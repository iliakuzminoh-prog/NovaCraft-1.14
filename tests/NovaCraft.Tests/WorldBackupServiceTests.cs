using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class WorldBackupServiceTests
{
    [Fact]
    public async Task ListWorldsAsync_ShowsOnlyDirectoriesWithLevelDat()
    {
        using var temp = new TemporaryDirectory();
        var saves = Path.Combine(temp.Path, "saves");
        var first = Path.Combine(saves, "Survival");
        var second = Path.Combine(saves, "Creative");
        Directory.CreateDirectory(Path.Combine(first, "region"));
        Directory.CreateDirectory(second);
        Directory.CreateDirectory(Path.Combine(saves, "not-a-world"));

        File.WriteAllText(Path.Combine(first, "level.dat"), "survival");
        File.WriteAllText(Path.Combine(first, "region", "r.0.0.mca"), "region");
        File.WriteAllText(Path.Combine(second, "level.dat"), "creative");

        var worlds = await WorldBackupService.ListWorldsAsync(saves);

        Assert.Equal(2, worlds.Count);
        Assert.Contains(worlds, item => item.FolderName == "Survival" && item.FilesScanned == 2);
        Assert.Contains(worlds, item => item.FolderName == "Creative" && item.FilesScanned == 1);
        Assert.DoesNotContain(worlds, item => item.FolderName == "not-a-world");
    }

    [Fact]
    public async Task CreateAndInspectBackup_RoundTripsWorldMetadataAndHashes()
    {
        using var temp = new TemporaryDirectory();
        var saves = Path.Combine(temp.Path, "saves");
        var world = Path.Combine(saves, "Survival");
        Directory.CreateDirectory(Path.Combine(world, "region"));
        Directory.CreateDirectory(Path.Combine(world, "data"));
        var levelBytes = "level metadata"u8.ToArray();
        var regionBytes = new byte[] { 1, 2, 3, 4, 5 };
        await File.WriteAllBytesAsync(Path.Combine(world, "level.dat"), levelBytes);
        await File.WriteAllBytesAsync(Path.Combine(world, "region", "r.0.0.mca"), regionBytes);
        await File.WriteAllTextAsync(Path.Combine(world, "session.lock"), "volatile lock");
        var backup = Path.Combine(temp.Path, "survival.zip");

        var result = await WorldBackupService.CreateBackupAsync(
            saves, "Survival", "1.21.1", backup);

        Assert.Equal(2, result.FileCount);
        Assert.True(File.Exists(backup));

        var inspection = await WorldBackupService.InspectAsync(backup);
        Assert.Equal("Survival", inspection.WorldFolderName);
        Assert.Equal("1.21.1", inspection.MinecraftVersion);
        Assert.Equal(2, inspection.FileCount);
        Assert.Equal(levelBytes.Length + regionBytes.Length, inspection.UncompressedBytes);

        using var archive = ZipFile.OpenRead(backup);
        Assert.NotNull(archive.GetEntry("level.dat"));
        Assert.NotNull(archive.GetEntry("region/r.0.0.mca"));
        Assert.Null(archive.GetEntry("session.lock"));
        Assert.NotNull(archive.GetEntry("novacraft-world-backup.json"));
    }

    [Fact]
    public async Task RestoreAsNewWorld_CreatesNewDirectoryAndPreservesExistingWorld()
    {
        using var temp = new TemporaryDirectory();
        var sourceSaves = Path.Combine(temp.Path, "source-saves");
        var sourceWorld = Path.Combine(sourceSaves, "Original");
        Directory.CreateDirectory(Path.Combine(sourceWorld, "region"));
        await File.WriteAllTextAsync(Path.Combine(sourceWorld, "level.dat"), "backup-level");
        await File.WriteAllTextAsync(Path.Combine(sourceWorld, "region", "r.0.0.mca"), "backup-region");

        var backup = Path.Combine(temp.Path, "world.zip");
        await WorldBackupService.CreateBackupAsync(
            sourceSaves, "Original", "1.21.1", backup);

        var targetSaves = Path.Combine(temp.Path, "target-saves");
        var existingWorld = Path.Combine(targetSaves, "Existing");
        Directory.CreateDirectory(existingWorld);
        await File.WriteAllTextAsync(Path.Combine(existingWorld, "level.dat"), "keep-existing");

        var restored = await WorldBackupService.RestoreAsNewWorldAsync(
            backup, targetSaves, "Restored copy");

        Assert.Equal("Restored copy", restored.WorldFolderName);
        Assert.Equal("backup-level", await File.ReadAllTextAsync(
            Path.Combine(targetSaves, "Restored copy", "level.dat")));
        Assert.Equal("backup-region", await File.ReadAllTextAsync(
            Path.Combine(targetSaves, "Restored copy", "region", "r.0.0.mca")));
        Assert.Equal("keep-existing", await File.ReadAllTextAsync(
            Path.Combine(existingWorld, "level.dat")));
    }

    [Fact]
    public async Task RestoreAsNewWorld_RefusesExistingDestinationWithoutOverwriting()
    {
        using var temp = new TemporaryDirectory();
        var sourceSaves = Path.Combine(temp.Path, "source-saves");
        var sourceWorld = Path.Combine(sourceSaves, "Survival");
        Directory.CreateDirectory(sourceWorld);
        await File.WriteAllTextAsync(Path.Combine(sourceWorld, "level.dat"), "backup");
        var backup = Path.Combine(temp.Path, "world.zip");
        await WorldBackupService.CreateBackupAsync(sourceSaves, "Survival", "1.21.1", backup);

        var targetSaves = Path.Combine(temp.Path, "target-saves");
        var existing = Path.Combine(targetSaves, "Do not replace");
        Directory.CreateDirectory(existing);
        await File.WriteAllTextAsync(Path.Combine(existing, "level.dat"), "original");

        await Assert.ThrowsAsync<IOException>(() =>
            WorldBackupService.RestoreAsNewWorldAsync(backup, targetSaves, "Do not replace"));

        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(existing, "level.dat")));
        Assert.Empty(Directory.GetDirectories(targetSaves, ".novacraft-world-restore-*"));
    }

    [Fact]
    public async Task InspectAsync_RejectsZipSlipManifestPath()
    {
        using var temp = new TemporaryDirectory();
        var backup = Path.Combine(temp.Path, "bad-world.zip");
        var bytes = new byte[] { 1, 2, 3 };
        var manifest = new WorldBackupManifest(
            1,
            "Bad",
            "1.21.1",
            DateTimeOffset.UtcNow,
            new[]
            {
                new WorldBackupFile(
                    "../escape.txt",
                    bytes.Length,
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()),
                new WorldBackupFile(
                    "level.dat",
                    bytes.Length,
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant())
            });

        using (var archive = ZipFile.Open(backup, ZipArchiveMode.Create))
        {
            var escape = archive.CreateEntry("../escape.txt");
            await using (var output = escape.Open())
                await output.WriteAsync(bytes);
            var level = archive.CreateEntry("level.dat");
            await using (var output = level.Open())
                await output.WriteAsync(bytes);
            var meta = archive.CreateEntry("novacraft-world-backup.json");
            await using (var output = meta.Open())
                await JsonSerializer.SerializeAsync(output, manifest);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            WorldBackupService.InspectAsync(backup));
        Assert.False(File.Exists(Path.Combine(temp.Path, "escape.txt")));
    }

    [Fact]
    public async Task RestoreAsNewWorld_WhenSha256IsWrongLeavesNoPartialWorld()
    {
        using var temp = new TemporaryDirectory();
        var backup = Path.Combine(temp.Path, "bad-hash.zip");
        var bytes = "tampered level data"u8.ToArray();
        var manifest = new WorldBackupManifest(
            1,
            "Damaged",
            "1.21.1",
            DateTimeOffset.UtcNow,
            new[]
            {
                new WorldBackupFile("level.dat", bytes.Length, new string('0', 64))
            });

        using (var archive = ZipFile.Open(backup, ZipArchiveMode.Create))
        {
            var level = archive.CreateEntry("level.dat");
            await using (var output = level.Open())
                await output.WriteAsync(bytes);
            var meta = archive.CreateEntry("novacraft-world-backup.json");
            await using (var output = meta.Open())
                await JsonSerializer.SerializeAsync(output, manifest);
        }

        var saves = Path.Combine(temp.Path, "saves");
        await Assert.ThrowsAsync<CryptographicException>(() =>
            WorldBackupService.RestoreAsNewWorldAsync(backup, saves, "Recovered"));

        Assert.False(Directory.Exists(Path.Combine(saves, "Recovered")));
        Assert.Empty(Directory.GetDirectories(saves, ".novacraft-world-restore-*"));
    }

    [Fact]
    public async Task CreateBackupAsync_RefusesDestinationInsideSourceWorld()
    {
        using var temp = new TemporaryDirectory();
        var saves = Path.Combine(temp.Path, "saves");
        var world = Path.Combine(saves, "Survival");
        Directory.CreateDirectory(world);
        await File.WriteAllTextAsync(Path.Combine(world, "level.dat"), "world");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            WorldBackupService.CreateBackupAsync(
                saves,
                "Survival",
                "1.21.1",
                Path.Combine(world, "backup.zip")));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "NovaCraft-World-Backup-Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
