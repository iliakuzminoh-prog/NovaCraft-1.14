namespace NovaCraft.Builds;

public enum BuildSortOrder
{
    FavoritesFirst,
    Name,
    MinecraftVersion,
    Loader,
    MaximumRam,
    LastPlayed,
    PlayTime
}

public static class BuildProfileQuery
{
    public static IReadOnlyList<BuildProfile> FilterAndSort(
        IEnumerable<BuildProfile> builds,
        string? searchText,
        string? loaderId,
        bool favoritesOnly,
        BuildSortOrder sortOrder,
        string? groupName = null,
        bool pinnedOnly = false)
    {
        ArgumentNullException.ThrowIfNull(builds);

        var query = builds;
        if (favoritesOnly)
            query = query.Where(build => build.Favorite);
        if (pinnedOnly)
            query = query.Where(build => build.Pinned);
        if (!string.IsNullOrWhiteSpace(groupName))
            query = query.Where(build => string.Equals(
                build.Group, groupName.Trim(), StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(loaderId))
        {
            var normalizedLoader = loaderId.Trim();
            query = query.Where(build =>
                string.Equals(build.Loader, normalizedLoader, StringComparison.OrdinalIgnoreCase));
        }

        var search = searchText?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(build =>
                build.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                build.MinecraftVersion.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                build.Loader.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                build.DisplayLoader.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                build.Group.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        var nameComparer = StringComparer.CurrentCultureIgnoreCase;
        return sortOrder switch
        {
            BuildSortOrder.FavoritesFirst => query
                .OrderByDescending(build => build.Pinned)
                .ThenByDescending(build => build.Favorite)
                .ThenBy(build => build.Name, nameComparer)
                .ToArray(),

            BuildSortOrder.LastPlayed => query
                .OrderByDescending(build => build.LastPlayedUtc)
                .ThenByDescending(build => build.Pinned)
                .ThenBy(build => build.Name, nameComparer)
                .ToArray(),

            BuildSortOrder.PlayTime => query
                .OrderByDescending(build => build.TotalPlayTimeSeconds)
                .ThenByDescending(build => build.Pinned)
                .ThenBy(build => build.Name, nameComparer)
                .ToArray(),

            BuildSortOrder.Name => query
                .OrderBy(build => build.Name, nameComparer)
                .ToArray(),

            BuildSortOrder.MinecraftVersion => query
                .OrderBy(build => build.MinecraftVersion, MinecraftVersionComparer.Instance)
                .ThenBy(build => build.Name, nameComparer)
                .ToArray(),

            BuildSortOrder.Loader => query
                .OrderBy(build => build.DisplayLoader, nameComparer)
                .ThenBy(build => build.Name, nameComparer)
                .ToArray(),

            BuildSortOrder.MaximumRam => query
                .OrderByDescending(build => build.MaximumRamMb)
                .ThenBy(build => build.Name, nameComparer)
                .ToArray(),

            _ => throw new ArgumentOutOfRangeException(nameof(sortOrder), sortOrder, "Unknown build sort order.")
        };
    }
}
