using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace NovaCraft.Services;

public sealed record BuildBackupFile(string Path, long Size, string Sha256);

public sealed record BuildBackupManifest(
    int SchemaVersion,
    string BuildName,
    string MinecraftVersion,
    string Loader,
    DateTimeOffset CreatedUtc,
    IReadOnlyList<BuildBackupFile> Files);

public sealed record BuildBackupInspection(
    string BuildName,
    string MinecraftVersion,
    string Loader,
    DateTimeOffset CreatedUtc,
    int FileCount,
    long UncompressedBytes);

public sealed record BuildBackupResult(
    string BackupPath,
    int FileCount,
    long UncompressedBytes,
    long ArchiveBytes);

public sealed record BuildBackupRestoreResult(
    int FileCount,
    long RestoredBytes,
    string? PreviousDataPath);

/// <summary>
/// Creates and restores profile-data ZIP backups. Shared libraries, versions,
/// assets and runtime folders are deliberately excluded because instances share them.
/// Restore is staged and verified before existing profile folders are moved aside.
/// </summary>
public static class BuildBackupService
{
    private const int SchemaVersion = 1;
    private const int MaximumFiles = 100_000;
    private const int MaximumManifestBytes = 4 * 1024 * 1024;
    private const long MaximumUncompressedBytes = 30L * 1024 * 1024 * 1024;
    private const long MaximumArchiveBytes = 50L * 1024 * 1024 * 1024;
    private const int BufferSize = 128 * 1024;

    private static readonly string[] BackupDirectories =
    {
        "mods", "config", "saves", "resourcepacks", "shaderpacks"
    };

