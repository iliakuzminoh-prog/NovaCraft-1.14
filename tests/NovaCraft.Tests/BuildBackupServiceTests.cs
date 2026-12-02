using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class BuildBackupServiceTests
{
    [Fact]
    public async Task CreateAndInspect_BackupOnlyProfileDataAndRecordHashes()
    {
        using var temp = new TemporaryDirectory();
        var game = Path.Combine(temp.Path, "game");
        Directory.CreateDirectory(Path.Combine(game, "mods"));
        Directory.CreateDirectory(Path.Combine(game, "saves", "world"));
        Directory.CreateDirectory(Path.Combine(game, "libraries"));
        File.WriteAllBytes(Path.Combine(game, "mods", "test.jar"), new byte[] { 1, 2, 3, 4 });
        File.WriteAllText(Path.Combine(game, "saves", "world", "level.dat"), "world data");
        File.WriteAllText(Path.Combine(game, "options.txt"), "renderDistance:6");
        File.WriteAllText(Path.Combine(game, "libraries", "shared.jar"), "shared runtime");
        var backup = Path.Combine(temp.Path, "backup.zip");

        var result = await BuildBackupService.CreateAsync(
            game, "Test build", "1.21.1", "fabric", backup);

        Assert.Equal(3, result.FileCount);
        Assert.True(File.Exists(backup));
        Assert.True(result.ArchiveBytes > 0);
        var inspection = await BuildBackupService.InspectAsync(backup);
        Assert.Equal("Test build", inspection.BuildName);
        Assert.Equal("1.21.1", inspection.MinecraftVersion);
        Assert.Equal("fabric", inspection.Loader);
        Assert.Equal(3, inspection.FileCount);
        Assert.True(inspection.UncompressedBytes > 0);

        using var archive = ZipFile.OpenRead(backup);
        Assert.Null(archive.GetEntry("libraries/shared.jar"));
        Assert.NotNull(archive.GetEntry("novacraft-backup.json"));
    }

    [Fact]
    public async Task RestoreAsync_StagesAndPreservesPreviousBuildData()
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "source");
        Directory.CreateDirectory(Path.Combine(source, "mods"));
        Directory.CreateDirectory(Path.Combine(source, "saves", "new-world"));
        File.WriteAllText(Path.Combine(source, "mods", "new.jar"), "new mod");
        File.WriteAllText(Path.Combine(source, "saves", "new-world", "level.dat"), "new world");
        File.WriteAllText(Path.Combine(source, "options.txt"), "renderDistance:6");
        var backup = Path.Combine(temp.Path, "profile.zip");
        await BuildBackupService.CreateAsync(source, "Backup", "1.21.1", "fabric", backup);

        var destination = Path.Combine(temp.Path, "destination");
        Directory.CreateDirectory(Path.Combine(destination, "mods"));
        Directory.CreateDirectory(Path.Combine(destination, "saves", "old-world"));
        Directory.CreateDirectory(Path.Combine(destination, "resourcepacks"));
        File.WriteAllText(Path.Combine(destination, "mods", "old.jar"), "old mod");
        File.WriteAllText(Path.Combine(destination, "saves", "old-world", "level.dat"), "old world");
        File.WriteAllText(Path.Combine(destination, "resourcepacks", "keep.zip"), "keep");

        var result = await BuildBackupService.RestoreAsync(backup, destination);

        Assert.Equal(3, result.FileCount);
        Assert.True(File.Exists(Path.Combine(destination, "mods", "new.jar")));
        Assert.True(File.Exists(Path.Combine(destination, "saves", "new-world", "level.dat")));
        Assert.Equal("renderDistance:6", File.ReadAllText(Path.Combine(destination, "options.txt")));
        Assert.True(File.Exists(Path.Combine(destination, "resourcepacks", "keep.zip")));

        Assert.NotNull(result.PreviousDataPath);
        Assert.True(Directory.Exists(result.PreviousDataPath));
        Assert.Equal("old mod", File.ReadAllText(Path.Combine(result.PreviousDataPath!, "mods", "old.jar")));
        Assert.Equal("old world", File.ReadAllText(Path.Combine(result.PreviousDataPath!, "saves", "old-world", "level.dat")));
    }

    [Fact]
    public async Task InspectAsync_RejectsZipSlipManifestPath()
    {
        using var temp = new TemporaryDirectory();
        var backup = Path.Combine(temp.Path, "malicious.zip");
        var fileBytes = new byte[] { 1, 2, 3 };
        var fileRecord = new BuildBackupFile(
            "../escape.txt",
            fileBytes.Length,
            Convert.ToHexString(SHA256.HashData(fileBytes)).ToLowerInvariant());
        var manifest = new BuildBackupManifest(
            1, "Bad", "1.21.1", "fabric", DateTimeOffset.UtcNow, new[] { fileRecord });

        using (var archive = ZipFile.Open(backup, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../escape.txt");
            await using (var output = entry.Open())
                await output.WriteAsync(fileBytes);

            var manifestEntry = archive.CreateEntry("novacraft-backup.json");
            await using (var output = manifestEntry.Open())
                await JsonSerializer.SerializeAsync(output, manifest);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            BuildBackupService.InspectAsync(backup));
        Assert.False(File.Exists(Path.Combine(temp.Path, "escape.txt")));
    }

    [Fact]
    public async Task CreateAsync_RefusesBackupInsideSourceDirectory()
    {
        using var temp = new TemporaryDirectory();
        var game = Path.Combine(temp.Path, "game");
        Directory.CreateDirectory(Path.Combine(game, "saves"));
        File.WriteAllText(Path.Combine(game, "saves", "level.dat"), "world");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BuildBackupService.CreateAsync(
                game, "Build", "1.21.1", "fabric",
                Path.Combine(game, "saves", "backup.zip")));
    }

    [Fact]
    public async Task RestoreAsync_LeavesCurrentBuildUntouchedWhenArchiveHashIsWrong()
    {
        using var temp = new TemporaryDirectory();
        var backup = Path.Combine(temp.Path, "bad-hash.zip");
        var bytes = new byte[] { 9, 8, 7 };
        var manifest = new BuildBackupManifest(
            1,
            "Bad",
            "1.21.1",
            "fabric",
            DateTimeOffset.UtcNow,
            new[]
            {
                new BuildBackupFile(
                    "mods/test.jar",
                    bytes.Length,
                    new string('0', 64))
            });

        using (var archive = ZipFile.Open(backup, ZipArchiveMode.Create))
        {
            var file = archive.CreateEntry("mods/test.jar");
            await using (var output = file.Open())
                await output.WriteAsync(bytes);
            var meta = archive.CreateEntry("novacraft-backup.json");
            await using (var output = meta.Open())
                await JsonSerializer.SerializeAsync(output, manifest);
        }

        var destination = Path.Combine(temp.Path, "destination");
        Directory.CreateDirectory(Path.Combine(destination, "mods"));
        File.WriteAllText(Path.Combine(destination, "mods", "keep.jar"), "original");

        await Assert.ThrowsAsync<CryptographicException>(() =>
            BuildBackupService.RestoreAsync(backup, destination));

        Assert.Equal(
            "original",
            File.ReadAllText(Path.Combine(destination, "mods", "keep.jar")));
        Assert.False(File.Exists(Path.Combine(destination, "mods", "test.jar")));
        Assert.Empty(Directory.GetDirectories(temp.Path, ".novacraft-previous-data-*"));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "NovaCraft-Build-Backup-Tests",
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
