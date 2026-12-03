using System.Security;
using System.Security.Cryptography;
using System.Text.Json;

namespace NovaCraft.Services;

public sealed record ModrinthUpdateJournalFile(
    string ProjectId,
    string VersionId,
    string VersionNumber,
    string FileName,
    string Sha512,
    bool InstalledAsDependency);

public sealed class ModrinthUpdateTransactionJournal
{
    public int SchemaVersion { get; set; } = 1;
    public string MinecraftVersion { get; set; } = "";
    public string Loader { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string OldVersionId { get; set; } = "";
    public string OldVersionNumber { get; set; } = "";
    public string OldFileName { get; set; } = "";
    public string OldSha512 { get; set; } = "";
    public string NewVersionId { get; set; } = "";
    public string BackupFileName { get; set; } = ModrinthModUpdateRecoveryService.DefaultBackupFileName;
    public List<ModrinthUpdateJournalFile> NewFiles { get; set; } = new();
}

public sealed record ModrinthUpdateRecoveryResult(
    int RecoveredTransactions,
    int FinalizedTransactions,
    IReadOnlyList<string> Messages);

/// <summary>
/// Recovers interrupted Modrinth update transactions.
/// It only removes staged JARs after their SHA-512 matches the transaction journal.
/// Unknown, modified, or unjournaled backups are preserved for manual inspection.
/// </summary>
public static class ModrinthModUpdateRecoveryService
{
    public const string JournalFileName = "transaction.json";
    public const string DefaultBackupFileName = "root-old.jar.bak";
    private const string StagingPrefix = ".novacraft-update-";
    private const int CurrentSchemaVersion = 1;
    private const int MaximumJournalBytes = 256 * 1024;
    private const int MaximumFilesPerTransaction = 128;
    private const long MaximumModBytes = 250L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 16
    };

    /// <summary>
    /// Writes and flushes the recovery journal. Call this before moving the original JAR.
    /// </summary>
    public static void WriteJournal(
        string stagingDirectory,
        ModrinthUpdateTransactionJournal journal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);
        ArgumentNullException.ThrowIfNull(journal);

        var stage = Path.GetFullPath(stagingDirectory);
        EnsureOwnedStagingDirectory(stage);
        ValidateJournal(journal, journal.MinecraftVersion, journal.Loader);

        var backupsDirectory = Path.Combine(stage, "backups");
        if (!Directory.Exists(backupsDirectory))
            throw new DirectoryNotFoundException("Папка резервов обновления не найдена.");
        RejectReparsePoint(backupsDirectory, "Папка резервов не может быть ссылкой.");
        var backupPath = Path.Combine(backupsDirectory, DefaultBackupFileName);
        if (EntryExists(backupPath))
            throw new IOException("Целевой файл резервной копии уже существует.");

        var path = Path.Combine(stage, JournalFileName);
        if (EntryExists(path))
            throw new IOException("Журнал транзакции уже существует.");

        var temporary = path + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(journal, JsonOptions);
        if (bytes.Length is <= 0 or > MaximumJournalBytes)
            throw new InvalidDataException("Размер журнала транзакции недопустим.");

