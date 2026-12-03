using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace NovaCraft.Services;

public sealed record MinecraftWorldInfo(
    string FolderName,
    string DirectoryPath,
    long SizeBytes,
    int FilesScanned,
    DateTimeOffset LastWriteTimeUtc,
    bool ScanComplete);

public sealed record WorldBackupFile(string Path, long Size, string Sha256);

public sealed record WorldBackupManifest(
    int SchemaVersion,
    string WorldFolderName,
    string MinecraftVersion,
    DateTimeOffset CreatedUtc,
    IReadOnlyList<WorldBackupFile> Files);

public sealed record WorldBackupInspection(
    string WorldFolderName,
    string MinecraftVersion,
    DateTimeOffset CreatedUtc,
    int FileCount,
    long UncompressedBytes);

public sealed record WorldBackupResult(
    string BackupPath,
    string WorldFolderName,
    int FileCount,
    long UncompressedBytes,
    long ArchiveBytes);

public sealed record WorldRestoreResult(
    string WorldFolderName,
    string WorldDirectory,
    int FileCount,
    long RestoredBytes);

/// <summary>
/// Lists, backs up and restores individual Minecraft worlds.
/// Restores always create a new world directory and never overwrite an existing world.
/// ZIP contents are checked against a SHA-256 manifest before a directory is committed.
/// </summary>
public static class WorldBackupService
{
    private const int SchemaVersion = 1;
    private const int MaximumFiles = 100_000;
    private const int MaximumManifestBytes = 4 * 1024 * 1024;
    private const long MaximumUncompressedBytes = 30L * 1024 * 1024 * 1024;
    private const long MaximumArchiveBytes = 50L * 1024 * 1024 * 1024;
    private const int BufferSize = 128 * 1024;
    private const int MaximumDirectoryEntries = 250_000;
    private const string ManifestEntryName = "novacraft-world-backup.json";
    private const string SessionLockFileName = "session.lock";

    private static readonly SemaphoreSlim OperationGate = new(1, 1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 24
    };

    private sealed record SourceFile(
        string FullPath,
        string ArchivePath,
        long Length,
        DateTime LastWriteTimeUtc);

    public static void ValidateWorldFolderName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Название мира не может быть пустым.", nameof(value));

        var name = value.Trim();
        if (name.Length > 96
            || name is "." or ".."
            || name.Any(char.IsControl)
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.Contains(Path.DirectorySeparatorChar)
            || name.Contains(Path.AltDirectorySeparatorChar)
            || name.EndsWith(' ')
            || name.EndsWith('.'))
        {
            throw new ArgumentException(
                "Название мира должно содержать от 1 до 96 допустимых символов Windows.",
                nameof(value));
        }

