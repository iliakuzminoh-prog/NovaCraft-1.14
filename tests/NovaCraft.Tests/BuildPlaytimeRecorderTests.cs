using NovaCraft.Builds;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class BuildPlaytimeRecorderTests
{
    [Fact]
    public void RecordStarted_StoresLastPlayedUtc()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "builds.json");
        var build = CreateBuild();
        new BuildProfileStore(path).Save(new[] { build });
        var started = new DateTimeOffset(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

        Assert.True(BuildPlaytimeRecorder.RecordStarted(path, build.Id, started));

        var loaded = Assert.Single(new BuildProfileStore(path).Load());
        Assert.Equal(started, loaded.LastPlayedUtc);
        Assert.Equal(0, loaded.TotalPlayTimeSeconds);
    }

    [Fact]
    public void RecordEnded_AddsElapsedSecondsWithoutChangingGroupOrPin()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "builds.json");
        var build = CreateBuild();
        build.Group = "Тесты";
        build.Pinned = true;
        build.TotalPlayTimeSeconds = 120;
        new BuildProfileStore(path).Save(new[] { build });
        var started = new DateTimeOffset(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);
        var ended = started.AddMinutes(2).AddSeconds(35);

        Assert.True(BuildPlaytimeRecorder.RecordEnded(path, build.Id, started, ended));

        var loaded = Assert.Single(new BuildProfileStore(path).Load());
        Assert.Equal(275, loaded.TotalPlayTimeSeconds);
        Assert.Equal("Тесты", loaded.Group);
        Assert.True(loaded.Pinned);
        Assert.Equal(started, loaded.LastPlayedUtc);
    }

    [Fact]
    public void RecordEnded_RejectsNegativeDuration()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "builds.json");
        var build = CreateBuild();
        new BuildProfileStore(path).Save(new[] { build });
        var started = DateTimeOffset.UtcNow;

        Assert.False(BuildPlaytimeRecorder.RecordEnded(path, build.Id, started, started.AddSeconds(-1)));
        Assert.Equal(0, Assert.Single(new BuildProfileStore(path).Load()).TotalPlayTimeSeconds);
    }

    [Fact]
    public void RecordStarted_ReturnsFalseForUnknownProfile()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "builds.json");
        new BuildProfileStore(path).Save(new[] { CreateBuild() });

        Assert.False(BuildPlaytimeRecorder.RecordStarted(path, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow));
    }

    private static BuildProfile CreateBuild() => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Name = "Test",
        MinecraftVersion = "1.21.1",
        Loader = "fabric",
        GameDirectory = Path.Combine(Path.GetTempPath(), "NovaCraft-Playtime-Test"),
        MaximumRamMb = 2048
    };

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NovaCraft-Playtime", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
