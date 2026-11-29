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
