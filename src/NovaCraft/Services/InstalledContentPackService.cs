using System.IO.Compression;
using System.Security;

namespace NovaCraft.Services;

public enum InstalledContentPackKind
{
    ResourcePack,
    ShaderPack
}

public enum InstalledContentPackStorage
{
    Enabled,
    Disabled
}

public enum InstalledContentPackValidation
{
    Valid,
    UnknownStructure,
    InvalidArchive,
    Unsafe
}

public sealed record InstalledContentPack(
    string Name,
    string FullPath,
    bool IsDirectory,
    InstalledContentPackKind Kind,
    InstalledContentPackStorage Storage,
    InstalledContentPackValidation Validation,
    long SizeBytes,
    int FileCount,
    DateTimeOffset LastWriteTimeUtc,
    string ValidationMessage);

/// <summary>
/// Manages resource packs and shader packs in one Minecraft instance.
/// Disable/restore is reversible: entries move to a dedicated child folder
/// and are never permanently deleted or overwritten.
/// </summary>
public static class InstalledContentPackService
{
    public const string DisabledFolderName = ".novacraft-disabled";

    private const int MaximumFilesPerPack = 100_000;
    private const int MaximumZipEntries = 50_000;
    private const long MaximumPackBytes = 30L * 1024 * 1024 * 1024;
    private const long MaximumZipUncompressedBytes = 20L * 1024 * 1024 * 1024;
    private const int BufferSize = 64 * 1024;

    private static readonly SemaphoreSlim OperationGate = new(1, 1);

    private sealed record PackScan(
        long SizeBytes,
        int FileCount,
        DateTime LastWriteTimeUtc,
        bool HasExpectedMarker,
        string Message);

    public static async Task<IReadOnlyList<InstalledContentPack>> ListAsync(
        string packDirectory,
        InstalledContentPackKind kind,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packDirectory);
        var root = Path.GetFullPath(packDirectory);

        if (!Directory.Exists(root))
            return Array.Empty<InstalledContentPack>();

