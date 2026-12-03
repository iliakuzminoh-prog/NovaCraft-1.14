using System.Security.Cryptography;
using System.Text.Json;

namespace NovaCraft.Services;

public sealed record SkinLibraryEntry(
    string Id,
    string Name,
    string FileName,
    bool Slim,
    string SourceUsername,
    string Sha256,
    DateTimeOffset AddedUtc);

/// <summary>
/// A small, per-user library of validated Minecraft Java skin PNGs.
/// Skin images are kept separately from active profile files.
/// </summary>
public sealed class SkinLibraryStore
{
    private const int MaximumEntries = 500;
    private const int MaximumManifestBytes = 1024 * 1024;
    private readonly string libraryDirectory;
    private readonly string manifestPath;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 12
    };

    public SkinLibraryStore(string novaCraftRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(novaCraftRoot);
        var root = Path.GetFullPath(novaCraftRoot);
        libraryDirectory = Path.Combine(root, "skins", "library");
        manifestPath = Path.Combine(root, "skins", "library.json");
    }

    public IReadOnlyList<SkinLibraryEntry> Load()
    {
        if (!File.Exists(manifestPath))
            return Array.Empty<SkinLibraryEntry>();

        RejectReparsePoint(manifestPath);
        var info = new FileInfo(manifestPath);
        if (info.Length is <= 0 or > MaximumManifestBytes)
            throw new InvalidDataException("Файл библиотеки скинов имеет недопустимый размер.");

        List<SkinLibraryEntry>? entries;
        try
        {
            entries = JsonSerializer.Deserialize<List<SkinLibraryEntry>>(
                File.ReadAllText(manifestPath), JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Библиотека скинов повреждена; исходный файл не был изменён.", ex);
        }

        entries ??= new List<SkinLibraryEntry>();
        if (entries.Count > MaximumEntries)
            throw new InvalidDataException("В библиотеке скинов больше допустимого количества записей.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            ValidateEntry(entry);
            if (!ids.Add(entry.Id) || !fileNames.Add(entry.FileName))
                throw new InvalidDataException("В библиотеке скинов обнаружены повторяющиеся записи.");
        }

        return entries
            .OrderByDescending(entry => entry.AddedUtc)
            .ToArray();
    }

    public SkinLibraryEntry Add(
        string sourcePngPath,
        string name,
        bool slim,
        string? sourceUsername = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePngPath);
        var sourcePath = Path.GetFullPath(sourcePngPath);
        RejectReparsePoint(sourcePath);
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Исходный PNG скина не найден.", sourcePath);

        var info = new FileInfo(sourcePath);
        if (info.Length is < 1 or > 2_000_000)
            throw new InvalidDataException("Исходный PNG скина должен занимать от 1 байта до 2 МБ.");

        var bytes = File.ReadAllBytes(sourcePath);
        MinecraftSkinService.ValidateSkinPng(bytes);
        return Add(bytes, name, slim, sourceUsername);
    }

    public SkinLibraryEntry Add(
        byte[] pngBytes,
        string name,
        bool slim,
        string? sourceUsername = null)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        MinecraftSkinService.ValidateSkinPng(pngBytes);
        var displayName = NormalizeName(name);
        var source = (sourceUsername ?? string.Empty).Trim();
        if (source.Length > 16 || source.Any(char.IsControl))
            throw new ArgumentException("Ник источника скина недопустим.", nameof(sourceUsername));

        var entries = Load().ToList();
        var hash = Convert.ToHexString(SHA256.HashData(pngBytes)).ToLowerInvariant();
        var existing = entries.FirstOrDefault(entry =>
            string.Equals(entry.Sha256, hash, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return existing;

        if (entries.Count >= MaximumEntries)
            throw new InvalidOperationException("Библиотека скинов заполнена (максимум 500 записей).");

        Directory.CreateDirectory(libraryDirectory);
        var id = Guid.NewGuid().ToString("N");
        var entry = new SkinLibraryEntry(
            id,
            displayName,
            id + ".png",
            slim,
            source,
            hash,
            DateTimeOffset.UtcNow);
        var path = GetEntryPath(entry);

        MinecraftSkinService.SavePngAtomically(pngBytes, path);
        entries.Insert(0, entry);
        try
        {
            SaveManifest(entries);
            return entry;
        }
        catch
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public SkinLibraryEntry Apply(string id, string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var entry = Load().FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException("Скин не найден в библиотеке.");

        var source = GetEntryPath(entry);
        RejectReparsePoint(source);
        if (!File.Exists(source))
            throw new FileNotFoundException("Файл выбранного скина отсутствует в библиотеке.", source);

        var bytes = File.ReadAllBytes(source);
        MinecraftSkinService.ValidateSkinPng(bytes);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("Файл скина в библиотеке изменился после сохранения.");

        MinecraftSkinService.SavePngAtomically(bytes, destinationPath);
        return entry;
    }

    public bool Delete(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var entries = Load().ToList();
        var entry = entries.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            return false;

        entries.Remove(entry);
        SaveManifest(entries);

        var path = GetEntryPath(entry);
        RejectReparsePoint(path);
        if (File.Exists(path))
            File.Delete(path);
        return true;
    }

    private void SaveManifest(IReadOnlyCollection<SkinLibraryEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
        RejectReparsePoint(manifestPath);
        var temporary = manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries, JsonOptions));
            File.Move(temporary, manifestPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private string GetEntryPath(SkinLibraryEntry entry)
    {
        ValidateEntry(entry);
        var path = Path.GetFullPath(Path.Combine(libraryDirectory, entry.FileName));
        var prefix = libraryDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь к файлу скина выходит за пределы библиотеки.");
        return path;
    }

    private static string NormalizeName(string value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 ||
            name.Any(char.IsControl) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Название скина должно содержать от 1 до 64 допустимых символов.", nameof(value));
        return name;
    }

    private static void ValidateEntry(SkinLibraryEntry entry)
    {
        if (entry is null ||
            !Guid.TryParseExact(entry.Id, "N", out _) ||
            !string.Equals(entry.FileName, entry.Id + ".png", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Length > 64 ||
            entry.Name.Any(char.IsControl) ||
            (entry.SourceUsername?.Length ?? 0) > 16 ||
            string.IsNullOrWhiteSpace(entry.Sha256) ||
            entry.Sha256.Length != 64 ||
            !entry.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("В библиотеке скинов найдена недопустимая запись.");
    }

    private static void RejectReparsePoint(string path)
    {
        if (Directory.Exists(path))
            throw new IOException("Ожидался файл библиотеки скинов, но найдена папка.");
        if (File.Exists(path) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Библиотека скинов не будет читать или изменять символические ссылки.");
    }
}
