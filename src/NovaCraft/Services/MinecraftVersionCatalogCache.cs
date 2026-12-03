using System.Text.Json;

namespace NovaCraft.Services;

/// <summary>
/// Stores the official version catalog locally so the launcher can still list
/// all known versions when Mojang's manifest endpoint is temporarily unreachable.
/// Writes use a temporary file followed by an atomic replacement.
/// </summary>
public sealed class MinecraftVersionCatalogCache
{
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly string filePath;

    public MinecraftVersionCatalogCache(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Cache file path is required.", nameof(filePath));

        this.filePath = Path.GetFullPath(filePath);
    }

    public void Save(MinecraftVersionCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Validate(catalog.LatestRelease, catalog.LatestSnapshot, catalog.Versions);

        var document = new CacheDocument(
            CurrentSchemaVersion,
            DateTimeOffset.UtcNow,
            catalog.LatestRelease,
            catalog.LatestSnapshot,
            catalog.Versions.ToList());

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                JsonSerializer.Serialize(stream, document, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    public bool TryLoad(
        out MinecraftVersionCatalog catalog,
        out DateTimeOffset cachedAtUtc,
        out string? error)
    {
        catalog = new MinecraftVersionCatalog(
            string.Empty,
            string.Empty,
            Array.Empty<MinecraftVersionEntry>());
        cachedAtUtc = default;
        error = null;

        try
        {
            if (!File.Exists(filePath))
            {
                error = "Файл кэша ещё не создан.";
                return false;
            }

            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var document = JsonSerializer.Deserialize<CacheDocument>(stream, JsonOptions);

            if (document is null || document.SchemaVersion != CurrentSchemaVersion)
                throw new InvalidDataException("Версия или формат кэша не поддерживается.");

            Validate(document.LatestRelease, document.LatestSnapshot, document.Versions);
            if (document.CachedAtUtc == default ||
                document.CachedAtUtc > DateTimeOffset.UtcNow.AddMinutes(5))
            {
                throw new InvalidDataException("Дата кэша некорректна.");
            }

            catalog = new MinecraftVersionCatalog(
                document.LatestRelease,
                document.LatestSnapshot,
                document.Versions);
            cachedAtUtc = document.CachedAtUtc;
            return true;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidDataException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void Validate(
        string latestRelease,
        string latestSnapshot,
        IReadOnlyList<MinecraftVersionEntry>? versions)
    {
        if (versions is null || versions.Count is < 1 or > 50_000)
            throw new InvalidDataException("Количество записей в кэше недопустимо.");

        if (latestRelease is null || latestSnapshot is null)
            throw new InvalidDataException("В кэше отсутствуют последние версии.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in versions)
        {
            if (entry is null ||
                string.IsNullOrWhiteSpace(entry.Id) ||
                entry.Id.Length > 128 ||
                string.IsNullOrWhiteSpace(entry.Type) ||
                entry.Type.Length > 32 ||
                !ids.Add(entry.Id))
            {
                throw new InvalidDataException("В кэше обнаружена некорректная или повторяющаяся версия.");
            }

            if (entry.MetadataUrl is not null &&
                (!Uri.TryCreate(entry.MetadataUrl, UriKind.Absolute, out var uri) ||
                 uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidDataException("В кэше обнаружен небезопасный адрес метаданных.");
            }

            if (entry.Sha1 is not null &&
                (entry.Sha1.Length != 40 || !entry.Sha1.All(Uri.IsHexDigit)))
            {
                throw new InvalidDataException("В кэше обнаружен некорректный SHA-1.");
            }
        }
    }

    private sealed class CacheDocument
    {
        public int SchemaVersion { get; set; }
        public DateTimeOffset CachedAtUtc { get; set; }
        public string LatestRelease { get; set; } = string.Empty;
        public string LatestSnapshot { get; set; } = string.Empty;
        public List<MinecraftVersionEntry> Versions { get; set; } = new();

        public CacheDocument() { }

        public CacheDocument(
            int schemaVersion,
            DateTimeOffset cachedAtUtc,
            string latestRelease,
            string latestSnapshot,
            List<MinecraftVersionEntry> versions)
        {
            SchemaVersion = schemaVersion;
            CachedAtUtc = cachedAtUtc;
            LatestRelease = latestRelease;
            LatestSnapshot = latestSnapshot;
            Versions = versions;
        }
    }
}