        try
        {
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

            // The journal must be durable before the old JAR is moved out of mods/.
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static async Task<ModrinthUpdateRecoveryResult> RecoverAsync(
        string modsDirectory,
        string minecraftVersion,
        string loader,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);

        var root = Path.GetFullPath(modsDirectory);
        if (!Directory.Exists(root))
            return new ModrinthUpdateRecoveryResult(0, 0, Array.Empty<string>());

        RejectReparsePoint(root, "Папка mods не может быть ссылкой.");
        // Recovery is scoped to this instance's mods directory. The transaction
        // journal carries the version/loader identity that was active when the
        // interrupted update began; the currently selected UI version may differ.
        await ModrinthModFileOperationGate.Gate.WaitAsync(cancellationToken);

        try
        {
            var recovered = 0;
            var finalized = 0;
            var messages = new List<string>();
            var directories = Directory.EnumerateDirectories(
                root, StagingPrefix + "*", SearchOption.TopDirectoryOnly).ToArray();

            foreach (var stage in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsOwnedStagingDirectory(stage))
                    continue;

                RejectReparsePoint(stage, "Папка незавершённой транзакции не может быть ссылкой.");
                var journalPath = Path.Combine(stage, JournalFileName);
                if (!EntryExists(journalPath))
                {
                    RecoverUnjournaledDownloadStage(stage);
                    recovered++;
                    messages.Add("Удалены временные файлы незавершённой загрузки: " + Path.GetFileName(stage));
                    continue;
                }

                try
                {
                    var journal = ReadJournal(journalPath);
                    ValidateJournal(journal, journal.MinecraftVersion, journal.Loader);
                    await ValidateJournalStageLayoutAsync(stage, journal);
                    var manifest = ModrinthModManifestStore.Load(
                        root, journal.MinecraftVersion, journal.Loader);

                    if (await IsCommittedAsync(root, manifest, journal))
                    {
                        await FinalizeCommittedTransactionAsync(stage, journal);
                        finalized++;
                        messages.Add("Завершено прерванное обновление: " + journal.ProjectId);
                    }
                    else
                    {
                        await RollbackInterruptedTransactionAsync(root, stage, manifest, journal);
                        recovered++;
                        messages.Add("Восстановлена прежняя версия мода: " + journal.ProjectId);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new IOException(
                        "NovaCraft обнаружил незавершённую транзакцию Modrinth и сохранил её файлы без изменений: " +
                        stage + ". Причина: " + ex.Message,
                        ex);
                }
            }

            return new ModrinthUpdateRecoveryResult(recovered, finalized, messages);
        }
        finally
        {
            ModrinthModFileOperationGate.Gate.Release();
        }
    }

    private static ModrinthUpdateTransactionJournal ReadJournal(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new UnauthorizedAccessException("Журнал транзакции не может быть папкой или ссылкой.");

        var info = new FileInfo(path);
        if (info.Length is <= 0 or > MaximumJournalBytes)
            throw new InvalidDataException("Размер журнала транзакции превышает допустимый предел.");

        return JsonSerializer.Deserialize<ModrinthUpdateTransactionJournal>(
                   File.ReadAllText(path), JsonOptions)
               ?? throw new InvalidDataException("Журнал транзакции пуст.");
    }

    private static async Task<bool> IsCommittedAsync(
        string root,
        ModrinthInstalledModManifest manifest,
        ModrinthUpdateTransactionJournal journal)
    {
        var rootFile = journal.NewFiles.Single(file =>
            string.Equals(file.ProjectId, journal.ProjectId, StringComparison.OrdinalIgnoreCase));
        var committedRoot = manifest.Mods.SingleOrDefault(item =>
            string.Equals(item.ProjectId, journal.ProjectId, StringComparison.OrdinalIgnoreCase));

        if (committedRoot is null ||
            !string.Equals(committedRoot.VersionId, rootFile.VersionId, StringComparison.Ordinal) ||
            !string.Equals(committedRoot.VersionNumber, rootFile.VersionNumber, StringComparison.Ordinal) ||
            !string.Equals(committedRoot.FileName, rootFile.FileName, StringComparison.Ordinal) ||
            !string.Equals(committedRoot.Sha512, rootFile.Sha512, StringComparison.OrdinalIgnoreCase) ||
            committedRoot.InstalledAsDependency != rootFile.InstalledAsDependency)
            return false;

        // Atomic manifest replacement is the commit point. Verify every file that the
        // new manifest transaction intended to add before discarding the old backup.
        foreach (var file in journal.NewFiles)
        {
            var record = manifest.Mods.SingleOrDefault(item =>
                string.Equals(item.ProjectId, file.ProjectId, StringComparison.OrdinalIgnoreCase));
            if (record is null ||
                !string.Equals(record.VersionId, file.VersionId, StringComparison.Ordinal) ||
                !string.Equals(record.VersionNumber, file.VersionNumber, StringComparison.Ordinal) ||
                !string.Equals(record.FileName, file.FileName, StringComparison.Ordinal) ||
                !string.Equals(record.Sha512, file.Sha512, StringComparison.OrdinalIgnoreCase) ||
                record.InstalledAsDependency != file.InstalledAsDependency)
                return false;

            await VerifyFileAsync(SafeCombine(root, file.FileName), file.Sha512, CancellationToken.None);
        }

        return true;
    }

