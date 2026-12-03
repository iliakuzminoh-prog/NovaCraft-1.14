using System.Security;
using System.Security.Cryptography;

namespace NovaCraft.Services;

public sealed record ModrinthModInstallPlan(
    string ModsDirectory,
    string MinecraftVersion,
    string Loader,
    ModrinthDependencyResolution Resolution);

public sealed record ModrinthModInstallProgress(
    string FileName,
    int CompletedFiles,
    int TotalFiles,
    double FileProgress);

public sealed record ModrinthModInstallResult(
    int InstalledFiles,
    int AlreadyInstalledFiles,
    string? CleanupWarning = null);

public static class ModrinthModInstaller
{
    private const long MaximumModBytes = 250L * 1024 * 1024;
    private static readonly SemaphoreSlim InstallGate = ModrinthModFileOperationGate.Gate;

    public static async Task<ModrinthModInstallPlan> PrepareAsync(
        HttpClient http,
        string projectId,
        System.Text.Json.Nodes.JsonObject selectedVersion,
        string minecraftVersion,
        string loader,
        string modsDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(selectedVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);

        var root = Path.GetFullPath(modsDirectory);
        await ModrinthModUpdateRecoveryService.RecoverAsync(
            root, minecraftVersion, loader, cancellationToken);
        IReadOnlyDictionary<string, string> installedVersions;
        await InstallGate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(root);
            RejectModsDirectory(root);

            var manifest = ModrinthModManifestStore.Load(root, minecraftVersion, loader);
            await ValidateAndPruneInstalledFilesAsync(root, manifest, cancellationToken);
            installedVersions = new Dictionary<string, string>(
                ModrinthModManifestStore.GetInstalledVersions(manifest),
                StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            InstallGate.Release();
        }

        // Do not hold the file-operation gate while resolving remote dependencies.
        var resolution = await ModrinthDependencyResolver.ResolveAsync(
            http, projectId, selectedVersion, minecraftVersion, loader,
            installedVersions, cancellationToken);

        return new ModrinthModInstallPlan(
            root, minecraftVersion.Trim(), loader.Trim().ToLowerInvariant(), resolution);
    }

    public static async Task<ModrinthModInstallResult> InstallAsync(
        HttpClient http,
        ModrinthModInstallPlan plan,
        bool includeOptionalDependencies,
        IProgress<ModrinthModInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(plan.Resolution);

        if (plan.Resolution.UnresolvedRequired.Count > 0)
        {
            var details = string.Join(
                Environment.NewLine,
                plan.Resolution.UnresolvedRequired.Select(item =>
                    "- " + (item.FileName ?? item.ProjectId) + ": " + item.Reason));
            throw new InvalidOperationException(
                "Не удалось разрешить обязательные зависимости:" + Environment.NewLine + details);
        }

        await ModrinthModUpdateRecoveryService.RecoverAsync(
            plan.ModsDirectory, plan.MinecraftVersion, plan.Loader, cancellationToken);

        await InstallGate.WaitAsync(cancellationToken);
        string? stagingDirectory = null;
        string? cleanupWarning = null;
        var movedFiles = new List<(string Path, string Sha512)>();
        ModrinthModInstallResult installResult;

        try
        {
            var root = Path.GetFullPath(plan.ModsDirectory);
            Directory.CreateDirectory(root);
            RejectModsDirectory(root);

            var manifest = ModrinthModManifestStore.Load(root, plan.MinecraftVersion, plan.Loader);
            await ValidateAndPruneInstalledFilesAsync(root, manifest, cancellationToken);
            var installedVersions = ModrinthModManifestStore.GetInstalledVersions(manifest);

            IEnumerable<ModrinthInstallableFile> requested = plan.Resolution.RequiredFiles;
            if (includeOptionalDependencies)
                requested = requested.Concat(plan.Resolution.OptionalFiles);

            var selected = requested
                .GroupBy(file => file.ProjectId, StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    var versions = group.Select(file => file.VersionId).Distinct(StringComparer.Ordinal).ToArray();
                    if (versions.Length != 1)
                        throw new InvalidDataException("Обнаружен конфликт версий проекта: " + group.Key);
                    return group.First();
                })
                .ToArray();

            var filesToDownload = new List<ModrinthInstallableFile>();
            var alreadyInstalled = 0;
            var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in selected)
            {
                ValidateInstallableFile(file);
                if (installedVersions.TryGetValue(file.ProjectId, out var installedVersion))
                {
                    if (!string.Equals(installedVersion, file.VersionId, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Уже установлена другая версия проекта " + file.ProjectId +
                            ". Автоматическое обновление пока отключено.");
                    alreadyInstalled++;
                    continue;
                }

                if (!targetNames.Add(file.FileName))
                    throw new InvalidDataException("Несколько проектов используют один файл: " + file.FileName);

                if (PathEntryExists(SafeCombine(root, file.FileName)))
                    throw new IOException(
                        "Файл уже существует и не управляется манифестом NovaCraft: " +
                        file.FileName + ". Он не будет перезаписан.");
                filesToDownload.Add(file);
            }

            if (filesToDownload.Count == 0)
            {
                installResult = new ModrinthModInstallResult(0, alreadyInstalled);
            }
            else
            {
                stagingDirectory = Path.Combine(root, ".novacraft-staging-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stagingDirectory);
                RejectModsDirectory(stagingDirectory);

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
                        http, file.DownloadUri, file.Sha512, stagingDirectory,
                        file.FileName, new[] { ".jar" }, Math.Min(MaximumModBytes, file.Size),
                        fileProgress, cancellationToken);

                    progress?.Report(new ModrinthModInstallProgress(
                        file.FileName, index + 1, filesToDownload.Count, 1d));
                }

                foreach (var file in filesToDownload)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (PathEntryExists(SafeCombine(root, file.FileName)))
                        throw new IOException("Во время загрузки появился файл с именем " + file.FileName);
                }

