using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace NovaCraft.Services;

public sealed record ModrinthModUpdatePlan(
    string ModsDirectory,
    string MinecraftVersion,
    string Loader,
    ModrinthModUpdate Update,
    ModrinthDependencyResolution Resolution);

public sealed record ModrinthModUpdateApplyResult(
    int UpdatedFiles,
    int InstalledDependencies,
    string? CleanupWarning = null);

public static class ModrinthModUpdateApplier
{
    private static readonly Uri ApiRoot = new("https://api.modrinth.com/v2/");
    private const int MaximumApiResponseBytes = 8 * 1024 * 1024;
    private const long MaximumModBytes = 250L * 1024 * 1024;

    public static async Task<ModrinthModUpdatePlan> PrepareAsync(
        HttpClient http,
        string modsDirectory,
        string minecraftVersion,
        string loader,
        ModrinthModUpdate update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);
        ArgumentNullException.ThrowIfNull(update);

        var root = Path.GetFullPath(modsDirectory);
        var normalizedLoader = loader.Trim().ToLowerInvariant();
        await ModrinthModUpdateRecoveryService.RecoverAsync(
            root, minecraftVersion, normalizedLoader, cancellationToken);

        Dictionary<string, string> installedVersions;

        // Snapshot the installed manifest and verify the current JAR while holding
        // the same gate as install, update and removal. Release before network I/O.
        await ModrinthModFileOperationGate.Gate.WaitAsync(cancellationToken);
        try
        {
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("Папка mods не найдена: " + root);
            RejectDirectory(root);

            var manifest = ModrinthModManifestStore.Load(root, minecraftVersion, normalizedLoader);
            var installedRecord = FindRecord(manifest, update.ProjectId);
            ValidateExpectedRecord(installedRecord, update);
            await VerifyFileAsync(
                SafeCombine(root, installedRecord.FileName),
                installedRecord.Sha512,
                cancellationToken);

            installedVersions = ModrinthModManifestStore.GetInstalledVersions(manifest)
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            ModrinthModFileOperationGate.Gate.Release();
        }

        var versionUri = new Uri(ApiRoot, "version/" + Uri.EscapeDataString(update.NewVersionId));
        using var request = new HttpRequestMessage(HttpMethod.Get, versionUri);
        using var response = await http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        EnsureApiUri(response.RequestMessage?.RequestUri ?? versionUri);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Modrinth API вернул {(int)response.StatusCode} ({response.ReasonPhrase}) при подготовке обновления.");

        var node = await ReadBoundedJsonAsync(response, cancellationToken);
        var version = node as JsonObject
            ?? throw new InvalidDataException("Modrinth вернул некорректное описание версии.");

        if (!string.Equals(RequiredString(version, "id"), update.NewVersionId, StringComparison.Ordinal) ||
            !string.Equals(RequiredString(version, "project_id"), update.ProjectId, StringComparison.Ordinal) ||
            !string.Equals(RequiredString(version, "version_number"), update.NewVersionNumber, StringComparison.Ordinal))
            throw new InvalidDataException("Ответ Modrinth не совпадает с найденным обновлением. Повтори проверку.");

        installedVersions.Remove(update.ProjectId);

        var resolution = await ModrinthDependencyResolver.ResolveAsync(
            http, update.ProjectId, version, minecraftVersion.Trim(), normalizedLoader,
            installedVersions, cancellationToken);

        if (resolution.UnresolvedRequired.Count > 0)
        {
            var issues = string.Join(
                Environment.NewLine,
                resolution.UnresolvedRequired.Select(item =>
                    "• " + (item.FileName ?? item.ProjectId) + ": " + item.Reason));
            throw new InvalidOperationException(
                "Обновление остановлено: не удалось разрешить обязательные зависимости." +
                Environment.NewLine + issues);
        }

        if (resolution.IncompatibleDependencies.Count > 0)
            throw new InvalidOperationException(
                "Обновление имеет несовместимые зависимости и не будет установлено:" +
                Environment.NewLine +
                string.Join(Environment.NewLine, resolution.IncompatibleDependencies.Select(item => "• " + item)));