        await OperationGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(
                () => ListCore(root, kind, cancellationToken),
                cancellationToken);
        }
        finally
        {
            OperationGate.Release();
        }
    }

    public static async Task<InstalledContentPack> DisableAsync(
        string packDirectory,
        string entryName,
        InstalledContentPackKind kind,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packDirectory);
        ValidateEntryName(entryName);

        await OperationGate.WaitAsync(cancellationToken);
        try
        {
            var root = Path.GetFullPath(packDirectory);
            EnsureNormalDirectory(root);

            var source = SafeCombine(root, entryName);
            if (!EntryExists(source))
                throw new FileNotFoundException("Пакет больше не существует.", source);

            EnsureSafeEntryForMove(source, cancellationToken);

            var disabledRoot = Path.Combine(root, DisabledFolderName);
            if (!Directory.Exists(disabledRoot))
                Directory.CreateDirectory(disabledRoot);
            EnsureNormalDirectory(disabledRoot);

            var destination = SafeCombine(disabledRoot, entryName);
            if (EntryExists(destination))
            {
                throw new IOException(
                    "В папке отключённых пакетов уже есть элемент с таким именем. " +
                    "Ничего не перезаписано: " + destination);
            }

            MoveNoOverwrite(source, destination);
            return InspectEntry(
                destination,
                kind,
                InstalledContentPackStorage.Disabled,
                cancellationToken);
        }
        finally
        {
            OperationGate.Release();
        }
    }

    public static async Task<InstalledContentPack> RestoreAsync(
        string packDirectory,
        string entryName,
        InstalledContentPackKind kind,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packDirectory);
        ValidateEntryName(entryName);

        await OperationGate.WaitAsync(cancellationToken);
        try
        {
            var root = Path.GetFullPath(packDirectory);
            EnsureNormalDirectory(root);

            var disabledRoot = Path.Combine(root, DisabledFolderName);
            EnsureNormalDirectory(disabledRoot);

            var source = SafeCombine(disabledRoot, entryName);
            if (!EntryExists(source))
                throw new FileNotFoundException("Отключённый пакет не найден.", source);

            EnsureSafeEntryForMove(source, cancellationToken);

            var destination = SafeCombine(root, entryName);
            if (EntryExists(destination))
            {
                throw new IOException(
                    "В активной папке уже есть элемент с таким именем. " +
                    "Выбери другое имя вручную; исходный и отключённый пакеты сохранены.");
            }

            MoveNoOverwrite(source, destination);
            RemoveDisabledFolderIfEmpty(disabledRoot);

            return InspectEntry(
                destination,
                kind,
                InstalledContentPackStorage.Enabled,
                cancellationToken);
        }
        finally
        {
            OperationGate.Release();
        }
    }

    public static string GetDirectoryName(InstalledContentPackKind kind) =>
        kind switch
        {
            InstalledContentPackKind.ResourcePack => "resourcepacks",
            InstalledContentPackKind.ShaderPack => "shaderpacks",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

    private static IReadOnlyList<InstalledContentPack> ListCore(
        string root,
        InstalledContentPackKind kind,
        CancellationToken cancellationToken)
    {
        EnsureNormalDirectory(root);

        var results = new List<InstalledContentPack>();
        AddEntries(root, kind, InstalledContentPackStorage.Enabled, results, cancellationToken);

        var disabledRoot = Path.Combine(root, DisabledFolderName);
        if (Directory.Exists(disabledRoot))
        {
            EnsureNormalDirectory(disabledRoot);
            AddEntries(
                disabledRoot,
                kind,
                InstalledContentPackStorage.Disabled,
                results,
                cancellationToken);
        }

        return results
            .OrderBy(item => item.Storage)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static void AddEntries(
        string folder,
        InstalledContentPackKind kind,
        InstalledContentPackStorage storage,
        ICollection<InstalledContentPack> destination,
        CancellationToken cancellationToken)
    {
        IEnumerable<string> paths;
        try
        {
            paths = Directory.EnumerateFileSystemEntries(folder).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = Path.GetFileName(path);
            if (string.Equals(name, DisabledFolderName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!IsPackCandidate(path, storage))
                continue;

            try
            {
                destination.Add(InspectEntry(path, kind, storage, cancellationToken));
            }
            catch (Exception ex) when (
                ex is IOException
                    or UnauthorizedAccessException
                    or SecurityException
                    or InvalidDataException)
            {
                var isDirectory = Directory.Exists(path);
                var timestamp = isDirectory
                    ? Directory.GetLastWriteTimeUtc(path)
                    : File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

                destination.Add(new InstalledContentPack(
                    name,
                    path,
                    isDirectory,
                    kind,
                    storage,
                    InstalledContentPackValidation.Unsafe,
                    0,
                    0,
                    new DateTimeOffset(timestamp, TimeSpan.Zero),
                    "Проверка остановлена: " + ex.Message));
            }
        }
    }

    private static bool IsPackCandidate(
        string path,
        InstalledContentPackStorage storage)
    {
        if (storage == InstalledContentPackStorage.Disabled)
            return Directory.Exists(path) ||
                (File.Exists(path) && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase));

        if (Directory.Exists(path))
            return true;

        return File.Exists(path) &&
            Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static InstalledContentPack InspectEntry(
        string path,
        InstalledContentPackKind kind,
        InstalledContentPackStorage storage,
        CancellationToken cancellationToken)
    {
        ValidateEntryName(Path.GetFileName(path));

        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            return new InstalledContentPack(
                Path.GetFileName(path),
                path,
                (attributes & FileAttributes.Directory) != 0,
                kind,
                storage,
                InstalledContentPackValidation.Unsafe,
                0,
                0,
                new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero),
                "Символическая ссылка или junction не управляется лаунчером.");
        }

        if ((attributes & FileAttributes.Directory) != 0)
        {
            var scan = ScanDirectory(path, kind, cancellationToken);
            var validation = scan.HasExpectedMarker
                ? InstalledContentPackValidation.Valid
                : InstalledContentPackValidation.UnknownStructure;

            return new InstalledContentPack(
                Path.GetFileName(path),
                path,
                true,
                kind,
                storage,
                validation,
                scan.SizeBytes,
                scan.FileCount,
                new DateTimeOffset(scan.LastWriteTimeUtc, TimeSpan.Zero),
                scan.Message);
        }

        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return new InstalledContentPack(
                Path.GetFileName(path),
                path,
                false,
                kind,
                storage,
                InstalledContentPackValidation.UnknownStructure,
                new FileInfo(path).Length,
                1,
                new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero),
                "Файл не является ZIP-пакетом.");
        }

        var archiveScan = InspectZip(path, kind, cancellationToken);
        var archiveValidation = archiveScan.HasExpectedMarker
            ? InstalledContentPackValidation.Valid
            : InstalledContentPackValidation.UnknownStructure;

        return new InstalledContentPack(
            Path.GetFileName(path),
            path,
            false,
            kind,
            storage,
            archiveValidation,
            new FileInfo(path).Length,
            archiveScan.FileCount,
            new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero),
            archiveScan.Message);
    }

    private static PackScan ScanDirectory(
        string root,
        InstalledContentPackKind kind,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);

        long totalBytes = 0;
        var files = 0;
        var entriesSeen = 0;
        var latestWrite = Directory.GetLastWriteTimeUtc(root);
        var hasMarker = kind == InstalledContentPackKind.ResourcePack
            ? File.Exists(Path.Combine(root, "pack.mcmeta"))
            : Directory.Exists(Path.Combine(root, "shaders"));

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            var entries = Directory.EnumerateFileSystemEntries(current).ToArray();

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entriesSeen > MaximumFilesPerPack)
                    throw new InvalidDataException("Пакет содержит слишком много файлов для сканирования.");

                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new SecurityException("В пакете обнаружена символическая ссылка: " + entry);

                var timestamp = File.GetLastWriteTimeUtc(entry);
                if (timestamp > latestWrite)
                    latestWrite = timestamp;

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (kind == InstalledContentPackKind.ShaderPack &&
                        string.Equals(Path.GetFileName(entry), "shaders", StringComparison.OrdinalIgnoreCase))
                    {
                        hasMarker = true;
                    }

                    pending.Push(entry);
                    continue;
                }

                if (kind == InstalledContentPackKind.ResourcePack &&
                    string.Equals(Path.GetFileName(entry), "pack.mcmeta", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Path.GetDirectoryName(entry), root, StringComparison.OrdinalIgnoreCase))
                {
                    hasMarker = true;
                }

                var info = new FileInfo(entry);
                totalBytes = checked(totalBytes + info.Length);
                files++;

                if (totalBytes > MaximumPackBytes)
                    throw new InvalidDataException("Пакет превышает лимит 30 ГБ.");
            }
        }

        return new PackScan(
            totalBytes,
            files,
            latestWrite,
            hasMarker,
            hasMarker
                ? "Каталог пакета просканирован, ссылок не обнаружено."
                : kind == InstalledContentPackKind.ResourcePack
                    ? "Не найден корневой pack.mcmeta. Структура ресурс-пака не подтверждена."
                    : "Не найдена папка shaders. Структура шейдер-пака не подтверждена.");
    }

    private static PackScan InspectZip(
        string path,
        InstalledContentPackKind kind,
        CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.SequentialScan);

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count is < 1 or > MaximumZipEntries)
            throw new InvalidDataException("В ZIP недопустимое количество записей.");

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasMarker = false;
        long totalUncompressed = 0;
        var fileCount = 0;

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = entry.FullName;
            var isDirectory = name.EndsWith("/", StringComparison.Ordinal);
            var normalized = isDirectory ? name.TrimEnd('/') : name;

            if (normalized.Length == 0)
                continue;

            ValidateArchivePath(normalized);
            RejectZipLink(entry);

            if (!paths.Add(normalized))
                throw new InvalidDataException("В ZIP повторяется путь: " + normalized);

            if (!isDirectory)
            {
                fileCount++;
                totalUncompressed = checked(totalUncompressed + entry.Length);
                if (entry.Length < 0 || totalUncompressed > MaximumZipUncompressedBytes)
                    throw new InvalidDataException("Распакованный размер ZIP превышает лимит 20 ГБ.");
            }

            if (kind == InstalledContentPackKind.ResourcePack &&
                string.Equals(normalized, "pack.mcmeta", StringComparison.OrdinalIgnoreCase))
            {
                hasMarker = true;
            }
            else if (kind == InstalledContentPackKind.ShaderPack &&
                (normalized.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(normalized, "shaders", StringComparison.OrdinalIgnoreCase)))
            {
                hasMarker = true;
            }
        }

        var fileInfo = new FileInfo(path);
        return new PackScan(
            fileInfo.Length,
            fileCount,
            fileInfo.LastWriteTimeUtc,
            hasMarker,
            hasMarker
                ? "ZIP читается; обязательная структура найдена."
                : kind == InstalledContentPackKind.ResourcePack
                    ? "ZIP читается, но pack.mcmeta в корне не найден."
                    : "ZIP читается, но папка shaders не найдена в корне архива.");
    }

    private static void EnsureSafeEntryForMove(
        string path,
        CancellationToken cancellationToken)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new SecurityException("Ссылки и junction не перемещаются менеджером пакетов.");

        if ((attributes & FileAttributes.Directory) != 0)
        {
            _ = ScanDirectory(path, InstalledContentPackKind.ResourcePack, cancellationToken);
            return;
        }

        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Менеджер перемещает только ZIP-пакеты и папки пакетов.");

        _ = InspectZip(path, InstalledContentPackKind.ResourcePack, cancellationToken);
    }

    private static void MoveNoOverwrite(string source, string destination)
    {
        if (EntryExists(destination))
            throw new IOException("Целевой путь уже занят: " + destination);

        if (Directory.Exists(source))
            Directory.Move(source, destination);
        else
            File.Move(source, destination, overwrite: false);
    }

    private static void RemoveDisabledFolderIfEmpty(string path)
    {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path, recursive: false);
    }

    private static void ValidateEntryName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 180
            || value is "." or ".."
            || value.Contains(Path.DirectorySeparatorChar)
            || value.Contains(Path.AltDirectorySeparatorChar)
            || value.Contains(':')
            || value.Any(char.IsControl)
            || value.EndsWith(' ')
            || value.EndsWith('.')
            || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidDataException("Имя пакета содержит недопустимые символы или путь.");
        }

        var stem = Path.GetFileNameWithoutExtension(value).TrimEnd(' ', '.');
        if (IsReservedWindowsName(stem))
            throw new InvalidDataException("Имя пакета зарезервировано Windows.");
    }

    private static void ValidateArchivePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 2048
            || value.StartsWith("/", StringComparison.Ordinal)
            || value.Contains('\\')
            || value.Contains(':')
            || value.Any(char.IsControl))
            throw new InvalidDataException("ZIP содержит недопустимый путь: " + value);

        var parts = value.Split('/');
        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part)
                || part is "." or ".."
                || part.EndsWith(' ')
                || part.EndsWith('.')
                || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || IsReservedWindowsName(Path.GetFileNameWithoutExtension(part)))
            {
                throw new InvalidDataException("ZIP содержит небезопасный сегмент пути: " + value);
            }
        }
    }

    private static void RejectZipLink(ZipArchiveEntry entry)
    {
        var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixType == 0xA000 ||
            (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
        {
            throw new SecurityException("ZIP содержит ссылку или reparse-point: " + entry.FullName);
        }
    }

    private static void EnsureNormalDirectory(string path)
    {
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException("Папка пакетов не найдена: " + path);

        var current = Path.GetPathRoot(Path.GetFullPath(path))
            ?? throw new IOException("Не удалось определить корень пути пакетов.");

        var remainder = Path.GetFullPath(path)[current.Length..];
        foreach (var segment in remainder.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current) && !File.Exists(current))
                continue;

            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new SecurityException("Путь содержит символическую ссылку или junction: " + current);
        }
    }

    private static string SafeCombine(string root, string entryName)
    {
        ValidateEntryName(entryName);
        var prefix = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var result = Path.GetFullPath(Path.Combine(prefix, entryName));

        if (!result.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь пакета выходит за пределы каталога.");

        return result;
    }

    private static bool EntryExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool IsReservedWindowsName(string stem)
    {
        var value = stem.TrimEnd(' ', '.');
        if (value.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || value.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || value.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || value.Equals("NUL", StringComparison.OrdinalIgnoreCase))
            return true;

        return value.Length == 4
            && (value.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && value[3] is >= '1' and <= '9';
    }
}
