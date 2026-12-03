using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NovaCraft.Services;

public sealed record MrpackMetadata(
    string Name,
    string VersionId,
    string MinecraftVersion,
    string Loader,
    string LoaderVersion,
    int RequiredFiles,
    int OptionalFiles,
    int UnsupportedFiles);

public sealed record MrpackProgress(string Stage, int Completed, int Total, string? CurrentItem = null);

public sealed record MrpackImportResult(
    MrpackMetadata Metadata,
    int InstalledFiles,
    int SkippedOptionalFiles,
    int SkippedUnsupportedFiles);

/// <summary>
/// Validates, imports and exports Modrinth .mrpack archives. All imported files are
/// staged in a new sibling directory and moved into the new instance only after
/// every download, hash check and override copy has completed.
/// </summary>
public static class MrpackService
{
    private const long MaximumArchiveBytes = 1024L * 1024 * 1024;
    private const long MaximumExpandedArchiveBytes = 2L * 1024 * 1024 * 1024;
    private const long MaximumSingleFileBytes = 250L * 1024 * 1024;
    private const long MaximumTotalDownloadBytes = 1024L * 1024 * 1024;
    private const int MaximumArchiveEntries = 30_000;
    private const int MaximumIndexBytes = 8 * 1024 * 1024;
    private const int MaximumCompressionRatio = 200;

    private static readonly string[] AllowedDownloadHosts =
    {
        "cdn.modrinth.com",
        "github.com",
        "raw.githubusercontent.com",
        "gitlab.com"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 48
    };

    public static MrpackMetadata Inspect(string archivePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        var fullPath = Path.GetFullPath(archivePath);
        var info = new FileInfo(fullPath);
        if (!info.Exists)
            throw new FileNotFoundException("Архив сборки не найден.", fullPath);
        if (info.Length <= 0 || info.Length > MaximumArchiveBytes)
            throw new InvalidDataException("Размер .mrpack должен быть от 1 байта до 1 ГБ.");

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        var plan = ReadPlan(archive);
        return plan.Metadata;
    }

    public static async Task<MrpackImportResult> ImportAsync(
        HttpClient http,
        string archivePath,
        string destinationGameDirectory,
        bool includeOptionalFiles,
        IProgress<MrpackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationGameDirectory);

        var destination = Path.GetFullPath(destinationGameDirectory);
        var parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidOperationException("Не удалось определить родительскую папку экземпляра.");

        Directory.CreateDirectory(parent);
        if (File.Exists(destination))
            throw new IOException("Путь экземпляра уже занят файлом.");
        if (Directory.Exists(destination))
        {
            if (IsReparsePoint(destination))
                throw new SecurityException("Папка экземпляра не может быть ссылкой или точкой подключения.");
            if (Directory.EnumerateFileSystemEntries(destination).Any())
                throw new IOException("Импорт сборки разрешён только в пустой новый экземпляр.");
        }