        var rootFile = resolution.RequiredFiles.SingleOrDefault(file =>
            string.Equals(file.ProjectId, update.ProjectId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Граф зависимостей не содержит файл обновляемого проекта.");
        EnsureMatchesUpdate(rootFile, update);

        return new ModrinthModUpdatePlan(
            root, minecraftVersion.Trim(), normalizedLoader, update, resolution);
    }

    public static async Task<ModrinthModUpdateApplyResult> ApplyAsync(
        HttpClient http,
        ModrinthModUpdatePlan plan,
        IProgress<ModrinthModInstallProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool includeOptionalDependencies = false)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(plan.Update);
        ArgumentNullException.ThrowIfNull(plan.Resolution);
        if (plan.Resolution.UnresolvedRequired.Count > 0 ||
            plan.Resolution.IncompatibleDependencies.Count > 0)
            throw new InvalidOperationException("План обновления содержит неразрешённые или несовместимые зависимости.");

        await ModrinthModUpdateRecoveryService.RecoverAsync(
            plan.ModsDirectory, plan.MinecraftVersion, plan.Loader, cancellationToken);

        await ModrinthModFileOperationGate.Gate.WaitAsync(cancellationToken);
        string? stagingDirectory = null;
        var preserveStaging = false;
        var committed = false;
        var movedNewFiles = new List<(string Path, string Sha512)>();
        var backups = new List<(string OriginalPath, string BackupPath, string Sha512)>();
        string? cleanupWarning = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = Path.GetFullPath(plan.ModsDirectory);
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("Папка mods не найдена: " + root);
            RejectDirectory(root);

            var manifest = ModrinthModManifestStore.Load(root, plan.MinecraftVersion, plan.Loader);
            var update = plan.Update;
            var oldRecord = FindRecord(manifest, update.ProjectId);
            ValidateExpectedRecord(oldRecord, update);

            // Revalidate all managed JARs while holding the same gate as install/removal.
            foreach (var record in manifest.Mods)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await VerifyFileAsync(SafeCombine(root, record.FileName), record.Sha512, cancellationToken);
            }

            var installedByProject = manifest.Mods.ToDictionary(
                item => item.ProjectId, StringComparer.OrdinalIgnoreCase);
            IEnumerable<ModrinthInstallableFile> plannedFiles = plan.Resolution.RequiredFiles;
            if (includeOptionalDependencies)
                plannedFiles = plannedFiles.Concat(plan.Resolution.OptionalFiles);

