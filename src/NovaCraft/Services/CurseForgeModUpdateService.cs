using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace NovaCraft.Services;

public sealed record CurseForgeModUpdatePlan(
    CurseForgeInstalledMod Current,
    CurseForgeInstalledMod Candidate,
    IReadOnlyList<int> MissingRequiredDependencies,
    IReadOnlyList<int> InstalledIncompatibilities)
{
    public bool CanApply =>
        MissingRequiredDependencies.Count == 0 &&
        InstalledIncompatibilities.Count == 0;
}

public sealed record CurseForgeModUpdateResult(
    CurseForgeInstalledMod Previous,
    CurseForgeInstalledMod Updated,
    string? CleanupWarning);

public static class CurseForgeModUpdateService
{
    private const int PageSize = 50;
    private const int MaximumPages = 3;
    private const long MaximumModBytes = 250L * 1024 * 1024;

    public static async Task<IReadOnlyList<CurseForgeModUpdatePlan>> CheckAsync(
        CurseForgeApiClient api,
        string apiKey,
        string modsDirectory,
        string minecraftVersion,
        string loader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);

        List<CurseForgeInstalledMod> installedMods;
        await ModrinthModFileOperationGate.Gate.WaitAsync(cancellationToken);
        try
        {
            var manifest = CurseForgeModManifestStore.Load(
                modsDirectory, minecraftVersion, loader);
            await CurseForgeModManifestStore.VerifyManagedFilesAsync(
                modsDirectory, manifest, cancellationToken);
            installedMods = manifest.Mods.ToList();
        }
        finally
        {
            ModrinthModFileOperationGate.Gate.Release();
        }

        if (installedMods.Count == 0)
            return Array.Empty<CurseForgeModUpdatePlan>();

        var installedIds = installedMods.Select(item => item.ModId).ToHashSet();
        var plans = new List<CurseForgeModUpdatePlan>();

        foreach (var installed in installedMods)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var availableFiles = new List<JsonObject>();
            for (var page = 0; page < MaximumPages; page++)
            {
                var files = await api.GetModFilesAsync(
                    apiKey,
                    installed.ModId,
                    minecraftVersion,
                    loader,
                    index: page * PageSize,
                    pageSize: PageSize,
                    cancellationToken);

                var pageItems = files.OfType<JsonObject>().ToList();
                availableFiles.AddRange(pageItems);
                if (pageItems.Count < PageSize)
                    break;
            }

            var candidates = new List<CurseForgeInstalledMod>();
            foreach (var file in availableFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!IsAvailableStableJarForVersion(file, minecraftVersion))
                    continue;

                var fileId = ReadPositiveInt(file["id"]);
                if (fileId <= 0 || fileId == installed.FileId)
                    continue;

                var candidate = TryCreateRecord(
                    file,
                    installed.ModId,
                    installed.DisplayName);

                if (candidate?.FileDateUtc is not DateTimeOffset candidateDate)
                    continue;

                if (installed.FileDateUtc is not DateTimeOffset currentDate
                    || candidateDate <= currentDate)
                    continue;