        var staging = Path.Combine(parent, ".novacraft-mrpack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);

        try
        {
            using var stream = new FileStream(
                Path.GetFullPath(archivePath), FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            var plan = ReadPlan(archive);

            var selectedFiles = includeOptionalFiles
                ? plan.RequiredFiles.Concat(plan.OptionalFiles).ToArray()
                : plan.RequiredFiles.ToArray();

            var totalBytes = selectedFiles.Sum(x => x.FileSize);
            if (totalBytes > MaximumTotalDownloadBytes)
                throw new InvalidDataException("Общий размер файлов сборки превышает лимит 1 ГБ.");

            var installed = 0;
            progress?.Report(new MrpackProgress("Загрузка файлов сборки", 0, selectedFiles.Length));

            foreach (var file in selectedFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = SafeCombine(staging, file.Path);
                var targetDirectory = Path.GetDirectoryName(target)
                    ?? throw new InvalidDataException("У файла сборки отсутствует папка назначения.");
                Directory.CreateDirectory(targetDirectory);

                await DownloadFileAsync(http, file, target, progress, installed, selectedFiles.Length, cancellationToken);
                installed++;
            }

            var downloadedPaths = plan.RequiredFiles
                .Concat(plan.OptionalFiles)
                .Select(file => file.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            CopyOverrides(archive, staging, "overrides/", downloadedPaths);
            CopyOverrides(archive, staging, "client-overrides/", downloadedPaths);

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                if (Directory.EnumerateFileSystemEntries(destination).Any())
                    throw new IOException("Папка назначения перестала быть пустой во время импорта.");
                Directory.Delete(destination);
            }

            Directory.Move(staging, destination);
            progress?.Report(new MrpackProgress("Импорт завершён", selectedFiles.Length, selectedFiles.Length));
            return new MrpackImportResult(
                plan.Metadata,
                installed,
                includeOptionalFiles ? 0 : plan.OptionalFiles.Count,
                plan.UnsupportedFiles);
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    public static async Task ExportAsync(
        string sourceGameDirectory,
        string destinationArchivePath,
        string name,
        string minecraftVersion,
        string loader,
        string loaderVersion,
        IProgress<MrpackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceGameDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationArchivePath);

        var source = Path.GetFullPath(sourceGameDirectory);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException("Папка выбранного экземпляра не найдена.");

        var target = Path.GetFullPath(destinationArchivePath);
        if (!string.Equals(Path.GetExtension(target), ".mrpack", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Файл экспорта должен иметь расширение .mrpack.");
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 128)
            throw new InvalidDataException("Название сборки должно содержать от 1 до 128 символов.");
        if (string.IsNullOrWhiteSpace(minecraftVersion) || minecraftVersion.Length > 128)
            throw new InvalidDataException("Версия Minecraft некорректна.");

        var normalizedLoader = loader.Trim().ToLowerInvariant();
        var dependencies = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["minecraft"] = minecraftVersion.Trim()
        };

        if (normalizedLoader != "vanilla")
        {
            if (string.IsNullOrWhiteSpace(loaderVersion))
                throw new InvalidOperationException(
                    "Точная версия загрузчика ещё не записана. Сначала установи и запусти эту сборку, затем экспортируй её.");
            var key = normalizedLoader switch
            {
                "fabric" => "fabric-loader",
                "quilt" => "quilt-loader",
                "forge" => "forge",
                "neoforge" => "neoforge",
                _ => throw new NotSupportedException("Этот загрузчик нельзя экспортировать в .mrpack.")
            };
            dependencies[key] = loaderVersion.Trim();
        }

        var exportedFolders = new[] { "mods", "config", "resourcepacks", "shaderpacks" };
        var files = new List<(string Source, string Relative)>();
        foreach (var folder in exportedFolders)
        {
            var directory = Path.Combine(source, folder);
            if (Directory.Exists(directory))
                CollectExportFiles(directory, folder, files, cancellationToken);
        }

        foreach (var nameToCopy in new[] { "options.txt" })
        {
            var file = Path.Combine(source, nameToCopy);
            if (File.Exists(file))
                files.Add((file, nameToCopy));
        }

        if (files.Count > MaximumArchiveEntries)
            throw new InvalidDataException("В сборке слишком много файлов для экспорта.");
        var totalBytes = files.Sum(x => new FileInfo(x.Source).Length);
        if (totalBytes > MaximumTotalDownloadBytes)
            throw new InvalidDataException("Размер экспортируемых файлов превышает лимит 1 ГБ.");

        var index = new Dictionary<string, object?>
        {
            ["formatVersion"] = 1,
            ["game"] = "minecraft",
            ["versionId"] = Guid.NewGuid().ToString("N"),
            ["name"] = name.Trim(),
            ["summary"] = "Экспортировано из NovaCraft",
            ["files"] = Array.Empty<object>(),
            ["dependencies"] = dependencies
        };

        var directoryPath = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directoryPath))
            Directory.CreateDirectory(directoryPath);

        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fileStream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                var indexEntry = zip.CreateEntry("modrinth.index.json", CompressionLevel.Optimal);
                await using (var indexStream = indexEntry.Open())
                {
                    await JsonSerializer.SerializeAsync(indexStream, index, JsonOptions, cancellationToken);
                }

                var completed = 0;
                foreach (var item in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = zip.CreateEntry("overrides/" + item.Relative.Replace(Path.DirectorySeparatorChar, '/'),
                        CompressionLevel.Optimal);
                    await using var entryStream = entry.Open();
                    await using var input = new FileStream(
                        item.Source, FileMode.Open, FileAccess.Read, FileShare.Read,
                        128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await input.CopyToAsync(entryStream, 128 * 1024, cancellationToken);
                    completed++;
                    progress?.Report(new MrpackProgress("Упаковка файлов", completed, files.Count, item.Relative));
                }
            }

            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static bool IsAllowedDownloadUri(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               uri.Scheme == Uri.UriSchemeHttps &&
               string.IsNullOrEmpty(uri.UserInfo) &&
               AllowedDownloadHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);
    }

