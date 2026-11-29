using System.Text.Json;
using System.Text.RegularExpressions;
using CmlLib.Core;

namespace NovaCraft.Services;

/// <summary>Loader identifiers used in settings and instance.json (lower-case) and their UI names.</summary>
public static class LoaderIds
{
    public static bool TryNormalize(string? id, out string normalized)
    {
        normalized = id?.Trim().ToLowerInvariant() switch
        {
            "vanilla" => "vanilla",
            "fabric" => "fabric",
            "forge" => "forge",
            "neoforge" => "neoforge",
            "quilt" => "quilt",
            _ => ""
        };
        return normalized.Length > 0;
    }

    public static string NormalizeRequired(string? id)
    {
        if (TryNormalize(id, out var normalized))
            return normalized;

        throw new ArgumentException($"Unsupported Minecraft loader: '{id}'.", nameof(id));
    }

    public static string FromDisplay(string? display) => display switch
    {
        "Forge" => "forge",
        "NeoForge" => "neoforge",
        "Quilt" => "quilt",
        "Vanilla" => "vanilla",
        _ => "fabric"
    };

    public static string ToDisplay(string? id) => id switch
    {
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "quilt" => "Quilt",
        "vanilla" => "Vanilla",
        _ => "Fabric"
    };

    // Legacy settings retain their historical Fabric fallback. Persistent instance data
    // and new instance creation use NormalizeRequired instead of silently coercing values.
    public static string Normalize(string? id) =>
        TryNormalize(id, out var normalized) ? normalized : "fabric";
}

