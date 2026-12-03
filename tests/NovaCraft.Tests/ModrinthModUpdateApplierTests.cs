using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ModrinthModUpdateApplierTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftModUpdateApplyTests", Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = respond(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private static byte[] Payload(byte marker)
    {
        var bytes = new byte[64];
        bytes[0] = (byte)'P'; bytes[1] = (byte)'K'; bytes[2] = 3; bytes[3] = 4;
        for (var i = 4; i < bytes.Length; i++) bytes[i] = (byte)(marker + i);
        return bytes;
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA512.HashData(bytes)).ToLowerInvariant();

    private static JsonObject Version(
        string id, string projectId, string versionNumber, string fileName,
        byte[] bytes, JsonArray? dependencies = null) =>
        new()
        {
            ["id"] = id,
            ["project_id"] = projectId,
            ["version_number"] = versionNumber,
            ["version_type"] = "release",
            ["date_published"] = "2026-11-20T00:00:00Z",
            ["game_versions"] = new JsonArray(JsonValue.Create("1.21.1")),
            ["loaders"] = new JsonArray(JsonValue.Create("fabric")),
            ["files"] = new JsonArray(new JsonObject
            {
                ["primary"] = true,
                ["filename"] = fileName,
                ["url"] = "https://cdn.modrinth.com/" + fileName,
                ["size"] = bytes.LongLength,
                ["hashes"] = new JsonObject { ["sha512"] = Hash(bytes) }
            }),
            ["dependencies"] = dependencies ?? new JsonArray()
        };

    private static ModrinthModUpdate MakeUpdate(string oldName, string newName, byte[] newBytes) =>
        new(
            "root-project", "root-v1", "1.0.0", oldName,
            "root-v2", "2.0.0", newName,
            new Uri("https://cdn.modrinth.com/" + newName),
            Hash(newBytes), newBytes.LongLength, "test changelog");

    private static void SaveInstalled(string mods, string oldName, byte[] oldBytes)
    {
        Directory.CreateDirectory(mods);
        File.WriteAllBytes(System.IO.Path.Combine(mods, oldName), oldBytes);
        ModrinthModManifestStore.SaveAtomic(mods, new ModrinthInstalledModManifest
        {
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            Mods =
            {
                new ModrinthInstalledMod(
                    "root-project", "root-v1", oldName, Hash(oldBytes), false, "1.0.0")
            }
        });
    }

    private static HttpResponseMessage Json(JsonNode node) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage FileResponse(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static HttpClient CreateClient(
        JsonObject root,
        byte[] rootBytes,
        string? failingFile = null,
        JsonObject? dependency = null,
        byte[]? dependencyBytes = null) =>
        new(new StubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.modrinth.com" && uri.AbsolutePath == "/v2/version/root-v2")
                return Json(root);
            if (dependency is not null &&
                uri.Host == "api.modrinth.com" &&
                uri.AbsolutePath == "/v2/version/dependency-v1")
                return Json(dependency);
            if (uri.Host == "cdn.modrinth.com")
            {
                var name = uri.AbsolutePath.TrimStart('/');
                if (string.Equals(name, failingFile, StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                if (string.Equals(name, root["files"]![0]!["filename"]!.ToString(), StringComparison.Ordinal))
                    return FileResponse(rootBytes);
                if (dependency is not null && dependencyBytes is not null &&
                    string.Equals(name, dependency["files"]![0]!["filename"]!.ToString(), StringComparison.Ordinal))
                    return FileResponse(dependencyBytes);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

    [Fact]
    public async Task PrepareAsync_WaitsForModMutationBeforeReadingInstalledJar()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(15);
        var newBytes = Payload(35);
        SaveInstalled(mods, "root-old.jar", oldBytes);
        var rootVersion = Version("root-v2", "root-project", "2.0.0", "root-new.jar", newBytes);
        using var http = CreateClient(rootVersion, newBytes);

        await ModrinthModFileOperationGate.Gate.WaitAsync();
        Task<ModrinthModUpdatePlan> preparation;
        try
        {
            preparation = ModrinthModUpdateApplier.PrepareAsync(
                http,
                mods,
                "1.21.1",
                "fabric",
                MakeUpdate("root-old.jar", "root-new.jar", newBytes));
            Assert.False(preparation.IsCompleted);
        }
        finally
        {
            ModrinthModFileOperationGate.Gate.Release();
        }

        var plan = await preparation;
        Assert.Equal("root-v2", plan.Update.NewVersionId);
        Assert.Equal(newBytes.LongLength, plan.Update.Size);
    }

    [Fact]
    public async Task ApplyAsync_ReplacesOldJarAndInstallsRequiredDependency()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(3);
        var newBytes = Payload(17);
        var dependencyBytes = Payload(91);
        SaveInstalled(mods, "root-old.jar", oldBytes);

        var dependency = Version("dependency-v1", "dependency-project", "1.0.0",
            "dependency.jar", dependencyBytes);
        var root = Version("root-v2", "root-project", "2.0.0",
            "root-new.jar", newBytes,
            new JsonArray(new JsonObject
            {
                ["dependency_type"] = "required",
                ["project_id"] = "dependency-project",
                ["version_id"] = "dependency-v1"
            }));

        using var http = CreateClient(root, newBytes, dependency: dependency, dependencyBytes: dependencyBytes);
        var plan = await ModrinthModUpdateApplier.PrepareAsync(
            http, mods, "1.21.1", "fabric", MakeUpdate("root-old.jar", "root-new.jar", newBytes));
        var result = await ModrinthModUpdateApplier.ApplyAsync(http, plan);

        Assert.Equal(1, result.UpdatedFiles);
        Assert.Equal(1, result.InstalledDependencies);
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "root-old.jar")));
        Assert.Equal(newBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-new.jar")));
        Assert.Equal(dependencyBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "dependency.jar")));

        var manifest = ModrinthModManifestStore.Load(mods, "1.21.1", "fabric");
        Assert.Equal("root-v2", Assert.Single(manifest.Mods, item => item.ProjectId == "root-project").VersionId);
        Assert.Single(manifest.Mods, item => item.ProjectId == "dependency-project");
        Assert.Empty(Directory.GetDirectories(mods));
    }

    [Fact]
    public async Task ApplyAsync_WhenDependencyDownloadFailsKeepsOldJarAndManifest()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(5);
        var newBytes = Payload(25);
        var dependencyBytes = Payload(91);
        SaveInstalled(mods, "root-old.jar", oldBytes);

        var dependency = Version("dependency-v1", "dependency-project", "1.0.0",
            "dependency.jar", dependencyBytes);
        var root = Version("root-v2", "root-project", "2.0.0",
            "root-new.jar", newBytes,
            new JsonArray(new JsonObject
            {
                ["dependency_type"] = "required",
                ["project_id"] = "dependency-project",
                ["version_id"] = "dependency-v1"
            }));

        using var http = CreateClient(root, newBytes, "dependency.jar", dependency, dependencyBytes);
        var plan = await ModrinthModUpdateApplier.PrepareAsync(
            http, mods, "1.21.1", "fabric", MakeUpdate("root-old.jar", "root-new.jar", newBytes));

        await Assert.ThrowsAsync<HttpRequestException>(() => ModrinthModUpdateApplier.ApplyAsync(http, plan));

        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "root-new.jar")));
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "dependency.jar")));
        Assert.Empty(Directory.GetDirectories(mods));
        Assert.Equal("root-v1", Assert.Single(
            ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods).VersionId);
    }

    [Fact]
    public async Task ApplyAsync_RejectsOldJarChangedAfterPreparation()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(7);
        var newBytes = Payload(27);
        SaveInstalled(mods, "root-old.jar", oldBytes);
        var root = Version("root-v2", "root-project", "2.0.0", "root-new.jar", newBytes);
        using var http = CreateClient(root, newBytes);

        var plan = await ModrinthModUpdateApplier.PrepareAsync(
            http, mods, "1.21.1", "fabric", MakeUpdate("root-old.jar", "root-new.jar", newBytes));
        var changed = Payload(8);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar"), changed);

        await Assert.ThrowsAsync<CryptographicException>(() => ModrinthModUpdateApplier.ApplyAsync(http, plan));

        Assert.Equal(changed, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "root-new.jar")));
        Assert.Equal("root-v1", Assert.Single(
            ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods).VersionId);
    }

    [Fact]
    public async Task ApplyAsync_DoesNotOverwriteUntrackedFileAtNewName()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(9);
        var newBytes = Payload(29);
        var untracked = Payload(77);
        SaveInstalled(mods, "root-old.jar", oldBytes);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(mods, "root-new.jar"), untracked);
        var root = Version("root-v2", "root-project", "2.0.0", "root-new.jar", newBytes);
        using var http = CreateClient(root, newBytes);

        var plan = await ModrinthModUpdateApplier.PrepareAsync(
            http, mods, "1.21.1", "fabric", MakeUpdate("root-old.jar", "root-new.jar", newBytes));
        await Assert.ThrowsAsync<IOException>(() => ModrinthModUpdateApplier.ApplyAsync(http, plan));

        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
        Assert.Equal(untracked, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-new.jar")));
        Assert.Equal("root-v1", Assert.Single(
            ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods).VersionId);
    }

    [Fact]
    public async Task ApplyAsync_WhenCancelledBeforeMutationKeepsOldJarAndManifest()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(13);
        var newBytes = Payload(33);
        SaveInstalled(mods, "root-old.jar", oldBytes);
        var root = Version("root-v2", "root-project", "2.0.0", "root-new.jar", newBytes);
        using var http = CreateClient(root, newBytes);
        var plan = await ModrinthModUpdateApplier.PrepareAsync(
            http, mods, "1.21.1", "fabric", MakeUpdate("root-old.jar", "root-new.jar", newBytes));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ModrinthModUpdateApplier.ApplyAsync(http, plan, cancellationToken: cancellation.Token));

        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "root-new.jar")));
        Assert.Equal("root-v1", Assert.Single(
            ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods).VersionId);
        Assert.Empty(Directory.GetDirectories(mods));
    }

    [Fact]
    public async Task ApplyAsync_InstallsOptionalDependenciesOnlyWhenExplicitlySelected()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(35);
        var newBytes = Payload(45);
        var optionalBytes = Payload(55);
        SaveInstalled(mods, "root-old.jar", oldBytes);

        var optional = Version(
            "dependency-v1", "dependency-project", "1.0.0", "optional.jar", optionalBytes);
        var root = Version(
            "root-v2", "root-project", "2.0.0", "root-new.jar", newBytes,
            new JsonArray(new JsonObject
            {
                ["dependency_type"] = "optional",
                ["project_id"] = "dependency-project",
                ["version_id"] = "dependency-v1"
            }));

        using var http = CreateClient(root, newBytes, dependency: optional, dependencyBytes: optionalBytes);
        var plan = await ModrinthModUpdateApplier.PrepareAsync(
            http, mods, "1.21.1", "fabric", MakeUpdate("root-old.jar", "root-new.jar", newBytes));
        Assert.Single(plan.Resolution.OptionalFiles);

        var result = await ModrinthModUpdateApplier.ApplyAsync(
            http, plan, includeOptionalDependencies: true);

        Assert.Equal(1, result.UpdatedFiles);
        Assert.Equal(1, result.InstalledDependencies);
        Assert.True(File.Exists(System.IO.Path.Combine(mods, "optional.jar")));
        Assert.Equal(optionalBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "optional.jar")));
        Assert.Equal(2, ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods.Count);
    }

    [Fact]
    public async Task ApplyAsync_RestoresOldJarWhenManifestCommitFails()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(61);
        var newBytes = Payload(71);
        SaveInstalled(mods, "root-old.jar", oldBytes);

        var manifestPath = ModrinthModManifestStore.GetManifestPath(mods);
        var preservedManifestPath = System.IO.Path.Combine(temp.Path, "original-manifest.json");
        var root = Version("root-v2", "root-project", "2.0.0", "root-new.jar", newBytes);
        using var http = CreateClient(root, newBytes);
        var plan = await ModrinthModUpdateApplier.PrepareAsync(
            http, mods, "1.21.1", "fabric", MakeUpdate("root-old.jar", "root-new.jar", newBytes));

        var sabotageTriggered = false;
        var sabotagingProgress = new InlineProgress<ModrinthModInstallProgress>(value =>
        {
            // Trigger only after every replacement file has been downloaded and verified,
            // immediately before the applier begins moving the old JAR.
            if (!sabotageTriggered &&
                value.TotalFiles > 0 &&
                value.CompletedFiles == value.TotalFiles &&
                File.Exists(manifestPath) &&
                !Directory.Exists(manifestPath))
            {
                File.Move(manifestPath, preservedManifestPath);
                Directory.CreateDirectory(manifestPath);
                sabotageTriggered = true;
            }
        });

        Exception? commitError = null;
        try
        {
            commitError = await Record.ExceptionAsync(() =>
                ModrinthModUpdateApplier.ApplyAsync(http, plan, sabotagingProgress));
        }
        finally
        {
            if (Directory.Exists(manifestPath))
                Directory.Delete(manifestPath, recursive: true);
            if (File.Exists(preservedManifestPath))
                File.Move(preservedManifestPath, manifestPath, overwrite: true);
        }

        Assert.True(sabotageTriggered, "The manifest commit failure was not injected.");
        Assert.NotNull(commitError);
        Assert.True(
            commitError is IOException or UnauthorizedAccessException,
            "Unexpected manifest commit exception: " + commitError.GetType().FullName);

        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "root-new.jar")));
        Assert.Equal("root-v1", Assert.Single(
            ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods).VersionId);
        Assert.Empty(Directory.GetDirectories(mods));
    }

    [Fact]
    public async Task ApplyAsync_SupportsReplacingJarWithSameFileName()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(11);
        var newBytes = Payload(31);
        SaveInstalled(mods, "root.jar", oldBytes);
        var root = Version("root-v2", "root-project", "2.0.0", "root.jar", newBytes);
        using var http = CreateClient(root, newBytes);

        var plan = await ModrinthModUpdateApplier.PrepareAsync(
            http, mods, "1.21.1", "fabric", MakeUpdate("root.jar", "root.jar", newBytes));
        var result = await ModrinthModUpdateApplier.ApplyAsync(http, plan);

        Assert.Equal(1, result.UpdatedFiles);
        Assert.Equal(newBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root.jar")));
        Assert.Equal("root-v2", Assert.Single(
            ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods).VersionId);
        Assert.Empty(Directory.GetDirectories(mods));
    }
}