    private static MrpackPlan ReadPlan(ZipArchive archive)
    {
        if (archive.Entries.Count is < 1 or > MaximumArchiveEntries)
            throw new InvalidDataException("В архиве сборки недопустимое количество записей.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            ValidateArchiveEntry(entry);
            if (!names.Add(entry.FullName))
                throw new InvalidDataException("В архиве есть повторяющиеся пути: " + entry.FullName);
            expandedBytes = checked(expandedBytes + entry.Length);
            if (expandedBytes > MaximumExpandedArchiveBytes)
                throw new InvalidDataException("Распакованный размер архива превышает лимит 2 ГБ.");
        }

        var indexEntry = archive.GetEntry("modrinth.index.json")
            ?? throw new InvalidDataException("В архиве отсутствует modrinth.index.json.");
        if (indexEntry.Length <= 0 || indexEntry.Length > MaximumIndexBytes)
            throw new InvalidDataException("Размер modrinth.index.json недопустим.");

        using var indexStream = indexEntry.Open();
        using var memory = new MemoryStream();
        indexStream.CopyTo(memory);
        var index = JsonSerializer.Deserialize<MrpackIndex>(memory.ToArray(), JsonOptions)
            ?? throw new InvalidDataException("Не удалось прочитать modrinth.index.json.");

        if (index.FormatVersion != 1)
            throw new NotSupportedException("Поддерживается только формат Modrinth .mrpack версии 1.");
        if (!string.Equals(index.Game, "minecraft", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Этот .mrpack не предназначен для Minecraft Java Edition.");
        if (string.IsNullOrWhiteSpace(index.Name) || index.Name.Length > 128 ||
            string.IsNullOrWhiteSpace(index.VersionId) || index.VersionId.Length > 128)
            throw new InvalidDataException("В манифесте отсутствует название или идентификатор версии сборки.");
        if (index.Dependencies is null ||
            string.IsNullOrWhiteSpace(index.Dependencies.Minecraft) ||
            index.Dependencies.Minecraft.Length > 128)
            throw new InvalidDataException("В манифесте отсутствует версия Minecraft.");

        var (loader, loaderVersion) = ReadLoader(index.Dependencies);
        var required = new List<MrpackFilePlan>();
        var optional = new List<MrpackFilePlan>();
        var unsupported = 0;
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long declaredDownloadBytes = 0;

        foreach (var file in index.Files ?? new List<MrpackFileIndex>())
        {
            if (file is null)
                throw new InvalidDataException("В списке файлов обнаружена пустая запись.");
            var relativePath = ValidateRelativePath(file.Path);
            if (!seenPaths.Add(relativePath))
                throw new InvalidDataException("В манифесте повторяется путь: " + relativePath);

            var clientEnvironment = string.IsNullOrWhiteSpace(file.Env?.Client)
                ? "required"
                : file.Env!.Client.Trim().ToLowerInvariant();
            if (clientEnvironment == "unsupported")
            {
                unsupported++;
                continue;
            }
            if (clientEnvironment is not ("required" or "optional"))
                throw new InvalidDataException("В манифесте неизвестное значение env.client.");

            if (file.FileSize < 0 || file.FileSize > MaximumSingleFileBytes)
                throw new InvalidDataException("Размер файла сборки выходит за допустимые пределы: " + relativePath);

            ValidateHash(file.Hashes?.Sha1, 40, "SHA-1", relativePath);
            ValidateHash(file.Hashes?.Sha512, 128, "SHA-512", relativePath);

            var downloads = (file.Downloads ?? new List<string>())
                .Where(IsAllowedDownloadUri)
                .Select(x => new Uri(x, UriKind.Absolute))
                .ToArray();
            if (downloads.Length == 0)
                throw new SecurityException("У файла нет разрешённой HTTPS-ссылки: " + relativePath);

            declaredDownloadBytes = checked(declaredDownloadBytes + file.FileSize);
            if (declaredDownloadBytes > MaximumTotalDownloadBytes)
                throw new InvalidDataException("Общий размер файлов сборки превышает лимит 1 ГБ.");

            var plan = new MrpackFilePlan(
                relativePath,
                file.FileSize,
                file.Hashes!.Sha1!,
                file.Hashes.Sha512!,
                downloads[0]);

            if (clientEnvironment == "optional")
                optional.Add(plan);
            else
                required.Add(plan);
        }

        return new MrpackPlan(
            new MrpackMetadata(
                index.Name.Trim(),
                index.VersionId.Trim(),
                index.Dependencies.Minecraft.Trim(),
                loader,
                loaderVersion,
                required.Count,
                optional.Count,
                unsupported),
            required,
            optional,
            unsupported);
    }

    private static (string Loader, string LoaderVersion) ReadLoader(MrpackDependencies dependencies)
    {
        var loaders = new List<(string Key, string Id)>();
        if (!string.IsNullOrWhiteSpace(dependencies.FabricLoader)) loaders.Add(("fabric-loader", "fabric"));
        if (!string.IsNullOrWhiteSpace(dependencies.QuiltLoader)) loaders.Add(("quilt-loader", "quilt"));
        if (!string.IsNullOrWhiteSpace(dependencies.Forge)) loaders.Add(("forge", "forge"));
        if (!string.IsNullOrWhiteSpace(dependencies.NeoForge)) loaders.Add(("neoforge", "neoforge"));

        if (loaders.Count > 1)
            throw new InvalidDataException("В сборке указано несколько несовместимых загрузчиков.");
        if (loaders.Count == 0)
            return ("vanilla", string.Empty);

        var selected = loaders[0];
        var version = selected.Key switch
        {
            "fabric-loader" => dependencies.FabricLoader,
            "quilt-loader" => dependencies.QuiltLoader,
            "forge" => dependencies.Forge,
            "neoforge" => dependencies.NeoForge,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(version) || version.Length > 128)
            throw new InvalidDataException("Версия загрузчика в манифесте недопустима.");
        return (selected.Id, version.Trim());
    }

    private static void ValidateArchiveEntry(ZipArchiveEntry entry)
    {
        if (string.IsNullOrEmpty(entry.FullName))
            throw new InvalidDataException("В архиве найдена запись без имени.");

        var name = entry.FullName.TrimEnd('/');
        if (name.Length > 0)
            ValidateRelativePath(name);

        var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixMode == 0xA000 ||
            (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
            throw new SecurityException("Архив содержит ссылку или reparse-point: " + entry.FullName);

        if (entry.Length > MaximumSingleFileBytes && !entry.FullName.EndsWith("/", StringComparison.Ordinal))
            throw new InvalidDataException("Один файл архива превышает лимит 250 МБ: " + entry.FullName);

        if (entry.Length > 1024 * 1024)
        {
            if (entry.CompressedLength <= 0 ||
                entry.Length / Math.Max(1, entry.CompressedLength) > MaximumCompressionRatio)
                throw new InvalidDataException("Обнаружена подозрительная степень сжатия: " + entry.FullName);
        }
    }

    private static string ValidateRelativePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException("Путь файла сборки пуст.");

        var path = value.Trim();
        if (path.Length > 512 ||
            path.Contains('\\') ||
            path.Contains(':') ||
            path.StartsWith("/", StringComparison.Ordinal) ||
            Path.IsPathRooted(path) ||
            path.IndexOf('\0') >= 0)
            throw new SecurityException("В архиве указан небезопасный путь: " + value);

        var segments = path.Split('/');
        if (segments.Any(x => string.IsNullOrWhiteSpace(x) || x is "." or ".."))
            throw new SecurityException("В архиве указан путь с недопустимым сегментом: " + value);

        return string.Join('/', segments);
    }

    private static void ValidateHash(string? value, int expectedLength, string label, string path)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length != expectedLength ||
            !value.All(Uri.IsHexDigit))
            throw new InvalidDataException($"У файла {path} отсутствует корректный {label}.");
    }

