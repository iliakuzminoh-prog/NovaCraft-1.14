using System.Security.Cryptography;
using NovaCraft.Services;
using Xunit;

namespace NovaCraft.Tests;

public sealed class CurseForgeModManifestStoreTests
{
    [Fact]
    public async Task SaveAndLoad_RoundTripsIdentityAndVerifiesManagedFile()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var bytes = "verified CurseForge JAR"u8.ToArray();
        var fileName = "example-mod.jar";
        await File.WriteAllBytesAsync(Path.Combine(mods, fileName), bytes);

        var record = CreateRecord(
            modId: 101,
            fileId: 202,
            fileName,
            bytes,
            displayName: "Example Mod",
            versionLabel: "Example Mod 1.2.3");

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[] { record });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var loaded = CurseForgeModManifestStore.Load(mods, "1.21.1", "FABRIC");
        var saved = Assert.Single(loaded.Mods);

        Assert.Equal(101, saved.ModId);
        Assert.Equal(202, saved.FileId);
        Assert.Equal("example-mod.jar", saved.FileName);
        Assert.Equal(record.Sha1, saved.Sha1);
        Assert.Equal(bytes.Length, saved.Size);
        Assert.Equal("fabric", loaded.Loader);

        await CurseForgeModManifestStore.VerifyManagedFilesAsync(mods, loaded);
    }

    [Fact]
    public void Load_DoesNotClaimUnmanagedJarsFoundInModsDirectory()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        File.WriteAllText(Path.Combine(mods, "manually-added.jar"), "user file");

        var manifest = CurseForgeModManifestStore.Load(mods, "1.21.1", "fabric");

        Assert.Empty(manifest.Mods);
        Assert.True(File.Exists(Path.Combine(mods, "manually-added.jar")));
    }

    [Fact]
    public void Load_RejectsManifestFromAnotherGameVersionOrLoader()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        CurseForgeModManifestStore.SaveAtomic(mods, CreateManifest());

        Assert.Throws<InvalidDataException>(() =>
            CurseForgeModManifestStore.Load(mods, "1.20.1", "fabric"));
        Assert.Throws<InvalidDataException>(() =>
            CurseForgeModManifestStore.Load(mods, "1.21.1", "forge"));
    }

    [Fact]
    public void Upsert_IsIdempotentForSameProviderFileButRejectsImplicitUpdate()
    {
        var manifest = CreateManifest();
        var firstBytes = "first provider file"u8.ToArray();
        var first = CreateRecord(101, 202, "example.jar", firstBytes);

        CurseForgeModManifestStore.Upsert(manifest, new[] { first });
        CurseForgeModManifestStore.Upsert(manifest, new[] { first });

        Assert.Single(manifest.Mods);

        var newer = CreateRecord(
            101, 303, "example-new.jar", "updated provider file"u8.ToArray());

        Assert.Throws<InvalidOperationException>(() =>
            CurseForgeModManifestStore.Upsert(manifest, new[] { newer }));
        Assert.Equal(202, Assert.Single(manifest.Mods).FileId);
    }

    [Theory]
    [InlineData("../outside.jar")]
    [InlineData(@"..\outside.jar")]
    [InlineData("CON.jar")]
    [InlineData("nul.jar")]
    [InlineData("folder/mod.jar")]
    [InlineData("mod.txt")]
    [InlineData("trailing-dot.jar.")]
    public void Upsert_RejectsUnsafeJarFileNames(string fileName)
    {
        var manifest = CreateManifest();
        var record = CreateRecord(1, 2, fileName, "sample"u8.ToArray());

        Assert.Throws<InvalidDataException>(() =>
            CurseForgeModManifestStore.Upsert(manifest, new[] { record }));
    }

    [Fact]
    public void Upsert_RejectsDuplicateModIdsAndFileNames()
    {
        var manifest = CreateManifest();
        var first = CreateRecord(1, 11, "first.jar", "first"u8.ToArray());
        var secondId = CreateRecord(1, 12, "second.jar", "second"u8.ToArray());

        CurseForgeModManifestStore.Upsert(manifest, new[] { first });
        Assert.Throws<InvalidOperationException>(() =>
            CurseForgeModManifestStore.Upsert(manifest, new[] { secondId }));

        var secondName = CreateRecord(2, 22, "first.jar", "other"u8.ToArray());
        Assert.Throws<InvalidDataException>(() =>
            CurseForgeModManifestStore.Upsert(manifest, new[] { secondName }));
    }

    [Fact]
    public async Task VerifyManagedFilesAsync_RejectsChangedJarContents()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var original = "original"u8.ToArray();
        var path = Path.Combine(mods, "example.jar");
        await File.WriteAllBytesAsync(path, original);

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(
            manifest,
            new[] { CreateRecord(1, 2, "example.jar", original) });

        await File.WriteAllTextAsync(path, "tampered");

        await Assert.ThrowsAsync<CryptographicException>(() =>
            CurseForgeModManifestStore.VerifyManagedFilesAsync(mods, manifest));
    }

    [Fact]
    public async Task VerifyManagedFilesAsync_RejectsChangedJarSize()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var original = "original"u8.ToArray();
        var path = Path.Combine(mods, "example.jar");
        await File.WriteAllBytesAsync(path, original);

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(
            manifest,
            new[] { CreateRecord(1, 2, "example.jar", original) });

        await File.WriteAllTextAsync(path, "this file is now longer");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CurseForgeModManifestStore.VerifyManagedFilesAsync(mods, manifest));
    }

    [Fact]
    public async Task DeleteIfHashMatchesAsync_PreservesFileThatWasChangedAfterInstall()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var expectedBytes = "expected"u8.ToArray();
        var path = Path.Combine(mods, "example.jar");
        await File.WriteAllBytesAsync(path, "user changed this"u8.ToArray());

        var record = CreateRecord(1, 2, "example.jar", expectedBytes);
        var deleted = await CurseForgeModManifestStore.DeleteIfHashMatchesAsync(mods, record);

        Assert.False(deleted);
        Assert.True(File.Exists(path));
        Assert.Equal("user changed this", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task DeleteIfHashMatchesAsync_DeletesOnlyTheExactCommittedBytes()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var expectedBytes = "newly committed file"u8.ToArray();
        var path = Path.Combine(mods, "example.jar");
        await File.WriteAllBytesAsync(path, expectedBytes);

        var record = CreateRecord(1, 2, "example.jar", expectedBytes);
        var deleted = await CurseForgeModManifestStore.DeleteIfHashMatchesAsync(mods, record);

        Assert.True(deleted);
        Assert.False(File.Exists(path));
    }


    [Fact]
    public async Task InspectAsync_ClassifiesVerifiedMissingModifiedAndUnmanagedFiles()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var verifiedBytes = "verified"u8.ToArray();
        var modifiedBytes = "tampered"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(mods, "verified.jar"), verifiedBytes);
        await File.WriteAllBytesAsync(Path.Combine(mods, "modified.jar"), modifiedBytes);
        await File.WriteAllTextAsync(Path.Combine(mods, "manual.jar"), "user data");

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[]
        {
            CreateRecord(1, 11, "verified.jar", verifiedBytes),
            CreateRecord(2, 22, "missing.jar", "missing"u8.ToArray()),
            CreateRecord(3, 33, "modified.jar", "original"u8.ToArray())
        });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var items = await CurseForgeModManifestStore.InspectAsync(mods, "1.21.1", "fabric");

        Assert.Equal(3, items.Count);
        Assert.Equal(CurseForgeManagedFileState.Verified, items.Single(item => item.Mod.ModId == 1).State);
        Assert.Equal(CurseForgeManagedFileState.Missing, items.Single(item => item.Mod.ModId == 2).State);
        Assert.Equal(CurseForgeManagedFileState.Modified, items.Single(item => item.Mod.ModId == 3).State);
        Assert.True(File.Exists(Path.Combine(mods, "manual.jar")));
    }

    [Fact]
    public async Task RemoveAsync_DeletesVerifiedManagedJarAndRemovesManifestRecord()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var bytes = "verified removal"u8.ToArray();
        var jarPath = Path.Combine(mods, "managed.jar");
        await File.WriteAllBytesAsync(jarPath, bytes);

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[]
        {
            CreateRecord(10, 20, "managed.jar", bytes)
        });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var result = await CurseForgeModManifestStore.RemoveAsync(
            mods, "1.21.1", "fabric", 10);

        Assert.NotNull(result);
        Assert.True(result.ManifestEntryRemoved);
        Assert.True(result.FileDeleted);
        Assert.False(File.Exists(jarPath));
        Assert.Empty(CurseForgeModManifestStore.Load(mods, "1.21.1", "fabric").Mods);
        Assert.Empty(Directory.GetDirectories(mods, ".novacraft-curseforge-remove-*", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task RemoveAsync_PreservesModifiedJarAndRemovesOnlyManifestRecord()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var original = "original"u8.ToArray();
        var changed = "tampered"u8.ToArray();
        var jarPath = Path.Combine(mods, "managed.jar");
        await File.WriteAllBytesAsync(jarPath, changed);

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[]
        {
            CreateRecord(10, 20, "managed.jar", original)
        });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var result = await CurseForgeModManifestStore.RemoveAsync(
            mods, "1.21.1", "fabric", 10);

        Assert.NotNull(result);
        Assert.True(result.ManifestEntryRemoved);
        Assert.False(result.FileDeleted);
        Assert.NotNull(result.Warning);
        Assert.True(File.Exists(jarPath));
        Assert.Equal(changed, await File.ReadAllBytesAsync(jarPath));
        Assert.Empty(CurseForgeModManifestStore.Load(mods, "1.21.1", "fabric").Mods);
    }

    [Fact]
    public async Task RemoveAsync_RemovesStaleManifestEntryWhenJarIsMissing()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[]
        {
            CreateRecord(10, 20, "missing.jar", "expected bytes"u8.ToArray())
        });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var result = await CurseForgeModManifestStore.RemoveAsync(
            mods, "1.21.1", "fabric", 10);

        Assert.NotNull(result);
        Assert.True(result.ManifestEntryRemoved);
        Assert.False(result.FileDeleted);
        Assert.Empty(CurseForgeModManifestStore.Load(mods, "1.21.1", "fabric").Mods);
    }

    [Fact]
    public async Task RemoveAsync_ReturnsNullForUnknownProviderModId()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);

        var manifest = CreateManifest();
        CurseForgeModManifestStore.Upsert(manifest, new[]
        {
            CreateRecord(10, 20, "managed.jar", "expected"u8.ToArray())
        });
        CurseForgeModManifestStore.SaveAtomic(mods, manifest);

        var result = await CurseForgeModManifestStore.RemoveAsync(
            mods, "1.21.1", "fabric", 999);

        Assert.Null(result);
        Assert.Single(CurseForgeModManifestStore.Load(mods, "1.21.1", "fabric").Mods);
    }

    private static CurseForgeInstalledModManifest CreateManifest() =>
        new()
        {
            MinecraftVersion = "1.21.1",
            Loader = "fabric"
        };

    private static CurseForgeInstalledMod CreateRecord(
        int modId,
        int fileId,
        string fileName,
        byte[] bytes,
        string displayName = "Example Mod",
        string versionLabel = "1.0")
    {
        return new CurseForgeInstalledMod(
            modId,
            fileId,
            displayName,
            versionLabel,
            fileName,
            bytes.LongLength,
            Convert.ToHexString(SHA1.HashData(bytes)),
            DateTimeOffset.Parse("2026-12-03T00:00:00Z"));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftCurseForgeManifest", Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }
}
