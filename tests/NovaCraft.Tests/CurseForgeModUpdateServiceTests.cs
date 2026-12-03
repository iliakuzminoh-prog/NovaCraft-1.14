using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NovaCraft.Services;
using Xunit;

namespace NovaCraft.Tests;

public sealed class CurseForgeModUpdateServiceTests
{
    [Fact]
    public async Task CheckAsync_UsesStableNewerCompatibleFileAndReportsDependencyBlockers()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var oldBytes = "old-jar"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(mods, "old.jar"), oldBytes);
        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[]
        {
            CreateRecord(10, 20, "old.jar", oldBytes, "2026-12-01T10:00:00Z")
        });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var candidate = CreateFileJson(
            10, 21, "new.jar", "candidate"u8.ToArray(),
            "2026-12-02T10:00:00Z", "1.21.1", 1,
            new JsonArray(Dependency(99, 3)));

        using var apiHttp = new HttpClient(new StubHandler(request =>
        {
            Assert.Equal("/v1/mods/10/files", request.RequestUri!.AbsolutePath);
            Assert.Contains("gameVersion=1.21.1", request.RequestUri.Query);
            Assert.Contains("modLoaderType=4", request.RequestUri.Query);
            return JsonResponse(new JsonObject
            {
                ["data"] = new JsonArray(candidate.DeepClone())
            });
        }));

        var updates = await CurseForgeModUpdateService.CheckAsync(
            new CurseForgeApiClient(apiHttp),
            "test-api-key-123456789",
            mods,
            "1.21.1",
            "fabric");

        var plan = Assert.Single(updates);
        Assert.Equal(21, plan.Candidate.FileId);
        Assert.False(plan.CanApply);
        Assert.Equal(new[] { 99 }, plan.MissingRequiredDependencies);
        Assert.Empty(plan.InstalledIncompatibilities);
    }

    [Fact]
    public async Task CheckAsync_SkipsBetaAndWrongGameVersionFiles()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var oldBytes = "old-jar"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(mods, "old.jar"), oldBytes);
        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[]
        {
            CreateRecord(10, 20, "old.jar", oldBytes, "2026-12-01T10:00:00Z")
        });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var beta = CreateFileJson(
            10, 21, "beta.jar", "beta"u8.ToArray(),
            "2026-12-03T10:00:00Z", "1.21.1", 2);
        var wrongVersion = CreateFileJson(
            10, 22, "wrong.jar", "wrong"u8.ToArray(),
            "2026-12-04T10:00:00Z", "1.21.2", 1);

        using var apiHttp = new HttpClient(new StubHandler(_ =>
            JsonResponse(new JsonObject
            {
                ["data"] = new JsonArray(beta, wrongVersion)
            })));

        var updates = await CurseForgeModUpdateService.CheckAsync(
            new CurseForgeApiClient(apiHttp),
            "test-api-key-123456789",
            mods,
            "1.21.1",
            "fabric");

        Assert.Empty(updates);
    }

    [Fact]
    public async Task ApplyAsync_ReplacesVerifiedManagedFileAndUpdatesManifest()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var oldBytes = "old-jar"u8.ToArray();
        var newBytes = CreateJarBytes();
        var oldPath = Path.Combine(mods, "old.jar");
        var newPath = Path.Combine(mods, "new.jar");
        await File.WriteAllBytesAsync(oldPath, oldBytes);

        var current = CreateRecord(
            10, 20, "old.jar", oldBytes, "2026-12-01T10:00:00Z");
        var candidate = CreateRecord(
            10, 21, "new.jar", newBytes, "2026-12-02T10:00:00Z");

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[] { current });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var candidateJson = CreateFileJson(
            10, 21, "new.jar", newBytes,
            "2026-12-02T10:00:00Z", "1.21.1", 1);

        using var apiHttp = new HttpClient(new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/mods/10/files/21")
            {
                return JsonResponse(new JsonObject
                {
                    ["data"] = candidateJson.DeepClone()
                });
            }

            if (request.RequestUri.AbsolutePath == "/v1/mods/10/files/21/download-url")
            {
                return JsonResponse(new JsonObject
                {
                    ["data"] = "https://edge.forgecdn.net/files/10/21/new.jar"
                });
            }

            throw new InvalidOperationException("Unexpected API request: " + request.RequestUri);
        }));

        using var downloadHttp = new HttpClient(new StubHandler(request =>
        {
            Assert.Equal("edge.forgecdn.net", request.RequestUri!.Host);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(newBytes)
            };
        }));

        var plan = new CurseForgeModUpdatePlan(
            current, candidate, Array.Empty<int>(), Array.Empty<int>());

        var result = await CurseForgeModUpdateService.ApplyAsync(
            new CurseForgeApiClient(apiHttp),
            downloadHttp,
            "test-api-key-123456789",
            mods,
            "1.21.1",
            "fabric",
            plan);

        Assert.Equal(20, result.Previous.FileId);
        Assert.Equal(21, result.Updated.FileId);
        Assert.False(File.Exists(oldPath));
        Assert.True(File.Exists(newPath));
        Assert.Equal(newBytes, await File.ReadAllBytesAsync(newPath));

        var updatedManifest = CurseForgeModManifestStore.Load(mods, "1.21.1", "fabric");
        var saved = Assert.Single(updatedManifest.Mods);
        Assert.Equal(21, saved.FileId);
        Assert.Equal("new.jar", saved.FileName);
        await CurseForgeModManifestStore.VerifyManagedFilesAsync(mods, updatedManifest);

        Assert.Empty(Directory.GetDirectories(
            mods, ".novacraft-curseforge-update-*", SearchOption.TopDirectoryOnly));
    }


    [Fact]
    public async Task CheckAsync_ReportsConflictWithAlreadyInstalledCurseForgeProject()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var firstBytes = "first-mod"u8.ToArray();
        var secondBytes = "second-mod"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(mods, "first.jar"), firstBytes);
        await File.WriteAllBytesAsync(Path.Combine(mods, "second.jar"), secondBytes);

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[]
        {
            CreateRecord(10, 20, "first.jar", firstBytes, "2026-12-01T10:00:00Z"),
            CreateRecord(20, 30, "second.jar", secondBytes, "2026-12-01T10:00:00Z")
        });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var candidate = CreateFileJson(
            10,
            21,
            "first-new.jar",
            "candidate"u8.ToArray(),
            "2026-12-02T10:00:00Z",
            "1.21.1",
            1,
            new JsonArray(Dependency(20, 5)));

        using var apiHttp = new HttpClient(new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/mods/10/files")
            {
                return JsonResponse(new JsonObject
                {
                    ["data"] = new JsonArray(candidate.DeepClone())
                });
            }

            if (request.RequestUri.AbsolutePath == "/v1/mods/20/files")
                return JsonResponse(new JsonObject { ["data"] = new JsonArray() });

            throw new InvalidOperationException("Unexpected API request: " + request.RequestUri);
        }));

        var plans = await CurseForgeModUpdateService.CheckAsync(
            new CurseForgeApiClient(apiHttp),
            "test-api-key-123456789",
            mods,
            "1.21.1",
            "fabric");

        var plan = Assert.Single(plans);
        Assert.Equal(10, plan.Current.ModId);
        Assert.Equal(new[] { 20 }, plan.InstalledIncompatibilities);
        Assert.Empty(plan.MissingRequiredDependencies);
        Assert.False(plan.CanApply);
    }

    [Fact]
    public async Task ApplyAsync_WhenNewFileNameBelongsToUnmanagedJar_PreservesItAndOldMod()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var oldBytes = "old-managed-jar"u8.ToArray();
        var newBytes = CreateJarBytes();
        var userBytes = "user-owned jar with the same name"u8.ToArray();
        var oldPath = Path.Combine(mods, "old.jar");
        var newPath = Path.Combine(mods, "new.jar");
        await File.WriteAllBytesAsync(oldPath, oldBytes);
        await File.WriteAllBytesAsync(newPath, userBytes);

        var current = CreateRecord(
            10, 20, "old.jar", oldBytes, "2026-12-01T10:00:00Z");
        var candidate = CreateRecord(
            10, 21, "new.jar", newBytes, "2026-12-02T10:00:00Z");

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[] { current });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var candidateJson = CreateFileJson(
            10, 21, "new.jar", newBytes,
            "2026-12-02T10:00:00Z", "1.21.1", 1);

        using var apiHttp = new HttpClient(new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/mods/10/files/21")
            {
                return JsonResponse(new JsonObject
                {
                    ["data"] = candidateJson.DeepClone()
                });
            }

            if (request.RequestUri.AbsolutePath == "/v1/mods/10/files/21/download-url")
            {
                return JsonResponse(new JsonObject
                {
                    ["data"] = "https://edge.forgecdn.net/files/10/21/new.jar"
                });
            }

            throw new InvalidOperationException("Unexpected API request: " + request.RequestUri);
        }));

        var downloadCalls = 0;
        using var downloadHttp = new HttpClient(new StubHandler(_ =>
        {
            downloadCalls++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(newBytes)
            };
        }));

        var plan = new CurseForgeModUpdatePlan(
            current, candidate, Array.Empty<int>(), Array.Empty<int>());

        await Assert.ThrowsAsync<IOException>(() =>
            CurseForgeModUpdateService.ApplyAsync(
                new CurseForgeApiClient(apiHttp),
                downloadHttp,
                "test-api-key-123456789",
                mods,
                "1.21.1",
                "fabric",
                plan));

        Assert.Equal(0, downloadCalls);
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(oldPath));
        Assert.Equal(userBytes, await File.ReadAllBytesAsync(newPath));

        var saved = Assert.Single(
            CurseForgeModManifestStore.Load(mods, "1.21.1", "fabric").Mods);
        Assert.Equal(20, saved.FileId);
        Assert.Equal("old.jar", saved.FileName);
    }

    [Fact]
    public async Task ApplyAsync_WhenDownloadedSha1DoesNotMatch_PreservesOldModAndManifest()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var oldBytes = "old-managed-jar"u8.ToArray();
        var newBytes = CreateJarBytes();
        var wrongBytes = (byte[])newBytes.Clone();
        wrongBytes[^1] ^= 0x5A;

        var oldPath = Path.Combine(mods, "old.jar");
        var newPath = Path.Combine(mods, "new.jar");
        await File.WriteAllBytesAsync(oldPath, oldBytes);

        var current = CreateRecord(
            10, 20, "old.jar", oldBytes, "2026-12-01T10:00:00Z");
        var candidate = CreateRecord(
            10, 21, "new.jar", newBytes, "2026-12-02T10:00:00Z");

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[] { current });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var candidateJson = CreateFileJson(
            10, 21, "new.jar", newBytes,
            "2026-12-02T10:00:00Z", "1.21.1", 1);

        using var apiHttp = new HttpClient(new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/mods/10/files/21")
            {
                return JsonResponse(new JsonObject
                {
                    ["data"] = candidateJson.DeepClone()
                });
            }

            if (request.RequestUri.AbsolutePath == "/v1/mods/10/files/21/download-url")
            {
                return JsonResponse(new JsonObject
                {
                    ["data"] = "https://edge.forgecdn.net/files/10/21/new.jar"
                });
            }

            throw new InvalidOperationException("Unexpected API request: " + request.RequestUri);
        }));

        using var downloadHttp = new HttpClient(new StubHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(wrongBytes)
            }));

        var plan = new CurseForgeModUpdatePlan(
            current, candidate, Array.Empty<int>(), Array.Empty<int>());

        await Assert.ThrowsAsync<CryptographicException>(() =>
            CurseForgeModUpdateService.ApplyAsync(
                new CurseForgeApiClient(apiHttp),
                downloadHttp,
                "test-api-key-123456789",
                mods,
                "1.21.1",
                "fabric",
                plan));

        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(oldPath));
        Assert.False(File.Exists(newPath));

        var saved = Assert.Single(
            CurseForgeModManifestStore.Load(mods, "1.21.1", "fabric").Mods);
        Assert.Equal(20, saved.FileId);
        Assert.Equal("old.jar", saved.FileName);

        Assert.Empty(Directory.GetDirectories(
            mods, ".novacraft-curseforge-update-*", SearchOption.TopDirectoryOnly));
    }

    private static CurseForgeInstalledModManifest CreateManifest() =>
        new() { MinecraftVersion = "1.21.1", Loader = "fabric" };

    private static CurseForgeInstalledMod CreateRecord(
        int modId,
        int fileId,
        string fileName,
        byte[] bytes,
        string fileDateUtc)
    {
        return new CurseForgeInstalledMod(
            modId,
            fileId,
            "Example Mod",
            "Version " + fileId,
            fileName,
            bytes.LongLength,
            Convert.ToHexString(SHA1.HashData(bytes)),
            DateTimeOffset.Parse(fileDateUtc));
    }

    private static JsonObject CreateFileJson(
        int modId,
        int fileId,
        string fileName,
        byte[] bytes,
        string fileDateUtc,
        string gameVersion,
        int releaseType,
        JsonArray? dependencies = null)
    {
        return new JsonObject
        {
            ["id"] = fileId,
            ["modId"] = modId,
            ["displayName"] = "Version " + fileId,
            ["fileName"] = fileName,
            ["fileLength"] = bytes.LongLength,
            ["fileDate"] = fileDateUtc,
            ["isAvailable"] = true,
            ["isServerPack"] = false,
            ["releaseType"] = releaseType,
            ["gameVersions"] = new JsonArray(gameVersion),
            ["hashes"] = new JsonArray(new JsonObject
            {
                ["algo"] = 1,
                ["value"] = Convert.ToHexString(SHA1.HashData(bytes))
            }),
            ["dependencies"] = dependencies ?? new JsonArray()
        };
    }

    private static JsonObject Dependency(int modId, int relationType) =>
        new()
        {
            ["modId"] = modId,
            ["relationType"] = relationType
        };

    private static byte[] CreateJarBytes()
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("META-INF/example.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("test");
        }

        return memory.ToArray();
    }

    private static HttpResponseMessage JsonResponse(JsonObject node) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                node.ToJsonString(),
                System.Text.Encoding.UTF8,
                "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "NovaCraftCurseForgeUpdate",
            Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, true);
            }
            catch
            {
            }
        }
    }
}
