using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NovaCraft.Services;

public sealed record CurseForgeInstalledMod(
    int ModId,
    int FileId,
    string DisplayName,
    string VersionLabel,
    string FileName,
    long Size,
    string Sha1,
    DateTimeOffset? FileDateUtc);

public sealed class CurseForgeInstalledModManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string MinecraftVersion { get; set; } = string.Empty;
    public string Loader { get; set; } = string.Empty;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<CurseForgeInstalledMod> Mods { get; set; } = new();
}

public enum CurseForgeManagedFileState
{
    Verified,
    Missing,
    Modified,
    Unsafe
}

public sealed record CurseForgeManagedModInfo(
    CurseForgeInstalledMod Mod,
    CurseForgeManagedFileState State,
    string Detail);

public sealed record CurseForgeModRemovalResult(
    CurseForgeInstalledMod Mod,
    bool ManifestEntryRemoved,
    bool FileDeleted,
    string? Warning);

/// <summary>
/// Tracks only CurseForge files that NovaCraft downloaded, verified and committed.
/// Files found in mods/ without a matching manifest record are never claimed,
/// overwritten or removed by this store.
/// </summary>
public static class CurseForgeModManifestStore
{
    public const string ManifestFileName = "novacraft-curseforge.json";

    private const int CurrentSchemaVersion = 1;
    private const int MaximumManifestBytes = 2 * 1024 * 1024;
    private const int MaximumTrackedMods = 4096;
    private const long MaximumModBytes = 250L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        MaxDepth = 32,
        PropertyNameCaseInsensitive = true
    };

    public static string GetManifestPath(string modsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        return Path.Combine(Path.GetFullPath(modsDirectory), ManifestFileName);
    }

    public static CurseForgeInstalledModManifest Load(
        string modsDirectory,
        string minecraftVersion,
        string loader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);

        var root = Path.GetFullPath(modsDirectory);
        var normalizedLoader = NormalizeLoader(loader);
        if (!Directory.Exists(root))
            return CreateEmpty(minecraftVersion, normalizedLoader);

        RejectReparsePoint(root, "Папка mods не может быть ссылкой при чтении манифеста.");

        var path = GetManifestPath(root);
        if (!EntryExists(path))
            return CreateEmpty(minecraftVersion, normalizedLoader);

        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Directory) != 0)
            throw new InvalidDataException("Путь манифеста CurseForge занят папкой.");

        RejectReparsePoint(path, "Файл манифеста CurseForge не может быть ссылкой.");

        var info = new FileInfo(path);
        if (info.Length is <= 0 or > MaximumManifestBytes)
            throw new InvalidDataException("Размер манифеста CurseForge недопустим.");

        CurseForgeInstalledModManifest manifest;
        using (var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            16 * 1024, FileOptions.SequentialScan))
        {
            manifest = JsonSerializer.Deserialize<CurseForgeInstalledModManifest>(stream, JsonOptions)
                ?? throw new InvalidDataException("Манифест CurseForge пуст.");
        }

        Validate(manifest);

        if (!string.Equals(
                manifest.MinecraftVersion.Trim(),
                minecraftVersion.Trim(),
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                manifest.Loader,
                normalizedLoader,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "Манифест CurseForge относится к другой версии Minecraft или загрузчику. " +
                "Он не будет автоматически объединён с текущей сборкой.");
        }

        return manifest;
    }

    public static void SaveAtomic(
        string modsDirectory,
        CurseForgeInstalledModManifest manifest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentNullException.ThrowIfNull(manifest);

        var root = Path.GetFullPath(modsDirectory);
        Directory.CreateDirectory(root);
        RejectReparsePoint(root, "Папка mods не может быть ссылкой при сохранении манифеста.");

        manifest.Loader = NormalizeLoader(manifest.Loader);
        Validate(manifest);

        var path = GetManifestPath(root);
        if (EntryExists(path))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) != 0)
                throw new InvalidDataException("Путь манифеста CurseForge занят папкой.");
            RejectReparsePoint(path, "Файл манифеста CurseForge не может быть ссылкой.");
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
        if (bytes.Length is 0 or > MaximumManifestBytes)
            throw new InvalidDataException("Размер сериализованного манифеста CurseForge недопустим.");

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                16 * 1024, FileOptions.WriteThrough))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static IReadOnlyDictionary<int, CurseForgeInstalledMod> GetInstalledByModId(
        CurseForgeInstalledModManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Validate(manifest);

        return manifest.Mods.ToDictionary(item => item.ModId);
    }

    public static void Upsert(
        CurseForgeInstalledModManifest manifest,
        IEnumerable<CurseForgeInstalledMod> additions)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(additions);
        Validate(manifest);

        var byModId = manifest.Mods.ToDictionary(item => item.ModId);
        var byFileName = manifest.Mods.ToDictionary(
            item => item.FileName,
            StringComparer.OrdinalIgnoreCase);

        foreach (var addition in additions)
        {
            ArgumentNullException.ThrowIfNull(addition);
            ValidateRecord(addition);

            var normalized = addition with
            {
                Sha1 = addition.Sha1.ToUpperInvariant(),
                DisplayName = addition.DisplayName.Trim(),
                VersionLabel = addition.VersionLabel.Trim()
            };

            if (byModId.TryGetValue(normalized.ModId, out var existing))
            {
                if (existing.FileId != normalized.FileId)
                {
                    throw new InvalidOperationException(
                        "Мод CurseForge #" + normalized.ModId +
                        " уже установлен с другим file ID. Автоматическая замена запрещена; " +
                        "сначала требуется отдельная проверенная операция обновления.");
                }

                if (existing != normalized)
                {
                    throw new InvalidDataException(
                        "Метаданные уже установленного CurseForge file ID изменились неожиданным образом.");
                }

                continue;
            }

            if (byFileName.TryGetValue(normalized.FileName, out var sameName))
            {
                throw new InvalidDataException(
                    "Имя JAR уже принадлежит CurseForge-моду #" + sameName.ModId +
                    ": " + normalized.FileName);
            }

            manifest.Mods.Add(normalized);
            byModId.Add(normalized.ModId, normalized);
            byFileName.Add(normalized.FileName, normalized);
        }

        manifest.UpdatedUtc = DateTimeOffset.UtcNow;
        Validate(manifest);
    }

    public static void ReplaceManagedMod(
        CurseForgeInstalledModManifest manifest,
        CurseForgeInstalledMod expectedCurrent,
        CurseForgeInstalledMod replacement)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(expectedCurrent);
        ArgumentNullException.ThrowIfNull(replacement);
        Validate(manifest);

        if (expectedCurrent.ModId != replacement.ModId)
            throw new InvalidOperationException("Обновление не может менять CurseForge mod ID.");

        var index = manifest.Mods.FindIndex(item => item.ModId == expectedCurrent.ModId);
        if (index < 0)
            throw new InvalidOperationException("Текущий CurseForge-мод отсутствует в манифесте.");

        if (manifest.Mods[index] != expectedCurrent)
            throw new InvalidOperationException(
                "Запись CurseForge изменилась после проверки. Повтори проверку обновлений.");

        ValidateRecord(replacement);
        var normalized = replacement with
        {
            Sha1 = replacement.Sha1.ToUpperInvariant(),
            DisplayName = replacement.DisplayName.Trim(),
            VersionLabel = replacement.VersionLabel.Trim()
        };

        for (var otherIndex = 0; otherIndex < manifest.Mods.Count; otherIndex++)
        {
            if (otherIndex == index)
                continue;

            if (string.Equals(
                manifest.Mods[otherIndex].FileName,
                normalized.FileName,
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "Новое имя JAR уже принадлежит другому управляемому CurseForge-моду: " +
                    normalized.FileName);
            }
        }

        manifest.Mods[index] = normalized;
        manifest.UpdatedUtc = DateTimeOffset.UtcNow;
        Validate(manifest);
    }

    public static bool EntryExists(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    public static async Task VerifyManagedFilesAsync(
        string modsDirectory,
        CurseForgeInstalledModManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentNullException.ThrowIfNull(manifest);
        Validate(manifest);

        var root = Path.GetFullPath(modsDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Папка mods не найдена: " + root);

        RejectReparsePoint(root, "Папка mods не может быть ссылкой при проверке CurseForge-модов.");

        foreach (var record in manifest.Mods)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var path = SafeCombine(root, record.FileName);
            if (!EntryExists(path))
                throw new FileNotFoundException(
                    "Управляемый CurseForge JAR отсутствует. Запись манифеста сохранена: " + record.FileName,
                    path);

            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0
                || (attributes & FileAttributes.Directory) != 0)
            {
                throw new SecurityException(
                    "Управляемый CurseForge JAR не может быть ссылкой или папкой: " + record.FileName);
            }

            var info = new FileInfo(path);
            if (info.Length != record.Size)
                throw new InvalidDataException(
                    "Размер управляемого CurseForge JAR изменился: " + record.FileName);

            byte[] actual;
            await using (var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                actual = await SHA1.HashDataAsync(stream, cancellationToken);
            }

            if (!CryptographicOperations.FixedTimeEquals(
                    actual,
                    Convert.FromHexString(record.Sha1)))
            {
                throw new CryptographicException(
                    "SHA-1 управляемого CurseForge JAR не совпадает с манифестом: " + record.FileName);
            }
        }
    }

    /// <summary>
    /// Rollback helper: removes a newly committed JAR only when its bytes still
    /// match the SHA-1 recorded by the operation. Modified files are preserved.
    /// </summary>
    public static async Task<bool> DeleteIfHashMatchesAsync(
        string modsDirectory,
        CurseForgeInstalledMod record,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentNullException.ThrowIfNull(record);
        ValidateRecord(record);

        var root = Path.GetFullPath(modsDirectory);
        if (!Directory.Exists(root))
            return true;

        RejectReparsePoint(root, "Папка mods не может быть ссылкой при откате CurseForge-установки.");

        var path = SafeCombine(root, record.FileName);
        if (!EntryExists(path))
            return true;

        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0
            || (attributes & FileAttributes.Directory) != 0)
        {
            throw new SecurityException(
                "Откат CurseForge не удаляет ссылки или папки: " + record.FileName);
        }

        var info = new FileInfo(path);
        if (info.Length != record.Size)
            return false;

        byte[] actual;
        await using (var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            actual = await SHA1.HashDataAsync(stream, cancellationToken);
        }

        if (!CryptographicOperations.FixedTimeEquals(
                actual,
                Convert.FromHexString(record.Sha1)))
            return false;

        File.Delete(path);
        return true;
    }

    public static async Task<IReadOnlyList<CurseForgeManagedModInfo>> InspectAsync(
        string modsDirectory,
        string minecraftVersion,
        string loader,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        var manifest = Load(modsDirectory, minecraftVersion, loader);
        var root = Path.GetFullPath(modsDirectory);

        var results = new List<CurseForgeManagedModInfo>(manifest.Mods.Count);
        foreach (var record in manifest.Mods.OrderBy(
            item => item.DisplayName,
            StringComparer.CurrentCultureIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await InspectRecordAsync(root, record, cancellationToken));
        }

        return results;
    }

    /// <summary>
    /// Removes one CurseForge ownership record. A verified JAR is moved to a
    /// same-volume staging folder before the manifest is committed. It is
    /// permanently deleted only after that commit succeeds. Changed or unsafe
    /// files are never deleted.
    /// </summary>
    public static async Task<CurseForgeModRemovalResult?> RemoveAsync(
        string modsDirectory,
        string minecraftVersion,
        string loader,
        int modId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        if (modId <= 0)
            throw new ArgumentOutOfRangeException(nameof(modId));

        await ModrinthModFileOperationGate.Gate.WaitAsync(cancellationToken);
        try
        {
            var root = Path.GetFullPath(modsDirectory);
            var manifest = Load(root, minecraftVersion, loader);
            var record = manifest.Mods.SingleOrDefault(item => item.ModId == modId);
            if (record is null)
                return null;

            var inspection = await InspectRecordAsync(root, record, cancellationToken);
            string? stagingDirectory = null;
            string? stagedFile = null;
            var staged = false;

            if (inspection.State == CurseForgeManagedFileState.Verified)
            {
                stagingDirectory = Path.Combine(
                    root,
                    ".novacraft-curseforge-remove-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stagingDirectory);

                var sourcePath = SafeCombine(root, record.FileName);
                stagedFile = Path.Combine(stagingDirectory, record.FileName);

                try
                {
                    File.Move(sourcePath, stagedFile, overwrite: false);
                    staged = true;

                    var stagedInspection = await InspectSingleFileAsync(
                        stagedFile, record, cancellationToken);
                    if (stagedInspection.State != CurseForgeManagedFileState.Verified)
                    {
                        RestoreStagedFile(stagedFile, sourcePath);
                        staged = false;
                        throw new InvalidDataException(
                            "Содержимое CurseForge JAR изменилось во время удаления. " +
                            "Файл восстановлен и запись не изменена.");
                    }
                }
                catch
                {
                    if (staged && File.Exists(stagedFile))
                    {
                        try
                        {
                            RestoreStagedFile(stagedFile, sourcePath);
                            staged = false;
                        }
                        catch (Exception restoreError)
                        {
                            throw new IOException(
                                "Не удалось восстановить JAR после остановки удаления. " +
                                "Временное расположение: " + stagedFile,
                                restoreError);
                        }
                    }

                    throw;
                }
            }

            manifest.Mods.RemoveAll(item => item.ModId == modId);
            manifest.UpdatedUtc = DateTimeOffset.UtcNow;

            try
            {
                SaveAtomic(root, manifest);
            }
            catch
            {
                if (staged && !string.IsNullOrWhiteSpace(stagedFile))
                {
                    var originalPath = SafeCombine(root, record.FileName);
                    if (!EntryExists(originalPath))
                    {
                        try
                        {
                            RestoreStagedFile(stagedFile, originalPath);
                            staged = false;
                        }
                        catch (Exception restoreError)
                        {
                            throw new IOException(
                                "Не удалось сохранить манифест и восстановить исходный JAR. " +
                                "Файл сохранён во временной папке: " + stagedFile,
                                restoreError);
                        }
                    }
                    else
                    {
                        throw new IOException(
                            "Манифест не изменён. Исходный путь занят другим файлом; " +
                            "проверенный JAR сохранён во временной папке: " + stagedFile);
                    }
                }

                throw;
            }

            string? warning = null;
            var fileDeleted = false;

            if (staged && !string.IsNullOrWhiteSpace(stagedFile))
            {
                try
                {
                    File.Delete(stagedFile);
                    fileDeleted = true;
                    if (!string.IsNullOrWhiteSpace(stagingDirectory)
                        && Directory.Exists(stagingDirectory))
                        Directory.Delete(stagingDirectory, recursive: false);
                }
                catch (Exception cleanupError) when (
                    cleanupError is IOException or UnauthorizedAccessException)
                {
                    warning =
                        "Запись CurseForge удалена, но временный проверенный JAR не удалось окончательно удалить: " +
                        stagedFile + ". " + cleanupError.Message;
                }
            }
            else if (inspection.State is CurseForgeManagedFileState.Modified or CurseForgeManagedFileState.Unsafe)
            {
                warning =
                    "Запись CurseForge удалена из манифеста, но файл оставлен на диске, " +
                    "поскольку он изменён или небезопасен. Проверь вручную: " + record.FileName;
            }

            return new CurseForgeModRemovalResult(
                record,
                ManifestEntryRemoved: true,
                FileDeleted: fileDeleted,
                Warning: warning);
        }
        finally
        {
            ModrinthModFileOperationGate.Gate.Release();
        }
    }

    private static async Task<CurseForgeManagedModInfo> InspectRecordAsync(
        string root,
        CurseForgeInstalledMod record,
        CancellationToken cancellationToken)
    {
        try
        {
            var path = SafeCombine(root, record.FileName);
            if (!EntryExists(path))
                return new CurseForgeManagedModInfo(
                    record,
                    CurseForgeManagedFileState.Missing,
                    "Файл отсутствует; запись сохранена до решения пользователя.");

            return await InspectSingleFileAsync(path, record, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new CurseForgeManagedModInfo(
                record,
                CurseForgeManagedFileState.Unsafe,
                ex.Message);
        }
    }

    private static async Task<CurseForgeManagedModInfo> InspectSingleFileAsync(
        string path,
        CurseForgeInstalledMod record,
        CancellationToken cancellationToken)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0
            || (attributes & FileAttributes.Directory) != 0)
        {
            return new CurseForgeManagedModInfo(
                record,
                CurseForgeManagedFileState.Unsafe,
                "Путь указывает на ссылку или папку, а не на обычный JAR.");
        }

        var info = new FileInfo(path);
        if (info.Length != record.Size)
        {
            return new CurseForgeManagedModInfo(
                record,
                CurseForgeManagedFileState.Modified,
                "Размер на диске не совпадает с манифестом.");
        }

        byte[] actual;
        await using (var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            actual = await SHA1.HashDataAsync(stream, cancellationToken);
        }

        if (!CryptographicOperations.FixedTimeEquals(
            actual,
            Convert.FromHexString(record.Sha1)))
        {
            return new CurseForgeManagedModInfo(
                record,
                CurseForgeManagedFileState.Modified,
                "SHA-1 на диске не совпадает с официальным хешем файла.");
        }

        return new CurseForgeManagedModInfo(
            record,
            CurseForgeManagedFileState.Verified,
            "Размер и SHA-1 совпадают с манифестом CurseForge.");
    }

    private static void RestoreStagedFile(string stagedFile, string originalPath)
    {
        if (EntryExists(originalPath))
            throw new IOException(
                "Исходное имя JAR уже занято; автоматическое восстановление не перезаписывает существующий файл.");

        File.Move(stagedFile, originalPath, overwrite: false);
        var directory = Path.GetDirectoryName(stagedFile);
        if (!string.IsNullOrWhiteSpace(directory)
            && Directory.Exists(directory)
            && !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            Directory.Delete(directory, recursive: false);
        }
    }

    private static CurseForgeInstalledModManifest CreateEmpty(
        string minecraftVersion,
        string loader) =>
        new()
        {
            MinecraftVersion = minecraftVersion.Trim(),
            Loader = NormalizeLoader(loader)
        };

    private static void Validate(CurseForgeInstalledModManifest manifest)
    {
        if (manifest.SchemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException(
                "Версия схемы манифеста CurseForge не поддерживается: " + manifest.SchemaVersion);

        if (string.IsNullOrWhiteSpace(manifest.MinecraftVersion)
            || manifest.MinecraftVersion.Length > 128)
            throw new InvalidDataException("Версия Minecraft в манифесте CurseForge недопустима.");

        manifest.Loader = NormalizeLoader(manifest.Loader);

        if (manifest.Mods is null || manifest.Mods.Count > MaximumTrackedMods)
            throw new InvalidDataException("Количество CurseForge-модов в манифесте недопустимо.");

        var modIds = new HashSet<int>();
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in manifest.Mods)
        {
            if (mod is null)
                throw new InvalidDataException("Манифест CurseForge содержит пустую запись.");
            ValidateRecord(mod);

            if (!modIds.Add(mod.ModId))
                throw new InvalidDataException("Манифест CurseForge содержит повторный mod ID: " + mod.ModId);
            if (!fileNames.Add(mod.FileName))
                throw new InvalidDataException("Манифест CurseForge содержит повторное имя JAR: " + mod.FileName);
        }
    }

    private static void ValidateRecord(CurseForgeInstalledMod record)
    {
        if (record.ModId <= 0 || record.FileId <= 0)
            throw new InvalidDataException("Манифест CurseForge содержит некорректный mod ID или file ID.");

        if (string.IsNullOrWhiteSpace(record.DisplayName) || record.DisplayName.Length > 256)
            throw new InvalidDataException("Имя CurseForge-мода в манифесте недопустимо.");

        if (string.IsNullOrWhiteSpace(record.VersionLabel) || record.VersionLabel.Length > 256)
            throw new InvalidDataException("Версия CurseForge-файла в манифесте недопустима.");

        if (string.IsNullOrWhiteSpace(record.FileName)
            || record.FileName.Length > 180
            || record.FileName is "." or ".."
            || !string.Equals(Path.GetFileName(record.FileName), record.FileName, StringComparison.Ordinal)
            || record.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || record.FileName.EndsWith(' ')
            || record.FileName.EndsWith('.')
            || !record.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Манифест CurseForge содержит небезопасное имя JAR.");
        }

        var stem = Path.GetFileNameWithoutExtension(record.FileName);
        if (IsReservedWindowsName(stem))
            throw new InvalidDataException("Манифест CurseForge содержит зарезервированное имя файла.");

        if (record.Size is <= 0 or > MaximumModBytes)
            throw new InvalidDataException("Манифест CurseForge содержит недопустимый размер JAR.");

        if (record.Sha1 is null
            || record.Sha1.Length != 40
            || !record.Sha1.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("Манифест CurseForge содержит некорректный SHA-1.");
        }
    }

    private static bool IsReservedWindowsName(string stem)
    {
        var value = stem.TrimEnd(' ', '.');
        if (value.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || value.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || value.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || value.Equals("NUL", StringComparison.OrdinalIgnoreCase))
            return true;

        if (value.Length == 4
            && (value.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && value[3] is >= '1' and <= '9')
            return true;

        return false;
    }

    private static string NormalizeLoader(string loader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);
        var normalized = loader.Trim().ToLowerInvariant();
        if (normalized is not ("fabric" or "forge" or "neoforge" or "quilt"))
            throw new InvalidDataException("Загрузчик в манифесте CurseForge не поддерживается: " + normalized);
        return normalized;
    }

    private static string SafeCombine(string root, string fileName)
    {
        var fullRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(fullRoot, fileName));
        if (!path.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь CurseForge JAR выходит за папку mods.");
        return path;
    }

    private static void RejectReparsePoint(string path, string error)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new SecurityException(error);
    }
}
