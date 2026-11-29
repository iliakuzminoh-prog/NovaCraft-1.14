using NovaCraft.Builds;

namespace NovaCraft.Tests;

public sealed class BuildProfileQueryTests
{
    [Fact]
    public void FilterAndSort_SearchesNameVersionAndLoaderAndAppliesLoaderFilter()
    {
        var builds = new[]
        {
            Create("Survival", "1.21.1", "fabric", 4096),
            Create("Forge Test", "1.20.1", "forge", 3072),
            Create("Neo Pack", "1.21.1", "neoforge", 2048)
        };

        var byVersionAndLoader = BuildProfileQuery.FilterAndSort(
            builds,
            "1.21",
            "fabric",
            favoritesOnly: false,
            BuildSortOrder.Name);
        var byLoaderName = BuildProfileQuery.FilterAndSort(
            builds,
            "forge",
            loaderId: null,
            favoritesOnly: false,
            BuildSortOrder.Name);

        Assert.Single(byVersionAndLoader);
        Assert.Equal("Survival", byVersionAndLoader[0].Name);
        Assert.Equal(2, byLoaderName.Count);
    }

    [Fact]
    public void FilterAndSort_UsesNumericMinecraftVersionSegments()
    {
        var builds = new[]
        {
            Create("Version 1.21.10", "1.21.10", "fabric", 4096),
            Create("Version 1.9", "1.9", "vanilla", 1024),
            Create("Version 1.21.1", "1.21.1", "forge", 3072),
            Create("Version 1.10", "1.10", "quilt", 2048),
            Create("Version 1.21.9", "1.21.9", "neoforge", 5120)
        };

        var sorted = BuildProfileQuery.FilterAndSort(
            builds,
            searchText: null,
            loaderId: null,
            favoritesOnly: false,
            BuildSortOrder.MinecraftVersion);

        Assert.Equal(
            new[] { "1.9", "1.10", "1.21.1", "1.21.9", "1.21.10" },
            sorted.Select(build => build.MinecraftVersion));
    }

    [Fact]
    public void FilterAndSort_FavoritesOnlyExcludesRegularBuilds()
    {
        var favorite = Create("Favorite", "1.21.1", "fabric", 4096, favorite: true);
        var regular = Create("Regular", "1.20.1", "forge", 2048);

        var result = BuildProfileQuery.FilterAndSort(
            new[] { regular, favorite },
            searchText: null,
            loaderId: null,
            favoritesOnly: true,
            BuildSortOrder.FavoritesFirst);

        Assert.Single(result);
        Assert.Equal(favorite.Id, result[0].Id);
    }

    [Fact]
    public void FilterAndSort_SortsByRamDescending()
    {
        var small = Create("Small", "1.20.1", "vanilla", 1024);
        var large = Create("Large", "1.21.1", "fabric", 6144);
        var medium = Create("Medium", "1.21.1", "forge", 3072);

        var result = BuildProfileQuery.FilterAndSort(
            new[] { small, large, medium },
            searchText: null,
            loaderId: null,
            favoritesOnly: false,
            BuildSortOrder.MaximumRam);

        Assert.Equal(new[] { "Large", "Medium", "Small" }, result.Select(build => build.Name));
    }

    private static BuildProfile Create(
        string name,
        string version,
        string loader,
        int ramMb,
        bool favorite = false) =>
        new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            MinecraftVersion = version,
            Loader = loader,
            MaximumRamMb = ramMb,
            Favorite = favorite
        };
}