    private static readonly HashSet<string> BackupRootDirectories =
        new(BackupDirectories, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> BackupRootFiles =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "options.txt",
            "optionsof.txt",
            "optionsshaders.txt",
            "servers.dat",
            "servers.dat_old",
            "usercache.json"
        };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 16
    };

    private sealed record SourceFile(string FullPath, string ArchivePath, long Length);

    private static CompressionLevel GetCompressionLevel(string archivePath)
    {
        var extension = Path.GetExtension(archivePath);
        return extension.ToLowerInvariant() switch
        {
            ".jar" or ".zip" or ".png" or ".jpg" or ".jpeg" or ".webp" or
            ".ogg" or ".mp3" or ".mp4" or ".gz" or ".7z" => CompressionLevel.NoCompression,
            _ => CompressionLevel.Optimal
        };
    }

    public static async Task<BuildBackupResult> CreateAsync(
        string gameDirectory,
        string buildName,
        string minecraftVersion,
        string loader,
        string backupPath,
        IProgress<(int Completed, int Total, string CurrentFile)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildName);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);

        var root = Path.GetFullPath(gameDirectory);
        EnsureNormalDirectory(root);
        var destination = Path.GetFullPath(backupPath);
        if (!string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Для резервной копии выбери файл с расширением .zip.", nameof(backupPath));
        if (IsInside(destination, root))
            throw new InvalidOperationException("Резервную копию нельзя сохранять внутрь папки самой сборки.");

        var destinationDirectory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("Не удалось определить папку резервной копии.");
        Directory.CreateDirectory(destinationDirectory);
        RejectReparsePointIfExists(destination);

        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("Файл резервной копии уже существует. Выбери другое имя.");

        var sourceFiles = EnumerateBackupFiles(root, cancellationToken);
        var totalBytes = sourceFiles.Sum(file => file.Length);
        if (totalBytes > MaximumUncompressedBytes)
            throw new InvalidDataException("Выбранные данные превышают лимит резервной копии 30 ГБ.");

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var manifestFiles = new List<BuildBackupFile>(sourceFiles.Count);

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
                long writtenBytes = 0;

                for (var index = 0; index < sourceFiles.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var source = sourceFiles[index];
                    progress?.Report((index, sourceFiles.Count, source.ArchivePath));

                    RejectReparsePointIfExists(source.FullPath);
                    var currentInfo = new FileInfo(source.FullPath);
                    if (!currentInfo.Exists || currentInfo.Length != source.Length)
                        throw new IOException("Файл изменился во время подготовки резервной копии: " + source.ArchivePath);

                    var entry = archive.CreateEntry(source.ArchivePath, GetCompressionLevel(source.ArchivePath));
                    var fileTimestamp = new DateTimeOffset(currentInfo.LastWriteTimeUtc, TimeSpan.Zero);
                    var zipMinimum = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    var zipMaximum = new DateTimeOffset(2107, 12, 31, 23, 59, 58, TimeSpan.Zero);
                    entry.LastWriteTime = fileTimestamp < zipMinimum
                        ? zipMinimum
                        : fileTimestamp > zipMaximum
                            ? zipMaximum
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
                    long fileLength = 0;

                    while (true)
                    {
                        var read = await input.ReadAsync(buffer, cancellationToken);
                        if (read == 0)
                            break;

                        fileLength += read;
                        writtenBytes += read;
                        if (fileLength > source.Length || writtenBytes > MaximumUncompressedBytes)
                            throw new IOException("Размер файлов изменился во время создания резервной копии.");

                        hash.AppendData(buffer, 0, read);
                        await entryStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }

                    if (fileLength != source.Length)
                        throw new IOException("Файл изменился во время резервного копирования: " + source.ArchivePath);

                    manifestFiles.Add(new BuildBackupFile(
                        source.ArchivePath,
                        fileLength,
                        Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()));
                    progress?.Report((index + 1, sourceFiles.Count, source.ArchivePath));
                }

                var manifest = new BuildBackupManifest(
                    SchemaVersion,
                    buildName.Trim(),
                    minecraftVersion.Trim(),
                    loader.Trim().ToLowerInvariant(),
                    DateTimeOffset.UtcNow,
                    manifestFiles);

                var manifestEntry = archive.CreateEntry("novacraft-backup.json", CompressionLevel.Optimal);
                await using (var manifestStream = manifestEntry.Open())
                {
                    await JsonSerializer.SerializeAsync(
                        manifestStream, manifest, JsonOptions, cancellationToken);
                }

                await fileStream.FlushAsync(cancellationToken);
            }

            var archiveInfo = new FileInfo(temporary);
            if (archiveInfo.Length <= 0 || archiveInfo.Length > MaximumArchiveBytes)
                throw new InvalidDataException("Размер архива резервной копии недопустим.");

            File.Move(temporary, destination, overwrite: false);
            return new BuildBackupResult(
                destination,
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

    public static async Task<BuildBackupInspection> InspectAsync(
        string backupPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        var archivePath = Path.GetFullPath(backupPath);
        RejectReparsePointIfExists(archivePath);
        var info = new FileInfo(archivePath);
        if (!info.Exists || info.Length is <= 0 or > MaximumArchiveBytes)
            throw new InvalidDataException("Архив резервной копии отсутствует или имеет недопустимый размер.");

        await using var stream = new FileStream(
            archivePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

        if (archive.Entries.Count is < 1 or > MaximumFiles + 1)
            throw new InvalidDataException("В архиве недопустимое количество записей.");

        var manifestEntry = archive.GetEntry("novacraft-backup.json")
            ?? throw new InvalidDataException("В архиве отсутствует манифест NovaCraft.");

        if (manifestEntry.Length is <= 0 or > MaximumManifestBytes)
            throw new InvalidDataException("Манифест резервной копии слишком большой.");

        BuildBackupManifest? manifest;
        await using (var manifestStream = manifestEntry.Open())
        {
            manifest = await JsonSerializer.DeserializeAsync<BuildBackupManifest>(
                manifestStream, JsonOptions, cancellationToken);
        }

        if (manifest is null)
            throw new InvalidDataException("Манифест резервной копии пустой.");
        ValidateManifest(manifest);

        var archiveFiles = archive.Entries
            .Where(entry => !string.Equals(entry.FullName, "novacraft-backup.json", StringComparison.Ordinal))
            .ToDictionary(entry => entry.FullName, StringComparer.Ordinal);

        if (archiveFiles.Count != manifest.Files.Count)
            throw new InvalidDataException("Список файлов в архиве не совпадает с манифестом.");

        long totalBytes = 0;
        foreach (var file in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateArchivePath(file.Path);
            if (!archiveFiles.TryGetValue(file.Path, out var entry))
                throw new InvalidDataException("В архиве отсутствует файл " + file.Path + ".");
            if (entry.Length != file.Size || file.Size < 0)
                throw new InvalidDataException("Размер файла не совпадает с манифестом: " + file.Path);
            totalBytes = checked(totalBytes + file.Size);
            if (totalBytes > MaximumUncompressedBytes)
                throw new InvalidDataException("Распакованный архив превышает лимит 30 ГБ.");
        }

        return new BuildBackupInspection(
            manifest.BuildName,
            manifest.MinecraftVersion,
            manifest.Loader,
            manifest.CreatedUtc,
            manifest.Files.Count,
            totalBytes);
    }

    public static async Task<BuildBackupRestoreResult> RestoreAsync(
        string backupPath,
        string destinationGameDirectory,
        IProgress<(int Completed, int Total, string CurrentFile)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationGameDirectory);
        var inspection = await InspectAsync(backupPath, cancellationToken);
        var archivePath = Path.GetFullPath(backupPath);
        var destinationRoot = Path.GetFullPath(destinationGameDirectory);
        EnsureNormalDirectory(destinationRoot);

        var parent = Path.GetDirectoryName(destinationRoot)
            ?? throw new InvalidOperationException("Не удалось определить родительскую папку сборки.");
        var stage = Path.Combine(parent, ".novacraft-restore-stage-" + Guid.NewGuid().ToString("N"));
        var rollback = Path.Combine(parent, ".novacraft-previous-data-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);

        var appliedRoots = new List<string>();
        var movedRoots = new List<(string Original, string Backup, bool IsDirectory)>();
        var committed = false;

        try
        {
            CheckFreeSpace(stage, inspection.UncompressedBytes);
            var manifest = await ExtractAndVerifyAsync(
                archivePath, stage, progress, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            var affectedRoots = manifest.Files
                .Select(file => GetTopLevelSegment(file.Path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var rootName in affectedRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var currentPath = Path.Combine(destinationRoot, rootName);
                if (!File.Exists(currentPath) && !Directory.Exists(currentPath))
                    continue;

                RejectReparsePoint(currentPath);
                Directory.CreateDirectory(rollback);
                var rollbackPath = Path.Combine(rollback, rootName);
                if (Directory.Exists(currentPath))
                {
                    Directory.Move(currentPath, rollbackPath);
                    movedRoots.Add((currentPath, rollbackPath, true));
                }
                else
                {
                    File.Move(currentPath, rollbackPath);
                    movedRoots.Add((currentPath, rollbackPath, false));
                }
            }

            foreach (var rootName in affectedRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stagedPath = Path.Combine(stage, rootName);
                if (!File.Exists(stagedPath) && !Directory.Exists(stagedPath))
                    continue;

                var finalPath = Path.Combine(destinationRoot, rootName);
                if (Directory.Exists(stagedPath))
                    Directory.Move(stagedPath, finalPath);
                else
                    File.Move(stagedPath, finalPath);
                appliedRoots.Add(finalPath);
            }

            committed = true;
            if (movedRoots.Count == 0)
            {
                try { Directory.Delete(rollback, recursive: true); }
                catch (DirectoryNotFoundException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            return new BuildBackupRestoreResult(
                manifest.Files.Count,
                inspection.UncompressedBytes,
                movedRoots.Count == 0 ? null : rollback);
        }
        catch
        {
            if (!committed)
            {
                foreach (var path in appliedRoots.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (Directory.Exists(path))
                            Directory.Delete(path, recursive: true);
                        else if (File.Exists(path))
                            File.Delete(path);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }

                foreach (var moved in movedRoots.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (moved.IsDirectory && Directory.Exists(moved.Backup))
                            Directory.Move(moved.Backup, moved.Original);
                        else if (!moved.IsDirectory && File.Exists(moved.Backup))
                            File.Move(moved.Backup, moved.Original);
                    }
                    catch (Exception restoreError)
                    {
                        throw new AggregateException(
                            "Восстановление не завершилось, и NovaCraft не смог вернуть все исходные каталоги.",
                            restoreError);
                    }
                }
            }

            throw;
        }
        finally
        {
            try
            {
                if (Directory.Exists(stage))
                    Directory.Delete(stage, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<BuildBackupManifest> ExtractAndVerifyAsync(
        string archivePath,
        string stagingDirectory,
        IProgress<(int Completed, int Total, string CurrentFile)>? progress,
        CancellationToken cancellationToken)
    {
        await using var archiveStream = new FileStream(
            archivePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: true);
        var manifestEntry = archive.GetEntry("novacraft-backup.json")
            ?? throw new InvalidDataException("В архиве отсутствует манифест NovaCraft.");

        BuildBackupManifest manifest;
        await using (var manifestStream = manifestEntry.Open())
        {
            manifest = await JsonSerializer.DeserializeAsync<BuildBackupManifest>(
                manifestStream, JsonOptions, cancellationToken)
                ?? throw new InvalidDataException("Манифест резервной копии пустой.");
        }

        ValidateManifest(manifest);
        var entries = archive.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
        var buffer = new byte[BufferSize];

        for (var index = 0; index < manifest.Files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = manifest.Files[index];
            ValidateArchivePath(file.Path);
            if (!entries.TryGetValue(file.Path, out var entry))
                throw new InvalidDataException("В архиве отсутствует файл " + file.Path + ".");

            var destination = SafeCombine(stagingDirectory, file.Path);
            var directory = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(directory);
            EnsureNoReparsePointsInPath(stagingDirectory, directory);

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var input = entry.Open();
            await using var output = new FileStream(
                destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

            long written = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                    break;
                written += read;
                if (written > file.Size || written > MaximumUncompressedBytes)
                    throw new InvalidDataException("Файл резервной копии превышает объявленный размер: " + file.Path);
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            if (written != file.Size)
                throw new InvalidDataException("Размер файла не совпадает с манифестом: " + file.Path);

            var actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new CryptographicException("SHA-256 не совпадает для файла " + file.Path + ".");

            progress?.Report((index + 1, manifest.Files.Count, file.Path));
        }

        return manifest;
    }

    private static List<SourceFile> EnumerateBackupFiles(
        string gameDirectory,
        CancellationToken cancellationToken)
    {
        var result = new List<SourceFile>();
        long totalBytes = 0;

        foreach (var directoryName in BackupDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Path.Combine(gameDirectory, directoryName);
            if (!Directory.Exists(directory))
                continue;

            EnsureNormalDirectory(directory);
            var pending = new Stack<string>();
            pending.Push(directory);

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
                    throw new IOException("Не удалось прочитать папку данных " + current + ".", ex);
                }

                foreach (var entry in entries)
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Резервное копирование остановлено: найдена символическая ссылка " + entry + ".");

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                        continue;
                    }

                    var info = new FileInfo(entry);
                    if (!info.Exists)
                        throw new IOException("Файл исчез во время подготовки резервной копии: " + entry);

                    var relative = Path.GetRelativePath(gameDirectory, entry)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    ValidateArchivePath(relative);
                    totalBytes = checked(totalBytes + info.Length);
                    if (totalBytes > MaximumUncompressedBytes)
                        throw new InvalidDataException("Выбранные данные превышают лимит резервной копии 30 ГБ.");
                    result.Add(new SourceFile(entry, relative, info.Length));

                    if (result.Count > MaximumFiles)
                        throw new InvalidDataException("В сборке слишком много файлов для резервной копии.");
                }
            }
        }

        foreach (var fileName in BackupRootFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = Path.Combine(gameDirectory, fileName);
            if (!File.Exists(fullPath))
                continue;

            RejectReparsePointIfExists(fullPath);
            var info = new FileInfo(fullPath);
            totalBytes = checked(totalBytes + info.Length);
            if (totalBytes > MaximumUncompressedBytes)
                throw new InvalidDataException("Выбранные данные превышают лимит резервной копии 30 ГБ.");
            result.Add(new SourceFile(fullPath, fileName, info.Length));
            if (result.Count > MaximumFiles)
                throw new InvalidDataException("В сборке слишком много файлов для резервной копии.");
        }

        return result.OrderBy(file => file.ArchivePath, StringComparer.Ordinal).ToList();
    }

    private static void ValidateManifest(BuildBackupManifest? manifest)
    {
        if (manifest is null || manifest.SchemaVersion != SchemaVersion ||
            string.IsNullOrWhiteSpace(manifest.BuildName) || manifest.BuildName.Length > 128 ||
            manifest.BuildName.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(manifest.MinecraftVersion) || manifest.MinecraftVersion.Length > 128 ||
            string.IsNullOrWhiteSpace(manifest.Loader) || manifest.Loader.Length > 32 ||
            manifest.Files is null || manifest.Files.Count > MaximumFiles)
            throw new InvalidDataException("Манифест резервной копии имеет неизвестную или повреждённую структуру.");

        var names = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var file in manifest.Files)
        {
            if (file is null || file.Size < 0 || string.IsNullOrWhiteSpace(file.Sha256) ||
                file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("В манифесте найдена некорректная запись файла.");

            ValidateArchivePath(file.Path);
            if (!names.Add(file.Path))
                throw new InvalidDataException("В манифесте повторяется путь: " + file.Path);

            total = checked(total + file.Size);
            if (total > MaximumUncompressedBytes)
                throw new InvalidDataException("Объявленный размер данных превышает 30 ГБ.");
        }
    }

    private static void ValidateArchivePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 ||
            value.StartsWith("/", StringComparison.Ordinal) ||
            value.Contains('\\') || value.Contains(':') ||
            value.Any(char.IsControl))
            throw new InvalidDataException("Путь в архиве резервной копии недопустим.");

        var parts = value.Split('/');
        if (parts.Length == 0 || parts.Any(part =>
                string.IsNullOrWhiteSpace(part) || part is "." or ".." ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("Путь в архиве резервной копии содержит недопустимые сегменты.");

        if (parts.Length == 1)
        {
            if (!BackupRootFiles.Contains(parts[0]))
                throw new InvalidDataException("Архив содержит неподдерживаемый корневой файл: " + parts[0]);
        }
        else if (!BackupRootDirectories.Contains(parts[0]))
        {
            throw new InvalidDataException("Архив содержит неподдерживаемую папку: " + parts[0]);
        }
    }

    private static string GetTopLevelSegment(string archivePath) =>
        archivePath.Split('/')[0];

    private static string SafeCombine(string root, string archivePath)
    {
        ValidateArchivePath(archivePath);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(
            root,
            archivePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь распаковки вышел за пределы временной папки.");
        return fullPath;
    }

    private static void CheckFreeSpace(string stagingDirectory, long requiredBytes)
    {
        var driveRoot = Path.GetPathRoot(Path.GetFullPath(stagingDirectory))
            ?? throw new IOException("Не удалось определить диск для восстановления.");
        var drive = new DriveInfo(driveRoot);
        if (drive.IsReady && drive.AvailableFreeSpace < requiredBytes + 64L * 1024 * 1024)
            throw new IOException(
                "Недостаточно свободного места для безопасного восстановления. " +
                "Нужно около " + FormatBytes(requiredBytes + 64L * 1024 * 1024) + ".");
    }

    private static string FormatBytes(long bytes)
    {
        var size = Math.Max(0, bytes);
        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        double value = size;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return value.ToString(value >= 10 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + units[index];
    }

    private static void EnsureNormalDirectory(string path)
    {
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException("Папка сборки не найдена: " + path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("NovaCraft не выполняет резервирование через символическую ссылку: " + path);
    }

    private static void RejectReparsePointIfExists(string path)
    {
        if (Directory.Exists(path))
            throw new IOException("По пути резервной копии обнаружена папка вместо файла: " + path);
        RejectReparsePoint(path);
    }

    private static void RejectReparsePoint(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Операция резервного копирования не использует символические ссылки: " + path);
    }

    private static void EnsureNoReparsePointsInPath(string root, string directory)
    {
        var current = Path.GetFullPath(root);
        var relative = Path.GetRelativePath(current, directory);
        foreach (var segment in relative.Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (Directory.Exists(current) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Временная папка восстановления содержит ссылку: " + current);
        }
    }

    private static bool IsInside(string path, string directory)
    {
        var fullDirectory = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(fullDirectory, StringComparison.OrdinalIgnoreCase);
    }
}
