using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class MinecraftVersionCatalogCacheTests
{
    [Fact]
    public void SaveAndLoad_PreservesLatestVersionsAndEveryEntry()
    {
        using var temp = new TemporaryDirectory();
        var cache = new MinecraftVersionCatalogCache(Path.Combine(temp.Path, "cache", "versions.json"));
        var entries = Enumerable.Range(0, 2048)
            .Select(index => new MinecraftVersionEntry(
                $"test-version-{index}",
                (index % 4) switch
                {
                    0 => "release",
                    1 => "snapshot",
                    2 => "old_beta",
                    _ => "old_alpha"
                },
                DateTimeOffset.UtcNow.AddDays(-index).ToString("O"),
                "https://piston-meta.mojang.com/v1/packages/example/version.json",
                new string('a', 40),
                1))
            .ToArray();
        var original = new MinecraftVersionCatalog(
            "test-version-0",
            "test-version-1",
            entries);

        cache.Save(original);

        var loadedSuccessfully = cache.TryLoad(out var loaded, out var cachedAtUtc, out var error);

        Assert.True(loadedSuccessfully, error);
        Assert.Equal(original.LatestRelease, loaded.LatestRelease);
        Assert.Equal(original.LatestSnapshot, loaded.LatestSnapshot);
        Assert.Equal(entries.Length, loaded.Versions.Count);
        Assert.Equal(entries.Select(x => x.Id), loaded.Versions.Select(x => x.Id));
        Assert.NotEqual(default, cachedAtUtc);
    }

    [Fact]
    public void TryLoad_ReturnsFalseForCorruptJson()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "versions.json");
        File.WriteAllText(path, "{ definitely-not-json");

        var cache = new MinecraftVersionCatalogCache(path);

        Assert.False(cache.TryLoad(out var catalog, out var cachedAtUtc, out var error));
        Assert.Empty(catalog.Versions);
        Assert.Equal(default, cachedAtUtc);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Save_RejectsDuplicateVersionIds()
    {
        using var temp = new TemporaryDirectory();
        var cache = new MinecraftVersionCatalogCache(Path.Combine(temp.Path, "versions.json"));
        var catalog = new MinecraftVersionCatalog(
            "1.21.1",
            "24w01a",
            new[]
            {
                new MinecraftVersionEntry("1.21.1", "release", null, null, null, 1),
                new MinecraftVersionEntry("1.21.1", "snapshot", null, null, null, 1)
            });

        Assert.Throws<InvalidDataException>(() => cache.Save(catalog));
    }

    [Fact]
    public void TryLoad_ReturnsFalseWhenCacheDoesNotExist()
    {
        using var temp = new TemporaryDirectory();
        var cache = new MinecraftVersionCatalogCache(Path.Combine(temp.Path, "missing.json"));

        Assert.False(cache.TryLoad(out _, out _, out _));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftCatalogCacheTests", Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { }
        }
    }
}
