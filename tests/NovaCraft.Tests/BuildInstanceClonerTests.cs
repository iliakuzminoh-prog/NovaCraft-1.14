using NovaCraft.Builds;

namespace NovaCraft.Tests;

public sealed class BuildInstanceClonerTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "NovaCraftTests", Guid.NewGuid().ToString("N"));
    readonly string source;
    readonly string destination;

    public BuildInstanceClonerTests()
    {
        source = Path.Combine(root, "source-game");
        destination = Path.Combine(root, "destination-game");
        Directory.CreateDirectory(source);
    }

    [Fact]
    public void CopySelected_CopiesOnlyRequestedFilesAndLeavesSourceUntouched()
    {
        Write("mods/example.jar", "mod");
        Write("config/example.toml", "config");
        Write("resourcepacks/example.zip", "resource");
        Write("shaderpacks/example.zip", "shader");
        Write("saves/world/level.dat", "world");
        Write("screenshots/example.png", "screenshot");
        Write("options.txt", "video-settings");
        Write("servers.dat", "server-addresses");

        var options = new BuildCloneOptions
        {
            CopyMods = true,
            CopyConfigs = false,
            CopyResourcePacks = false,
            CopyShaderPacks = false,
            CopyWorlds = false,
            CopyScreenshots = false,
            CopyClientSettings = true,
            CopyServerList = false
        };

        var result = BuildInstanceCloner.CopySelected(source, destination, options);

        Assert.Equal(2, result.FilesCopied);
        Assert.Contains("mods", result.CopiedItems);
        Assert.Contains("options.txt", result.CopiedItems);
        Assert.True(File.Exists(Path.Combine(destination, "mods", "example.jar")));
        Assert.True(File.Exists(Path.Combine(destination, "options.txt")));
        Assert.False(File.Exists(Path.Combine(destination, "config", "example.toml")));
        Assert.False(File.Exists(Path.Combine(destination, "resourcepacks", "example.zip")));
        Assert.False(File.Exists(Path.Combine(destination, "shaderpacks", "example.zip")));
        Assert.False(File.Exists(Path.Combine(destination, "saves", "world", "level.dat")));
        Assert.False(File.Exists(Path.Combine(destination, "screenshots", "example.png")));
        Assert.False(File.Exists(Path.Combine(destination, "servers.dat")));
        Assert.Equal("mod", File.ReadAllText(Path.Combine(source, "mods", "example.jar")));
        Assert.Equal("world", File.ReadAllText(Path.Combine(source, "saves", "world", "level.dat")));
    }

    [Fact]
    public void CopySelected_CopiesWorldsWithTheirDatapacksOnlyWhenRequested()
    {
        Write("saves/world/level.dat", "world");
        Write("saves/world/datapacks/custom/data/example/function/test.mcfunction", "say copied");
        Write("mods/example.jar", "mod");

        var result = BuildInstanceCloner.CopySelected(
            source,
            destination,
            new BuildCloneOptions
            {
                CopyMods = false,
                CopyConfigs = false,
                CopyResourcePacks = false,
                CopyShaderPacks = false,
                CopyWorlds = true,
                CopyScreenshots = false,
                CopyClientSettings = false,
                CopyServerList = false
            });

        Assert.Equal(2, result.FilesCopied);
        Assert.True(File.Exists(Path.Combine(destination, "saves", "world", "level.dat")));
        Assert.True(File.Exists(Path.Combine(destination, "saves", "world", "datapacks", "custom", "data", "example", "function", "test.mcfunction")));
        Assert.False(File.Exists(Path.Combine(destination, "mods", "example.jar")));
    }

    [Fact]
    public void CopySelected_RejectsOverlappingSourceAndDestination()
    {
        var nestedDestination = Path.Combine(source, "nested-copy");

        Assert.Throws<InvalidOperationException>(() =>
            BuildInstanceCloner.CopySelected(source, nestedDestination, new BuildCloneOptions()));
        Assert.False(Directory.Exists(nestedDestination));
    }

    [Fact]
    public void CopySelected_ReturnsEmptyResultWhenSourceDirectoryDoesNotExist()
    {
        var missingSource = Path.Combine(root, "missing");

        var result = BuildInstanceCloner.CopySelected(
            missingSource,
            destination,
            new BuildCloneOptions());

        Assert.Equal(0, result.FilesCopied);
        Assert.Equal(0L, result.BytesCopied);
        Assert.Empty(result.CopiedItems);
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public void EstimateSelected_CountsOnlySelectedFilesWithoutCreatingDestination()
    {
        Write("mods/one.jar", "mod-data");
        Write("config/settings.toml", "configuration");

        var estimate = BuildInstanceCloner.EstimateSelected(
            source,
            destination,
            new BuildCloneOptions
            {
                CopyMods = true,
                CopyConfigs = false,
                CopyResourcePacks = false,
                CopyShaderPacks = false,
                CopyWorlds = false,
                CopyScreenshots = false,
                CopyClientSettings = false,
                CopyServerList = false
            });

        Assert.Equal(1, estimate.FilesToCopy);
        Assert.Equal(8L, estimate.BytesToCopy);
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public void CopySelected_ReportsProgressAndFinalByteTotals()
    {
        var data = Enumerable.Repeat((byte)0x5A, 2 * 1024 * 1024 + 17).ToArray();
        var sourceFile = Path.Combine(source, "mods", "large.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(sourceFile)!);
        File.WriteAllBytes(sourceFile, data);
        var progress = new RecordingProgress();

        var result = BuildInstanceCloner.CopySelected(
            source,
            destination,
            new BuildCloneOptions
            {
                CopyMods = true,
                CopyConfigs = false,
                CopyResourcePacks = false,
                CopyShaderPacks = false,
                CopyWorlds = false,
                CopyScreenshots = false,
                CopyClientSettings = false,
                CopyServerList = false
            },
            CancellationToken.None,
            progress);

        Assert.Equal(1, result.FilesCopied);
        Assert.Equal((long)data.Length, result.BytesCopied);
        Assert.NotEmpty(progress.Reports);
        var final = progress.Reports[^1];
        Assert.Equal(100, final.Percent);
        Assert.Equal(1, final.FilesCopied);
        Assert.Equal(1, final.TotalFiles);
        Assert.Equal((long)data.Length, final.BytesCopied);
        Assert.Equal((long)data.Length, final.TotalBytes);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(destination, "mods", "large.jar")));
    }

    [Theory]
    [InlineData(0, 0, 100)]
    [InlineData(0, 2, 0)]
    [InlineData(1, 2, 50)]
    [InlineData(2, 2, 100)]
    public void ProgressPercent_HandlesZeroByteFilesAndCompletedFileCounts(
        int filesCopied,
        int totalFiles,
        int expectedPercent)
    {
        var progress = new BuildCloneProgress(
            filesCopied,
            totalFiles,
            0,
            0,
            "test");

        Assert.Equal(expectedPercent, progress.Percent);
    }

    [Fact]
    public void CopySelected_CancellationBeforeCopyDoesNotCreateDestination()
    {
        Write("mods/example.jar", "mod");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            BuildInstanceCloner.CopySelected(
                source,
                destination,
                new BuildCloneOptions(),
                cancellation.Token));

        Assert.False(Directory.Exists(destination));
        Assert.True(File.Exists(Path.Combine(source, "mods", "example.jar")));
    }

    [Fact]
    public void CopySelected_RemovesPartialDestinationWhenCancelledMidCopy()
    {
        var firstSourceFile = Path.Combine(source, "mods", "first.jar");
        var secondSourceFile = Path.Combine(source, "mods", "second.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(firstSourceFile)!);
        File.WriteAllText(firstSourceFile, "first-file");
        var secondData = Enumerable.Repeat((byte)0x2A, 2 * 1024 * 1024).ToArray();
        File.WriteAllBytes(secondSourceFile, secondData);
        using var cancellation = new CancellationTokenSource();
        var progress = new CancellingProgress(cancellation);

        Assert.Throws<OperationCanceledException>(() =>
            BuildInstanceCloner.CopySelected(
                source,
                destination,
                new BuildCloneOptions(),
                cancellation.Token,
                progress));

        Assert.False(Directory.Exists(destination));
        Assert.True(File.Exists(firstSourceFile));
        Assert.True(File.Exists(secondSourceFile));
        Assert.Equal("first-file", File.ReadAllText(firstSourceFile));
        Assert.Equal(secondData, File.ReadAllBytes(secondSourceFile));
    }

    [Fact]
    public void CopySelected_ZeroByteFilesStillReachOneHundredPercent()
    {
        var sourceFile = Path.Combine(source, "mods", "empty.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(sourceFile)!);
        File.WriteAllBytes(sourceFile, Array.Empty<byte>());
        var progress = new RecordingProgress();

        var result = BuildInstanceCloner.CopySelected(
            source,
            destination,
            new BuildCloneOptions(),
            CancellationToken.None,
            progress);

        Assert.Equal(1, result.FilesCopied);
        Assert.Equal(0L, result.BytesCopied);
        Assert.Equal(100, progress.Reports[^1].Percent);
    }

    [Fact]
    public void CopySelected_AbortsAndCleansDestinationWhenSourceChangesAfterPreflight()
    {
        var sourceFile = Path.Combine(source, "mods", "changing.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(sourceFile)!);
        File.WriteAllText(sourceFile, "small");
        var progress = new MutatingProgress(() => File.WriteAllText(sourceFile, "source-grew-after-preflight"));

        Assert.Throws<IOException>(() =>
            BuildInstanceCloner.CopySelected(
                source,
                destination,
                new BuildCloneOptions(),
                CancellationToken.None,
                progress));

        Assert.False(Directory.Exists(destination));
        Assert.Equal("source-grew-after-preflight", File.ReadAllText(sourceFile));
    }

    [Fact]
    public void CopySelected_RejectsExpectedFolderWhenAFileOccupiesItsPath()
    {
        var modsPath = Path.Combine(source, "mods");
        File.WriteAllText(modsPath, "not-a-folder");

        Assert.Throws<IOException>(() =>
            BuildInstanceCloner.EstimateSelected(source, destination, new BuildCloneOptions()));

        Assert.True(File.Exists(modsPath));
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public void CopySelected_RejectsNonEmptyDestinationWithoutChangingIt()
    {
        Write("mods/example.jar", "source");
        Directory.CreateDirectory(destination);
        var marker = Path.Combine(destination, "do-not-overwrite.txt");
        File.WriteAllText(marker, "destination-data");

        Assert.Throws<IOException>(() =>
            BuildInstanceCloner.CopySelected(source, destination, new BuildCloneOptions()));

        Assert.Equal("destination-data", File.ReadAllText(marker));
        Assert.False(File.Exists(Path.Combine(destination, "mods", "example.jar")));
    }

    private sealed class RecordingProgress : IProgress<BuildCloneProgress>
    {
        public List<BuildCloneProgress> Reports { get; } = new();

        public void Report(BuildCloneProgress value) => Reports.Add(value);
    }

    private sealed class MutatingProgress(Action mutate) : IProgress<BuildCloneProgress>
    {
        private bool mutated;

        public void Report(BuildCloneProgress value)
        {
            if (mutated || value.CurrentItem != "Подготовка файлов")
                return;

            mutated = true;
            mutate();
        }
    }


    private sealed class CancellingProgress(CancellationTokenSource cancellation) : IProgress<BuildCloneProgress>
    {
        public void Report(BuildCloneProgress value)
        {
            if (value.FilesCopied > 0)
                cancellation.Cancel();
        }
    }


    void Write(string relativePath, string content)
    {
        var path = Path.Combine(source, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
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
            // Best-effort test cleanup.
        }
    }
}