        var stem = Path.GetFileNameWithoutExtension(name).TrimEnd(' ', '.');
        if (IsReservedWindowsName(stem))
            throw new ArgumentException("Это имя зарезервировано Windows.", nameof(value));
    }

    public static async Task<IReadOnlyList<MinecraftWorldInfo>> ListWorldsAsync(
        string savesDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(savesDirectory);

        var root = Path.GetFullPath(savesDirectory);
        RejectReparsePointsInPath(root);
        if (!Directory.Exists(root))
            return Array.Empty<MinecraftWorldInfo>();

        await OperationGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(
                () => ListWorlds(root, cancellationToken),
                cancellationToken);
        }
        finally
        {
            OperationGate.Release();
        }
    }

    public static async Task<WorldBackupResult> CreateBackupAsync(
        string savesDirectory,
        string worldFolderName,
        string minecraftVersion,
        string backupPath,
        IProgress<(int Completed, int Total, string CurrentFile)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(savesDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        ValidateWorldFolderName(worldFolderName);

        await OperationGate.WaitAsync(cancellationToken);
        try
        {
            return await CreateBackupCoreAsync(
                Path.GetFullPath(savesDirectory),
                worldFolderName.Trim(),
                minecraftVersion.Trim(),
                Path.GetFullPath(backupPath),
                progress,
                cancellationToken);
        }
        finally
        {
            OperationGate.Release();
        }
    }

    public static async Task<WorldBackupInspection> InspectAsync(
        string backupPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        var archivePath = Path.GetFullPath(backupPath);
        RejectReparsePointsInPath(archivePath);

        var info = new FileInfo(archivePath);
        if (!info.Exists || info.Length is <= 0 or > MaximumArchiveBytes)
            throw new InvalidDataException("Архив мира отсутствует или имеет недопустимый размер.");

        await using var stream = new FileStream(
            archivePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count is < 2 or > MaximumFiles + 1)
            throw new InvalidDataException("В архиве мира недопустимое количество записей.");

        var manifestEntry = archive.GetEntry(ManifestEntryName)
            ?? throw new InvalidDataException("В архиве отсутствует манифест мира NovaCraft.");

        if (manifestEntry.Length is <= 0 or > MaximumManifestBytes)
            throw new InvalidDataException("Манифест резервной копии мира слишком большой.");

        WorldBackupManifest manifest;
        await using (var manifestStream = manifestEntry.Open())
        {
            manifest = await JsonSerializer.DeserializeAsync<WorldBackupManifest>(
                manifestStream,
                JsonOptions,
                cancellationToken)
                ?? throw new InvalidDataException("Манифест резервной копии мира пуст.");
        }

        ValidateManifest(manifest);

        var entries = BuildEntryMap(archive);
        if (entries.Count != manifest.Files.Count)
            throw new InvalidDataException("Список файлов ZIP не совпадает с манифестом мира.");

        foreach (var file in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!entries.TryGetValue(file.Path, out var entry))
                throw new InvalidDataException("В архиве отсутствует файл " + file.Path + ".");

            RejectLinkEntry(entry);
            if (entry.Length != file.Size)
                throw new InvalidDataException("Размер файла не совпадает с манифестом: " + file.Path);
        }

        return new WorldBackupInspection(
            manifest.WorldFolderName,
            manifest.MinecraftVersion,
            manifest.CreatedUtc,
            manifest.Files.Count,
            manifest.Files.Sum(item => item.Size));
    }

    public static async Task<WorldRestoreResult> RestoreAsNewWorldAsync(
        string backupPath,
        string savesDirectory,
        string newWorldFolderName,
        IProgress<(int Completed, int Total, string CurrentFile)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(savesDirectory);
        ValidateWorldFolderName(newWorldFolderName);

        await OperationGate.WaitAsync(cancellationToken);
        string? stageDirectory = null;

        try
        {
            var root = Path.GetFullPath(savesDirectory);
            var archivePath = Path.GetFullPath(backupPath);
            RejectReparsePointsInPath(archivePath);

            Directory.CreateDirectory(root);
            EnsureNormalDirectory(root);

            var inspection = await InspectAsync(archivePath, cancellationToken);
            var targetName = newWorldFolderName.Trim();
            var targetPath = SafeCombine(root, targetName);

            if (EntryExists(targetPath))
                throw new IOException(
                    "Мир с таким именем уже существует. Выбери другое имя; существующий мир не изменён.");

            CheckFreeSpace(root, inspection.UncompressedBytes);

            stageDirectory = Path.Combine(
                root,
                ".novacraft-world-restore-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stageDirectory);
            EnsureNormalDirectory(stageDirectory);

            var manifest = await ExtractAndVerifyAsync(
                archivePath,
                stageDirectory,
                progress,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            var levelDat = Path.Combine(stageDirectory, "level.dat");
            if (!File.Exists(levelDat))
                throw new InvalidDataException("Архив не содержит обязательный файл level.dat.");

            RejectReparsePointsInPath(levelDat);

            // Directory.Move is a same-volume commit. It fails instead of replacing an
            // existing world if another process creates the destination in the meantime.
            if (EntryExists(targetPath))
                throw new IOException("Целевая папка мира появилась во время восстановления. Ничего не перезаписано.");

            Directory.Move(stageDirectory, targetPath);
            stageDirectory = null;

            return new WorldRestoreResult(
                targetName,
                targetPath,
                manifest.Files.Count,
                manifest.Files.Sum(item => item.Size));
        }
        finally
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(stageDirectory) && Directory.Exists(stageDirectory))
                    Directory.Delete(stageDirectory, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            OperationGate.Release();
        }
    }

    private static IReadOnlyList<MinecraftWorldInfo> ListWorlds(
        string root,
        CancellationToken cancellationToken)
    {
        var result = new List<MinecraftWorldInfo>();
        var entries = Directory.EnumerateFileSystemEntries(root).ToArray();

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            // Do not follow junctions/symlinks from the saves directory.
            if ((attributes & FileAttributes.ReparsePoint) != 0
                || (attributes & FileAttributes.Directory) == 0)
                continue;

            var folderName = Path.GetFileName(entry);
            try
            {
                ValidateWorldFolderName(folderName);
                var levelDat = Path.Combine(entry, "level.dat");
                if (!File.Exists(levelDat))
                    continue;

                var levelAttributes = File.GetAttributes(levelDat);
                if ((levelAttributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    continue;

                var scan = ScanWorldDirectory(entry, cancellationToken);
                result.Add(new MinecraftWorldInfo(
                    folderName,
                    entry,
                    scan.TotalBytes,
                    scan.FilesScanned,
                    new DateTimeOffset(Directory.GetLastWriteTimeUtc(entry), TimeSpan.Zero),
                    scan.Complete));
            }
            catch (Exception ex) when (
                ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // A damaged world folder does not prevent other worlds from appearing.
            }
        }

        return result
            .OrderBy(item => item.FolderName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static (long TotalBytes, int FilesScanned, bool Complete) ScanWorldDirectory(
        string worldDirectory,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(worldDirectory);
        long totalBytes = 0;
        var filesScanned = 0;
        var entriesSeen = 0;
        var complete = true;

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            IEnumerable<string> entries;

            try
            {
                entries = Directory.EnumerateFileSystemEntries(current).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                complete = false;
                continue;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                entriesSeen++;
                if (entriesSeen > MaximumDirectoryEntries)
                    return (totalBytes, filesScanned, false);

                try
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        complete = false;
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                        continue;
                    }

                    if (string.Equals(
                        Path.GetFileName(entry),
                        SessionLockFileName,
                        StringComparison.OrdinalIgnoreCase)
                        && string.Equals(
                            Path.GetFullPath(Path.GetDirectoryName(entry)!),
                            Path.GetFullPath(worldDirectory),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var file = new FileInfo(entry);
                    if (!file.Exists)
                    {
                        complete = false;
                        continue;
                    }

                    totalBytes = checked(totalBytes + file.Length);
                    filesScanned++;
                }
                catch (Exception ex) when (
                    ex is IOException or UnauthorizedAccessException or OverflowException)
                {
                    complete = false;
                }
            }
        }

        return (totalBytes, filesScanned, complete);
    }

    private static async Task<WorldBackupResult> CreateBackupCoreAsync(
        string savesRoot,
        string worldFolderName,
        string minecraftVersion,
        string destination,
        IProgress<(int Completed, int Total, string CurrentFile)>? progress,
        CancellationToken cancellationToken)
    {
        EnsureNormalDirectory(savesRoot);

        var worldDirectory = SafeCombine(savesRoot, worldFolderName);
        EnsureNormalDirectory(worldDirectory);

        var levelDat = Path.Combine(worldDirectory, "level.dat");
        if (!File.Exists(levelDat))
            throw new InvalidDataException("Выбранная папка не является миром Minecraft: отсутствует level.dat.");
        RejectReparsePointsInPath(levelDat);

        if (!string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Для резервной копии мира выбери файл с расширением .zip.", nameof(destination));

        if (IsInside(destination, worldDirectory))
            throw new InvalidOperationException("Резервную копию нельзя сохранять внутрь папки мира.");

        var destinationDirectory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("Не удалось определить папку резервной копии.");
        Directory.CreateDirectory(destinationDirectory);
        EnsureNormalDirectory(destinationDirectory);

        if (EntryExists(destination))
            throw new IOException("Файл резервной копии уже существует. Выбери другое имя.");

        var files = await Task.Run(
            () => EnumerateWorldFiles(worldDirectory, cancellationToken),
            cancellationToken);

        var totalBytes = files.Sum(item => item.Length);
        if (totalBytes > MaximumUncompressedBytes)
            throw new InvalidDataException("Мир превышает лимит резервной копии 30 ГБ.");

        if (!files.Any(item => string.Equals(item.ArchivePath, "level.dat", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("В выбранной папке нет level.dat.");

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var manifestFiles = new List<WorldBackupFile>(files.Count);

        try
        {
            await using (var fileStream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var buffer = new byte[BufferSize];
                long totalWritten = 0;

                for (var index = 0; index < files.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var source = files[index];
                    progress?.Report((index, files.Count, source.ArchivePath));

                    RejectReparsePointsInPath(source.FullPath);
                    var currentInfo = new FileInfo(source.FullPath);
                    if (!currentInfo.Exists
                        || currentInfo.Length != source.Length
                        || currentInfo.LastWriteTimeUtc != source.LastWriteTimeUtc)
                    {
                        throw new IOException(
                            "Мир изменился во время подготовки резервной копии: " + source.ArchivePath +
                            ". Закрой Minecraft и повтори операцию.");
                    }

                    var entry = archive.CreateEntry(
                        source.ArchivePath,
                        GetCompressionLevel(source.ArchivePath));
                    var fileTimestamp = new DateTimeOffset(currentInfo.LastWriteTimeUtc, TimeSpan.Zero);
                    var minZipTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    var maxZipTime = new DateTimeOffset(2107, 12, 31, 23, 59, 58, TimeSpan.Zero);
                    entry.LastWriteTime = fileTimestamp < minZipTime
                        ? minZipTime
                        : fileTimestamp > maxZipTime
                            ? maxZipTime
                            : fileTimestamp;

                    using var entryStream = entry.Open();
                    await using var input = new FileStream(
                        source.FullPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        BufferSize,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long fileWritten = 0;

                    while (true)
                    {
                        var read = await input.ReadAsync(buffer, cancellationToken);
                        if (read == 0)
                            break;

                        fileWritten += read;
                        totalWritten += read;
                        if (fileWritten > source.Length || totalWritten > MaximumUncompressedBytes)
                            throw new IOException("Размер файлов мира изменился во время резервного копирования.");

                        hash.AppendData(buffer, 0, read);
                        await entryStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }

                    currentInfo.Refresh();
                    if (fileWritten != source.Length
                        || currentInfo.Length != source.Length
                        || currentInfo.LastWriteTimeUtc != source.LastWriteTimeUtc)
                    {
                        throw new IOException(
                            "Файл мира изменился во время резервного копирования: " + source.ArchivePath +
                            ". Архив не будет сохранён.");
                    }

                    manifestFiles.Add(new WorldBackupFile(
                        source.ArchivePath,
                        fileWritten,
                        Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()));

                    progress?.Report((index + 1, files.Count, source.ArchivePath));
                }

                var manifest = new WorldBackupManifest(
                    SchemaVersion,
                    worldFolderName,
                    minecraftVersion,
                    DateTimeOffset.UtcNow,
                    manifestFiles);

                ValidateManifest(manifest);
                var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                await using (var manifestStream = manifestEntry.Open())
                {
                    await JsonSerializer.SerializeAsync(
                        manifestStream,
                        manifest,
                        JsonOptions,
                        cancellationToken);
                }

                await fileStream.FlushAsync(cancellationToken);
            }

            var archiveInfo = new FileInfo(temporary);
            if (archiveInfo.Length is <= 0 or > MaximumArchiveBytes)
                throw new InvalidDataException("Размер ZIP резервной копии мира недопустим.");

            File.Move(temporary, destination, overwrite: false);
            return new WorldBackupResult(
                destination,
                worldFolderName,
                manifestFiles.Count,
                totalBytes,
                new FileInfo(destination).Length);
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

    private static List<SourceFile> EnumerateWorldFiles(
        string worldDirectory,
        CancellationToken cancellationToken)
    {
        var result = new List<SourceFile>();
        var pending = new Stack<string>();
        pending.Push(worldDirectory);
        var entriesSeen = 0;
        long totalBytes = 0;

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            IEnumerable<string> entries;

            try
            {
                entries = Directory.EnumerateFileSystemEntries(current).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("Не удалось прочитать данные мира: " + current, ex);
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                entriesSeen++;
                if (entriesSeen > MaximumDirectoryEntries)
                    throw new InvalidDataException("В мире слишком много записей для безопасного резервного копирования.");

                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Резервное копирование мира остановлено: найдена символическая ссылка " + entry + ".");

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                    continue;
                }

                var name = Path.GetFileName(entry);
                if (string.Equals(name, SessionLockFileName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        Path.GetFullPath(Path.GetDirectoryName(entry)!),
                        Path.GetFullPath(worldDirectory),
                        StringComparison.OrdinalIgnoreCase))
                {
                    // This transient lock file is recreated by Minecraft when the world opens.
                    continue;
                }

                var info = new FileInfo(entry);
                if (!info.Exists)
                    throw new IOException("Файл мира исчез во время подготовки резервной копии: " + entry);

                var relative = Path.GetRelativePath(worldDirectory, entry)
                    .Replace(Path.DirectorySeparatorChar, '/');
                ValidateArchivePath(relative);

                totalBytes = checked(totalBytes + info.Length);
                if (totalBytes > MaximumUncompressedBytes)
                    throw new InvalidDataException("Мир превышает лимит резервной копии 30 ГБ.");

                result.Add(new SourceFile(
                    entry,
                    relative,
                    info.Length,
                    info.LastWriteTimeUtc));

                if (result.Count > MaximumFiles)
                    throw new InvalidDataException("В мире слишком много файлов для резервной копии.");
            }
        }

        return result.OrderBy(item => item.ArchivePath, StringComparer.Ordinal).ToList();
    }

    private static async Task<WorldBackupManifest> ExtractAndVerifyAsync(
        string archivePath,
        string stageDirectory,
        IProgress<(int Completed, int Total, string CurrentFile)>? progress,
        CancellationToken cancellationToken)
    {
        await using var archiveStream = new FileStream(
            archivePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: true);

        var manifestEntry = archive.GetEntry(ManifestEntryName)
            ?? throw new InvalidDataException("В архиве отсутствует манифест мира.");

        WorldBackupManifest manifest;
        await using (var manifestStream = manifestEntry.Open())
        {
            manifest = await JsonSerializer.DeserializeAsync<WorldBackupManifest>(
                manifestStream,
                JsonOptions,
                cancellationToken)
                ?? throw new InvalidDataException("Манифест мира пуст.");
        }

        ValidateManifest(manifest);
        var entries = BuildEntryMap(archive);
        if (entries.Count != manifest.Files.Count)
            throw new InvalidDataException("Список файлов архива не совпадает с манифестом.");

        var buffer = new byte[BufferSize];
        for (var index = 0; index < manifest.Files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = manifest.Files[index];
            if (!entries.TryGetValue(file.Path, out var entry))
                throw new InvalidDataException("В архиве отсутствует файл " + file.Path + ".");

            RejectLinkEntry(entry);
            var destination = SafeCombine(stageDirectory, file.Path);
            var parent = Path.GetDirectoryName(destination)
                ?? throw new InvalidDataException("У файла мира отсутствует родительская папка.");
            Directory.CreateDirectory(parent);
            EnsureNoReparsePointsInPath(parent);

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var input = entry.Open();
            await using var output = new FileStream(
                destination,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            long written = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                    break;

                written += read;
                if (written > file.Size || written > MaximumUncompressedBytes)
                    throw new InvalidDataException("Распакованный файл превысил объявленный размер: " + file.Path);

                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            if (written != file.Size)
                throw new InvalidDataException("Размер распакованного файла не совпадает с манифестом: " + file.Path);

            var actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new CryptographicException("SHA-256 не совпадает для файла мира " + file.Path + ".");

            progress?.Report((index + 1, manifest.Files.Count, file.Path));
        }

        if (!File.Exists(Path.Combine(stageDirectory, "level.dat")))
            throw new InvalidDataException("В архиве отсутствует обязательный файл level.dat.");

        return manifest;
    }

    private static Dictionary<string, ZipArchiveEntry> BuildEntryMap(ZipArchive archive)
    {
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.Ordinal))
                continue;

            ValidateArchivePath(entry.FullName);
            RejectLinkEntry(entry);
            if (!entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("В ZIP повторяется путь: " + entry.FullName);
        }

        return entries;
    }

    private static void ValidateManifest(WorldBackupManifest? manifest)
    {
        if (manifest is null
            || manifest.SchemaVersion != SchemaVersion
            || string.IsNullOrWhiteSpace(manifest.MinecraftVersion)
            || manifest.MinecraftVersion.Length > 128
            || manifest.MinecraftVersion.Any(char.IsControl)
            || manifest.Files is null
            || manifest.Files.Count is < 1 or > MaximumFiles)
        {
            throw new InvalidDataException("Манифест резервной копии мира имеет повреждённую структуру.");
        }

        ValidateWorldFolderName(manifest.WorldFolderName);

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var file in manifest.Files)
        {
            if (file is null
                || file.Size < 0
                || string.IsNullOrWhiteSpace(file.Sha256)
                || file.Sha256.Length != 64
                || !file.Sha256.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException("В манифесте мира найдена некорректная запись файла.");
            }

            ValidateArchivePath(file.Path);
            if (!paths.Add(file.Path))
                throw new InvalidDataException("В манифесте мира повторяется путь: " + file.Path);

            totalBytes = checked(totalBytes + file.Size);
            if (totalBytes > MaximumUncompressedBytes)
                throw new InvalidDataException("Мир в архиве превышает лимит 30 ГБ.");
        }

        if (!paths.Contains("level.dat"))
            throw new InvalidDataException("Манифест не содержит обязательный файл level.dat.");
    }

    private static void ValidateArchivePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 2048
            || value.StartsWith("/", StringComparison.Ordinal)
            || value.Contains('\\')
            || value.Contains(':')
            || value.Any(char.IsControl)
            || string.Equals(value, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Путь в архиве мира недопустим.");
        }

        var parts = value.Split('/');
        if (parts.Length == 0 || parts.Any(part =>
            string.IsNullOrWhiteSpace(part)
            || part is "." or ".."
            || part.EndsWith(' ')
            || part.EndsWith('.')
            || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || IsReservedWindowsName(Path.GetFileNameWithoutExtension(part))))
        {
            throw new InvalidDataException("Путь в архиве мира содержит недопустимый сегмент.");
        }
    }

    private static string SafeCombine(string root, string relativePath)
    {
        ValidateArchivePath(relativePath);
        var prefix = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(
            prefix,
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь распаковки вышел за пределы папки мира.");

        return fullPath;
    }

    private static void RejectLinkEntry(ZipArchiveEntry entry)
    {
        var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixType == 0xA000
            || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("ZIP содержит ссылку или reparse-point: " + entry.FullName);
        }
    }

    private static void EnsureNormalDirectory(string path)
    {
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException("Папка не найдена: " + path);

        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0
            || (attributes & FileAttributes.Directory) == 0)
        {
            throw new IOException("Путь должен указывать на обычную папку, а не ссылку или файл: " + path);
        }

        RejectReparsePointsInPath(path);
    }

    private static void RejectReparsePointsInPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath)
            ?? throw new IOException("Не удалось определить корень пути: " + fullPath);
        var current = root;

        var remainder = fullPath[root.Length..];
        var segments = remainder.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current))
                continue;

            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Путь содержит символическую ссылку или junction: " + current);
        }
    }

    private static void CheckFreeSpace(string destinationDirectory, long requiredBytes)
    {
        var drive = new DriveInfo(Path.GetPathRoot(destinationDirectory)!);
        if (drive.IsReady && drive.AvailableFreeSpace < requiredBytes + 256L * 1024 * 1024)
            throw new IOException(
                "Недостаточно свободного места для восстановления мира с запасом 256 МБ.");
    }

    private static bool IsInside(string path, string directory)
    {
        var fullPath = Path.GetFullPath(path);
        var fullDirectory = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        return fullPath.StartsWith(fullDirectory, StringComparison.OrdinalIgnoreCase)
            || string.Equals(
                fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                fullDirectory.TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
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

    private static CompressionLevel GetCompressionLevel(string archivePath)
    {
        var extension = Path.GetExtension(archivePath);
        return extension.ToLowerInvariant() switch
        {
            ".mca" or ".dat" or ".dat_old" or ".nbt"
                or ".zip" or ".png" or ".jpg" or ".jpeg" or ".webp"
                or ".ogg" or ".mp3" or ".mp4" or ".gz" or ".7z"
                => CompressionLevel.NoCompression,
            _ => CompressionLevel.Optimal
        };
    }
}
