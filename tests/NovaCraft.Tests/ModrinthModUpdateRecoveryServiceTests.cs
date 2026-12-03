using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ModrinthModUpdateRecoveryServiceTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftUpdateRecoveryTests", Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }

    private static byte[] Payload(byte marker)
    {
        var bytes = new byte[96];
        bytes[0] = (byte)'P'; bytes[1] = (byte)'K'; bytes[2] = 3; bytes[3] = 4;
        for (var index = 4; index < bytes.Length; index++) bytes[index] = (byte)(marker + index);
        return bytes;
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(bytes)).ToLowerInvariant();

    private static void SaveManifest(string mods, string versionId, string versionNumber, string fileName, byte[] bytes)
    {
        Directory.CreateDirectory(mods);
        File.WriteAllBytes(System.IO.Path.Combine(mods, fileName), bytes);
        ModrinthModManifestStore.SaveAtomic(mods, new ModrinthInstalledModManifest
        {
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            Mods =
            {
                new ModrinthInstalledMod("root-project", versionId, fileName, Hash(bytes), false, versionNumber)
            }
        });
    }

    private static string CreateStage(string mods)
    {
        var stage = System.IO.Path.Combine(mods, ".novacraft-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(System.IO.Path.Combine(stage, "downloads"));
        Directory.CreateDirectory(System.IO.Path.Combine(stage, "backups"));
        return stage;
    }

    private static ModrinthUpdateTransactionJournal CreateJournal(string oldFileName, byte[] oldBytes, string newFileName, byte[] newBytes) =>
        new()
        {
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            ProjectId = "root-project",
            OldVersionId = "root-v1",
            OldVersionNumber = "1.0.0",
            OldFileName = oldFileName,
            OldSha512 = Hash(oldBytes),
            NewVersionId = "root-v2",
            BackupFileName = ModrinthModUpdateRecoveryService.DefaultBackupFileName,
            NewFiles =
            {
                new ModrinthUpdateJournalFile("root-project", "root-v2", "2.0.0", newFileName, Hash(newBytes), false)
            }
        };

    [Fact]
    public async Task RecoverAsync_RestoresOldJarUsingJournalIdentityAfterBuildSelectionChanges()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(17); var newBytes = Payload(29);
        SaveManifest(mods, "root-v1", "1.0.0", "root-old.jar", oldBytes);
        var stage = CreateStage(mods);
        ModrinthModUpdateRecoveryService.WriteJournal(
            stage, CreateJournal("root-old.jar", oldBytes, "root-new.jar", newBytes));
        var backup = System.IO.Path.Combine(stage, "backups", ModrinthModUpdateRecoveryService.DefaultBackupFileName);
        File.Move(System.IO.Path.Combine(mods, "root-old.jar"), backup);
        File.WriteAllBytes(System.IO.Path.Combine(mods, "root-new.jar"), newBytes);

        var result = await ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.20.1", "forge");

        Assert.Equal(1, result.RecoveredTransactions);
        Assert.Equal(0, result.FinalizedTransactions);
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "root-new.jar")));
        Assert.Equal("root-v1", Assert.Single(ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods).VersionId);
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public async Task RecoverAsync_FinalizesManifestCommittedUpdateAfterCrash()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(37); var newBytes = Payload(49);
        SaveManifest(mods, "root-v2", "2.0.0", "root-new.jar", newBytes);
        var stage = CreateStage(mods);
        ModrinthModUpdateRecoveryService.WriteJournal(
            stage, CreateJournal("root-old.jar", oldBytes, "root-new.jar", newBytes));
        var backup = System.IO.Path.Combine(stage, "backups", ModrinthModUpdateRecoveryService.DefaultBackupFileName);
        await File.WriteAllBytesAsync(backup, oldBytes);

        var result = await ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.21.1", "fabric");

        Assert.Equal(0, result.RecoveredTransactions);
        Assert.Equal(1, result.FinalizedTransactions);
        Assert.Equal(newBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-new.jar")));
        Assert.False(Directory.Exists(stage));
        Assert.Equal("root-v2", Assert.Single(ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods).VersionId);
    }

    [Fact]
    public async Task RecoverAsync_RestoresSameFilenameUpdateWithoutDeletingOldBytes()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(51); var newBytes = Payload(63);
        SaveManifest(mods, "root-v1", "1.0.0", "root.jar", oldBytes);
        var stage = CreateStage(mods);
        ModrinthModUpdateRecoveryService.WriteJournal(
            stage, CreateJournal("root.jar", oldBytes, "root.jar", newBytes));
        var backup = System.IO.Path.Combine(stage, "backups", ModrinthModUpdateRecoveryService.DefaultBackupFileName);
        File.Move(System.IO.Path.Combine(mods, "root.jar"), backup);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(mods, "root.jar"), newBytes);

        await ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.21.1", "fabric");

        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root.jar")));
        Assert.Equal("root-v1", Assert.Single(ModrinthModManifestStore.Load(mods, "1.21.1", "fabric").Mods).VersionId);
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public async Task RecoverAsync_PreservesTamperedReplacementAndBackup()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(71); var newBytes = Payload(83); var tampered = Payload(97);
        SaveManifest(mods, "root-v1", "1.0.0", "root-old.jar", oldBytes);
        var stage = CreateStage(mods);
        ModrinthModUpdateRecoveryService.WriteJournal(
            stage, CreateJournal("root-old.jar", oldBytes, "root-new.jar", newBytes));
        var backup = System.IO.Path.Combine(stage, "backups", ModrinthModUpdateRecoveryService.DefaultBackupFileName);
        File.Move(System.IO.Path.Combine(mods, "root-old.jar"), backup);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(mods, "root-new.jar"), tampered);

        await Assert.ThrowsAsync<IOException>(() =>
            ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.21.1", "fabric"));

        Assert.True(File.Exists(backup));
        Assert.True(Directory.Exists(stage));
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "root-old.jar")));
        Assert.Equal(tampered, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-new.jar")));
    }

    [Fact]
    public async Task RecoverAsync_CleansDownloadOnlyStageButKeepsOriginalJar()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(103);
        SaveManifest(mods, "root-v1", "1.0.0", "root-old.jar", oldBytes);
        var stage = CreateStage(mods);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(stage, "downloads", "partial.jar.download"), Payload(111));

        var result = await ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.21.1", "fabric");

        Assert.Equal(1, result.RecoveredTransactions);
        Assert.False(Directory.Exists(stage));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
    }

    [Fact]
    public async Task RecoverAsync_PreservesUnknownTemporaryFileInDownloadOnlyStage()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(113);
        SaveManifest(mods, "root-v1", "1.0.0", "root-old.jar", oldBytes);
        var stage = CreateStage(mods);
        var unknown = System.IO.Path.Combine(stage, "downloads", "partial.tmp");
        await File.WriteAllBytesAsync(unknown, Payload(127));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.21.1", "fabric"));

        Assert.True(File.Exists(unknown));
        Assert.True(Directory.Exists(stage));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
    }

    [Fact]
    public async Task RecoverAsync_PreservesBackupWithoutJournal()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(119);
        SaveManifest(mods, "root-v1", "1.0.0", "root-old.jar", oldBytes);
        var stage = CreateStage(mods);
        var backup = System.IO.Path.Combine(stage, "backups", ModrinthModUpdateRecoveryService.DefaultBackupFileName);
        File.Move(System.IO.Path.Combine(mods, "root-old.jar"), backup);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.21.1", "fabric"));

        Assert.True(File.Exists(backup));
        Assert.True(Directory.Exists(stage));
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "root-old.jar")));
    }
    [Fact]
    public async Task RecoverAsync_PreservesUnexpectedTopLevelFileInJournaledStage()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(131);
        var newBytes = Payload(137);
        SaveManifest(mods, "root-v1", "1.0.0", "root-old.jar", oldBytes);

        var stage = CreateStage(mods);
        ModrinthModUpdateRecoveryService.WriteJournal(
            stage, CreateJournal("root-old.jar", oldBytes, "root-new.jar", newBytes));
        var unknown = System.IO.Path.Combine(stage, "keep-me.txt");
        await File.WriteAllTextAsync(unknown, "user data");

        await Assert.ThrowsAsync<IOException>(() =>
            ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.21.1", "fabric"));

        Assert.True(File.Exists(unknown));
        Assert.True(Directory.Exists(stage));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
    }

    [Fact]
    public async Task RecoverAsync_PreservesUnknownFileInsideBackupDirectory()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(139);
        var newBytes = Payload(149);
        SaveManifest(mods, "root-v1", "1.0.0", "root-old.jar", oldBytes);

        var stage = CreateStage(mods);
        ModrinthModUpdateRecoveryService.WriteJournal(
            stage, CreateJournal("root-old.jar", oldBytes, "root-new.jar", newBytes));
        var unknown = System.IO.Path.Combine(stage, "backups", "do-not-delete.txt");
        await File.WriteAllTextAsync(unknown, "preserve");
        var backup = System.IO.Path.Combine(
            stage, "backups", ModrinthModUpdateRecoveryService.DefaultBackupFileName);
        File.Move(System.IO.Path.Combine(mods, "root-old.jar"), backup);

        await Assert.ThrowsAsync<IOException>(() =>
            ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.21.1", "fabric"));

        Assert.True(File.Exists(unknown));
        Assert.True(File.Exists(backup));
        Assert.True(Directory.Exists(stage));
        Assert.False(File.Exists(System.IO.Path.Combine(mods, "root-old.jar")));
    }

    [Fact]
    public async Task RecoverAsync_PreservesUnknownFileInsideUnjournaledDownloads()
    {
        using var temp = new TemporaryDirectory();
        var mods = System.IO.Path.Combine(temp.Path, "mods");
        var oldBytes = Payload(157);
        SaveManifest(mods, "root-v1", "1.0.0", "root-old.jar", oldBytes);

        var stage = CreateStage(mods);
        var unknown = System.IO.Path.Combine(stage, "downloads", "keep.txt");
        await File.WriteAllTextAsync(unknown, "preserve");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ModrinthModUpdateRecoveryService.RecoverAsync(mods, "1.21.1", "fabric"));

        Assert.True(File.Exists(unknown));
        Assert.True(Directory.Exists(stage));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(System.IO.Path.Combine(mods, "root-old.jar")));
    }

}
