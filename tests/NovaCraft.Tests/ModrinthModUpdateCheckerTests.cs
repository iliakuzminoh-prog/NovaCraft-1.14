using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ModrinthModUpdateCheckerTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftModUpdateTests", Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int ApiRequests { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ApiRequests++;
            LastRequestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var response = respond(request);
            response.RequestMessage = request;
            return response;
        }
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA512.HashData(bytes)).ToLowerInvariant();

    private static void SaveInstalledMod(string mods, byte[] bytes)
    {
        Directory.CreateDirectory(mods);
        File.WriteAllBytes(System.IO.Path.Combine(mods, "sample.jar"), bytes);
        ModrinthModManifestStore.SaveAtomic(mods, new ModrinthInstalledModManifest
        {
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            Mods =
            {
                new ModrinthInstalledMod("project-1", "version-old", "sample.jar", Hash(bytes), false, "1.0.0")
            }
        });
    }

    private static JsonObject LatestVersion(string url = "https://cdn.modrinth.com/new/sample.jar") =>
        new()
        {
            ["id"] = "version-new",
            ["project_id"] = "project-1",
            ["version_number"] = "2.0.0",
            ["changelog"] = "Compatibility fixes",
            ["files"] = new JsonArray(new JsonObject
            {
                ["primary"] = true,
                ["filename"] = "sample-2.0.0.jar",
                ["url"] = url,
                ["size"] = 128,
                ["hashes"] = new JsonObject { ["sha512"] = new string('a', 128) }
            })
        };

    private static HttpResponseMessage Json(JsonNode node) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json")
        };

    [Fact]
    public async Task CheckAsync_WaitsForFileMutationBeforeReadingManifest()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        ModrinthModManifestStore.SaveAtomic(mods, new ModrinthInstalledModManifest
        {
            MinecraftVersion = "1.21.1",
            Loader = "fabric"
        });

        await ModrinthModFileOperationGate.Gate.WaitAsync();
        Task<ModrinthModUpdateCheckResult> check;
        try
        {
            using var http = new HttpClient(new StubHandler(_ =>
                throw new InvalidOperationException("No API call should be made for an empty manifest.")));
            check = ModrinthModUpdateChecker.CheckAsync(http, mods, "1.21.1", "fabric");
            Assert.False(check.IsCompleted);
        }
        finally
        {
            ModrinthModFileOperationGate.Gate.Release();
        }

        var result = await check;
        Assert.Equal(0, result.CheckedMods);
        Assert.Empty(result.Updates);
    }

    [Fact]
    public async Task CheckAsync_FindsLatestCompatibleVersionUsingSha512Endpoint()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var installedBytes = new byte[] { 1, 2, 3, 4, 5 };
        SaveInstalledMod(mods, installedBytes);
        var key = Hash(installedBytes);

        var handler = new StubHandler(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v2/version_files/update", request.RequestUri?.AbsolutePath);
            return Json(new JsonObject { [key] = LatestVersion() });
        });
        using var http = new HttpClient(handler);

        var result = await ModrinthModUpdateChecker.CheckAsync(http, mods, "1.21.1", "fabric");

        var update = Assert.Single(result.Updates);
        Assert.Equal(1, result.CheckedMods);
        Assert.Equal("version-new", update.NewVersionId);
        Assert.Equal("2.0.0", update.NewVersionNumber);
        Assert.Equal("sample-2.0.0.jar", update.NewFileName);
        Assert.Equal("cdn.modrinth.com", update.DownloadUri.Host);
        var requestBody = JsonNode.Parse(handler.LastRequestBody!)!;
        Assert.Equal("sha512", requestBody["algorithm"]!.ToString());
        Assert.Equal("fabric", requestBody["loaders"]![0]!.ToString());
        Assert.Equal("1.21.1", requestBody["game_versions"]![0]!.ToString());
    }

    [Fact]
    public async Task CheckAsync_ReturnsNoUpdatesWhenApiDoesNotMatchInstalledHashes()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        SaveInstalledMod(mods, new byte[] { 9, 8, 7 });

        using var http = new HttpClient(new StubHandler(_ => Json(new JsonObject())));
        var result = await ModrinthModUpdateChecker.CheckAsync(http, mods, "1.21.1", "fabric");

        Assert.Equal(1, result.CheckedMods);
        Assert.Empty(result.Updates);
        Assert.Empty(result.MissingFiles);
    }

    [Fact]
    public async Task CheckAsync_RejectsTamperedInstalledFileBeforeCallingApi()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        SaveInstalledMod(mods, new byte[] { 1, 1, 1 });
        await File.WriteAllBytesAsync(System.IO.Path.Combine(mods, "sample.jar"), new byte[] { 2, 2, 2 });

        var handler = new StubHandler(_ => Json(new JsonObject()));
        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<CryptographicException>(() =>
            ModrinthModUpdateChecker.CheckAsync(http, mods, "1.21.1", "fabric"));

        Assert.Equal(0, handler.ApiRequests);
    }

    [Fact]
    public async Task CheckAsync_RejectsNonOfficialDownloadHost()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var bytes = new byte[] { 4, 5, 6 };
        SaveInstalledMod(mods, bytes);
        var key = Hash(bytes);

        using var http = new HttpClient(new StubHandler(_ =>
            Json(new JsonObject { [key] = LatestVersion("https://example.invalid/unsafe.jar") })));

        await Assert.ThrowsAsync<SecurityException>(() =>
            ModrinthModUpdateChecker.CheckAsync(http, mods, "1.21.1", "fabric"));
    }

    [Fact]
    public async Task CheckAsync_ReportsMissingFilesWithoutSendingThemToApi()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        SaveInstalledMod(mods, new byte[] { 7, 7, 7 });
        File.Delete(System.IO.Path.Combine(mods, "sample.jar"));

        var handler = new StubHandler(_ => Json(new JsonObject()));
        using var http = new HttpClient(handler);
        var result = await ModrinthModUpdateChecker.CheckAsync(http, mods, "1.21.1", "fabric");

        Assert.Equal(0, result.CheckedMods);
        Assert.Empty(result.Updates);
        Assert.Equal(new[] { "sample.jar" }, result.MissingFiles);
        Assert.Equal(0, handler.ApiRequests);
    }
}