    private static string SafeCombine(string root, string relative)
    {
        var cleanRelative = ValidateRelativePath(relative);
        var basePath = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var platformRelative = cleanRelative.Replace('/', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(root, platformRelative));
        if (!fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь сборки выходит за пределы папки экземпляра.");
        return fullPath;
    }

    private static async Task DownloadFileAsync(
        HttpClient http,
        MrpackFilePlan file,
        string destination,
        IProgress<MrpackProgress>? progress,
        int completed,
        int totalFiles,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            using var response = await http.GetAsync(
                file.DownloadUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            var finalUri = response.RequestMessage?.RequestUri ?? file.DownloadUri;
            if (finalUri.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(finalUri.UserInfo) ||
                !AllowedDownloadHosts.Contains(finalUri.Host, StringComparer.OrdinalIgnoreCase))
                throw new SecurityException("Ссылка после перенаправления выходит за список разрешённых HTTPS-хостов.");

            if (response.Content.Headers.ContentLength is long contentLength &&
                contentLength != file.FileSize)
                throw new InvalidDataException("Размер загружаемого файла не совпадает с манифестом.");

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
            var buffer = new byte[128 * 1024];
            long downloaded = 0;

            while (true)
            {
                var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (read == 0) break;

                downloaded += read;
                if (downloaded > file.FileSize || downloaded > MaximumSingleFileBytes)
                    throw new InvalidDataException("Файл оказался больше указанного в .mrpack размера.");

                sha1.AppendData(buffer, 0, read);
                sha512.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            await output.FlushAsync(cancellationToken);
            if (downloaded != file.FileSize)
                throw new InvalidDataException("Загруженный файл неполный: " + file.Path);

            var actualSha1 = Convert.ToHexString(sha1.GetHashAndReset());
            var actualSha512 = Convert.ToHexString(sha512.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualSha1),
                    Convert.FromHexString(file.Sha1)) ||
                !CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualSha512),
                    Convert.FromHexString(file.Sha512)))
                throw new CryptographicException("Хеш загруженного файла не совпадает с .mrpack: " + file.Path);