    private static async Task RollbackInterruptedTransactionAsync(
        string root,
        string stage,
        ModrinthInstalledModManifest manifest,
        ModrinthUpdateTransactionJournal journal)
    {
        var oldRecord = manifest.Mods.SingleOrDefault(item =>
            string.Equals(item.ProjectId, journal.ProjectId, StringComparison.OrdinalIgnoreCase));
        if (oldRecord is null ||
            !string.Equals(oldRecord.VersionId, journal.OldVersionId, StringComparison.Ordinal) ||
            !string.Equals(oldRecord.VersionNumber, journal.OldVersionNumber, StringComparison.Ordinal) ||
            !string.Equals(oldRecord.FileName, journal.OldFileName, StringComparison.Ordinal) ||
            !string.Equals(oldRecord.Sha512, journal.OldSha512, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "Манифест не соответствует ни старой, ни подтверждённой новой версии. Файлы оставлены на месте.");

        var backupDirectory = Path.Combine(stage, "backups");
        var backupPath = SafeCombine(backupDirectory, journal.BackupFileName);
        var oldPath = SafeCombine(root, journal.OldFileName);
        var backupExists = EntryExists(backupPath);

        if (!backupExists)
        {
            // The updater writes the journal before moving the old JAR and moves the
            // old JAR before any replacement. No backup means the mutation phase did
            // not begin, so keep the original and only discard downloaded staging data.
            await VerifyFileAsync(oldPath, journal.OldSha512, CancellationToken.None);
            DeleteStagingDirectorySafely(stage);
            return;
        }

        await VerifyFileAsync(backupPath, journal.OldSha512, CancellationToken.None);

        var rootFile = journal.NewFiles.Single(file =>
            string.Equals(file.ProjectId, journal.ProjectId, StringComparison.OrdinalIgnoreCase));

        // Remove only replacement files that still match their journaled hashes.
        // Never delete a file already referenced by the old manifest or changed by the user.
        foreach (var file in journal.NewFiles)
        {
            var target = SafeCombine(root, file.FileName);
            if (!EntryExists(target))
                continue;

            var isOldRootPath = string.Equals(
                file.ProjectId, journal.ProjectId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(file.FileName, journal.OldFileName, StringComparison.OrdinalIgnoreCase);

            if (isOldRootPath)
            {
                if (await HasExpectedHashAsync(target, journal.OldSha512))
                    continue;
                if (await HasExpectedHashAsync(target, rootFile.Sha512))
                {
                    File.Delete(target);
                    continue;
                }

                throw new CryptographicException(
                    "Путь старого JAR содержит неизвестные данные; файл не удалён: " + target);
            }

            if (manifest.Mods.Any(record =>
                string.Equals(record.FileName, file.FileName, StringComparison.OrdinalIgnoreCase)))
                throw new IOException(
                    "Новый файл теперь используется старым манифестом; он оставлен без изменений: " + file.FileName);

            await VerifyFileAsync(target, file.Sha512, CancellationToken.None);
            File.Delete(target);
        }

        if (EntryExists(oldPath))
        {
            await VerifyFileAsync(oldPath, journal.OldSha512, CancellationToken.None);
            File.Delete(backupPath);
        }
        else
        {
            File.Move(backupPath, oldPath, overwrite: false);
            await VerifyFileAsync(oldPath, journal.OldSha512, CancellationToken.None);
        }

        DeleteStagingDirectorySafely(stage);
    }

    private static async Task FinalizeCommittedTransactionAsync(
        string stage,
        ModrinthUpdateTransactionJournal journal)
    {
        var backupDirectory = Path.Combine(stage, "backups");
        var backupPath = SafeCombine(backupDirectory, journal.BackupFileName);
        if (EntryExists(backupPath))
        {
            await VerifyFileAsync(backupPath, journal.OldSha512, CancellationToken.None);
            File.Delete(backupPath);
        }

        DeleteStagingDirectorySafely(stage);
    }

    private static async Task ValidateJournalStageLayoutAsync(
        string stage,
        ModrinthUpdateTransactionJournal journal)
    {
        var allowedTopLevel = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "downloads",
            "backups",
            JournalFileName
        };

        foreach (var entry in Directory.EnumerateFileSystemEntries(stage))
        {
            var name = Path.GetFileName(entry);
            if (!allowedTopLevel.Contains(name))
                throw new InvalidDataException(
                    "Временная папка транзакции содержит неожиданный объект; она оставлена без изменений: " + name);

            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException(
                    "Временная папка транзакции содержит ссылку; она оставлена без изменений: " + name);

            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            if ((name.Equals("downloads", StringComparison.OrdinalIgnoreCase) ||
                 name.Equals("backups", StringComparison.OrdinalIgnoreCase)) != isDirectory)
                throw new InvalidDataException(
                    "Структура временной папки транзакции повреждена: " + name);
        }

        var downloadsDirectory = Path.Combine(stage, "downloads");
        if (Directory.Exists(downloadsDirectory))
        {
            var expectedFiles = journal.NewFiles.ToDictionary(
                item => item.FileName,
                StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Directory.EnumerateFileSystemEntries(downloadsDirectory))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new UnauthorizedAccessException(
                        "Каталог загрузок содержит папку или ссылку; он сохранён: " + entry);

                var fileName = Path.GetFileName(entry);
                if (!expectedFiles.TryGetValue(fileName, out var expected))
                    throw new InvalidDataException(
                        "В каталоге загрузок обнаружен файл, отсутствующий в журнале; файл сохранён: " + fileName);

                await VerifyFileAsync(entry, expected.Sha512, CancellationToken.None);
            }
        }

        var backupsDirectory = Path.Combine(stage, "backups");
        if (Directory.Exists(backupsDirectory))
        {
            var backupPath = Path.Combine(backupsDirectory, journal.BackupFileName);
            foreach (var entry in Directory.EnumerateFileSystemEntries(backupsDirectory))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new UnauthorizedAccessException(
                        "Каталог резервов содержит папку или ссылку; он сохранён: " + entry);

                if (!string.Equals(
                    Path.GetFileName(entry),
                    journal.BackupFileName,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "В каталоге резервов обнаружен неизвестный файл; он сохранён: " + entry);

                await VerifyFileAsync(backupPath, journal.OldSha512, CancellationToken.None);
            }
        }
    }

