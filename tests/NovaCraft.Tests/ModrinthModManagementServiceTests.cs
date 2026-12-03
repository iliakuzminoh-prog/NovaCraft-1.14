using System.Security.Cryptography;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ModrinthModManagementServiceTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftModManagementTests", Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }

    private static byte[] Payload(byte marker) =>
        Enumerable.Range(0, 64).Select(i => (byte)(marker + i)).ToArray();

    private static string Sha512(byte[] value) =>
        Convert.ToHexString(SHA512.HashData(value)).ToLowerInvariant();

    private static ModrinthInstalledModManifest CreateManifest(
        string projectId, string fileName, byte[] payload)
    {
        var manifest = new ModrinthInstalledModManifest
        {
            MinecraftVersion = "1.21.1",
            Loader = "fabric"
        };
        var file = new ModrinthInstallableFile(
            projectId, "version-1", "1.0", fileName,
            new Uri("https://cdn.modrinth.com/" + fileName),
            Sha512(payload), payload.Length, false);
        ModrinthModManifestStore.Upsert(manifest, new[] { file });
        return manifest;
    }

    [Fact]
    public async Task InspectAsync_ReportsVerifiedFile()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        var payload = Payload(3);
        File.WriteAllBytes(Path.Combine(mods, "example.jar"), payload);
        ModrinthModManifestStore.SaveAtomic(mods, CreateManifest("project-a", "example.jar", payload));

        var items = await ModrinthModManagementService.InspectAsync(mods, "1.21.1", "fabric");

        var item = Assert.Single(items);
        Assert.Equal(ModrinthManagedFileState.Verified, item.State);
        Assert.Equal(payload.Length, item.FileSize);
    }

    [Fact]
    public async Task InspectAsync_ReportsModifiedFileWithoutChangingIt()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        var original = Payload(5);
        var modified = Payload(9);
        File.WriteAllBytes(Path.Combine(mods, "example.jar"), modified);
        ModrinthModManifestStore.SaveAtomic(mods, CreateManifest("project-a", "example.jar", original));

        var items = await ModrinthModManagementService.InspectAsync(mods, "1.21.1", "fabric");

        Assert.Equal(ModrinthManagedFileState.Modified, Assert.Single(items).State);
        Assert.Equal(modified, File.ReadAllBytes(Path.Combine(mods, "example.jar")));
    }

    [Fact]
    public async Task InspectAsync_WaitsForFileMutationToFinish()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        var payload = Payload(31);
        File.WriteAllBytes(Path.Combine(mods, "example.jar"), payload);
        ModrinthModManifestStore.SaveAtomic(mods, CreateManifest("project-a", "example.jar", payload));

        await ModrinthModFileOperationGate.Gate.WaitAsync();
        Task<IReadOnlyList<ModrinthManagedModInfo>> inspection;
        try
        {
            inspection = ModrinthModManagementService.InspectAsync(mods, "1.21.1", "fabric");
            Assert.False(inspection.IsCompleted);
        }
        finally
        {
            ModrinthModFileOperationGate.Gate.Release();
        }

        var items = await inspection;
        Assert.Equal(ModrinthManagedFileState.Verified, Assert.Single(items).State);
    }

    [Fact]
    public async Task RemoveAsync_DeletesOnlyVerifiedFileAndManifestRecord()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        var payload = Payload(11);
        var file = Path.Combine(mods, "example.jar");
        File.WriteAllBytes(file, payload);
        ModrinthModManifestStore.SaveAtomic(mods, CreateManifest("project-a", "example.jar", payload));

        var result = await ModrinthModManagementService.RemoveAsync(
            mods, "1.21.1", "fabric", "project-a", deleteVerifiedFile: true);

        Assert.NotNull(result);
        Assert.True(result.FileDeleted);
        Assert.False(File.Exists(file));
        Assert.Empty(ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods);
    }

    [Fact]
    public async Task RemoveAsync_RefusesToDeleteModifiedFile()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        var original = Payload(13);
        var changed = Payload(17);
        var file = Path.Combine(mods, "example.jar");
        File.WriteAllBytes(file, changed);
        ModrinthModManifestStore.SaveAtomic(mods, CreateManifest("project-a", "example.jar", original));

        await Assert.ThrowsAsync<CryptographicException>(() =>
            ModrinthModManagementService.RemoveAsync(
                mods, "1.21.1", "fabric", "project-a", deleteVerifiedFile: true));

        Assert.Equal(changed, File.ReadAllBytes(file));
        Assert.Single(ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods);
    }

    [Fact]
    public async Task RemoveAsync_CanForgetModifiedFileWithoutDeletingIt()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        var original = Payload(21);
        var changed = Payload(25);
        var file = Path.Combine(mods, "example.jar");
        File.WriteAllBytes(file, changed);
        ModrinthModManifestStore.SaveAtomic(mods, CreateManifest("project-a", "example.jar", original));

        var result = await ModrinthModManagementService.RemoveAsync(
            mods, "1.21.1", "fabric", "project-a", deleteVerifiedFile: false);

        Assert.NotNull(result);
        Assert.False(result.FileDeleted);
        Assert.Equal(changed, File.ReadAllBytes(file));
        Assert.Empty(ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods);
    }
}
