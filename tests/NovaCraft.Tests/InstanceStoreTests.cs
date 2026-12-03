using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class InstanceStoreTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "NovaCraftTests", Guid.NewGuid().ToString("N"));

    public InstanceStoreTests() => Directory.CreateDirectory(root);

    [Fact]
    public void Create_SkipsExistingUnregisteredDirectoryAndPreservesItsFiles()
    {
        var store = new InstanceStore(root);
        var orphanedDirectory = store.InstanceDir("preserved");
        Directory.CreateDirectory(orphanedDirectory);
        var marker = Path.Combine(orphanedDirectory, "user-note.txt");
        File.WriteAllText(marker, "do-not-overwrite");

        var created = store.Create("Preserved", "1.21.1", "fabric");

        Assert.Equal("preserved-2", created.Id);
        Assert.NotEqual(orphanedDirectory, store.InstanceDir(created.Id));
        Assert.True(File.Exists(marker));
        Assert.Equal("do-not-overwrite", File.ReadAllText(marker));
        Assert.True(store.Exists(created.Id));
    }

    [Fact]
    public void Create_SkipsFileOccupyingInstanceDirectoryPath()
    {
        var store = new InstanceStore(root);
        Directory.CreateDirectory(store.InstancesDir);
        var occupiedPath = store.InstanceDir("blocked");
        File.WriteAllText(occupiedPath, "preserve-this-file");

        var created = store.Create("Blocked", "1.21.1", "fabric");

        Assert.Equal("blocked-2", created.Id);
        Assert.True(File.Exists(occupiedPath));
        Assert.Equal("preserve-this-file", File.ReadAllText(occupiedPath));
        Assert.True(store.Exists(created.Id));
    }

    [Fact]
    public void Create_RejectsUnknownLoaderInsteadOfDefaultingToFabric()
    {
        var store = new InstanceStore(root);

        Assert.Throws<ArgumentException>(() => store.Create("Invalid", "1.21.1", "unknown-loader"));
        Assert.Empty(store.List());
    }

    [Fact]
    public void List_SkipsDamagedInstanceAndKeepsOtherInstancesAvailable()
    {
        var store = new InstanceStore(root);
        var healthy = store.Create("Healthy", "1.21.1", "fabric");
        var damaged = store.Create("Damaged", "1.21.1", "forge");
        var damagedRecord = store.RecordPath(damaged.Id);
        var json = File.ReadAllText(damagedRecord).Replace(
            "\"Loader\": \"forge\"",
            "\"Loader\": \"invalid-loader\"");
        File.WriteAllText(damagedRecord, json);
        var damagedBytes = File.ReadAllBytes(damagedRecord);

        var listed = store.List();

        Assert.Contains(listed, item => item.Id == healthy.Id);
        Assert.DoesNotContain(listed, item => item.Id == damaged.Id);
        Assert.True(File.Exists(damagedRecord));
        Assert.Equal(damagedBytes, File.ReadAllBytes(damagedRecord));
    }

    [Fact]
    public void Load_RejectsUnknownLoaderInPersistentInstanceRecord()
    {
        var store = new InstanceStore(root);
        var instance = store.Create("Known", "1.21.1", "fabric");
        var recordPath = store.RecordPath(instance.Id);
        var json = File.ReadAllText(recordPath).Replace(
            "\"Loader\": \"fabric\"",
            "\"Loader\": \"unknown-loader\"");
        File.WriteAllText(recordPath, json);

        Assert.Throws<InvalidDataException>(() => store.Load(instance.Id));
    }

    [Fact]
    public void Matches_ReturnsFalseForUnknownLoaderInsteadOfTreatingItAsFabric()
    {
        var info = new InstanceInfo
        {
            Id = "bad-loader",
            Name = "Bad",
            MinecraftVersion = "1.21.1",
            Loader = "unknown-loader"
        };

        Assert.False(InstanceStore.Matches(info, "1.21.1", "fabric"));
    }

    [Fact]
    public void Save_RejectsUnknownLoaderWithoutWritingInstanceRecord()
    {
        var store = new InstanceStore(root);
        var info = new InstanceInfo
        {
            Id = "unsupported",
            Name = "Unsupported",
            MinecraftVersion = "1.21.1",
            Loader = "unknown-loader"
        };

        Assert.Throws<InvalidDataException>(() => store.Save(info));
        Assert.False(store.Exists(info.Id));
    }

    [Fact]
    public void Save_RejectsRelativeCustomGameDirectory()
    {
        var store = new InstanceStore(root);
        var info = new InstanceInfo
        {
            Id = "relative-custom",
            Name = "Relative custom folder",
            MinecraftVersion = "1.21.1",
            Loader = "vanilla",
            UsesSharedStorage = false,
            CustomGameDir = "relative-game"
        };

        Assert.Throws<InvalidDataException>(() => store.Save(info));
        Assert.False(store.Exists(info.Id));
    }

    [Fact]
    public void Load_RejectsUnsupportedInstanceSchema()
    {
        var store = new InstanceStore(root);
        var instance = store.Create("Schema test", "1.21.1", "fabric");
        var recordPath = store.RecordPath(instance.Id);
        var json = File.ReadAllText(recordPath).Replace(
            "\"SchemaVersion\": 1",
            "\"SchemaVersion\": 99");
        File.WriteAllText(recordPath, json);

        Assert.Throws<InvalidDataException>(() => store.Load(instance.Id));
    }

    [Fact]
    public void CreatePending_IsHiddenUntilCompleted()
    {
        var store = new InstanceStore(root);
        var pending = store.CreatePending("Pending copy", "1.21.1", "fabric");

        Assert.True(store.IsPending(pending.Id));
        Assert.DoesNotContain(store.List(), item => item.Id == pending.Id);
        Assert.Contains(store.ListPending(), item => item.Id == pending.Id);

        store.CompletePending(pending.Id);

        Assert.False(store.IsPending(pending.Id));
        Assert.Contains(store.List(), item => item.Id == pending.Id);
        Assert.DoesNotContain(store.ListPending(), item => item.Id == pending.Id);
    }

    [Fact]
    public void CompletePending_RejectsDamagedMetadataAndKeepsPendingMarker()
    {
        var store = new InstanceStore(root);
        var pending = store.CreatePending("Damaged pending", "1.21.1", "fabric");
        var recordPath = store.RecordPath(pending.Id);
        var json = File.ReadAllText(recordPath).Replace(
            "\"Loader\": \"fabric\"",
            "\"Loader\": \"unsupported-loader\"");
        File.WriteAllText(recordPath, json);

        Assert.Throws<InvalidDataException>(() => store.CompletePending(pending.Id));
        Assert.True(store.IsPending(pending.Id));
        Assert.DoesNotContain(store.List(), item => item.Id == pending.Id);
        Assert.Contains(store.ListPending(), item => item.Id == pending.Id);
    }

    [Fact]
    public void CompletePending_IsIdempotentForAnAlreadyReadyInstance()
    {
        var store = new InstanceStore(root);
        var ready = store.Create("Ready", "1.21.1", "fabric");

        store.CompletePending(ready.Id);
        store.CompletePending(ready.Id);

        Assert.Contains(store.List(), item => item.Id == ready.Id);
    }

    [Fact]
    public void ListPending_IncludesMarkerEvenWhenInstanceRecordWasNotWritten()
    {
        var store = new InstanceStore(root);
        var id = "interrupted-copy";
        var directory = store.InstanceDir(id);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ".novacraft-pending"), "interrupted");

        var pending = Assert.Single(store.ListPending());

        Assert.Equal(id, pending.Id);
        Assert.True(store.IsPending(id));
        Assert.Empty(store.List());
    }

    [Fact]
    public void DifferentLoadersGetDifferentGameFolders()
    {
        var store = new InstanceStore(root);
        var fabric = new InstanceInfo
        {
            Id = "fabric-1-21-1",
            Name = "Fabric",
            MinecraftVersion = "1.21.1",
            Loader = "fabric"
        };
        var forge = new InstanceInfo
        {
            Id = "forge-1-21-1",
            Name = "Forge",
            MinecraftVersion = "1.21.1",
            Loader = "forge"
        };

        store.Save(fabric);
        store.Save(forge);

        var fabricMods = Path.Combine(store.GameDir(fabric), "mods");
        var forgeMods = Path.Combine(store.GameDir(forge), "mods");

        Assert.NotEqual(
            Path.GetFullPath(fabricMods),
            Path.GetFullPath(forgeMods));
        Assert.DoesNotContain(
            Path.DirectorySeparatorChar + "forge-",
            Path.GetFullPath(fabricMods),
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            Path.DirectorySeparatorChar + "fabric-",
            Path.GetFullPath(forgeMods),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SharedStorageIsIdenticalAcrossInstancesButGameFoldersAreNot()
    {
        var store = new InstanceStore(root);
        var first = new InstanceInfo
        {
            Id = "fabric-one",
            Name = "First",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            UsesSharedStorage = true
        };
        var second = new InstanceInfo
        {
            Id = "forge-one",
            Name = "Second",
            MinecraftVersion = "1.21.1",
            Loader = "forge",
            UsesSharedStorage = true
        };

        var firstPath = store.CreateMinecraftPath(first);
        var secondPath = store.CreateMinecraftPath(second);

        Assert.NotEqual(store.GameDir(first), store.GameDir(second));
        Assert.Equal(firstPath.Library, secondPath.Library);
        Assert.Equal(firstPath.Versions, secondPath.Versions);
        Assert.Equal(firstPath.Assets, secondPath.Assets);
        Assert.Equal(firstPath.Runtime, secondPath.Runtime);
    }

    [Fact]
    public void LegacyMigrationAdoptsWithoutMovingOrCopyingUserFiles()
    {
        var store = new InstanceStore(root);
        var legacy = Path.Combine(root, "legacy-game");
        Directory.CreateDirectory(legacy);
        var userFile = Path.Combine(legacy, "options.txt");
        File.WriteAllText(userFile, "keep-me");

        var info = store.MigrateLegacy(legacy, "1.21.1", "vanilla");

        Assert.NotNull(info);
        Assert.False(info!.UsesSharedStorage);
        Assert.Equal(Path.GetFullPath(legacy), Path.GetFullPath(info.CustomGameDir!));
        Assert.True(File.Exists(userFile));
        Assert.Equal("keep-me", File.ReadAllText(userFile));
        Assert.DoesNotContain(
            Path.Combine(store.InstancesDir, "legacy-game"),
            Directory.GetDirectories(store.InstancesDir, "*", SearchOption.AllDirectories),
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void EmptyUserSelectedDirectoryCanBeAdoptedWithoutMovingOrCopyingFiles()
    {
        var store = new InstanceStore(root);
        var selected = Path.Combine(root, "custom-empty-game");
        Directory.CreateDirectory(selected);

        var info = store.MigrateLegacy(selected, "1.21.1", "fabric");

        Assert.NotNull(info);
        Assert.False(info!.UsesSharedStorage);
        Assert.Equal(Path.GetFullPath(selected), store.GameDir(info));
        Assert.Empty(Directory.GetFileSystemEntries(selected));
    }

    [Fact]
    public void InvalidInstanceIdsCannotEscapeInstancesDirectory()
    {
        var store = new InstanceStore(root);

        Assert.False(InstanceStore.IsValidId("../escape"));
        Assert.False(InstanceStore.IsValidId(".."));
        Assert.False(InstanceStore.IsValidId("CON"));
        Assert.Throws<ArgumentException>(() => store.InstanceDir("../escape"));
    }


    [Fact]
    public void ResolveReusesMatchingInstanceAndSeparatesVersionOrLoader()
    {
        var store = new InstanceStore(root);
        var fabric = new InstanceInfo
        {
            Id = "fabric-1-21-1",
            Name = "Fabric 1.21.1",
            MinecraftVersion = "1.21.1",
            Loader = "fabric"
        };
        var forge = new InstanceInfo
        {
            Id = "forge-1-21-1",
            Name = "Forge 1.21.1",
            MinecraftVersion = "1.21.1",
            Loader = "forge"
        };
        store.Save(fabric);
        store.Save(forge);

        Assert.Equal(fabric.Id, store.Resolve(fabric.Id, "1.21.1", "fabric").Id);
        Assert.Equal(forge.Id, store.Resolve(fabric.Id, "1.21.1", "forge").Id);

        var newVersion = store.Resolve(fabric.Id, "1.21.2", "fabric");
        Assert.NotEqual(fabric.Id, newVersion.Id);
        Assert.Equal("1.21.2", newVersion.MinecraftVersion);
        Assert.Equal("fabric", newVersion.Loader);
        Assert.False(store.Exists(newVersion.Id));
    }

    [Fact]
    public void Forget_UnregistersInstanceButPreservesGameDirectoryAndFiles()
    {
        var store = new InstanceStore(root);
        var instance = store.Create("Keep files", "1.21.1", "fabric");
        var gameDirectory = store.GameDir(instance);
        var modsDirectory = Path.Combine(gameDirectory, "mods");
        Directory.CreateDirectory(modsDirectory);
        var modFile = Path.Combine(modsDirectory, "preserve.jar");
        File.WriteAllText(modFile, "user-data");

        Assert.True(store.Forget(instance.Id));

        Assert.False(store.Exists(instance.Id));
        Assert.Null(store.Load(instance.Id));
        Assert.DoesNotContain(store.List(), item => item.Id == instance.Id);
        Assert.True(Directory.Exists(gameDirectory));
        Assert.True(File.Exists(modFile));
        Assert.Equal("user-data", File.ReadAllText(modFile));
        Assert.False(store.Forget(instance.Id));
    }

    [Fact]
    public void CustomGameDirectoryMustBeAbsoluteAndIsUsedVerbatim()
    {
        var store = new InstanceStore(root);
        var info = new InstanceInfo
        {
            Id = "custom",
            Name = "Custom",
            MinecraftVersion = "1.21.1",
            Loader = "vanilla",
            UsesSharedStorage = false,
            CustomGameDir = Path.Combine(root, "external-game")
        };

        Assert.Equal(Path.GetFullPath(info.CustomGameDir), store.GameDir(info));

        info.CustomGameDir = "relative-game";
        Assert.Throws<InvalidDataException>(() => store.GameDir(info));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
        catch
        {
            // Best-effort cleanup only; test assertions are independent of cleanup.
        }
    }
}
