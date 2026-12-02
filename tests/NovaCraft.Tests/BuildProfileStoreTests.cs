using NovaCraft.Builds;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class BuildProfileStoreTests
{
    [Fact]
    public void DuplicateToNewInstance_CreatesIndependentFolderAndPreservesOriginalFiles()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var instanceStore = new InstanceStore(Path.Combine(temp.Path, "NovaCraftData"));
        var originalInstance = instanceStore.Create("Основная", "1.21.1", "fabric", "0.16.5");
        var originalDirectory = instanceStore.GameDir(originalInstance);
        Directory.CreateDirectory(Path.Combine(originalDirectory, "mods"));
        var marker = Path.Combine(originalDirectory, "mods", "keep.jar");
        File.WriteAllText(marker, "original");

        var original = new BuildProfile
        {
            Id = originalInstance.Id,
            Name = "Основная",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            LoaderVersion = "0.16.5",
            GameDirectory = originalDirectory,
            MaximumRamMb = 4096,
            FpsBoost = true,
            Favorite = true,
            Group = "Модовые",
            Pinned = true,
            LastPlayedUtc = DateTimeOffset.UtcNow.AddDays(-2),
            TotalPlayTimeSeconds = 12_345,
            JavaPathOverride = Path.Combine(Path.GetTempPath(), "java", "bin", "javaw.exe"),
            ExtraJvmArguments = "-XX:+UseG1GC -Dprofile=copy",
            ScreenWidth = 1600,
            ScreenHeight = 900,
            FullScreen = true,
            RuntimeSettingsInitialized = true,
            AccountProfileId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            AccountProfileInitialized = true
        };
        var builds = new List<BuildProfile> { original };

        var copy = store.DuplicateToNewInstance(builds, original.Id, instanceStore);

        Assert.Equal(2, builds.Count);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.NotEqual(original.GameDirectory, copy.GameDirectory);
        Assert.Equal("Основная — копия", copy.Name);
        Assert.Equal(original.MinecraftVersion, copy.MinecraftVersion);
        Assert.Equal(original.Loader, copy.Loader);
        Assert.Equal(original.LoaderVersion, copy.LoaderVersion);
        Assert.Equal(original.MaximumRamMb, copy.MaximumRamMb);
        Assert.Equal(original.FpsBoost, copy.FpsBoost);
        Assert.False(copy.Favorite);
        Assert.Equal("Модовые", copy.Group);
        Assert.False(copy.Pinned);
        Assert.Null(copy.LastPlayedUtc);
        Assert.Equal(0, copy.TotalPlayTimeSeconds);
        Assert.Equal(original.JavaPathOverride, copy.JavaPathOverride);
        Assert.Equal(original.ExtraJvmArguments, copy.ExtraJvmArguments);
        Assert.Equal(original.ScreenWidth, copy.ScreenWidth);
        Assert.Equal(original.ScreenHeight, copy.ScreenHeight);
        Assert.Equal(original.FullScreen, copy.FullScreen);
        Assert.True(copy.RuntimeSettingsInitialized);
        Assert.True(instanceStore.Exists(copy.Id));
        Assert.Equal(copy.GameDirectory, instanceStore.GameDir(instanceStore.Load(copy.Id)!));
        Assert.True(File.Exists(marker));
        Assert.Equal("original", File.ReadAllText(marker));
    }

    [Fact]
    public void SaveAndLoad_PreservesBuildGroupPinAndPlaytime()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var played = DateTimeOffset.UtcNow.AddHours(-3);
        var profile = new BuildProfile
        {
            Name = "Техническая",
            MinecraftVersion = "1.21.11",
            Loader = "fabric",
            GameDirectory = Path.Combine(temp.Path, "instance"),
            Group = "Тесты",
            Pinned = true,
            Favorite = true,
            LastPlayedUtc = played,
            TotalPlayTimeSeconds = 987_654,
            JavaPathOverride = Path.Combine(Path.GetTempPath(), "java", "bin", "javaw.exe"),
            ExtraJvmArguments = "-XX:+UseG1GC -Dprofile=stored",
            ScreenWidth = 1920,
            ScreenHeight = 1080,
            FullScreen = true,
            RuntimeSettingsInitialized = true,
            AccountProfileId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            AccountProfileInitialized = true
        };

        store.Save(new[] { profile });
        var loaded = Assert.Single(store.Load());

        Assert.Equal("Тесты", loaded.Group);
        Assert.True(loaded.Pinned);
        Assert.True(loaded.Favorite);
        Assert.Equal(played, loaded.LastPlayedUtc);
        Assert.Equal(987_654, loaded.TotalPlayTimeSeconds);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "java", "bin", "javaw.exe"), loaded.JavaPathOverride);
        Assert.Equal("-XX:+UseG1GC -Dprofile=stored", loaded.ExtraJvmArguments);
        Assert.Equal(1920, loaded.ScreenWidth);
        Assert.Equal(1080, loaded.ScreenHeight);
        Assert.True(loaded.FullScreen);
        Assert.True(loaded.RuntimeSettingsInitialized);
        Assert.Equal("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", loaded.AccountProfileId);
        Assert.True(loaded.AccountProfileInitialized);
    }

    [Fact]
    public void Save_RejectsInvalidBuildGroupAndNegativePlaytime()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var profile = new BuildProfile
        {
            Name = "Invalid",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = Path.Combine(temp.Path, "instance"),
            Group = "bad\nname"
        };

        Assert.Throws<ArgumentException>(() => store.Save(new[] { profile }));
        profile.Group = "Valid";
        profile.TotalPlayTimeSeconds = -1;
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Save(new[] { profile }));
    }

    [Fact]
    public void Save_RejectsInvalidPerBuildJavaAndDisplaySettings()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var profile = new BuildProfile
        {
            Name = "Invalid runtime",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = Path.Combine(temp.Path, "instance"),
            JavaPathOverride = "relative\\javaw.exe"
        };

        Assert.Throws<ArgumentException>(() => store.Save(new[] { profile }));
        profile.JavaPathOverride = Path.Combine(Path.GetTempPath(), "javaw.exe");
        profile.ScreenWidth = 799;
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Save(new[] { profile }));
        profile.ScreenWidth = 1280;
        profile.ExtraJvmArguments = new string('x', 4097);
        Assert.Throws<ArgumentException>(() => store.Save(new[] { profile }));
    }

    [Fact]
    public void Save_RejectsInvalidAccountProfileId()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var profile = new BuildProfile
        {
            Name = "Invalid account",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = Path.Combine(temp.Path, "instance"),
            AccountProfileId = "../not-a-profile"
        };

        Assert.Throws<ArgumentException>(() => store.Save(new[] { profile }));
    }

    [Fact]
    public void DuplicateToNewInstance_CleansUpNewInstanceWhenProfileIdCollides()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var instanceStore = new InstanceStore(Path.Combine(temp.Path, "NovaCraftData"));
        var sourceInstance = instanceStore.Create("source", "1.21.1", "fabric");
        var source = new BuildProfile
        {
            Id = sourceInstance.Id,
            Name = "Main",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = instanceStore.GameDir(sourceInstance)
        };
        var collisionId = InstanceStore.Slug("Main — копия");
        Assert.False(instanceStore.Exists(collisionId));
        var collision = new BuildProfile
        {
            Id = collisionId,
            Name = "Historical entry",
            MinecraftVersion = "1.21.1",
            Loader = "vanilla"
        };
        var builds = new List<BuildProfile> { source, collision };

        Assert.Throws<InvalidOperationException>(() =>
            store.DuplicateToNewInstance(builds, source.Id, instanceStore));

        Assert.Equal(2, builds.Count);
        Assert.Contains(collision, builds);
        Assert.False(instanceStore.Exists(collisionId));
        Assert.False(Directory.Exists(instanceStore.InstanceDir(collisionId)));
    }

    [Fact]
    public void DuplicateToNewPendingInstance_RemainsHiddenUntilExplicitlyCompleted()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var instanceStore = new InstanceStore(Path.Combine(temp.Path, "NovaCraftData"));
        var originalInstance = instanceStore.Create("Original", "1.21.1", "fabric");
        var original = new BuildProfile
        {
            Id = originalInstance.Id,
            Name = "Original",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = instanceStore.GameDir(originalInstance)
        };
        var builds = new List<BuildProfile> { original };

        var copy = store.DuplicateToNewPendingInstance(builds, original.Id, instanceStore);

        Assert.Equal(2, builds.Count);
        Assert.True(instanceStore.IsPending(copy.Id));
        Assert.DoesNotContain(instanceStore.List(), item => item.Id == copy.Id);
        Assert.Contains(instanceStore.ListPending(), item => item.Id == copy.Id);
        Assert.NotEqual(original.GameDirectory, copy.GameDirectory);

        instanceStore.CompletePending(copy.Id);

        Assert.Contains(instanceStore.List(), item => item.Id == copy.Id);
    }

    [Fact]
    public void DuplicateToNewInstance_TruncatesGeneratedCopyNameToSupportedLimit()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var instanceStore = new InstanceStore(Path.Combine(temp.Path, "NovaCraftData"));
        var longName = new string('A', 128);
        var sourceInstance = instanceStore.Create(longName, "1.21.1", "fabric");
        var source = new BuildProfile
        {
            Id = sourceInstance.Id,
            Name = longName,
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = instanceStore.GameDir(sourceInstance)
        };
        var builds = new List<BuildProfile> { source };

        var copy = store.DuplicateToNewInstance(builds, source.Id, instanceStore);

        Assert.InRange(copy.Name.Length, 1, 128);
        Assert.NotEqual(source.Name, copy.Name);
        Assert.NotEqual(source.GameDirectory, copy.GameDirectory);
    }

    [Fact]
    public void ChangeVersionAndLoader_CreatesValidArchiveNameForLongBuildName()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var instanceStore = new InstanceStore(Path.Combine(temp.Path, "NovaCraftData"));
        var longName = new string('B', 128);
        var oldInstance = instanceStore.Create(longName, "1.21.1", "fabric");
        var build = new BuildProfile
        {
            Id = oldInstance.Id,
            Name = longName,
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = instanceStore.GameDir(oldInstance)
        };
        var builds = new List<BuildProfile> { build };

        var archived = store.ChangeVersionAndLoader(
            builds, build, "1.21.4", "forge", instanceStore, longName);

        Assert.InRange(archived.Name.Length, 1, 128);
        Assert.Equal(2, builds.Count);
        Assert.Equal("1.21.4", build.MinecraftVersion);
        Assert.Equal("forge", build.Loader);
    }

    [Fact]
    public void AddImportedAndSave_RemovesNewInstanceWhenBuildListCannotBePersisted()
    {
        using var temp = new TemporaryDirectory();
        var blockedParent = Path.Combine(temp.Path, "blocked-parent");
        File.WriteAllText(blockedParent, "not a directory");
        var store = new BuildProfileStore(Path.Combine(blockedParent, "builds.json"));
        var instanceStore = new InstanceStore(Path.Combine(temp.Path, "NovaCraftData"));
        var instance = instanceStore.Create("Imported Pack", "1.21.1", "fabric", "0.16.5");
        var imported = new BuildProfile
        {
            Id = instance.Id,
            Name = instance.Name,
            MinecraftVersion = instance.MinecraftVersion,
            Loader = instance.Loader,
            LoaderVersion = instance.LoaderVersion,
            GameDirectory = instanceStore.GameDir(instance)
        };
        var builds = new List<BuildProfile>();

        Assert.Throws<IOException>(() => store.AddImportedAndSave(builds, imported, instanceStore));

        Assert.Empty(builds);
        Assert.False(instanceStore.Exists(instance.Id));
        Assert.False(Directory.Exists(instanceStore.InstanceDir(instance.Id)));
    }

    [Fact]
    public void AddImportedAndSave_DoesNotDeleteInstanceWhenIdBelongsToExistingBuild()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var instanceStore = new InstanceStore(Path.Combine(temp.Path, "NovaCraftData"));
        var instance = instanceStore.Create("Existing", "1.21.1", "fabric");
        var marker = Path.Combine(instanceStore.GameDir(instance), "preserve-import-data.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, "preserve");

        var existing = new BuildProfile
        {
            Id = instance.Id,
            Name = "Existing legacy profile",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = Path.Combine(temp.Path, "external-game")
        };
        var imported = new BuildProfile
        {
            Id = instance.Id,
            Name = "Imported duplicate",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = instanceStore.GameDir(instance)
        };
        var builds = new List<BuildProfile> { existing };

        Assert.Throws<InvalidOperationException>(() =>
            store.AddImportedAndSave(builds, imported, instanceStore));

        Assert.Single(builds);
        Assert.Same(existing, builds[0]);
        Assert.True(instanceStore.Exists(instance.Id));
        Assert.True(File.Exists(marker));
        Assert.Equal("preserve", File.ReadAllText(marker));
    }

    [Fact]
    public void SaveAndLoad_PreservesProfiles()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var source = new[]
        {
            new BuildProfile
            {
                Id = "fabric-1211",
                Name = "Fabric 1.21.1",
                MinecraftVersion = "1.21.1",
                Loader = "fabric",
                GameDirectory = Path.Combine(temp.Path, "fabric"),
                MaximumRamMb = 3072
            }
        };

        store.Save(source);
        var loaded = store.Load();

        var build = Assert.Single(loaded);
        Assert.Equal("fabric-1211", build.Id);
        Assert.Equal("Fabric 1.21.1", build.Name);
        Assert.Equal("fabric", build.Loader);
        Assert.Equal(3072, build.MaximumRamMb);
    }

    [Fact]
    public void ChangeVersionAndLoader_ArchivesOldInstanceAndCreatesSeparateFolder()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var instanceStore = new InstanceStore(Path.Combine(temp.Path, "NovaCraftData"));
        var oldInstance = instanceStore.Create("Основная", "1.21.1", "fabric");
        var oldGameDirectory = instanceStore.GameDir(oldInstance);
        Directory.CreateDirectory(Path.Combine(oldGameDirectory, "mods"));
        var markerFile = Path.Combine(oldGameDirectory, "mods", "keep-this-mod.jar");
        File.WriteAllText(markerFile, "preserve");

        var build = new BuildProfile
        {
            Id = oldInstance.Id,
            Name = "Основная",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = oldGameDirectory,
            MaximumRamMb = 4096,
            FpsBoost = true,
            Favorite = true
        };
        var builds = new List<BuildProfile> { build };

        var archived = store.ChangeVersionAndLoader(
            builds, build, "1.21.4", "forge", instanceStore, "Основная — новая");

        Assert.Equal(2, builds.Count);
        Assert.NotSame(build, archived);
        Assert.Equal(oldInstance.Id, archived.Id);
        Assert.Equal(oldGameDirectory, archived.GameDirectory);
        Assert.Equal("1.21.1", archived.MinecraftVersion);
        Assert.Equal("fabric", archived.Loader);
        Assert.Equal("Основная — новая", build.Name);
        Assert.Equal("1.21.4", build.MinecraftVersion);
        Assert.Equal("forge", build.Loader);
        Assert.NotEqual(oldGameDirectory, build.GameDirectory);
        Assert.NotEqual(oldInstance.Id, build.Id);
        Assert.True(File.Exists(markerFile));
        Assert.Contains(instanceStore.List(), item => item.Id == build.Id);
    }

    [Fact]
    public void ChangeVersionAndLoader_RejectsUnsupportedLoaderWithoutChangingBuild()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var instanceStore = new InstanceStore(Path.Combine(temp.Path, "NovaCraftData"));
        var originalInstance = instanceStore.Create("Основная", "1.21.1", "fabric");
        var build = new BuildProfile
        {
            Id = originalInstance.Id,
            Name = "Основная",
            MinecraftVersion = "1.21.1",
            Loader = "fabric",
            GameDirectory = instanceStore.GameDir(originalInstance)
        };
        var builds = new List<BuildProfile> { build };

        Assert.Throws<NotSupportedException>(() =>
            store.ChangeVersionAndLoader(builds, build, "1.21.4", "unsupported", instanceStore));

        Assert.Single(builds);
        Assert.Equal(originalInstance.Id, build.Id);
        Assert.Equal("1.21.1", build.MinecraftVersion);
        Assert.Equal("fabric", build.Loader);
    }

    [Fact]
    public void Add_RejectsDuplicateIds()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var builds = new List<BuildProfile>
        {
            new() { Id = "same", Name = "A", MinecraftVersion = "1.21.1" }
        };

        Assert.Throws<InvalidOperationException>(() =>
            store.Add(builds, new BuildProfile
            {
                Id = "same",
                Name = "B",
                MinecraftVersion = "1.21.1"
            }));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("CON")]
    [InlineData("bad/id")]
    public void Add_RejectsUnsafeBuildIds(string id)
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var builds = new List<BuildProfile>();

        Assert.Throws<ArgumentException>(() => store.Add(builds, new BuildProfile
        {
            Id = id,
            Name = "Unsafe ID",
            MinecraftVersion = "1.21.1",
            Loader = "vanilla"
        }));
        Assert.Empty(builds);
    }

    [Fact]
    public void Add_NormalizesBuildIdAndAbsoluteGamePath()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var builds = new List<BuildProfile>();
        var requestedPath = Path.Combine(temp.Path, "game");

        var added = store.Add(builds, new BuildProfile
        {
            Id = "MAIN-BUILD",
            Name = "Main build",
            MinecraftVersion = "1.21.1",
            Loader = "vanilla",
            GameDirectory = requestedPath
        });

        Assert.Equal("main-build", added.Id);
        Assert.Equal(Path.GetFullPath(requestedPath), added.GameDirectory);
    }

    [Fact]
    public void Save_RejectsRelativeGameDirectory()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));

        Assert.Throws<ArgumentException>(() => store.Save(new[]
        {
            new BuildProfile
            {
                Id = "relative-path",
                Name = "Relative path",
                MinecraftVersion = "1.21.1",
                Loader = "vanilla",
                GameDirectory = "relative-game-folder"
            }
        }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Invalid\nName")]
    public void Add_RejectsInvalidBuildNames(string name)
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var builds = new List<BuildProfile>();

        Assert.Throws<ArgumentException>(() => store.Add(builds, new BuildProfile
        {
            Id = "invalid-name",
            Name = name,
            MinecraftVersion = "1.21.1",
            Loader = "vanilla"
        }));
        Assert.Empty(builds);
    }

    [Fact]
    public void Load_RejectsDuplicateIdsBeforeTheyCanBeUsed()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "builds.json");
        File.WriteAllText(path,
            """[{"Id":"same","Name":"First","MinecraftVersion":"1.21.1","Loader":"vanilla"},{"Id":"same","Name":"Second","MinecraftVersion":"1.21.1","Loader":"vanilla"}]""");

        var store = new BuildProfileStore(path);

        Assert.Throws<InvalidDataException>(() => store.Load());
    }

    [Fact]
    public void Load_RejectsNullEntriesWithClearDataError()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "builds.json");
        File.WriteAllText(path, "[null]");

        var store = new BuildProfileStore(path);

        Assert.Throws<InvalidDataException>(() => store.Load());
    }

    [Fact]
    public void InvalidLoader_IsRejected()
    {
        using var temp = new TemporaryDirectory();
        var store = new BuildProfileStore(Path.Combine(temp.Path, "builds.json"));
        var builds = new List<BuildProfile>();

        Assert.Throws<ArgumentException>(() =>
            store.Add(builds, new BuildProfile
            {
                Id = "bad",
                Name = "Bad",
                MinecraftVersion = "1.21.1",
                Loader = "unknown"
            }));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftTests", Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { }
        }
    }
}