                foreach (var file in filesToDownload)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var source = SafeCombine(stagingDirectory, file.FileName);
                    var destination = SafeCombine(root, file.FileName);
                    File.Move(source, destination, overwrite: false);
                    movedFiles.Add((destination, file.Sha512));
                }

                ModrinthModManifestStore.Upsert(manifest, filesToDownload);
                ModrinthModManifestStore.SaveAtomic(root, manifest);
                installResult = new ModrinthModInstallResult(filesToDownload.Count, alreadyInstalled);
            }
        }
        catch
        {
            foreach (var moved in movedFiles)
            {
                try
                {
                    if (!File.Exists(moved.Path))
                        continue;

                    await using var stream = new FileStream(
                        moved.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    var currentHash = await SHA512.HashDataAsync(stream, CancellationToken.None);
                    if (CryptographicOperations.FixedTimeEquals(currentHash, Convert.FromHexString(moved.Sha512)))
                        File.Delete(moved.Path);
                }
                catch
                {
                    // Preserve changed or inaccessible files during rollback.
                }
            }
            throw;
        }
        finally
        {
            if (stagingDirectory is not null && Directory.Exists(stagingDirectory))
            {
                try { Directory.Delete(stagingDirectory, true); }
                catch (Exception ex) { cleanupWarning = "Не удалось удалить временную папку загрузки: " + ex.Message; }
            }
            InstallGate.Release();
        }

        return cleanupWarning is null
            ? installResult
            : installResult with { CleanupWarning = cleanupWarning };
    }

    private static async Task ValidateAndPruneInstalledFilesAsync(
        string modsDirectory,
        ModrinthInstalledModManifest manifest,
        CancellationToken cancellationToken)
    {
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in manifest.Mods.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = SafeCombine(modsDirectory, record.FileName);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { missing.Add(record.ProjectId); continue; }
            catch (DirectoryNotFoundException) { missing.Add(record.ProjectId); continue; }

            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                (attributes & FileAttributes.Directory) != 0)
                throw new SecurityException("Установленный JAR не должен быть ссылкой или папкой: " + record.FileName);

            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaximumModBytes)
                throw new InvalidDataException("Размер установленного JAR недопустим: " + record.FileName);

            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var actual = await SHA512.HashDataAsync(stream, cancellationToken);
            if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(record.Sha512)))
                throw new CryptographicException(
                    "SHA-512 установленного файла не совпадает с манифестом: " + record.FileName);
        }

        if (missing.Count > 0)
        {
            manifest.Mods.RemoveAll(record => missing.Contains(record.ProjectId));
            ModrinthModManifestStore.SaveAtomic(modsDirectory, manifest);
        }
    }

    private static void ValidateInstallableFile(ModrinthInstallableFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (string.IsNullOrWhiteSpace(file.ProjectId) ||
            string.IsNullOrWhiteSpace(file.VersionId) ||
            string.IsNullOrWhiteSpace(file.VersionNumber))
            throw new InvalidDataException("Modrinth вернул неполные данные проекта или версии.");

        var name = file.FileName;
        if (string.IsNullOrWhiteSpace(name) ||
            name.Length > 240 ||
            !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) ||
            name.Contains('/') ||
            name.Contains(Path.DirectorySeparatorChar) ||
            name.Contains(Path.AltDirectorySeparatorChar) ||
            name.EndsWith(' ') ||
            name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(Path.GetExtension(name), ".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Modrinth вернул небезопасное имя JAR: " + name);

        var stem = Path.GetFileNameWithoutExtension(name);
        if (new[]
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            }.Contains(stem, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Modrinth вернул зарезервированное Windows-имя JAR.");

        if (!file.DownloadUri.IsAbsoluteUri ||
            file.DownloadUri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(file.DownloadUri.UserInfo) ||
            !string.Equals(file.DownloadUri.Host, "cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("JAR должен загружаться с официального HTTPS CDN Modrinth.");

        if (string.IsNullOrWhiteSpace(file.Sha512) ||
            file.Sha512.Length != 128 ||
            !file.Sha512.All(Uri.IsHexDigit))
            throw new InvalidDataException("SHA-512 файла Modrinth имеет некорректный формат.");

        if (file.Size is <= 0 or > MaximumModBytes)
            throw new InvalidDataException("Размер JAR отсутствует или превышает 250 МБ.");
    }

    private static string SafeCombine(string root, string fileName)
    {
        var fullRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = fullRoot + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, fileName));
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь JAR выходит за пределы папки mods.");
        return fullPath;
    }

    private static bool PathEntryExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void RejectModsDirectory(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0 ||
            (attributes & FileAttributes.Directory) == 0)
            throw new SecurityException("Папка установки модов не должна быть ссылкой или файлом.");
    }
}