/// <summary>Persistent description of one isolated game instance (instance.json).</summary>
public sealed class InstanceInfo
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string MinecraftVersion { get; set; } = "";
    public string Loader { get; set; } = "vanilla";
    public string LoaderVersion { get; set; } = "";

    /// <summary>
    /// True: libraries, versions, assets and Java runtime live in the shared folder.
    /// False: everything stays inside the game folder (used for adopted legacy folders).
    /// </summary>
    public bool UsesSharedStorage { get; set; } = true;

    /// <summary>Absolute path of an existing game folder adopted from an older NovaCraft. Never moved or deleted.</summary>
    public string? CustomGameDir { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Layout and persistence of instances:
/// <code>
/// {Root}\shared\{libraries,versions,assets,runtime}   one copy for every instance
/// {Root}\instances\{id}\instance.json
/// {Root}\instances\{id}\game\                         mods, saves, config, resourcepacks, ...
/// </code>
/// </summary>
public sealed class InstanceStore
{
    const string PendingMarkerFileName = ".novacraft-pending";
    static readonly Regex IdPattern = new(@"^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.Compiled);
    static readonly Regex ReservedName = new(@"^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\..*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Root { get; }
    public string InstancesDir => Path.Combine(Root, "instances");
    public string SharedDir => Path.Combine(Root, "shared");

    public InstanceStore(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
            throw new ArgumentException("Папка данных NovaCraft должна быть абсолютным путём.", nameof(root));
        Root = Path.GetFullPath(root);
    }

    // ---------- ids and paths ----------

    public static bool IsValidId(string? id) =>
        id is not null && IdPattern.IsMatch(id) && !id.Contains("..") && !id.EndsWith('.') && !ReservedName.IsMatch(id);

    /// <summary>Lower-case file-system-safe slug; never empty.</summary>
    public static string Slug(string? text)
    {
        var chars = (text ?? "").Trim().ToLowerInvariant()
            .Select(c => (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9') || c is '.' or '_' ? c : '-')
            .ToArray();
        var slug = Regex.Replace(new string(chars), "-{2,}", "-").Trim('-', '.', '_');
        if (slug.Length > 48) slug = slug[..48].TrimEnd('-', '.', '_');
        if (slug.Length == 0) slug = "instance";
        if (ReservedName.IsMatch(slug)) slug = "i-" + slug;
        return slug;
    }

    /// <summary>Deterministic id for the automatic instance of a version/loader pair.</summary>
    public static string MakeId(string loader, string version) => Slug(LoaderIds.NormalizeRequired(loader) + "-" + version);

    public string InstanceDir(string id)
    {
        if (!IsValidId(id)) throw new ArgumentException("Недопустимый идентификатор экземпляра: " + id, nameof(id));
        var dir = Path.GetFullPath(Path.Combine(InstancesDir, id));
        var prefix = Path.GetFullPath(InstancesDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Путь экземпляра выходит за пределы папки instances.");
        return dir;
    }

    public string RecordPath(string id) => Path.Combine(InstanceDir(id), "instance.json");

    public string GameDir(InstanceInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (!string.IsNullOrWhiteSpace(info.CustomGameDir))
        {
            if (!Path.IsPathRooted(info.CustomGameDir))
                throw new InvalidDataException("Папка игры экземпляра должна быть абсолютным путём.");
            return Path.GetFullPath(info.CustomGameDir);
        }
        return Path.Combine(InstanceDir(info.Id), "game");
    }

    /// <summary>
    /// MinecraftPath for CmlLib.Core 4.1.0: BasePath is the instance game folder; for shared-storage instances
    /// Library/Versions/Assets/Runtime point to the shared folder (all four are settable in 4.1.0).
    /// </summary>
    public MinecraftPath CreateMinecraftPath(InstanceInfo info)
    {
        var path = new MinecraftPath(GameDir(info));
        if (info.UsesSharedStorage)
        {
            path.Library = Path.Combine(SharedDir, "libraries");
            path.Versions = Path.Combine(SharedDir, "versions");
            path.Assets = Path.Combine(SharedDir, "assets");
            path.Runtime = Path.Combine(SharedDir, "runtime");
        }
        return path;
    }

    // ---------- persistence ----------

    public bool Exists(string id) => IsValidId(id) && File.Exists(RecordPath(id));

    public InstanceInfo? Load(string id)
    {
        if (!IsValidId(id)) return null;
        var file = RecordPath(id);
        if (!File.Exists(file)) return null;
        try
        {
            var info = JsonSerializer.Deserialize<InstanceInfo>(File.ReadAllText(file));
            if (info is null || !string.Equals(info.Id, id, StringComparison.Ordinal)) return null;
            NormalizeAndValidate(info);
            return info;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public IReadOnlyList<InstanceInfo> List()
    {
        if (!Directory.Exists(InstancesDir)) return Array.Empty<InstanceInfo>();
        var result = new List<InstanceInfo>();
        foreach (var dir in Directory.EnumerateDirectories(InstancesDir))
        {
            var id = Path.GetFileName(dir);
            if (!IsValidId(id) || IsPending(id)) continue;

            try
            {
                var info = Load(id);
                if (info is not null)
                    result.Add(info);
            }
            catch (InvalidDataException)
            {
                // One damaged instance record must not prevent the remaining builds from loading.
                // The original metadata is left untouched for a later explicit recovery action.
            }
        }

        return result.OrderBy(x => x.CreatedUtc).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Lists incomplete instances left by an interrupted clone operation.</summary>
    public IReadOnlyList<InstanceInfo> ListPending()
    {
        if (!Directory.Exists(InstancesDir)) return Array.Empty<InstanceInfo>();
        var result = new List<InstanceInfo>();
        foreach (var dir in Directory.EnumerateDirectories(InstancesDir))
        {
            var id = Path.GetFileName(dir);
            if (!IsValidId(id) || !IsPending(id)) continue;
            InstanceInfo? info = null;
            try
            {
                info = Load(id);
            }
            catch (InvalidDataException)
            {
                // Keep malformed pending records discoverable so the user can remove the partial copy.
            }

            result.Add(info ?? new InstanceInfo
            {
                Id = id,
                Name = "Незавершённая копия " + id,
                MinecraftVersion = "",
                Loader = "vanilla"
            });
        }
        return result.OrderBy(x => x.CreatedUtc).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool IsPending(string id) =>
        IsValidId(id) && File.Exists(Path.Combine(InstanceDir(id), PendingMarkerFileName));

    /// <summary>Writes a validated instance.json atomically (temp file + move).</summary>
    public void Save(InstanceInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        NormalizeAndValidate(info);

        var dir = InstanceDir(info.Id);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "instance.json");
        var temp = file + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(info, JsonOptions));
            File.Move(temp, file, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static void NormalizeAndValidate(InstanceInfo info)
    {
        if (info.SchemaVersion != 1)
            throw new InvalidDataException($"Unsupported instance schema version: {info.SchemaVersion}.");
        if (!IsValidId(info.Id))
            throw new InvalidDataException("Instance ID is not filesystem-safe.");

        var name = info.Name?.Trim() ?? "";
        var version = info.MinecraftVersion?.Trim() ?? "";
        var loaderVersion = info.LoaderVersion?.Trim() ?? "";

        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Any(char.IsControl))
            throw new InvalidDataException("Instance name must contain 1–128 printable characters.");
        if (string.IsNullOrWhiteSpace(version) || version.Length > 128 || version.Any(char.IsControl))
            throw new InvalidDataException("Minecraft version is empty, too long or contains control characters.");
        if (loaderVersion.Length > 128 || loaderVersion.Any(char.IsControl))
            throw new InvalidDataException("Loader version is too long or contains control characters.");
        if (!LoaderIds.TryNormalize(info.Loader, out var normalizedLoader))
            throw new InvalidDataException($"Unsupported Minecraft loader: '{info.Loader}'.");

        if (!string.IsNullOrWhiteSpace(info.CustomGameDir))
        {
            var customGameDir = info.CustomGameDir.Trim();
            if (!Path.IsPathRooted(customGameDir))
                throw new InvalidDataException("Custom game directory must be an absolute path.");
            info.CustomGameDir = Path.GetFullPath(customGameDir);
        }
        else
        {
            info.CustomGameDir = null;
        }

        info.Name = name;
        info.MinecraftVersion = version;
        info.LoaderVersion = loaderVersion;
        info.Loader = normalizedLoader;
    }

    public void EnsureSaved(InstanceInfo info)
    {
        if (!Exists(info.Id)) Save(info);
    }

    /// <summary>
    /// Returns a filesystem-safe ID whose instance directory does not already exist.
    /// An orphaned directory may contain user data even when instance.json is absent.
    /// </summary>
    public string UniqueId(string baseId)
    {
        var b = Slug(baseId);
        var id = b;
        for (var n = 2; Directory.Exists(InstanceDir(id)) || File.Exists(InstanceDir(id)); n++)
            id = b + "-" + n;
        return id;
    }

    public InstanceInfo Create(string name, string version, string loader, string? loaderVersion = null)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? "Экземпляр" : name.Trim();
        var info = new InstanceInfo
        {
            Id = UniqueId(cleanName),
            Name = cleanName,
            MinecraftVersion = version,
            Loader = LoaderIds.NormalizeRequired(loader),
            LoaderVersion = loaderVersion?.Trim() ?? ""
        };
        Save(info);
        return info;
    }

    /// <summary>
    /// Creates an instance hidden from normal discovery until CompletePending is called.
    /// Interrupted copies therefore cannot reappear as usable builds after restart.
    /// </summary>
    public InstanceInfo CreatePending(string name, string version, string loader, string? loaderVersion = null)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? "Экземпляр" : name.Trim();
        var info = new InstanceInfo
        {
            Id = UniqueId(cleanName),
            Name = cleanName,
            MinecraftVersion = version,
            Loader = LoaderIds.NormalizeRequired(loader),
            LoaderVersion = loaderVersion?.Trim() ?? ""
        };

        var directory = InstanceDir(info.Id);
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, PendingMarkerFileName), DateTime.UtcNow.ToString("O"));
            Save(info);
            return info;
        }
        catch (Exception createException)
        {
            try
            {
                Delete(info.Id);
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException("Pending instance creation failed and its partial directory could not be removed.",
                    createException, cleanupException);
            }

            throw;
        }
    }

    /// <summary>Marks a completed pending instance as available to normal instance discovery.</summary>
    public void CompletePending(string id)
    {
        var marker = Path.Combine(InstanceDir(id), PendingMarkerFileName);
        var info = Load(id);
        if (info is null)
            throw new InvalidDataException("The pending instance record is missing or invalid.");

        // Validate the persisted record before exposing the instance to normal discovery.
        // Idempotent: retrying after a successful marker removal is safe.
        if (File.Exists(marker))
            File.Delete(marker);
    }

    /// <summary>Removes the instance record and its isolated game folder. An adopted CustomGameDir is never touched.</summary>
    public void Delete(string id)
    {
        var dir = InstanceDir(id);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    /// <summary>
    /// Unregisters an instance without touching its game directory or user files.
    /// The instance will no longer be rediscovered by the build-profile migration.
    /// </summary>
    public bool Forget(string id)
    {
        var record = RecordPath(id);
        if (!File.Exists(record))
            return false;

        File.Delete(record);
        return true;
    }

    // ---------- selection ----------

    public static bool Matches(InstanceInfo info, string version, string loader)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (!LoaderIds.TryNormalize(info.Loader, out var instanceLoader) ||
            !LoaderIds.TryNormalize(loader, out var requestedLoader))
            return false;

        return string.Equals(info.MinecraftVersion, version, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(instanceLoader, requestedLoader, StringComparison.Ordinal);
    }

    /// <summary>
    /// Picks the instance for a version/loader pair so that mods of different loaders or versions never share a folder:
    /// the active instance if it matches, else the oldest matching instance, else a new (not yet saved) automatic one.
    /// </summary>
    public InstanceInfo Resolve(string? activeId, string version, string loader)
    {
        var all = List();
        var active = all.FirstOrDefault(x => x.Id == activeId);
        if (active is not null && Matches(active, version, loader)) return active;

        var existing = all.FirstOrDefault(x => Matches(x, version, loader));
        if (existing is not null) return existing;

        var normalized = LoaderIds.NormalizeRequired(loader);
        return new InstanceInfo
        {
            Id = UniqueId(MakeId(normalized, version)),
            Name = LoaderIds.ToDisplay(normalized) + " " + version,
            MinecraftVersion = version,
            Loader = normalized
        };
    }

    // ---------- migration ----------

    /// <summary>
    /// Adopts an existing user-selected game folder without moving or copying anything.
    /// An empty folder is valid when the user explicitly selected it.
    /// Returns null for missing folders or paths inside NovaCraft's managed instances/shared storage.
    /// Safe to call repeatedly.
    /// </summary>
    public InstanceInfo? MigrateLegacy(string? legacyDir, string version, string loader)
    {
        if (string.IsNullOrWhiteSpace(legacyDir) || !Path.IsPathRooted(legacyDir) || !Directory.Exists(legacyDir))
            return null;

        var full = Path.GetFullPath(legacyDir);
        if (IsInside(full, InstancesDir) || IsInside(full, SharedDir)) return null;
        var existing = List().FirstOrDefault(x =>
            !string.IsNullOrWhiteSpace(x.CustomGameDir) &&
            string.Equals(Path.GetFullPath(x.CustomGameDir), full, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;

        var info = new InstanceInfo
        {
            Id = UniqueId("main"),
            Name = "Основной",
            MinecraftVersion = version,
            Loader = LoaderIds.NormalizeRequired(loader),
            UsesSharedStorage = false,
            CustomGameDir = full
        };
        Save(info);
        return info;
    }

    static bool IsInside(string path, string dir)
    {
        var d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar).Length >= d.Length - 1 &&
               (Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar)
                   .StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }
}
