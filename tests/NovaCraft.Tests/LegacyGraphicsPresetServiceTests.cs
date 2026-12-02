using NovaCraft.Services;
using System.Text;

namespace NovaCraft.Tests;

public sealed class LegacyGraphicsPresetServiceTests
{
    [Fact]
    public void Apply_PreservesUnrelatedSettingsAndCreatesBackup()
    {
        using var folder = new TemporaryFolder();
        const string original = "lang:ru_ru\r\nrenderDistance:12\r\nlastServer:example.invalid\r\nkey_key.jump:57\r\n";
        File.WriteAllText(System.IO.Path.Combine(folder.Path, "options.txt"), original, new UTF8Encoding(false));

        var result = LegacyGraphicsPresetService.Apply(folder.Path, "1.21.1");

        var updated = File.ReadAllText(result.OptionsPath);
        Assert.True(result.BackupCreated);
        Assert.Equal(original, File.ReadAllText(result.BackupPath));
        Assert.Contains("lang:ru_ru", updated);
        Assert.Contains("lastServer:example.invalid", updated);
        Assert.Contains("key_key.jump:57", updated);
        Assert.Contains("renderDistance:6", updated);
        Assert.Contains("simulationDistance:5", updated);
        Assert.Contains("particles:2", updated);
        Assert.Contains("graphicsMode:0", updated);
        Assert.Contains("entityDistanceScaling:0.5", updated);
    }

    [Fact]
    public void Apply_DoesNotReplaceFirstBackupOnRepeatedApplication()
    {
        using var folder = new TemporaryFolder();
        var options = System.IO.Path.Combine(folder.Path, "options.txt");
        const string original = "lang:en_us\nrenderDistance:12\n";
        File.WriteAllText(options, original);

        LegacyGraphicsPresetService.Apply(folder.Path, "1.21.1");
        File.WriteAllText(options, "lang:de_de\nrenderDistance:10\n");
        var second = LegacyGraphicsPresetService.Apply(folder.Path, "1.21.1");

        Assert.False(second.BackupCreated);
        Assert.Equal(original, File.ReadAllText(second.BackupPath));
        Assert.Contains("lang:de_de", File.ReadAllText(options));
    }

    [Fact]
    public void Restore_ReinstatesOriginalFileAndKeepsBackup()
    {
        using var folder = new TemporaryFolder();
        var options = System.IO.Path.Combine(folder.Path, "options.txt");
        const string original = "lang:ru_ru\nrenderDistance:10\n";
        File.WriteAllText(options, original);

        LegacyGraphicsPresetService.Apply(folder.Path, "1.21.1");
        var restored = LegacyGraphicsPresetService.Restore(folder.Path);

        Assert.True(restored);
        Assert.Equal(original, File.ReadAllText(options));
        Assert.True(File.Exists(options + ".novacraft-backup"));
    }

    [Fact]
    public void Restore_RemovesOptionsFileWhenItDidNotExistBeforeApply()
    {
        using var folder = new TemporaryFolder();
        var options = System.IO.Path.Combine(folder.Path, "options.txt");
        Assert.False(File.Exists(options));

        var applied = LegacyGraphicsPresetService.Apply(folder.Path, "1.21.1");
        Assert.True(File.Exists(options));
        Assert.False(File.Exists(applied.BackupPath));

        Assert.True(LegacyGraphicsPresetService.Restore(folder.Path));
        Assert.False(File.Exists(options));
        Assert.True(File.Exists(options + ".novacraft-absent"));
    }

    [Fact]
    public void Restore_ReturnsFalseWhenNoBackupExists()
    {
        using var folder = new TemporaryFolder();

        Assert.False(LegacyGraphicsPresetService.Restore(folder.Path));
    }

    [Theory]
    [InlineData("1.12.2", "fancyGraphics:false", "renderClouds:false", "ao:0")]
    [InlineData("1.16.5", "graphicsMode:0", "entityDistanceScaling:0.5", "renderClouds:false")]
    [InlineData("1.21.11", "graphicsPreset:fast", "simulationDistance:5", "biomeBlendRadius:0")]
    [InlineData("26.3", "graphicsPreset:fast", "simulationDistance:5", "entityDistanceScaling:0.5")]
    public void Apply_UsesVersionAppropriateOptionKeys(
        string version,
        string expectedFirst,
        string expectedSecond,
        string expectedThird)
    {
        using var folder = new TemporaryFolder();

        var result = LegacyGraphicsPresetService.Apply(folder.Path, version);
        var updated = File.ReadAllText(result.OptionsPath);

        Assert.Contains(expectedFirst, updated);
        Assert.Contains(expectedSecond, updated);
        Assert.Contains(expectedThird, updated);
    }

    [Fact]
    public void Apply_RejectsDirectoryNamedOptionsWithoutChangingIt()
    {
        using var folder = new TemporaryFolder();
        var options = System.IO.Path.Combine(folder.Path, "options.txt");
        Directory.CreateDirectory(options);

        Assert.Throws<IOException>(() =>
            LegacyGraphicsPresetService.Apply(folder.Path, "1.21.1"));
        Assert.True(Directory.Exists(options));
        Assert.False(File.Exists(options + ".novacraft-backup"));
        Assert.False(File.Exists(options + ".novacraft-absent"));
    }

    [Fact]
    public void Apply_RejectsOversizedOptionsWithoutChangingIt()
    {
        using var folder = new TemporaryFolder();
        var options = System.IO.Path.Combine(folder.Path, "options.txt");
        var original = new string('x', 2 * 1024 * 1024 + 1);
        File.WriteAllText(options, original);

        Assert.Throws<InvalidDataException>(() =>
            LegacyGraphicsPresetService.Apply(folder.Path, "1.21.1"));
        Assert.Equal(original, File.ReadAllText(options));
        Assert.False(File.Exists(options + ".novacraft-backup"));
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public TemporaryFolder()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "NovaCraft-Legacy-Graphics-Tests",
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