            File.Move(temporary, destination, overwrite: false);
            progress?.Report(new MrpackProgress("Загрузка файлов сборки", completed + 1, totalFiles, file.Path));
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static void CopyOverrides(
        ZipArchive archive,
        string staging,
        string prefix,
        HashSet<string> downloadedPaths)
    {
        foreach (var entry in archive.Entries)
        {
            if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                continue;

            var relative = entry.FullName[prefix.Length..];
            var safeRelative = ValidateRelativePath(relative);
            if (safeRelative.Equals("modrinth.index.json", StringComparison.OrdinalIgnoreCase))
                throw new SecurityException("Overrides не могут заменять modrinth.index.json.");
            if (downloadedPaths.Contains(safeRelative))
                throw new SecurityException("Overrides не могут подменять файл, проверяемый по хешу: " + safeRelative);
            if (entry.Length > MaximumSingleFileBytes)
                throw new InvalidDataException("Файл в overrides превышает лимит 250 МБ: " + relative);

            var destination = SafeCombine(staging, safeRelative);
            var directory = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(directory);

            using var input = entry.Open();
            using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            CopyBounded(input, output, MaximumSingleFileBytes);
        }
    }

    private static void CopyBounded(Stream input, Stream output, long maxBytes)
    {
        var buffer = new byte[128 * 1024];
        long total = 0;
        while (true)
        {
            var read = input.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("Файл overrides распаковывается за пределы лимита.");
            output.Write(buffer, 0, read);
        }
        output.Flush();
    }