            var files = plannedFiles
                .GroupBy(file => file.ProjectId, StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    if (group.Select(file => file.VersionId).Distinct(StringComparer.Ordinal).Count() != 1)
                        throw new InvalidDataException("В плане обновления обнаружен конфликт версий проекта " + group.Key);
                    return group.First();
                })
                .ToArray();

            var rootFile = files.SingleOrDefault(file =>
                string.Equals(file.ProjectId, update.ProjectId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("План обновления не содержит новый JAR обновляемого проекта.");
            EnsureMatchesUpdate(rootFile, update);

            var filesToDownload = new List<ModrinthInstallableFile>();
            var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                ValidateInstallableFile(file);
                if (!targetNames.Add(file.FileName))
                    throw new InvalidDataException("Несколько проектов используют один файл: " + file.FileName);

                if (string.Equals(file.ProjectId, update.ProjectId, StringComparison.OrdinalIgnoreCase))
                {
                    if (!installedByProject.TryGetValue(file.ProjectId, out var currentRoot) ||
                        !string.Equals(currentRoot.VersionId, update.CurrentVersionId, StringComparison.Ordinal))
                        throw new InvalidOperationException("Состояние обновляемого проекта изменилось. Повтори проверку.");
                    filesToDownload.Add(file);
                    continue;
                }

                if (installedByProject.TryGetValue(file.ProjectId, out var installedDependency))
                {
                    if (!string.Equals(installedDependency.VersionId, file.VersionId, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Обновление потребовало заменить ещё один установленный проект (" +
                            file.ProjectId + "). Обнови его отдельно; текущие файлы не изменены.");
                    continue;
                }

                filesToDownload.Add(file);
            }

            if (!filesToDownload.Any(file =>
                string.Equals(file.ProjectId, update.ProjectId, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Не найден новый JAR для замены.");

            var oldPath = SafeCombine(root, oldRecord.FileName);
            foreach (var file in filesToDownload)
            {
                var otherProject = manifest.Mods.FirstOrDefault(record =>
                    string.Equals(record.FileName, file.FileName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(record.ProjectId, file.ProjectId, StringComparison.OrdinalIgnoreCase));
                if (otherProject is not null)
                    throw new IOException("Имя файла обновления занято другим проектом: " + file.FileName);

                var target = SafeCombine(root, file.FileName);
                var isOldRootPath = string.Equals(target, oldPath, StringComparison.OrdinalIgnoreCase);
                if (PathEntryExists(target) && !isOldRootPath)
                    throw new IOException(
                        "Файл обновления уже существует и не управляется обновляемым проектом: " + file.FileName);
            }

            stagingDirectory = Path.Combine(root, ".novacraft-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDirectory);
            RejectDirectory(stagingDirectory);
            var downloadDirectory = Path.Combine(stagingDirectory, "downloads");
            var backupDirectory = Path.Combine(stagingDirectory, "backups");
            Directory.CreateDirectory(downloadDirectory);
            Directory.CreateDirectory(backupDirectory);
            RejectDirectory(downloadDirectory);
            RejectDirectory(backupDirectory);

            // Finish every download and hash check before touching the old JAR.
            for (var index = 0; index < filesToDownload.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = filesToDownload[index];
                IProgress<double>? fileProgress = null;
                if (progress is not null)
                {
                    var currentIndex = index;
                    fileProgress = new Progress<double>(fraction => progress.Report(
                        new ModrinthModInstallProgress(
                            file.FileName, currentIndex, filesToDownload.Count,
                            Math.Clamp(fraction, 0d, 1d))));
                }

                await DownloadService.DownloadVerifiedAsync(
                    http, file.DownloadUri, file.Sha512, downloadDirectory,
                    file.FileName, new[] { ".jar" }, Math.Min(MaximumModBytes, file.Size),
                    fileProgress, cancellationToken);

                progress?.Report(new ModrinthModInstallProgress(
                    file.FileName, index + 1, filesToDownload.Count, 1d));
            }

            foreach (var file in filesToDownload)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = SafeCombine(root, file.FileName);
                var isOldRootPath = string.Equals(target, oldPath, StringComparison.OrdinalIgnoreCase);
                if (PathEntryExists(target) && !isOldRootPath)
                    throw new IOException("Во время загрузки появился файл с именем " + file.FileName);
            }

            cancellationToken.ThrowIfCancellationRequested();
            await VerifyFileAsync(oldPath, oldRecord.Sha512, CancellationToken.None);

            var journal = new ModrinthUpdateTransactionJournal
            {
                MinecraftVersion = plan.MinecraftVersion,
                Loader = plan.Loader,
                ProjectId = update.ProjectId,
                OldVersionId = oldRecord.VersionId,
                OldVersionNumber = oldRecord.VersionNumber,
                OldFileName = oldRecord.FileName,
                OldSha512 = oldRecord.Sha512,
                NewVersionId = rootFile.VersionId,
                NewFiles = filesToDownload.Select(file => new ModrinthUpdateJournalFile(
                    file.ProjectId,
                    file.VersionId,
                    file.VersionNumber,
                    file.FileName,
                    file.Sha512,
                    file.InstalledAsDependency)).ToList()
            };

            // Durable recovery metadata is written before the first change in mods/.
            ModrinthModUpdateRecoveryService.WriteJournal(stagingDirectory, journal);
            var backupPath = SafeCombine(backupDirectory, journal.BackupFileName);
            File.Move(oldPath, backupPath, overwrite: false);
            backups.Add((oldPath, backupPath, oldRecord.Sha512));
            await VerifyFileAsync(backupPath, oldRecord.Sha512, CancellationToken.None);

            foreach (var file in filesToDownload)
            {
                var source = SafeCombine(downloadDirectory, file.FileName);
                var destination = SafeCombine(root, file.FileName);
                if (PathEntryExists(destination))
                    throw new IOException("Целевой файл появился во время замены: " + file.FileName);
                File.Move(source, destination, overwrite: false);
                movedNewFiles.Add((destination, file.Sha512));
            }

            manifest.Mods.Remove(oldRecord);
            ModrinthModManifestStore.Upsert(manifest, filesToDownload);
            ModrinthModManifestStore.SaveAtomic(root, manifest);
            committed = true;

            foreach (var backup in backups)
            {
                try { File.Delete(backup.BackupPath); }
                catch (Exception ex)
                {
                    preserveStaging = true;
                    cleanupWarning = "Обновление сохранено, но резерв старого JAR остался в " +
                                     backup.BackupPath + ": " + ex.Message;
                }
            }

            if (!preserveStaging && stagingDirectory is not null && Directory.Exists(stagingDirectory))
            {
                try
                {
                    Directory.Delete(stagingDirectory, recursive: true);
                    stagingDirectory = null;
                }
                catch (Exception ex)
                {
                    preserveStaging = true;
                    cleanupWarning = "Обновление сохранено, но временная папка не удалена: " +
                                     stagingDirectory + ". " + ex.Message;
                }
            }

            return new ModrinthModUpdateApplyResult(
                1, filesToDownload.Count - 1, cleanupWarning);
        }
        catch (Exception operationError) when (!committed)
        {
            var rollbackErrors = new List<Exception>();
            foreach (var moved in movedNewFiles.AsEnumerable().Reverse())
            {
                try
                {
                    if (!File.Exists(moved.Path))
                        continue;
                    await VerifyFileAsync(moved.Path, moved.Sha512, CancellationToken.None);
                    File.Delete(moved.Path);
                }
                catch (Exception ex)
                {
                    rollbackErrors.Add(new IOException(
                        "Новый файл не удалось безопасно удалить при откате: " + moved.Path, ex));
                }
            }

            foreach (var backup in backups.AsEnumerable().Reverse())
            {
                try
                {
                    if (!File.Exists(backup.BackupPath))
                        throw new FileNotFoundException("Резервная копия старого JAR отсутствует.", backup.BackupPath);
                    if (PathEntryExists(backup.OriginalPath))
                        throw new IOException("Путь для восстановления занят: " + backup.OriginalPath);
                    await VerifyFileAsync(backup.BackupPath, backup.Sha512, CancellationToken.None);
                    File.Move(backup.BackupPath, backup.OriginalPath, overwrite: false);
                }
                catch (Exception ex)
                {
                    rollbackErrors.Add(new IOException(
                        "Старый JAR не удалось восстановить: " + backup.OriginalPath, ex));
                }
            }

            if (rollbackErrors.Count > 0)
            {
                preserveStaging = true;
                var recoveryPath = stagingDirectory ?? "(неизвестно)";
                throw new AggregateException(
                    "Обновление не применено. Откат завершился не полностью; резервные файлы сохранены в " +
                    recoveryPath + ". " + operationError.Message,
                    new[] { operationError }.Concat(rollbackErrors));
            }

            throw;
        }
        finally
        {
            if (stagingDirectory is not null &&
                Directory.Exists(stagingDirectory) &&
                !preserveStaging)
            {
                try { Directory.Delete(stagingDirectory, recursive: true); }
                catch { /* Do not hide the original result or error. */ }
            }
            ModrinthModFileOperationGate.Gate.Release();
        }
    }

    private static ModrinthInstalledMod FindRecord(
        ModrinthInstalledModManifest manifest,
        string projectId) =>
        manifest.Mods.SingleOrDefault(record =>
            string.Equals(record.ProjectId, projectId, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException(
            "Обновляемый проект больше не записан в манифесте установленных модов: " + projectId);

    private static void ValidateExpectedRecord(ModrinthInstalledMod record, ModrinthModUpdate update)
    {
        if (!string.Equals(record.VersionId, update.CurrentVersionId, StringComparison.Ordinal) ||
            !string.Equals(record.VersionNumber, update.CurrentVersionNumber, StringComparison.Ordinal) ||
            !string.Equals(record.FileName, update.CurrentFileName, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Запись установленного мода изменилась после проверки обновлений. Повтори проверку.");
    }

    private static void EnsureMatchesUpdate(ModrinthInstallableFile file, ModrinthModUpdate update)
    {
        if (!string.Equals(file.VersionId, update.NewVersionId, StringComparison.Ordinal) ||
            !string.Equals(file.VersionNumber, update.NewVersionNumber, StringComparison.Ordinal) ||
            !string.Equals(file.FileName, update.NewFileName, StringComparison.Ordinal) ||
            !string.Equals(file.Sha512, update.Sha512, StringComparison.OrdinalIgnoreCase) ||
            file.Size != update.Size ||
            !string.Equals(file.DownloadUri.AbsoluteUri, update.DownloadUri.AbsoluteUri, StringComparison.Ordinal))
            throw new InvalidDataException("Файл версии, разрешённый через граф зависимостей, не совпадает с данными обновления.");
    }

    private static async Task VerifyFileAsync(
        string path, string expectedSha512, CancellationToken cancellationToken)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new SecurityException("Управляемый JAR не должен быть папкой или ссылкой: " + path);
        var info = new FileInfo(path);
        if (info.Length <= 0 || info.Length > MaximumModBytes)
            throw new InvalidDataException("Размер управляемого JAR недопустим: " + path);

        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var actual = await SHA512.HashDataAsync(stream, cancellationToken);
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(expectedSha512)))
            throw new CryptographicException("SHA-512 управляемого JAR не совпадает с манифестом: " + path);
    }

    private static async Task<JsonNode> ReadBoundedJsonAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaximumApiResponseBytes)
            throw new InvalidDataException("Ответ Modrinth превышает допустимый размер 8 МБ.");

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0) break;
            if (output.Length + read > MaximumApiResponseBytes)
                throw new InvalidDataException("Ответ Modrinth превышает допустимый размер 8 МБ.");
            output.Write(buffer, 0, read);
        }
        return JsonNode.Parse(output.ToArray())
            ?? throw new InvalidDataException("Modrinth API вернул пустой JSON.");
    }

    private static string RequiredString(JsonNode node, string propertyName)
    {
        var value = node[propertyName]?.ToString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512)
            throw new InvalidDataException("Modrinth не вернул корректное поле " + propertyName + ".");
        return value;
    }

    private static void EnsureApiUri(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.Equals(uri.Host, "api.modrinth.com", StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Обновление разрешено только через официальный HTTPS API Modrinth.");
    }

    private static string SafeCombine(string root, string fileName)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = fullRoot + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, fileName));
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь обновления выходит за пределы папки mods.");
        return fullPath;
    }

    private static bool PathEntryExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void RejectDirectory(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0 ||
            (attributes & FileAttributes.Directory) == 0)
            throw new SecurityException("Папка mods или временная папка не должна быть ссылкой или файлом.");
    }

    private static void ValidateInstallableFile(ModrinthInstallableFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (string.IsNullOrWhiteSpace(file.ProjectId) ||
            string.IsNullOrWhiteSpace(file.VersionId) ||
            string.IsNullOrWhiteSpace(file.VersionNumber) ||
            string.IsNullOrWhiteSpace(file.Sha512) ||
            file.Size is <= 0 or > MaximumModBytes ||
            file.Sha512.Length != 128 || !file.Sha512.All(Uri.IsHexDigit) ||
            !file.DownloadUri.IsAbsoluteUri ||
            file.DownloadUri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(file.DownloadUri.Host, "cdn.modrinth.com", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(file.DownloadUri.UserInfo))
            throw new InvalidDataException("Метаданные файла обновления недопустимы.");

        var name = file.FileName;
        if (string.IsNullOrWhiteSpace(name) ||
            name.Length > 240 ||
            !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) ||
            name.Contains('/') || name.Contains('\\') ||
            name.EndsWith(' ') || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(Path.GetExtension(name), ".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Modrinth вернул небезопасное имя JAR-файла.");

        var stem = Path.GetFileNameWithoutExtension(name);
        if (new[]
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            }.Contains(stem, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Modrinth вернул зарезервированное Windows-имя JAR-файла.");
    }
}
