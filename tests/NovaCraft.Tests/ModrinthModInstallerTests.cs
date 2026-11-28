using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ModrinthModInstallerTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftModInstallerTests", Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int DownloadRequests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (string.Equals(request.RequestUri?.Host, "cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
                DownloadRequests++;
            var response = respond(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private static byte[] JarPayload(byte marker)
    {
        var bytes = new byte[64];
        bytes[0] = (byte)'P'; bytes[1] = (byte)'K'; bytes[2] = 3; bytes[3] = 4;
        for (var index = 4; index < bytes.Length; index++) bytes[index] = (byte)(marker + index);
        return bytes;
    }

    private static string Sha512(byte[] bytes) =>
        Convert.ToHexString(SHA512.HashData(bytes)).ToLowerInvariant();

    private static JsonObject CreateVersion(
        string versionId, string projectId, string fileName, string fileUrl,
        byte[] content, JsonArray? dependencies = null) =>
        new()
        {
            ["id"] = versionId,
            ["project_id"] = projectId,
            ["version_number"] = "1.0.0",
            ["version_type"] = "release",
            ["date_published"] = "2026-11-01T00:00:00Z",
            ["game_versions"] = new JsonArray(JsonValue.Create("1.21.1")),
            ["loaders"] = new JsonArray(JsonValue.Create("fabric")),
            ["files"] = new JsonArray(new JsonObject
            {
                ["primary"] = true,
                ["filename"] = fileName,
                ["url"] = fileUrl,
                ["size"] = content.LongLength,
                ["hashes"] = new JsonObject { ["sha512"] = Sha512(content) }
            }),
            ["dependencies"] = dependencies ?? new JsonArray()
        };

    private static HttpResponseMessage Json(JsonNode node) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json")
        };

    private static HttpClient CreateClient(
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        out StubHandler handler)
    {
        handler = new StubHandler(respond);
        return new HttpClient(handler);
    }

    [Fact]
    public async Task InstallAsync_InstallsNestedRequiredDependenciesAndSavesManifest()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        var rootBytes = JarPayload(11);
        var depABytes = JarPayload(33);
        var depBBytes = JarPayload(55);

        var root = CreateVersion("root-v1", "root-project", "root.jar",
            "https://cdn.modrinth.com/root.jar", rootBytes,
            new JsonArray(new JsonObject
            {
                ["dependency_type"] = "required", ["project_id"] = "dep-a", ["version_id"] = "dep-a-v1"
            }));
        var depA = CreateVersion("dep-a-v1", "dep-a", "dep-a.jar",
            "https://cdn.modrinth.com/dep-a.jar", depABytes,
            new JsonArray(new JsonObject
            {
                ["dependency_type"] = "required", ["project_id"] = "dep-b", ["version_id"] = "dep-b-v1"
            }));
        var depB = CreateVersion("dep-b-v1", "dep-b", "dep-b.jar",
            "https://cdn.modrinth.com/dep-b.jar", depBBytes);

        using var http = CreateClient(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.modrinth.com" && uri.AbsolutePath.EndsWith("/version/dep-a-v1", StringComparison.Ordinal)) return Json(depA);
            if (uri.Host == "api.modrinth.com" && uri.AbsolutePath.EndsWith("/version/dep-b-v1", StringComparison.Ordinal)) return Json(depB);
            if (uri.Host == "cdn.modrinth.com" && uri.AbsolutePath == "/root.jar") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(rootBytes) };
            if (uri.Host == "cdn.modrinth.com" && uri.AbsolutePath == "/dep-a.jar") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(depABytes) };
            if (uri.Host == "cdn.modrinth.com" && uri.AbsolutePath == "/dep-b.jar") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(depBBytes) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }, out _);

        var plan = await ModrinthModInstaller.PrepareAsync(http, "root-project", root, "1.21.1", "fabric", mods);
        var result = await ModrinthModInstaller.InstallAsync(http, plan, false);

        Assert.Equal(3, result.InstalledFiles);
        Assert.Equal(rootBytes, await File.ReadAllBytesAsync(Path.Combine(mods, "root.jar")));
        Assert.Equal(depABytes, await File.ReadAllBytesAsync(Path.Combine(mods, "dep-a.jar")));
        Assert.Equal(depBBytes, await File.ReadAllBytesAsync(Path.Combine(mods, "dep-b.jar")));

        var manifest = ModrinthModManifestStore.Load(mods, "1.21.1", "fabric");
        Assert.Equal(3, manifest.Mods.Count);
        Assert.False(manifest.Mods.Single(item => item.ProjectId == "root-project").InstalledAsDependency);
        Assert.True(manifest.Mods.Single(item => item.ProjectId == "dep-a").InstalledAsDependency);
        Assert.True(manifest.Mods.Single(item => item.ProjectId == "dep-b").InstalledAsDependency);
    }

    [Fact]
    public async Task InstallAsync_DoesNotInstallOptionalDependenciesWhenNotSelected()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        var rootBytes = JarPayload(13);
        var optionalBytes = JarPayload(71);
        var root = CreateVersion("root-v1", "root-project", "root.jar",
            "https://cdn.modrinth.com/root.jar", rootBytes,
            new JsonArray(new JsonObject
            {
                ["dependency_type"] = "optional", ["project_id"] = "optional-project", ["version_id"] = "optional-v1"
            }));
        var optional = CreateVersion("optional-v1", "optional-project", "optional.jar",
            "https://cdn.modrinth.com/optional.jar", optionalBytes);

        using var http = CreateClient(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.modrinth.com" && uri.AbsolutePath.EndsWith("/version/optional-v1", StringComparison.Ordinal)) return Json(optional);
            if (uri.Host == "cdn.modrinth.com" && uri.AbsolutePath == "/root.jar") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(rootBytes) };
            if (uri.Host == "cdn.modrinth.com" && uri.AbsolutePath == "/optional.jar") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(optionalBytes) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }, out var handler);

        var plan = await ModrinthModInstaller.PrepareAsync(http, "root-project", root, "1.21.1", "fabric", mods);
        Assert.Single(plan.Resolution.OptionalFiles);

        var result = await ModrinthModInstaller.InstallAsync(http, plan, false);
        Assert.Equal(1, result.InstalledFiles);
        Assert.True(File.Exists(Path.Combine(mods, "root.jar")));
        Assert.False(File.Exists(Path.Combine(mods, "optional.jar")));
        Assert.Equal(1, handler.DownloadRequests);
    }

    [Fact]
    public async Task InstallAsync_RollsBackStagingWhenLaterDownloadFails()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        var rootBytes = JarPayload(21);
        var depBytes = JarPayload(44);
        var root = CreateVersion("root-v1", "root-project", "root.jar",
            "https://cdn.modrinth.com/root.jar", rootBytes,
            new JsonArray(new JsonObject
            {
                ["dependency_type"] = "required", ["project_id"] = "dep-project", ["version_id"] = "dep-v1"
            }));
        var dep = CreateVersion("dep-v1", "dep-project", "dep.jar",
            "https://cdn.modrinth.com/dep.jar", depBytes);

        using var http = CreateClient(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.modrinth.com" && uri.AbsolutePath.EndsWith("/version/dep-v1", StringComparison.Ordinal)) return Json(dep);
            if (uri.Host == "cdn.modrinth.com" && uri.AbsolutePath == "/root.jar") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(rootBytes) };
            if (uri.Host == "cdn.modrinth.com" && uri.AbsolutePath == "/dep.jar") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }, out _);

        var plan = await ModrinthModInstaller.PrepareAsync(http, "root-project", root, "1.21.1", "fabric", mods);
        await Assert.ThrowsAsync<HttpRequestException>(() => ModrinthModInstaller.InstallAsync(http, plan, false));

        Assert.Empty(Directory.EnumerateFiles(mods, "*.jar"));
        Assert.Empty(Directory.EnumerateDirectories(mods));
        Assert.False(File.Exists(ModrinthModManifestStore.GetManifestPath(mods)));
    }

    [Fact]
    public async Task PrepareAsync_RejectsTamperedManifestFile()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        var expected = JarPayload(41);
        var tampered = JarPayload(42);
        await File.WriteAllBytesAsync(Path.Combine(mods, "root.jar"), tampered);

        var manifest = new ModrinthInstalledModManifest
        {
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            Mods =
            {
                new ModrinthInstalledMod("root-project", "root-v1", "root.jar", Sha512(expected), false, "1.0.0")
            }
        };
        ModrinthModManifestStore.SaveAtomic(mods, manifest);

        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var root = CreateVersion("root-v1", "root-project", "root.jar",
            "https://cdn.modrinth.com/root.jar", expected);

        await Assert.ThrowsAsync<CryptographicException>(() =>
            ModrinthModInstaller.PrepareAsync(http, "other-project", root, "1.21.1", "fabric", mods));
    }
}