    private static void RecoverUnjournaledDownloadStage(string stage)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "downloads",
            "backups",
            JournalFileName + ".tmp"
        };

        foreach (var entry in Directory.EnumerateFileSystemEntries(stage))
        {
            var name = Path.GetFileName(entry);
            if (!allowed.Contains(name))
                throw new InvalidDataException(
                    "Временная папка без журнала содержит неизвестные файлы; папка сохранена.");

            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException(
                    "Временная папка без журнала содержит ссылку; папка сохранена.");

            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            if ((name.Equals("downloads", StringComparison.OrdinalIgnoreCase) ||
                 name.Equals("backups", StringComparison.OrdinalIgnoreCase)) != isDirectory)
                throw new InvalidDataException("Структура незавершённой загрузки повреждена; папка сохранена.");

            if (name.Equals(JournalFileName + ".tmp", StringComparison.OrdinalIgnoreCase))
            {
                var temporaryInfo = new FileInfo(entry);
                if (temporaryInfo.Length > MaximumJournalBytes)
                    throw new InvalidDataException("Временный журнал загрузки превышает допустимый размер.");
            }
        }

        var backups = Path.Combine(stage, "backups");
        if (Directory.Exists(backups) && Directory.EnumerateFileSystemEntries(backups).Any())
            throw new InvalidDataException(
                "Найден резервный JAR без журнала. Автоматическое восстановление небезопасно; файл сохранён.");

        var downloads = Path.Combine(stage, "downloads");
        if (Directory.Exists(downloads))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(downloads))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new UnauthorizedAccessException(
                        "Каталог загрузок без журнала содержит папку или ссылку; данные сохранены.");

                var name = Path.GetFileName(entry);
                var isJar = name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
                var isPartialJar = name.EndsWith(".jar.download", StringComparison.OrdinalIgnoreCase);
                if (!isJar && !isPartialJar)
                    throw new InvalidDataException(
                        "В каталоге загрузок без журнала найден неизвестный файл; он сохранён: " + name);

                if (new FileInfo(entry).Length > MaximumModBytes)
                    throw new InvalidDataException(
                        "Временный файл загрузки превышает допустимый размер; он сохранён: " + name);
            }
        }

        DeleteStagingDirectorySafely(stage);
    }

    private static void ValidateJournal(
        ModrinthUpdateTransactionJournal journal,
        string expectedMinecraftVersion,
        string expectedLoader)
    {
        if (journal.SchemaVersion != CurrentSchemaVersion)
            throw new NotSupportedException("Версия журнала транзакции не поддерживается.");

        RequiredText(journal.MinecraftVersion, "MinecraftVersion", 128);
        var normalizedJournalLoader = NormalizeLoader(journal.Loader);
        if (normalizedJournalLoader is not ("fabric" or "forge" or "neoforge" or "quilt"))
            throw new InvalidDataException("Журнал содержит неизвестный загрузчик.");

        if (!string.Equals(journal.MinecraftVersion, expectedMinecraftVersion.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(normalizedJournalLoader, NormalizeLoader(expectedLoader), StringComparison.Ordinal))
            throw new InvalidDataException("Журнал транзакции относится к другой версии Minecraft или загрузчику.");

        RequiredText(journal.ProjectId, "ProjectId", 128);
        RequiredText(journal.OldVersionId, "OldVersionId", 128);
        RequiredText(journal.OldVersionNumber, "OldVersionNumber", 128);
        RequiredText(journal.NewVersionId, "NewVersionId", 128);
        ValidateJarFileName(journal.OldFileName);
        ValidateSha512(journal.OldSha512);

        if (!string.Equals(journal.BackupFileName, DefaultBackupFileName, StringComparison.Ordinal))
            throw new InvalidDataException("Журнал содержит неожиданное имя резервного файла.");
        if (string.Equals(journal.OldVersionId, journal.NewVersionId, StringComparison.Ordinal))
            throw new InvalidDataException("Журнал не содержит изменения версии проекта.");

        if (journal.NewFiles is null ||
            journal.NewFiles.Count is < 1 or > MaximumFilesPerTransaction)
            throw new InvalidDataException("Количество файлов в журнале транзакции недопустимо.");

        var projectIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootFiles = 0;
        foreach (var file in journal.NewFiles)
        {
            ArgumentNullException.ThrowIfNull(file);
            RequiredText(file.ProjectId, "NewFiles.ProjectId", 128);
            RequiredText(file.VersionId, "NewFiles.VersionId", 128);
            RequiredText(file.VersionNumber, "NewFiles.VersionNumber", 128);
            ValidateJarFileName(file.FileName);
            ValidateSha512(file.Sha512);

            if (!projectIds.Add(file.ProjectId))
                throw new InvalidDataException("В журнале повторяется ID проекта.");
            if (!fileNames.Add(file.FileName))
                throw new InvalidDataException("В журнале повторяется имя JAR-файла.");

            if (string.Equals(file.ProjectId, journal.ProjectId, StringComparison.OrdinalIgnoreCase))
            {
                rootFiles++;
                if (file.InstalledAsDependency ||
                    !string.Equals(file.VersionId, journal.NewVersionId, StringComparison.Ordinal))
                    throw new InvalidDataException("Данные корневого проекта в журнале не согласованы.");
            }
            else if (!file.InstalledAsDependency)
            {
                throw new InvalidDataException("Зависимость в журнале не имеет признака зависимости.");
            }
        }

        if (rootFiles != 1)
            throw new InvalidDataException("В журнале должен быть ровно один файл обновляемого проекта.");
    }

    private static void ValidateJarFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Length > 240 ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            fileName.Contains('/') || fileName.Contains('\\') ||
            fileName.EndsWith(' ') || fileName.EndsWith('.') ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(Path.GetExtension(fileName), ".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Журнал содержит небезопасное имя JAR-файла.");

        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (new[]
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            }.Contains(stem, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Журнал содержит зарезервированное Windows-имя JAR-файла.");
    }

    private static void ValidateSha512(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length != 128 || !value.All(Uri.IsHexDigit))
            throw new InvalidDataException("Журнал содержит некорректный SHA-512.");
    }

    private static string RequiredText(string? value, string field, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength)
            throw new InvalidDataException("Журнал содержит некорректное поле " + field + ".");
        return value;
    }

    private static async Task VerifyFileAsync(
        string path, string expectedSha512, CancellationToken cancellationToken)
    {
        var hash = await ComputeFileSha512Async(path, cancellationToken);
        if (!CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(hash),
            Convert.FromHexString(expectedSha512)))
            throw new CryptographicException("SHA-512 файла транзакции не совпадает с журналом: " + path);
    }

    private static async Task<string> ComputeFileSha512Async(
        string path, CancellationToken cancellationToken)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new UnauthorizedAccessException("Файл транзакции не может быть папкой или ссылкой: " + path);

        var info = new FileInfo(path);
        if (info.Length <= 0 || info.Length > MaximumModBytes)
            throw new InvalidDataException("Размер JAR в транзакции недопустим: " + path);

        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var actual = await SHA512.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(actual).ToLowerInvariant();
    }

    private static async Task<bool> HasExpectedHashAsync(string path, string expectedSha512)
    {
        if (!EntryExists(path))
            return false;

        var actual = await ComputeFileSha512Async(path, CancellationToken.None);
        return CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(actual),
            Convert.FromHexString(expectedSha512));
    }

    private static void DeleteStagingDirectorySafely(string stage)
    {
        EnsureNoReparsePoints(stage);
        Directory.Delete(stage, recursive: true);
    }

    private static void EnsureNoReparsePoints(string directory)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException(
                        "NovaCraft не удаляет временную папку, содержащую ссылку: " + entry);
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
            }
        }
    }

    private static void EnsureOwnedStagingDirectory(string stage)
    {
        if (!IsOwnedStagingDirectory(stage) || !Directory.Exists(stage))
            throw new InvalidDataException("Путь не является временной папкой обновления NovaCraft.");
        RejectReparsePoint(stage, "Временная папка обновления не может быть ссылкой.");
    }

    private static bool IsOwnedStagingDirectory(string stage)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(stage));
        if (!name.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase))
            return false;
        var suffix = name[StagingPrefix.Length..];
        return Guid.TryParseExact(suffix, "N", out _);
    }

    private static string SafeCombine(string root, string fileName)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = fullRoot + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, fileName));
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь журнала вышел за пределы ожидаемой папки.");
        return fullPath;
    }

    private static bool EntryExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void RejectReparsePoint(string path, string error)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException(error);
    }

    private static string NormalizeLoader(string? loader) =>
        loader?.Trim().ToLowerInvariant() ?? "";
}
