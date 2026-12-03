using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NovaCraft.Services;

public sealed record CurseForgePackMetadata(
    string Name,
    string Version,
    string MinecraftVersion,
    string Loader,
    string LoaderVersion,
    int RequiredFiles,
    int OptionalFiles,
    string OverridesFolder);

public sealed record CurseForgePackProgress(string Stage, int Completed, int Total, string? Item = null);

public sealed record CurseForgePackImportResult(
    CurseForgePackMetadata Metadata,
    int InstalledFiles,
    int SkippedOptionalFiles,
    int CopiedOverrideFiles);

/// <summary>
/// Imports CurseForge manifest ZIP modpacks into a fresh isolated game directory.
/// Required mod files are resolved through the official API and verified with SHA-1.
/// API responses and project images are deliberately not persisted or cached.
/// </summary>
public static class CurseForgePackService
{
    private const long MaximumPackBytes = 1024L * 1024 * 1024;
    private const long MaximumExpandedBytes = 2L * 1024 * 1024 * 1024;
    private const long MaximumFileBytes = 250L * 1024 * 1024;
    private const long MaximumTotalDownloadBytes = 1024L * 1024 * 1024;
    private const int MaximumEntries = 30_000;
    private const int MaximumManifestBytes = 8 * 1024 * 1024;
    private const int MaximumRedirects = 3;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 48
    };

    public static CurseForgePackMetadata Inspect(string archivePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        var info = new FileInfo(Path.GetFullPath(archivePath));
        if (!info.Exists) throw new FileNotFoundException("Архив CurseForge не найден.", info.FullName);
        if (info.Length is <= 0 or > MaximumPackBytes)
            throw new InvalidDataException("Размер архива сборки должен быть от 1 байта до 1 ГБ.");

        using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        return ReadPlan(archive).Metadata;
    }

    public static async Task<CurseForgePackImportResult> ImportAsync(
        CurseForgeApiClient api,
        HttpClient downloadHttp,
        string apiKey,
        string archivePath,
        string destinationGameDirectory,
        bool includeOptionalFiles,
        IProgress<CurseForgePackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(downloadHttp);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationGameDirectory);

        var destination = Path.GetFullPath(destinationGameDirectory);
        var parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("Не удалось определить папку экземпляра.");
        Directory.CreateDirectory(parent);
        if (File.Exists(destination))
            throw new IOException("Папка назначения уже занята файлом.");
        if (Directory.Exists(destination))
        {
            if (IsReparsePoint(destination))
                throw new SecurityException("Папка экземпляра не может быть ссылкой.");
            if (Directory.EnumerateFileSystemEntries(destination).Any())
                throw new IOException("CurseForge-сборку можно импортировать только в пустой новый экземпляр.");
        }

        var staging = Path.Combine(parent, ".novacraft-curseforge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);

        try
        {
            using var stream = new FileStream(
                Path.GetFullPath(archivePath), FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var plan = ReadPlan(archive);
            var selected = includeOptionalFiles
                ? plan.Files
                : plan.Files.Where(x => x.Required).ToList();

            var installed = 0;
            long totalDownloadBytes = 0;
            progress?.Report(new CurseForgePackProgress("Проверка файлов CurseForge", 0, selected.Count));

            foreach (var entry in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = await api.GetModFileAsync(
                    apiKey, entry.ProjectId, entry.FileId, cancellationToken);

                if (file["isAvailable"]?.GetValue<bool>() != true)
                    throw new InvalidOperationException(
                        "Файл CurseForge больше недоступен: " + entry.Path);

                var filename = file["fileName"]?.ToString();
                if (string.IsNullOrWhiteSpace(filename) ||
                    !string.Equals(Path.GetFileName(filename), filename, StringComparison.Ordinal) ||
                    Path.GetExtension(filename).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("У CurseForge-файла некорректное имя.");

                var fileSize = file["fileLength"]?.GetValue<long>()
                    ?? throw new InvalidDataException("CurseForge не указал размер файла " + filename);
                if (fileSize is <= 0 or > MaximumFileBytes)
                    throw new InvalidDataException("Размер файла выходит за лимит 250 МБ: " + filename);

                var sha1 = ReadSha1(file);
                totalDownloadBytes = checked(totalDownloadBytes + fileSize);
                if (totalDownloadBytes > MaximumTotalDownloadBytes)
                    throw new InvalidDataException("Суммарный размер файлов сборки превышает 1 ГБ.");

                var downloadUri = await api.GetDownloadUrlAsync(
                    apiKey, entry.ProjectId, entry.FileId, cancellationToken);
                var target = SafeCombine(staging, entry.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                await DownloadVerifiedFileAsync(
                    downloadHttp,
                    apiKey,
                    downloadUri,
                    target,
                    fileSize,
                    sha1,
                    cancellationToken);

                installed++;
                progress?.Report(new CurseForgePackProgress(
                    "Загрузка файлов CurseForge", installed, selected.Count, entry.Path));
            }

            var copiedOverrides = CopyOverrides(archive, staging, plan.OverridesFolder, plan.Files);
            cancellationToken.ThrowIfCancellationRequested();

            if (Directory.Exists(destination))
            {
                if (Directory.EnumerateFileSystemEntries(destination).Any())
                    throw new IOException("Папка назначения перестала быть пустой во время импорта.");
                Directory.Delete(destination);
            }

            Directory.Move(staging, destination);
            progress?.Report(new CurseForgePackProgress("Импорт CurseForge завершён", selected.Count, selected.Count));
            return new CurseForgePackImportResult(
                plan.Metadata,
                installed,
                includeOptionalFiles ? 0 : plan.Files.Count(x => !x.Required),
                copiedOverrides);
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    public static async Task DownloadFileAsync(
        HttpClient http,
        string apiKey,
        Uri downloadUri,
        string destinationDirectory,
        string fileName,
        long expectedSize,
        string expectedSha1,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentNullException.ThrowIfNull(downloadUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        if (string.IsNullOrWhiteSpace(fileName) ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Имя файла CurseForge некорректно.");
        if (expectedSize is <= 0 or > MaximumFileBytes)
            throw new InvalidDataException("Размер файла CurseForge выходит за лимит 250 МБ.");
        if (expectedSha1.Length != 40 || !expectedSha1.All(Uri.IsHexDigit))
            throw new InvalidDataException("Хеш SHA-1 файла CurseForge некорректен.");

        Directory.CreateDirectory(destinationDirectory);
        var root = Path.GetFullPath(destinationDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var destination = Path.GetFullPath(Path.Combine(destinationDirectory, fileName));
        if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь загрузки выходит за пределы папки.");
        if (File.Exists(destination))
            throw new IOException("Файл уже существует: " + fileName);

        await DownloadVerifiedFileAsync(
            http, apiKey, downloadUri, destination, expectedSize, expectedSha1, cancellationToken);
    }

    private static async Task DownloadVerifiedFileAsync(
        HttpClient http,
        string apiKey,
        Uri initialUri,
        string destination,
        long expectedSize,
        string expectedSha1,
        CancellationToken cancellationToken)
    {
        if (!CurseForgeApiClient.IsAllowedCdnHost(initialUri.Host) ||
            initialUri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(initialUri.UserInfo))
            throw new SecurityException("Ссылка загрузки не относится к разрешённому CurseForge CDN.");

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            var uri = initialUri;
            HttpResponseMessage? response = null;
            try
            {
                for (var attempt = 0; attempt <= MaximumRedirects; attempt++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
                    request.Headers.Accept.ParseAdd("*/*");
                    response = await http.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken);

                    if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                    {
                        var location = response.Headers.Location;
                        response.Dispose();
                        response = null;
                        if (location is null || attempt == MaximumRedirects)
                            throw new HttpRequestException("CurseForge CDN вернул недопустимое перенаправление.");
                        uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                        if (uri.Scheme != Uri.UriSchemeHttps ||
                            !string.IsNullOrEmpty(uri.UserInfo) ||
                            !CurseForgeApiClient.IsAllowedCdnHost(uri.Host))
                            throw new SecurityException("Перенаправление CurseForge вышло за разрешённый CDN.");
                        continue;
                    }

                    response.EnsureSuccessStatusCode();
                    break;
                }

                if (response is null)
                    throw new HttpRequestException("Не удалось получить файл с CurseForge CDN.");

                var finalUri = response.RequestMessage?.RequestUri ?? uri;
                if (finalUri.Scheme != Uri.UriSchemeHttps ||
                    !CurseForgeApiClient.IsAllowedCdnHost(finalUri.Host))
                    throw new SecurityException("Финальный адрес загрузки CurseForge не разрешён.");

                if (response.Content.Headers.ContentLength is long declared && declared != expectedSize)
                    throw new InvalidDataException("Размер файла CurseForge не совпадает с API.");

                string actual;
                long total = 0;
                await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                    var buffer = new byte[128 * 1024];

                    await using (var output = new FileStream(
                        temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        while (true)
                        {
                            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                            if (read == 0) break;
                            total += read;
                            if (total > expectedSize || total > MaximumFileBytes)
                                throw new InvalidDataException("Загруженный файл CurseForge больше заявленного размера.");
                            hash.AppendData(buffer, 0, read);
                            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        }

                        await output.FlushAsync(cancellationToken);
                    }

                    if (total != expectedSize)
                        throw new InvalidDataException("Загружен неполный файл CurseForge.");

                    actual = Convert.ToHexString(hash.GetHashAndReset());
                }

                if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actual),
                    Convert.FromHexString(expectedSha1)))
                    throw new CryptographicException("SHA-1 CurseForge-файла не совпадает с API.");

                // The download stream is closed before the signature validator opens the file.
                await ValidateZipSignatureAsync(temporary, cancellationToken);
                File.Move(temporary, destination, overwrite: false);
            }
            finally
            {
                response?.Dispose();
            }
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static async Task ValidateZipSignatureAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        var signature = new byte[4];
        var read = await stream.ReadAsync(signature.AsMemory(0, 4), cancellationToken);
        if (read != 4 ||
            signature[0] != (byte)'P' ||
            signature[1] != (byte)'K' ||
            !((signature[2] == 3 && signature[3] == 4) ||
              (signature[2] == 5 && signature[3] == 6) ||
              (signature[2] == 7 && signature[3] == 8)))
            throw new InvalidDataException("Файл CurseForge не имеет корректной ZIP/JAR-сигнатуры.");
    }

    private static CurseForgePackPlan ReadPlan(ZipArchive archive)
    {
        if (archive.Entries.Count is < 1 or > MaximumEntries)
            throw new InvalidDataException("В ZIP-сборке недопустимое количество записей.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            var zipEntryName = entry.FullName.TrimEnd('/');
            if (zipEntryName.Length > 0)
                ValidateRelativePath(zipEntryName);
            if (!names.Add(entry.FullName))
                throw new InvalidDataException("В ZIP-сборке повторяется путь: " + entry.FullName);

            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new SecurityException("ZIP-сборка содержит символическую ссылку: " + entry.FullName);

            expandedBytes = checked(expandedBytes + entry.Length);
            if (expandedBytes > MaximumExpandedBytes)
                throw new InvalidDataException("Распакованный размер ZIP-сборки превышает 2 ГБ.");
        }

        var manifestEntry = archive.GetEntry("manifest.json")
            ?? throw new InvalidDataException("В ZIP-сборке отсутствует manifest.json.");
        if (manifestEntry.Length <= 0 || manifestEntry.Length > MaximumManifestBytes)
            throw new InvalidDataException("Размер manifest.json недопустим.");

        using var manifestStream = manifestEntry.Open();
        using var memory = new MemoryStream();
        manifestStream.CopyTo(memory);
        var manifest = JsonNode.Parse(memory.ToArray()) as JsonObject
            ?? throw new InvalidDataException("Не удалось разобрать manifest.json.");

        if (!string.Equals(manifest["manifestType"]?.ToString(), "minecraftModpack", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Архив не является CurseForge Minecraft modpack.");
        if (manifest["manifestVersion"]?.GetValue<int>() != 1)
            throw new NotSupportedException("Поддерживается manifestVersion=1.");

        var name = manifest["name"]?.ToString()?.Trim() ?? "";
        var version = manifest["version"]?.ToString()?.Trim() ?? "";
        var minecraft = manifest["minecraft"]?["version"]?.ToString()?.Trim() ?? "";
        if (name.Length is 0 or > 128 || version.Length > 128 || minecraft.Length is 0 or > 128)
            throw new InvalidDataException("Название, версия или Minecraft-версия в CurseForge-манифесте некорректны.");

        var (loader, loaderVersion) = ReadLoader(manifest["minecraft"]?["modLoaders"] as JsonArray);
        var files = new List<CurseForgePackFile>();
        var manifestFiles = manifest["files"] as JsonArray ?? new JsonArray();
        var manifestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifestFiles)
        {
            if (item is not JsonObject file)
                throw new InvalidDataException("В files найдена пустая запись.");
            var projectId = file["projectID"]?.GetValue<int>() ?? 0;
            var fileId = file["fileID"]?.GetValue<int>() ?? 0;
            var required = file["required"]?.GetValue<bool>() ?? true;
            var relative = ValidateRelativePath(file["path"]?.ToString() ?? "");
            if (projectId <= 0 || fileId <= 0)
                throw new InvalidDataException("В CurseForge-манифесте отсутствует projectID или fileID.");
            if (!manifestPaths.Add(relative))
                throw new InvalidDataException("В CurseForge-манифесте повторяется путь: " + relative);
            files.Add(new CurseForgePackFile(projectId, fileId, relative, required));
        }

        var overrides = manifest["overrides"]?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(overrides))
            overrides = "overrides";
        if (overrides.Contains('/') || overrides.Contains('\\') || overrides is "." or ".." ||
            Path.IsPathRooted(overrides) || overrides.Contains(':'))
            throw new SecurityException("Название папки overrides в манифесте небезопасно.");

        return new CurseForgePackPlan(
            new CurseForgePackMetadata(name, version, minecraft, loader, loaderVersion, files.Count(x => x.Required), files.Count(x => !x.Required), overrides),
            files,
            overrides);
    }

    private static (string Loader, string LoaderVersion) ReadLoader(JsonArray? loaders)
    {
        if (loaders is null || loaders.Count == 0)
            return ("vanilla", "");

        var selected = loaders
            .Where(x => x?["primary"]?.GetValue<bool>() == true)
            .Select(x => x?["id"]?.ToString())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();

        if (selected.Count == 0)
            selected = loaders.Select(x => x?["id"]?.ToString())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToList();

        if (selected.Count != 1)
            throw new InvalidDataException("CurseForge-манифест должен указывать ровно один основной загрузчик.");

        var id = selected[0]!;
        var dash = id.IndexOf('-');
        if (dash <= 0 || dash == id.Length - 1)
            throw new InvalidDataException("Некорректный ID загрузчика CurseForge: " + id);

        var loader = id[..dash].ToLowerInvariant();
        var version = id[(dash + 1)..].Trim();
        if (version.Length > 128)
            throw new InvalidDataException("Версия загрузчика в манифесте слишком длинная.");

        if (loader is not ("forge" or "fabric" or "quilt" or "neoforge"))
            throw new NotSupportedException("Загрузчик CurseForge не поддерживается: " + loader);
        return (loader, version);
    }

    private static string ReadSha1(JsonObject file)
    {
        var hashes = file["hashes"] as JsonArray
            ?? throw new InvalidDataException("CurseForge не вернул хеши файла.");
        foreach (var hash in hashes)
        {
            if (hash?["algo"]?.GetValue<int>() != 1)
                continue;
            var value = hash["value"]?.ToString();
            if (!string.IsNullOrWhiteSpace(value) && value.Length == 40 && value.All(Uri.IsHexDigit))
                return value;
        }
        throw new InvalidDataException("У файла CurseForge отсутствует корректный SHA-1.");
    }

    private static int CopyOverrides(
        ZipArchive archive,
        string staging,
        string overridesFolder,
        IReadOnlyCollection<CurseForgePackFile> selectedFiles)
    {
        var prefix = overridesFolder + "/";
        var manifestDestinations = selectedFiles
            .Select(x => x.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var copied = 0;

        foreach (var entry in archive.Entries)
        {
            if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                entry.FullName.EndsWith("/", StringComparison.Ordinal))
                continue;

            var relative = entry.FullName[prefix.Length..];
            var safeRelative = ValidateRelativePath(relative);
            if (manifestDestinations.Contains(safeRelative))
                throw new SecurityException("Overrides не могут подменять файл, который проверяется по API-хешу: " + safeRelative);
            if (entry.Length > MaximumFileBytes)
                throw new InvalidDataException("Файл overrides превышает лимит 250 МБ: " + relative);

            var target = SafeCombine(staging, safeRelative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            CopyBounded(input, output, MaximumFileBytes);
            copied++;
        }

        return copied;
    }

    private static void CopyBounded(Stream input, Stream output, long maximum)
    {
        var buffer = new byte[128 * 1024];
        long total = 0;
        while (true)
        {
            var read = input.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total += read;
            if (total > maximum)
                throw new InvalidDataException("Распакованный файл overrides превышает лимит.");
            output.Write(buffer, 0, read);
        }
        output.Flush();
    }

    private static string ValidateRelativePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512 ||
            value.Contains('\\') || value.Contains(':') ||
            value.StartsWith("/", StringComparison.Ordinal) || Path.IsPathRooted(value) ||
            value.IndexOf('\0') >= 0)
            throw new SecurityException("В сборке указан небезопасный путь: " + value);

        var segments = value.Split('/');
        if (segments.Any(x => string.IsNullOrWhiteSpace(x) || x is "." or ".."))
            throw new SecurityException("Путь сборки содержит недопустимый сегмент: " + value);

        return string.Join(Path.DirectorySeparatorChar, segments);
    }

    private static string SafeCombine(string root, string relative)
    {
        var normalized = ValidateRelativePath(relative);
        var basePath = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, normalized));
        if (!full.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь выходит за пределы экземпляра Minecraft.");
        return full;
    }

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { /* Do not replace the original import exception. */ }
    }

    private sealed record CurseForgePackPlan(
        CurseForgePackMetadata Metadata,
        List<CurseForgePackFile> Files,
        string OverridesFolder);

    private sealed record CurseForgePackFile(int ProjectId, int FileId, string Path, bool Required);
}