                candidates.Add(candidate);
            }

            var newest = candidates
                .OrderByDescending(item => item.FileDateUtc ?? DateTimeOffset.MinValue)
                .ThenByDescending(item => item.FileId)
                .FirstOrDefault();

            if (newest is null)
                continue;

            var fileJson = availableFiles.First(file =>
                ReadPositiveInt(file["id"]) == newest.FileId);

            var blockers = ReadDependencyBlockers(
                fileJson,
                installed.ModId,
                installedIds);

            plans.Add(new CurseForgeModUpdatePlan(
                installed,
                newest,
                blockers.MissingRequired,
                blockers.Conflicts));
        }

        return plans
            .OrderBy(item => item.Current.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public static async Task<CurseForgeModUpdateResult> ApplyAsync(
        CurseForgeApiClient api,
        HttpClient downloadHttp,
        string apiKey,
        string modsDirectory,
        string minecraftVersion,
        string loader,
        CurseForgeModUpdatePlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(downloadHttp);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentNullException.ThrowIfNull(plan);

        if (!plan.CanApply)
        {
            throw new InvalidOperationException(
                "Обновление заблокировано: обязательные зависимости отсутствуют или новый файл " +
                "несовместим с уже установленными CurseForge-модами.");
        }

        await ModrinthModFileOperationGate.Gate.WaitAsync(cancellationToken);

        string? stagingDirectory = null;
        string? backupFile = null;
        var oldFileStaged = false;
        var newFileCommitted = false;
        var manifestCommitted = false;

        try
        {
            var root = Path.GetFullPath(modsDirectory);
            var manifest = CurseForgeModManifestStore.Load(
                root, minecraftVersion, loader);

            await CurseForgeModManifestStore.VerifyManagedFilesAsync(
                root, manifest, cancellationToken);

            var current = manifest.Mods.SingleOrDefault(item =>
                item.ModId == plan.Current.ModId);

            if (current is null || current != plan.Current)
            {
                throw new InvalidOperationException(
                    "Манифест CurseForge изменился после проверки обновлений. " +
                    "Запусти проверку повторно.");
            }

            var fileJson = await api.GetModFileAsync(
                apiKey,
                current.ModId,
                plan.Candidate.FileId,
                cancellationToken);

            var refreshedCandidate = TryCreateRecord(
                fileJson,
                current.ModId,
                current.DisplayName);

            if (refreshedCandidate is null || refreshedCandidate != plan.Candidate)
            {
                throw new InvalidDataException(
                    "Метаданные обновления CurseForge изменились после проверки. " +
                    "Запусти проверку повторно.");
            }

            if (!IsAvailableStableJarForVersion(fileJson, minecraftVersion))
            {
                throw new InvalidDataException(
                    "Кандидат больше не является доступным стабильным JAR для выбранной версии Minecraft.");
            }

            var installedIds = manifest.Mods.Select(item => item.ModId).ToHashSet();
            var blockers = ReadDependencyBlockers(
                fileJson,
                current.ModId,
                installedIds);

            if (blockers.MissingRequired.Count > 0 || blockers.Conflicts.Count > 0)
            {
                throw new InvalidOperationException(
                    "Обновление содержит новые обязательные зависимости или конфликты. " +
                    "Автоматическая замена остановлена.");
            }

            CurseForgeModManifestStore.ReplaceManagedMod(
                manifest,
                current,
                refreshedCandidate);

            var downloadUri = await api.GetDownloadUrlAsync(
                apiKey,
                current.ModId,
                refreshedCandidate.FileId,
                cancellationToken);

            var targetPath = SafeCombine(root, refreshedCandidate.FileName);
            var currentPath = SafeCombine(root, current.FileName);
            var sameFileName = string.Equals(
                current.FileName,
                refreshedCandidate.FileName,
                StringComparison.OrdinalIgnoreCase);

            if (!sameFileName && CurseForgeModManifestStore.EntryExists(targetPath))
            {
                throw new IOException(
                    "Имя нового JAR уже занято файлом, который не принадлежит этому обновлению: " +
                    refreshedCandidate.FileName);
            }

            stagingDirectory = Path.Combine(
                root,
                ".novacraft-curseforge-update-" + Guid.NewGuid().ToString("N"));

            var downloadDirectory = Path.Combine(stagingDirectory, "download");
            var backupDirectory = Path.Combine(stagingDirectory, "backup");
            Directory.CreateDirectory(downloadDirectory);
            Directory.CreateDirectory(backupDirectory);

            var stagedDownload = Path.Combine(
                downloadDirectory,
                refreshedCandidate.FileName);

            backupFile = Path.Combine(
                backupDirectory,
                "previous-" + current.FileId.ToString(CultureInfo.InvariantCulture) + "-" +
                current.FileName);

            await CurseForgePackService.DownloadFileAsync(
                downloadHttp,
                apiKey,
                downloadUri,
                downloadDirectory,
                refreshedCandidate.FileName,
                refreshedCandidate.Size,
                refreshedCandidate.Sha1,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (!await VerifyFileAsync(currentPath, current, cancellationToken))
            {
                throw new CryptographicException(
                    "Текущий JAR изменился во время подготовки обновления. Он оставлен без изменений.");
            }

            File.Move(currentPath, backupFile, overwrite: false);
            oldFileStaged = true;

            if (!await VerifyFileAsync(backupFile, current, cancellationToken))
            {
                RestoreFileIfSafe(backupFile, currentPath);
                oldFileStaged = false;
                throw new CryptographicException(
                    "Контрольная сумма резервной копии не совпала. Старый JAR восстановлен.");
            }

            File.Move(stagedDownload, targetPath, overwrite: false);
            newFileCommitted = true;

            CurseForgeModManifestStore.SaveAtomic(root, manifest);
            manifestCommitted = true;

            string? cleanupWarning = null;
            try
            {
                if (!await VerifyFileAsync(backupFile, current, CancellationToken.None))
                {
                    cleanupWarning =
                        "Обновление сохранено, но резервная копия изменилась и оставлена: " +
                        backupFile;
                }
                else
                {
                    File.Delete(backupFile);
                    oldFileStaged = false;

                    if (Directory.Exists(stagingDirectory))
                        Directory.Delete(stagingDirectory, recursive: true);
                }
            }
            catch (Exception cleanupError) when (
                cleanupError is IOException or UnauthorizedAccessException)
            {
                cleanupWarning =
                    "Обновление сохранено, но резервную копию старого JAR не удалось удалить: " +
                    backupFile + ". " + cleanupError.Message;
            }

            return new CurseForgeModUpdateResult(
                current,
                refreshedCandidate,
                cleanupWarning);
        }
        catch (Exception updateError)
        {
            if (manifestCommitted)
                throw;

            var root = Path.GetFullPath(modsDirectory);
            var recoveryIssues = new List<string>();

            if (newFileCommitted)
            {
                try
                {
                    var deleted = await CurseForgeModManifestStore.DeleteIfHashMatchesAsync(
                        root,
                        plan.Candidate,
                        CancellationToken.None);

                    if (!deleted)
                    {
                        recoveryIssues.Add(
                            "Новый JAR изменился после перемещения и оставлен на месте: " +
                            plan.Candidate.FileName);
                    }
                }
                catch (Exception rollbackError)
                {
                    recoveryIssues.Add(
                        "Не удалось безопасно удалить новый JAR " +
                        plan.Candidate.FileName + ": " + rollbackError.Message);
                }
            }

            if (oldFileStaged && !string.IsNullOrWhiteSpace(backupFile))
            {
                var currentPath = SafeCombine(root, plan.Current.FileName);
                if (!CurseForgeModManifestStore.EntryExists(currentPath))
                {
                    try
                    {
                        if (!await VerifyFileAsync(
                            backupFile,
                            plan.Current,
                            CancellationToken.None))
                        {
                            throw new CryptographicException(
                                "Резервная копия больше не совпадает с исходным JAR.");
                        }

                        RestoreFileIfSafe(backupFile, currentPath);
                        oldFileStaged = false;
                    }
                    catch (Exception restoreError)
                    {
                        recoveryIssues.Add(
                            "Старый JAR сохранён в резервной папке и не был восстановлен: " +
                            backupFile + ". " + restoreError.Message);
                    }
                }
                else
                {
                    recoveryIssues.Add(
                        "Исходное имя старого JAR занято. Резервная копия сохранена: " +
                        backupFile);
                }
            }

            if (recoveryIssues.Count > 0)
            {
                throw new IOException(
                    "Обновление CurseForge остановлено. Требуется проверить восстановление:" +
                    Environment.NewLine + string.Join(Environment.NewLine, recoveryIssues),
                    updateError);
            }

            throw;
        }
        finally
        {
            ModrinthModFileOperationGate.Gate.Release();

            if (!string.IsNullOrWhiteSpace(stagingDirectory)
                && Directory.Exists(stagingDirectory))
            {
                var backupStillExists =
                    !string.IsNullOrWhiteSpace(backupFile) && File.Exists(backupFile);

                if (!backupStillExists)
                {
                    try
                    {
                        Directory.Delete(stagingDirectory, recursive: true);
                    }
                    catch (Exception cleanupError) when (
                        cleanupError is IOException or UnauthorizedAccessException)
                    {
                        // A leftover staging directory is safer than deleting
                        // bytes whose final ownership is uncertain.
                    }
                }
            }
        }
    }

    public static bool IsAvailableStableJarForVersion(
        JsonObject file,
        string minecraftVersion)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);

        if (!string.Equals(
            file["isAvailable"]?.ToString(),
            "true",
            StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.Equals(
            file["isServerPack"]?.ToString(),
            "true",
            StringComparison.OrdinalIgnoreCase))
            return false;

        if (ReadPositiveInt(file["releaseType"]) != 1)
            return false;

        var fileName = file["fileName"]?.ToString();
        if (string.IsNullOrWhiteSpace(fileName)
            || !string.Equals(
                Path.GetExtension(fileName),
                ".jar",
                StringComparison.OrdinalIgnoreCase))
            return false;

        var gameVersions = file["gameVersions"] as JsonArray;
        return gameVersions is not null &&
            gameVersions.Any(version => string.Equals(
                version?.ToString()?.Trim(),
                minecraftVersion.Trim(),
                StringComparison.OrdinalIgnoreCase));
    }

    private static (
        IReadOnlyList<int> MissingRequired,
        IReadOnlyList<int> Conflicts) ReadDependencyBlockers(
        JsonObject file,
        int currentModId,
        IReadOnlySet<int> installedModIds)
    {
        var missing = new HashSet<int>();
        var conflicts = new HashSet<int>();

        if (file["dependencies"] is JsonArray dependencies)
        {
            foreach (var dependency in dependencies)
            {
                var dependencyId = ReadPositiveInt(dependency?["modId"]);
                if (dependencyId <= 0 || dependencyId == currentModId)
                    continue;

                var relationType = ReadPositiveInt(dependency?["relationType"]);
                if (relationType == 3 && !installedModIds.Contains(dependencyId))
                    missing.Add(dependencyId);
                else if (relationType == 5 && installedModIds.Contains(dependencyId))
                    conflicts.Add(dependencyId);
            }
        }

        return (missing.Order().ToArray(), conflicts.Order().ToArray());
    }

    private static CurseForgeInstalledMod? TryCreateRecord(
        JsonObject file,
        int expectedModId,
        string fallbackDisplayName)
    {
        var modId = ReadPositiveInt(file["modId"]);
        var fileId = ReadPositiveInt(file["id"]);
        var fileName = file["fileName"]?.ToString();
        var size = long.TryParse(
            file["fileLength"]?.ToString(),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var parsedSize)
            ? parsedSize
            : 0;

        if (modId != expectedModId
            || fileId <= 0
            || string.IsNullOrWhiteSpace(fileName)
            || !fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
            || size is <= 0 or > MaximumModBytes)
            return null;

        string sha1;
        try
        {
            sha1 = ReadSha1(file);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        var fileDate = DateTimeOffset.TryParse(
            file["fileDate"]?.ToString(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsedDate)
            ? parsedDate
            : (DateTimeOffset?)null;

        var displayName = file["modName"]?.ToString();
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = fallbackDisplayName;

        var versionLabel = file["displayName"]?.ToString();
        if (string.IsNullOrWhiteSpace(versionLabel))
            versionLabel = fileName;

        try
        {
            return new CurseForgeInstalledMod(
                modId,
                fileId,
                displayName.Trim(),
                versionLabel.Trim(),
                fileName,
                size,
                sha1.ToUpperInvariant(),
                fileDate);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string ReadSha1(JsonObject file)
    {
        if (file["hashes"] is not JsonArray hashes)
            throw new InvalidDataException("CurseForge не вернул хеши файла.");

        foreach (var hash in hashes)
        {
            if (ReadPositiveInt(hash?["algo"]) != 1)
                continue;

            var value = hash?["value"]?.ToString();
            if (!string.IsNullOrWhiteSpace(value)
                && value.Length == 40
                && value.All(Uri.IsHexDigit))
                return value;
        }

        throw new InvalidDataException("У файла CurseForge отсутствует SHA-1.");
    }

    private static int ReadPositiveInt(JsonNode? value) =>
        int.TryParse(
            value?.ToString(),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var number)
            ? number
            : 0;

    private static async Task<bool> VerifyFileAsync(
        string path,
        CurseForgeInstalledMod record,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return false;

        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0
            || (attributes & FileAttributes.Directory) != 0)
            return false;

        var info = new FileInfo(path);
        if (info.Length != record.Size)
            return false;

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

        return CryptographicOperations.FixedTimeEquals(
            actual,
            Convert.FromHexString(record.Sha1));
    }

    private static string SafeCombine(string root, string fileName)
    {
        var prefix = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(prefix, fileName));
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь CurseForge update выходит за папку mods.");
        return path;
    }

    private static void RestoreFileIfSafe(string backupFile, string originalPath)
    {
        if (!File.Exists(backupFile))
            throw new FileNotFoundException(
                "Резервная копия CurseForge отсутствует.",
                backupFile);

        if (CurseForgeModManifestStore.EntryExists(originalPath))
            throw new IOException(
                "Исходный путь занят другим файлом; он не будет перезаписан.");

        File.Move(backupFile, originalPath, overwrite: false);
    }
}
