using NovaCraft.Services;
using System.Text.Json;

namespace NovaCraft.Builds;

public sealed class BuildProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string filePath;

    public BuildProfileStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Path is required.", nameof(filePath));

        this.filePath = Path.GetFullPath(filePath);
    }

    public IReadOnlyList<BuildProfile> Load()
    {
        if (!File.Exists(filePath))
            return Array.Empty<BuildProfile>();

        try
        {
            var json = File.ReadAllText(filePath);
            var builds = JsonSerializer.Deserialize<List<BuildProfile>>(json, JsonOptions);
            return NormalizeAll(builds ?? new List<BuildProfile>());
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Build profile file is invalid: {filePath}", ex);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
        {
            throw new InvalidDataException($"Build profile file contains invalid entries: {filePath}", ex);
        }
    }

    public void Save(IEnumerable<BuildProfile> builds)
    {
        ArgumentNullException.ThrowIfNull(builds);

        var normalized = NormalizeAll(builds);

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = filePath + ".tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(normalized, JsonOptions));
            File.Move(tempPath, filePath, true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    /// <summary>
    /// Persists an imported build profile and removes its newly created isolated instance
    /// if the build list could not be saved. Existing profile IDs are never cleaned up.
    /// </summary>
    public BuildProfile AddImportedAndSave(
        ICollection<BuildProfile> builds,
        BuildProfile imported,
        InstanceStore instanceStore)
    {
        ArgumentNullException.ThrowIfNull(builds);
        ArgumentNullException.ThrowIfNull(imported);
        ArgumentNullException.ThrowIfNull(instanceStore);

        var idWasAlreadyReferenced = builds.Any(item =>
            string.Equals(item.Id, imported.Id, StringComparison.OrdinalIgnoreCase));
        BuildProfile? added = null;

        try
        {
            added = Add(builds, imported);
            Save(builds);
            return added;
        }
        catch (Exception persistenceError)
        {
            if (added is not null)
                Remove(builds, added.Id);

            if (idWasAlreadyReferenced)
            {
                var existingPath = instanceStore.InstanceDir(imported.Id);
                throw new InvalidOperationException(
                    "The imported build ID already belongs to an existing profile. Its files were left untouched at: " +
                    existingPath,
                    persistenceError);
            }

            try
            {
                instanceStore.Delete(imported.Id);
            }
            catch (Exception deleteError)
            {
                Exception cleanupError;
                try
                {
                    var forgotten = instanceStore.Forget(imported.Id);
                    var path = instanceStore.InstanceDir(imported.Id);
                    cleanupError = new IOException(
                        forgotten
                            ? "The instance record was removed, but some imported files may remain at: " + path
                            : "The imported instance directory could not be removed: " + path,
                        deleteError);
                }
                catch (Exception forgetError)
                {
                    cleanupError = new AggregateException(
                        "The imported instance could not be deleted or unregistered.",
                        deleteError,
                        forgetError);
                }

                throw new AggregateException(
                    "The imported build could not be saved, and cleanup was incomplete.",
                    persistenceError,
                    cleanupError);
            }

            throw;
        }
    }

    public BuildProfile Add(ICollection<BuildProfile> builds, BuildProfile build)
    {
        ArgumentNullException.ThrowIfNull(builds);
        ArgumentNullException.ThrowIfNull(build);

        var normalized = Normalize(build);
        if (builds.Any(x => string.Equals(x.Id, normalized.Id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Build ID already exists: {normalized.Id}");

        builds.Add(normalized);
        return normalized;
    }

    /// <summary>
    /// Creates a duplicate profile in a new isolated game instance.
    /// If the profile cannot be added, the just-created instance is removed.
    /// </summary>
    public BuildProfile DuplicateToNewInstance(
        ICollection<BuildProfile> builds,
        string sourceId,
        InstanceStore instanceStore,
        string? requestedName = null) =>
        DuplicateToNewInstanceCore(builds, sourceId, instanceStore, requestedName, pending: false);

    public BuildProfile DuplicateToNewPendingInstance(
        ICollection<BuildProfile> builds,
        string sourceId,
        InstanceStore instanceStore,
        string? requestedName = null) =>
        DuplicateToNewInstanceCore(builds, sourceId, instanceStore, requestedName, pending: true);

    private BuildProfile DuplicateToNewInstanceCore(
        ICollection<BuildProfile> builds,
        string sourceId,
        InstanceStore instanceStore,
        string? requestedName,
        bool pending)
    {
        ArgumentNullException.ThrowIfNull(builds);
        ArgumentNullException.ThrowIfNull(instanceStore);

        var source = builds.FirstOrDefault(x =>
            string.Equals(x.Id, sourceId, StringComparison.OrdinalIgnoreCase));

        if (source is null)
            throw new KeyNotFoundException($"Build not found: {sourceId}");

        const int maxNameLength = 128;
        const string copySuffix = " — копия";
        var baseName = string.IsNullOrWhiteSpace(requestedName)
            ? source.Name[..Math.Min(source.Name.Length, maxNameLength - copySuffix.Length)].TrimEnd() + copySuffix
            : requestedName.Trim();

        if (string.IsNullOrWhiteSpace(baseName) || baseName.Length > maxNameLength || baseName.Any(char.IsControl))
            throw new ArgumentException("Copy name must contain 1–128 printable characters.", nameof(requestedName));

        var copyName = baseName;
        for (var suffix = 2; builds.Any(item =>
                 string.Equals(item.Name, copyName, StringComparison.OrdinalIgnoreCase)); suffix++)
        {
            var suffixText = $" ({suffix})";
            var prefixLength = maxNameLength - suffixText.Length;
            copyName = baseName[..Math.Min(baseName.Length, prefixLength)].TrimEnd() + suffixText;
        }

        var instance = pending
            ? instanceStore.CreatePending(copyName, source.MinecraftVersion, source.Loader, source.LoaderVersion)
            : instanceStore.Create(copyName, source.MinecraftVersion, source.Loader, source.LoaderVersion);

        try
        {
            return Add(builds, new BuildProfile
            {
                Id = instance.Id,
                Name = copyName,
                MinecraftVersion = source.MinecraftVersion,
                Loader = source.Loader,
                LoaderVersion = source.LoaderVersion,
                GameDirectory = instanceStore.GameDir(instance),
                MaximumRamMb = source.MaximumRamMb,
                FpsBoost = source.FpsBoost,
                Favorite = false,
                Pinned = false,
                Group = source.Group,
                JavaPathOverride = source.JavaPathOverride,
                ExtraJvmArguments = source.ExtraJvmArguments,
                ScreenWidth = source.ScreenWidth,
                ScreenHeight = source.ScreenHeight,
                FullScreen = source.FullScreen,
                RuntimeSettingsInitialized = source.RuntimeSettingsInitialized,
                AccountProfileId = source.AccountProfileId,
                AccountProfileInitialized = source.AccountProfileInitialized
            });
        }
        catch (Exception addException)
        {
            try
            {
                instanceStore.Delete(instance.Id);
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException(
                    "The duplicate profile could not be added, and its new instance could not be cleaned up.",
                    addException,
                    cleanupException);
            }

            throw;
        }
    }

    /// <summary>
    /// Changes a build's Minecraft version/loader without mixing files between combinations.
    /// The previous profile is retained as an archived build; its game directory is never moved or deleted.
    /// </summary>
    public BuildProfile ChangeVersionAndLoader(
        ICollection<BuildProfile> builds,
        BuildProfile build,
        string minecraftVersion,
        string loader,
        InstanceStore instanceStore,
        string? newName = null)
    {
        ArgumentNullException.ThrowIfNull(builds);
        ArgumentNullException.ThrowIfNull(build);
        ArgumentNullException.ThrowIfNull(instanceStore);

        if (!builds.Any(item => ReferenceEquals(item, build)))
            throw new InvalidOperationException("The build must belong to the supplied collection.");

        var normalizedVersion = minecraftVersion?.Trim() ?? string.Empty;
        var normalizedLoader = loader?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedVersion) || normalizedVersion.Length > 128)
            throw new ArgumentException("Minecraft version is empty or too long.", nameof(minecraftVersion));

        var supportedLoaders = new[] { "vanilla", "fabric", "forge", "quilt", "neoforge" };
        if (!supportedLoaders.Contains(normalizedLoader, StringComparer.Ordinal))
            throw new NotSupportedException($"The launcher does not currently install loader '{loader}'.");

        if (string.Equals(build.MinecraftVersion, normalizedVersion, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(build.Loader, normalizedLoader, StringComparison.Ordinal))
            return build;

        const int maxNameLength = 128;
        var archiveVersionLabel = build.MinecraftVersion.Length > 64
            ? build.MinecraftVersion[..64]
            : build.MinecraftVersion;
        var archiveSuffix = $" — {archiveVersionLabel} ({build.DisplayLoader})";
        var archivePrefixLength = Math.Max(0, maxNameLength - archiveSuffix.Length);
        var archivedNameBase = build.Name[..Math.Min(build.Name.Length, archivePrefixLength)].TrimEnd() + archiveSuffix;
        var archivedName = archivedNameBase;
        for (var suffix = 2; builds.Any(item =>
                 !ReferenceEquals(item, build) &&
                 string.Equals(item.Name, archivedName, StringComparison.OrdinalIgnoreCase)); suffix++)
        {
            var suffixText = $" ({suffix})";
            var prefixLength = maxNameLength - suffixText.Length;
            archivedName = archivedNameBase[..Math.Min(archivedNameBase.Length, prefixLength)].TrimEnd() + suffixText;
        }

        var archived = new BuildProfile
        {
            Id = build.Id,
            Name = archivedName,
            MinecraftVersion = build.MinecraftVersion,
            Loader = build.Loader,
            LoaderVersion = build.LoaderVersion,
            GameDirectory = build.GameDirectory,
            MaximumRamMb = build.MaximumRamMb,
            FpsBoost = build.FpsBoost,
            Favorite = false,
            Pinned = false,
            Group = build.Group,
            LastPlayedUtc = build.LastPlayedUtc,
            TotalPlayTimeSeconds = build.TotalPlayTimeSeconds,
            JavaPathOverride = build.JavaPathOverride,
            ExtraJvmArguments = build.ExtraJvmArguments,
            ScreenWidth = build.ScreenWidth,
            ScreenHeight = build.ScreenHeight,
            FullScreen = build.FullScreen,
            RuntimeSettingsInitialized = build.RuntimeSettingsInitialized,
            AccountProfileId = build.AccountProfileId,
            AccountProfileInitialized = build.AccountProfileInitialized
        };

        var targetName = string.IsNullOrWhiteSpace(newName) ? build.Name : newName.Trim();
        if (targetName.Length > maxNameLength || targetName.Any(char.IsControl))
            throw new ArgumentException("Build name must contain at most 128 printable characters.", nameof(newName));

        var newInstance = instanceStore.Create(targetName, normalizedVersion, normalizedLoader);

        var previousId = build.Id;
        var previousName = build.Name;
        var previousVersion = build.MinecraftVersion;
        var previousLoader = build.Loader;
        var previousLoaderVersion = build.LoaderVersion;
        var previousDirectory = build.GameDirectory;
        try
        {
            build.Id = newInstance.Id;
            build.Name = targetName;
            build.MinecraftVersion = normalizedVersion;
            build.Loader = normalizedLoader;
            build.LoaderVersion = "";
            build.GameDirectory = instanceStore.GameDir(newInstance);
            Add(builds, archived);
            return archived;
        }
        catch
        {
            build.Id = previousId;
            build.Name = previousName;
            build.MinecraftVersion = previousVersion;
            build.Loader = previousLoader;
            build.LoaderVersion = previousLoaderVersion;
            build.GameDirectory = previousDirectory;
            // This instance was just created by this method and has not yet been used.
            instanceStore.Delete(newInstance.Id);
            throw;
        }
    }

    public bool Remove(ICollection<BuildProfile> builds, string id)
    {
        ArgumentNullException.ThrowIfNull(builds);

        var existing = builds.FirstOrDefault(x =>
            string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));

        return existing is not null && builds.Remove(existing);
    }

    private static List<BuildProfile> NormalizeAll(IEnumerable<BuildProfile> builds)
    {
        ArgumentNullException.ThrowIfNull(builds);

        var normalized = builds.Select((source, index) =>
        {
            if (source is null)
                throw new InvalidDataException($"Build profile entry at index {index} is null.");
            return Normalize(source);
        }).ToList();

        var duplicateIds = normalized
            .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();

        if (duplicateIds.Length > 0)
            throw new InvalidDataException($"Duplicate build IDs: {string.Join(", ", duplicateIds)}");

        return normalized;
    }

    private static BuildProfile Normalize(BuildProfile source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var id = source.Id?.Trim().ToLowerInvariant() ?? "";
        var name = source.Name?.Trim() ?? "";
        var version = source.MinecraftVersion?.Trim() ?? "";
        var loader = source.Loader?.Trim().ToLowerInvariant() ?? "";
        var gameDirectory = source.GameDirectory?.Trim() ?? "";

        if (!InstanceStore.IsValidId(id))
            throw new ArgumentException("Build ID must be a safe, filesystem-compatible instance ID.", nameof(source.Id));
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Any(char.IsControl))
            throw new ArgumentException("Build name must contain 1–128 printable characters.", nameof(source.Name));
        if (string.IsNullOrWhiteSpace(version) || version.Length > 128 || version.Any(char.IsControl))
            throw new ArgumentException("Minecraft version is empty, too long or contains control characters.", nameof(source.MinecraftVersion));
        if (gameDirectory.Length > 2048)
            throw new ArgumentException("Game directory path is too long.", nameof(source.GameDirectory));
        if (gameDirectory.Length > 0)
        {
            if (!Path.IsPathRooted(gameDirectory))
                throw new ArgumentException("Game directory must be an absolute path.", nameof(source.GameDirectory));
            gameDirectory = Path.GetFullPath(gameDirectory);
            if (gameDirectory.Length > 2048)
                throw new ArgumentException("Normalized game directory path is too long.", nameof(source.GameDirectory));
        }

        var allowedLoaders = new[] { "vanilla", "fabric", "forge", "quilt", "neoforge" };
        if (!allowedLoaders.Contains(loader, StringComparer.Ordinal))
            throw new ArgumentException($"Unsupported loader: {source.Loader}", nameof(source));

        var loaderVersion = source.LoaderVersion?.Trim() ?? "";
        if (loaderVersion.Length > 128)
            throw new ArgumentException("Loader version is too long.", nameof(source.LoaderVersion));

        var group = source.Group?.Trim() ?? "";
        if (group.Length > 64 || group.Any(char.IsControl))
            throw new ArgumentException("Build group must contain at most 64 printable characters.", nameof(source.Group));

        if (source.TotalPlayTimeSeconds < 0 || source.TotalPlayTimeSeconds > 10L * 365 * 24 * 60 * 60)
            throw new ArgumentOutOfRangeException(nameof(source.TotalPlayTimeSeconds), "Build playtime is outside the supported range.");

        var javaPathOverride = source.JavaPathOverride?.Trim() ?? "";
        if (javaPathOverride.Length > 2048 ||
            (javaPathOverride.Length > 0 && !Path.IsPathRooted(javaPathOverride)) ||
            javaPathOverride.Any(char.IsControl))
            throw new ArgumentException("Custom Java path must be an absolute path of at most 2048 printable characters.", nameof(source.JavaPathOverride));

        var extraJvmArguments = source.ExtraJvmArguments ?? "";
        if (extraJvmArguments.Length > 4096 || extraJvmArguments.Contains('\0'))
            throw new ArgumentException("Extra JVM arguments exceed the 4096-character limit or contain a null character.", nameof(source.ExtraJvmArguments));

        var accountProfileId = source.AccountProfileId?.Trim().ToLowerInvariant() ?? "";
        if (accountProfileId.Length > 64 ||
            (accountProfileId.Length > 0 && !Guid.TryParseExact(accountProfileId, "N", out _)) ||
            accountProfileId.Any(char.IsControl))
            throw new ArgumentException("Account profile ID must be empty or a valid 32-character profile ID.", nameof(source.AccountProfileId));

        if (source.ScreenWidth is < 800 or > 7680)
            throw new ArgumentOutOfRangeException(nameof(source.ScreenWidth), "Screen width must be between 800 and 7680 pixels.");
        if (source.ScreenHeight is < 600 or > 4320)
            throw new ArgumentOutOfRangeException(nameof(source.ScreenHeight), "Screen height must be between 600 and 4320 pixels.");

        if (source.MaximumRamMb < 512)
            throw new ArgumentOutOfRangeException(nameof(source.MaximumRamMb), "RAM limit must be at least 512 MB.");

        return new BuildProfile
        {
            Id = id,
            Name = name,
            MinecraftVersion = version,
            Loader = loader,
            LoaderVersion = loaderVersion,
            GameDirectory = gameDirectory,
            MaximumRamMb = source.MaximumRamMb,
            FpsBoost = source.FpsBoost,
            Favorite = source.Favorite,
            Pinned = source.Pinned,
            Group = group,
            LastPlayedUtc = source.LastPlayedUtc,
            TotalPlayTimeSeconds = source.TotalPlayTimeSeconds,
            JavaPathOverride = javaPathOverride,
            ExtraJvmArguments = extraJvmArguments,
            ScreenWidth = source.ScreenWidth,
            ScreenHeight = source.ScreenHeight,
            FullScreen = source.FullScreen,
            RuntimeSettingsInitialized = source.RuntimeSettingsInitialized,
            AccountProfileId = accountProfileId,
            AccountProfileInitialized = source.AccountProfileInitialized
        };
    }
}
