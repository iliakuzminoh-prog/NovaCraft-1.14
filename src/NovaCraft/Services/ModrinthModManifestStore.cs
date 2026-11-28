using System.Text.Json;

namespace NovaCraft.Services;

public sealed record ModrinthInstalledMod(
    string ProjectId,
    string VersionId,
    string FileName,
    string Sha512,
    bool InstalledAsDependency,
    string VersionNumber);

public sealed class ModrinthInstalledModManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string MinecraftVersion { get; set; } = "";
    public string Loader { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<ModrinthInstalledMod> Mods { get; set; } = new();
}

/// <summary>
/// Persists the Modrinth identity of JAR files managed by NovaCraft.
/// The file is local to one isolated instance and is never used as a malware verdict.
/// </summary>
public static class ModrinthModManifestStore
{
    public const string FileName = "novacraft-mods.json";
    private const int CurrentSchemaVersion = 1;
    private const int MaximumManifestBytes = 2 * 1024 * 1024;
    private const int MaximumMods = 4096;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 16
    };

    public static string GetManifestPath(string modsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        return Path.Combine(Path.GetFullPath(modsDirectory), FileName);
    }

    public static ModrinthInstalledModManifest Load(
        string modsDirectory,
        string minecraftVersion,
        string loader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);

        var root = Path.GetFullPath(modsDirectory);
        if (!Directory.Exists(root))
            return CreateEmpty(minecraftVersion, loader);

        RejectReparsePoint(root, "Папка mods не может быть ссылкой при чтении манифеста.");
        var path = Path.Combine(root, FileName);
        if (!File.Exists(path))
            return CreateEmpty(minecraftVersion, loader);

        RejectReparsePoint(path, "Файл манифеста не может быть ссылкой.");
        var info = new FileInfo(path);
        if (info.Length <= 0 || info.Length > MaximumManifestBytes)
            throw new InvalidDataException("Размер novacraft-mods.json недопустим.");

        var manifest = JsonSerializer.Deserialize<ModrinthInstalledModManifest>(
            File.ReadAllText(path),
            JsonOptions)
            ?? throw new InvalidDataException("Не удалось прочитать novacraft-mods.json.");

        Validate(manifest);
        if (!string.Equals(
                manifest.MinecraftVersion,
                minecraftVersion.Trim(),
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                NormalizeLoader(manifest.Loader),
                NormalizeLoader(loader),
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Манифест модов относится к другой версии Minecraft или загрузчику. " +
                "NovaCraft остановил установку, чтобы не смешать содержимое экземпляров.");
        }

        manifest.Loader = NormalizeLoader(manifest.Loader);
        return manifest;
    }

    public static void SaveAtomic(
        string modsDirectory,
        ModrinthInstalledModManifest manifest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentNullException.ThrowIfNull(manifest);

        var root = Path.GetFullPath(modsDirectory);
        Directory.CreateDirectory(root);
        RejectReparsePoint(root, "Папка mods не может быть ссылкой при сохранении манифеста.");

        Validate(manifest);
        var path = Path.Combine(root, FileName);
        if (File.Exists(path))
            RejectReparsePoint(path, "Файл манифеста не может быть ссылкой.");

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(manifest, JsonOptions);
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            if (bytes.Length > MaximumManifestBytes)
                throw new InvalidDataException("Манифест модов превышает лимит 2 МБ.");

            using (var stream = new FileStream(
                       temporary,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       16 * 1024,
                       FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static IReadOnlyDictionary<string, string> GetInstalledVersions(
        ModrinthInstalledModManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Validate(manifest);

        return manifest.Mods.ToDictionary(
            item => item.ProjectId,
            item => item.VersionId,
            StringComparer.OrdinalIgnoreCase);
    }

    public static void Upsert(
        ModrinthInstalledModManifest manifest,
        IEnumerable<ModrinthInstallableFile> files)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(files);
        Validate(manifest);

        var byProject = manifest.Mods.ToDictionary(
            item => item.ProjectId,
            StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            ArgumentNullException.ThrowIfNull(file);
            ValidateRecord(new ModrinthInstalledMod(
                file.ProjectId,
                file.VersionId,
                file.FileName,
                file.Sha512,
                file.InstalledAsDependency,
                file.VersionNumber));

            if (byProject.TryGetValue(file.ProjectId, out var existing))
            {
                if (!string.Equals(existing.VersionId, file.VersionId, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        "Манифест уже содержит другую версию проекта " + file.ProjectId + ".");
                continue;
            }

            var sameFile = manifest.Mods.FirstOrDefault(item =>
                string.Equals(item.FileName, file.FileName, StringComparison.OrdinalIgnoreCase));
            if (sameFile is not null &&
                !string.Equals(sameFile.Sha512, file.Sha512, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "Два разных проекта пытаются занять один файл: " + file.FileName);
            }

            manifest.Mods.Add(new ModrinthInstalledMod(
                file.ProjectId,
                file.VersionId,
                file.FileName,
                file.Sha512.ToLowerInvariant(),
                file.InstalledAsDependency,
                file.VersionNumber));
            byProject.Add(file.ProjectId, manifest.Mods[^1]);
        }

        manifest.UpdatedUtc = DateTimeOffset.UtcNow;
        Validate(manifest);
    }

    private static ModrinthInstalledModManifest CreateEmpty(string minecraftVersion, string loader) =>
        new()
        {
            MinecraftVersion = minecraftVersion.Trim(),
            Loader = NormalizeLoader(loader),
            Mods = new List<ModrinthInstalledMod>()
        };

    private static void Validate(ModrinthInstalledModManifest manifest)
    {
        if (manifest.SchemaVersion != CurrentSchemaVersion)
            throw new NotSupportedException(
                "Версия схемы novacraft-mods.json не поддерживается: " + manifest.SchemaVersion);
        if (string.IsNullOrWhiteSpace(manifest.MinecraftVersion) ||
            manifest.MinecraftVersion.Length > 128)
            throw new InvalidDataException("В манифесте не указана корректная версия Minecraft.");

        manifest.Loader = NormalizeLoader(manifest.Loader);
        if (manifest.Loader is not ("vanilla" or "fabric" or "forge" or "quilt" or "neoforge"))
            throw new InvalidDataException("В манифесте указан неизвестный загрузчик.");

        if (manifest.Mods is null || manifest.Mods.Count > MaximumMods)
            throw new InvalidDataException("Количество записей в манифесте модов недопустимо.");

        var projectIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in manifest.Mods)
        {
            ValidateRecord(mod);
            if (!projectIds.Add(mod.ProjectId))
                throw new InvalidDataException("В манифесте повторяется project_id: " + mod.ProjectId);
            if (!fileNames.Add(mod.FileName))
                throw new InvalidDataException("В манифесте повторяется имя файла: " + mod.FileName);
        }
    }

    private static void ValidateRecord(ModrinthInstalledMod? mod)
    {
        if (mod is null ||
            string.IsNullOrWhiteSpace(mod.ProjectId) || mod.ProjectId.Length > 128 ||
            string.IsNullOrWhiteSpace(mod.VersionId) || mod.VersionId.Length > 128 ||
            string.IsNullOrWhiteSpace(mod.VersionNumber) || mod.VersionNumber.Length > 128)
            throw new InvalidDataException("Запись в novacraft-mods.json содержит пустые или слишком длинные поля.");

        var name = mod.FileName;
        if (string.IsNullOrWhiteSpace(name) ||
            name.Length > 240 ||
            !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) ||
            name.Contains('/') ||
            name.Contains('\\') ||
            name.EndsWith(' ') ||
            name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(Path.GetExtension(name), ".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("В манифесте указано небезопасное имя JAR-файла.");

        var stem = Path.GetFileNameWithoutExtension(name);
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                    "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }
            .Contains(stem, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("В манифесте указано зарезервированное Windows-имя файла.");

        if (string.IsNullOrWhiteSpace(mod.Sha512) ||
            mod.Sha512.Length != 128 || !mod.Sha512.All(Uri.IsHexDigit))
            throw new InvalidDataException("В манифесте указан некорректный SHA-512.");
    }

    private static string NormalizeLoader(string? loader) =>
        loader?.Trim().ToLowerInvariant() ?? "";

    private static void RejectReparsePoint(string path, string error)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException(error);
    }
}