    private static void CollectExportFiles(
        string directory,
        string relativeRoot,
        List<(string Source, string Relative)> files,
        CancellationToken cancellationToken)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new SecurityException("Экспорт сборки не включает ссылки и reparse-points: " + entry);

            var name = Path.GetFileName(entry);
            var relative = relativeRoot + "/" + name;
            ValidateRelativePath(relative);

            if ((attributes & FileAttributes.Directory) != 0)
            {
                CollectExportFiles(entry, relative, files, cancellationToken);
                continue;
            }

            var size = new FileInfo(entry).Length;
            if (size > MaximumSingleFileBytes)
                throw new InvalidDataException("Файл сборки превышает лимит 250 МБ: " + relative);
            files.Add((entry, relative));
            if (files.Count > MaximumArchiveEntries)
                throw new InvalidDataException("В сборке слишком много файлов для экспорта.");
        }
    }

    private static bool IsReparsePoint(string path)
    {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Preserve the original import exception; the diagnostics log can report the orphaned staging folder.
        }
    }

    private sealed record MrpackPlan(
        MrpackMetadata Metadata,
        List<MrpackFilePlan> RequiredFiles,
        List<MrpackFilePlan> OptionalFiles,
        int UnsupportedFiles);

    private sealed record MrpackFilePlan(
        string Path,
        long FileSize,
        string Sha1,
        string Sha512,
        Uri DownloadUri);

    private sealed class MrpackIndex
    {
        public int FormatVersion { get; set; }
        public string Game { get; set; } = "";
        public string VersionId { get; set; } = "";
        public string Name { get; set; } = "";
        public List<MrpackFileIndex> Files { get; set; } = new();
        public MrpackDependencies? Dependencies { get; set; }
    }

    private sealed class MrpackFileIndex
    {
        public string Path { get; set; } = "";
        public MrpackHashes? Hashes { get; set; }
        public List<string> Downloads { get; set; } = new();
        public long FileSize { get; set; }
        public MrpackEnvironment? Env { get; set; }
    }

    private sealed class MrpackHashes
    {
        public string? Sha1 { get; set; }
        public string? Sha512 { get; set; }
    }

    private sealed class MrpackEnvironment
    {
        public string? Client { get; set; }
    }

    private sealed class MrpackDependencies
    {
        [JsonPropertyName("minecraft")]
        public string Minecraft { get; set; } = "";

        [JsonPropertyName("fabric-loader")]
        public string? FabricLoader { get; set; }

        [JsonPropertyName("quilt-loader")]
        public string? QuiltLoader { get; set; }

        [JsonPropertyName("forge")]
        public string? Forge { get; set; }

        [JsonPropertyName("neoforge")]
        public string? NeoForge { get; set; }
    }
}
