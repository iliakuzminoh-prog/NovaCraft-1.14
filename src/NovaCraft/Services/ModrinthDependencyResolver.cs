using System.Globalization;
using System.Net;
using System.Security;
using System.Text;
using System.Text.Json.Nodes;

namespace NovaCraft.Services;

public sealed record ModrinthInstallableFile(
    string ProjectId,
    string VersionId,
    string VersionNumber,
    string FileName,
    Uri DownloadUri,
    string Sha512,
    long Size,
    bool InstalledAsDependency);

public sealed record ModrinthDependencyIssue(
    string ProjectId,
    string? FileName,
    string DependencyType,
    string Reason);

public sealed record ModrinthInstalledIncompatibility(
    string ProjectId,
    string DisplayName,
    string SourceProjectId,
    string InstalledVersionId);

public sealed record ModrinthDependencyResolution(
    IReadOnlyList<ModrinthInstallableFile> RequiredFiles,
    IReadOnlyList<ModrinthInstallableFile> OptionalFiles,
    IReadOnlyList<string> IncompatibleDependencies,
    IReadOnlyList<ModrinthDependencyIssue> UnresolvedRequired,
    IReadOnlyList<ModrinthDependencyIssue> UnresolvedOptional,
    int EmbeddedDependenciesSkipped)
{
    /// <summary>
    /// Conflicts declared by required projects against projects already tracked
    /// in this instance's verified Modrinth manifest. These block installation.
    /// </summary>
    public IReadOnlyList<ModrinthInstalledIncompatibility> InstalledConflicts { get; init; }
        = Array.Empty<ModrinthInstalledIncompatibility>();

    /// <summary>
    /// Conflicts declared by optional projects against already installed projects.
    /// They block only the optional part of the plan, not the required installation.
    /// </summary>
    public IReadOnlyList<ModrinthInstalledIncompatibility> OptionalInstalledConflicts { get; init; }
        = Array.Empty<ModrinthInstalledIncompatibility>();
}

/// <summary>
/// Resolves the Modrinth dependency graph for a specific Minecraft version and loader.
/// Required dependencies are traversed first. Optional dependencies and their required
/// dependency closures are kept separate so the UI can ask before installing them.
/// </summary>
public static class ModrinthDependencyResolver
{
    private static readonly Uri ApiRoot = new("https://api.modrinth.com/v2/");
    private const int MaximumApiResponseBytes = 8 * 1024 * 1024;
    private const int MaximumDependencyDepth = 24;
    private const int MaximumResolvedProjects = 128;
    private const long MaximumModBytes = 250L * 1024 * 1024;

    public static JsonObject SelectBestCompatibleVersion(
        JsonArray versions,
        string gameVersion,
        string loader)
    {
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);

        var selected = versions
            .OfType<JsonObject>()
            .Where(item => IsCompatible(item, gameVersion, loader))
            .OrderByDescending(item => VersionTypeRank(ReadString(item, "version_type")))
            .ThenByDescending(item => ParseDate(ReadString(item, "date_published")))
            .FirstOrDefault();

        return selected
            ?? throw new InvalidOperationException(
                $"Modrinth не вернул совместимую версию для Minecraft {gameVersion} и загрузчика {loader}.");
    }

    public static async Task<JsonObject> GetBestCompatibleProjectVersionAsync(
        HttpClient http,
        string projectId,
        string gameVersion,
        string loader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);

        var gameFilter = Uri.EscapeDataString(
            System.Text.Json.JsonSerializer.Serialize(new[] { gameVersion }));
        var loaderFilter = Uri.EscapeDataString(
            System.Text.Json.JsonSerializer.Serialize(new[] { loader }));
        var endpoint = new Uri(
            ApiRoot,
            "project/" + Uri.EscapeDataString(projectId) +
            "/version?game_versions=" + gameFilter +
            "&loaders=" + loaderFilter +
            "&include_changelog=false");

        var node = await GetJsonAsync(http, endpoint, cancellationToken);
        var versions = node as JsonArray
            ?? throw new InvalidDataException("Modrinth вернул некорректный список версий проекта.");

        return SelectBestCompatibleVersion(versions, gameVersion, loader);
    }

    public static async Task<ModrinthDependencyResolution> ResolveAsync(
        HttpClient http,
        string rootProjectId,
        JsonObject rootVersion,
        string gameVersion,
        string loader,
        IReadOnlyDictionary<string, string>? installedProjectVersions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootProjectId);
        ArgumentNullException.ThrowIfNull(rootVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);

        var rootVersionId = RequiredString(rootVersion, "id", "Modrinth не вернул ID выбранной версии.");
        var actualRootProjectId = RequiredString(
            rootVersion, "project_id", "Modrinth не вернул ID проекта выбранной версии.");
        if (!string.Equals(actualRootProjectId, rootProjectId, StringComparison.Ordinal))
            throw new InvalidDataException("Выбранная версия принадлежит другому проекту Modrinth.");

        EnsureCompatible(rootVersion, gameVersion, loader, rootProjectId);
        var rootFile = CreateInstallableFile(rootVersion, isDependency: false);

        var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (installedProjectVersions is not null)
        {
            foreach (var pair in installedProjectVersions)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                    throw new InvalidDataException("Манифест установленных модов содержит пустой ID проекта или версии.");
                if (!installed.TryAdd(pair.Key, pair.Value))
                    throw new InvalidDataException("Манифест содержит повторяющийся ID проекта: " + pair.Key);
            }
        }

        var requiredFiles = new List<ModrinthInstallableFile>();
        var optionalFiles = new List<ModrinthInstallableFile>();
        var incompatible = new List<string>();
        var installedConflicts = new List<ModrinthInstalledIncompatibility>();
        var optionalInstalledConflicts = new List<ModrinthInstalledIncompatibility>();
        var unresolvedRequired = new List<ModrinthDependencyIssue>();
        var unresolvedOptional = new List<ModrinthDependencyIssue>();
        var embeddedSkipped = 0;

        if (installed.TryGetValue(rootProjectId, out var installedRootVersion))
        {
            if (!string.Equals(installedRootVersion, rootVersionId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Проект уже установлен в версии {installedRootVersion}. " +
                    "Безопасное обновление этого мода ещё не выполнено; существующий файл не будет заменён.");
            }
        }
        else
        {
            requiredFiles.Add(rootFile);
        }

        var requiredProjects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [rootProjectId] = rootVersionId
        };
        var requiredQueue = new Queue<TraversalItem>();
        var processedRequiredVersions = new HashSet<string>(StringComparer.Ordinal);
        requiredQueue.Enqueue(new TraversalItem(rootVersion, rootProjectId, 0));

        var optionalRoots = new List<TraversalItem>();
        var resolvedCount = 1;

        while (requiredQueue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = requiredQueue.Dequeue();
            EnsureDepth(current.Depth);
            var currentVersionId = RequiredString(current.Version, "id", "В графе зависимостей отсутствует ID версии.");
            if (!processedRequiredVersions.Add(currentVersionId))
                continue;

            foreach (var dependency in ReadDependencies(current.Version))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var type = ReadString(dependency, "dependency_type").ToLowerInvariant();
                switch (type)
                {
                    case "required":
                    {
                        if (!HasProjectOrVersionReference(dependency))
                        {
                            unresolvedRequired.Add(CreateIssue(
                                dependency,
                                type,
                                "Обязательная зависимость не имеет project_id или version_id; автоматически найти её нельзя."));
                            continue;
                        }

                        var resolved = await ResolveDependencyVersionAsync(
                            http, dependency, gameVersion, loader, cancellationToken);
                        var projectId = RequiredString(
                            resolved, "project_id", "В ответе Modrinth у зависимости отсутствует project_id.");
                        var versionId = RequiredString(
                            resolved, "id", "В ответе Modrinth у зависимости отсутствует ID версии.");

                        if (installed.TryGetValue(projectId, out var installedVersion))
                        {
                            if (HasPinnedVersion(dependency) &&
                                !string.Equals(installedVersion, versionId, StringComparison.Ordinal))
                            {
                                throw new InvalidOperationException(
                                    $"Обязательная зависимость {projectId} требует версию {versionId}, " +
                                    $"но в экземпляре уже записана версия {installedVersion}.");
                            }
                            continue;
                        }

                        if (requiredProjects.TryGetValue(projectId, out var knownVersion))
                        {
                            if (!string.Equals(knownVersion, versionId, StringComparison.Ordinal))
                                throw CreateVersionConflict(projectId, knownVersion, versionId);
                            continue;
                        }

                        if (requiredProjects.Count + optionalFiles.Count >= MaximumResolvedProjects)
                            throw new InvalidDataException("Граф зависимостей превышает лимит 128 проектов.");

                        var file = CreateInstallableFile(resolved, isDependency: true);
                        requiredProjects.Add(projectId, versionId);
                        requiredFiles.Add(file);
                        requiredQueue.Enqueue(new TraversalItem(resolved, projectId, current.Depth + 1));
                        resolvedCount++;
                        break;
                    }

                    case "optional":
                    {
                        if (!HasProjectOrVersionReference(dependency))
                        {
                            unresolvedOptional.Add(CreateIssue(
                                dependency,
                                type,
                                "Необязательная внешняя зависимость не имеет project_id или version_id."));
                            continue;
                        }

                        if (requiredProjects.Count + optionalRoots.Count >= MaximumResolvedProjects)
                            throw new InvalidDataException("Граф зависимостей превышает лимит 128 проектов.");

                        optionalRoots.Add(new TraversalItem(
                            await ResolveDependencyVersionAsync(
                                http, dependency, gameVersion, loader, cancellationToken),
                            ReadString(dependency, "project_id"),
                            current.Depth + 1));
                        break;
                    }

                    case "incompatible":
                    {
                        incompatible.Add(FormatDependencyName(dependency));
                        AddInstalledIncompatibility(
                            dependency,
                            current.ProjectId,
                            installed,
                            installedConflicts);
                        break;
                    }

                    case "embedded":
                        embeddedSkipped++;
                        break;

                    default:
                        throw new InvalidDataException(
                            "Modrinth вернул неизвестный тип зависимости: " +
                            (string.IsNullOrWhiteSpace(type) ? "(пусто)" : type));
                }
            }
        }

        var optionalProjects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var optionalQueue = new Queue<TraversalItem>();
        foreach (var candidate in optionalRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnqueueOptional(candidate, requiredProjects, optionalProjects, optionalFiles, optionalQueue, installed);
        }

        var processedOptionalVersions = new HashSet<string>(StringComparer.Ordinal);
        while (optionalQueue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = optionalQueue.Dequeue();
            EnsureDepth(current.Depth);
            var currentVersionId = RequiredString(current.Version, "id", "В необязательной зависимости отсутствует ID версии.");
            if (!processedOptionalVersions.Add(currentVersionId))
                continue;

            foreach (var dependency in ReadDependencies(current.Version))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var type = ReadString(dependency, "dependency_type").ToLowerInvariant();
                switch (type)
                {
                    case "required":
                    case "optional":
                    {
                        if (!HasProjectOrVersionReference(dependency))
                        {
                            var issue = CreateIssue(
                                dependency,
                                type,
                                "Зависимость необязательного мода не имеет project_id или version_id.");
                            unresolvedOptional.Add(issue);
                            continue;
                        }

                        var resolved = await ResolveDependencyVersionAsync(
                            http, dependency, gameVersion, loader, cancellationToken);
                        var candidate = new TraversalItem(
                            resolved,
                            ReadString(resolved, "project_id"),
                            current.Depth + 1);
                        EnqueueOptional(candidate, requiredProjects, optionalProjects, optionalFiles, optionalQueue, installed);
                        break;
                    }

                    case "incompatible":
                        incompatible.Add(FormatDependencyName(dependency));
                        AddInstalledIncompatibility(
                            dependency,
                            current.ProjectId,
                            installed,
                            optionalInstalledConflicts);
                        break;

                    case "embedded":
                        embeddedSkipped++;
                        break;

                    default:
                        throw new InvalidDataException(
                            "Modrinth вернул неизвестный тип зависимости: " +
                            (string.IsNullOrWhiteSpace(type) ? "(пусто)" : type));
                }
            }
        }

        if (resolvedCount + optionalFiles.Count > MaximumResolvedProjects)
            throw new InvalidDataException("Граф зависимостей превышает лимит 128 проектов.");

        return new ModrinthDependencyResolution(
            requiredFiles,
            optionalFiles,
            incompatible.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            unresolvedRequired,
            unresolvedOptional,
            embeddedSkipped)
        {
            InstalledConflicts = installedConflicts.Distinct().ToArray(),
            OptionalInstalledConflicts = optionalInstalledConflicts.Distinct().ToArray()
        };
    }

    private static void EnqueueOptional(
        TraversalItem candidate,
        IReadOnlyDictionary<string, string> requiredProjects,
        IDictionary<string, string> optionalProjects,
        ICollection<ModrinthInstallableFile> optionalFiles,
        Queue<TraversalItem> optionalQueue,
        IReadOnlyDictionary<string, string> installed)
    {
        var projectId = RequiredString(
            candidate.Version, "project_id", "В необязательной зависимости отсутствует project_id.");
        var versionId = RequiredString(
            candidate.Version, "id", "В необязательной зависимости отсутствует ID версии.");

        if (installed.ContainsKey(projectId))
            return;

        if (requiredProjects.TryGetValue(projectId, out var requiredVersion))
        {
            if (!string.Equals(requiredVersion, versionId, StringComparison.Ordinal))
                throw CreateVersionConflict(projectId, requiredVersion, versionId);
            return;
        }

        if (optionalProjects.TryGetValue(projectId, out var knownVersion))
        {
            if (!string.Equals(knownVersion, versionId, StringComparison.Ordinal))
                throw CreateVersionConflict(projectId, knownVersion, versionId);
            return;
        }

        if (requiredProjects.Count + optionalProjects.Count >= MaximumResolvedProjects)
            throw new InvalidDataException("Граф зависимостей превышает лимит 128 проектов.");

        optionalProjects.Add(projectId, versionId);
        optionalFiles.Add(CreateInstallableFile(candidate.Version, isDependency: true));
        optionalQueue.Enqueue(candidate);
    }

    private static async Task<JsonObject> ResolveDependencyVersionAsync(
        HttpClient http,
        JsonObject dependency,
        string gameVersion,
        string loader,
        CancellationToken cancellationToken)
    {
        var versionId = ReadString(dependency, "version_id");
        var projectId = ReadString(dependency, "project_id");

        if (!string.IsNullOrWhiteSpace(versionId))
        {
            var uri = new Uri(ApiRoot, "version/" + Uri.EscapeDataString(versionId));
            var node = await GetJsonAsync(http, uri, cancellationToken);
            var resolved = node as JsonObject
                ?? throw new InvalidDataException("Modrinth вернул некорректное описание зависимой версии.");

            var actualProjectId = RequiredString(
                resolved, "project_id", "Modrinth не указал project_id зависимой версии.");
            if (!string.IsNullOrWhiteSpace(projectId) &&
                !string.Equals(actualProjectId, projectId, StringComparison.Ordinal))
                throw new InvalidDataException("ID версии зависимости не соответствует project_id в манифесте.");

            EnsureCompatible(resolved, gameVersion, loader, actualProjectId);
            return resolved;
        }

        if (string.IsNullOrWhiteSpace(projectId))
            throw new InvalidDataException("Для зависимости не указан project_id или version_id.");

        var gameFilter = Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(new[] { gameVersion }));
        var loaderFilter = Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(new[] { loader }));
        var endpoint = new Uri(
            ApiRoot,
            "project/" + Uri.EscapeDataString(projectId) +
            "/version?game_versions=" + gameFilter +
            "&loaders=" + loaderFilter +
            "&include_changelog=false");

        var versionsNode = await GetJsonAsync(http, endpoint, cancellationToken);
        var versions = versionsNode as JsonArray
            ?? throw new InvalidDataException("Modrinth вернул некорректный список версий зависимости.");
        return SelectBestCompatibleVersion(versions, gameVersion, loader);
    }

    private static async Task<JsonNode> GetJsonAsync(
        HttpClient http,
        Uri uri,
        CancellationToken cancellationToken)
    {
        EnsureOfficialApiUri(uri);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        var finalUri = response.RequestMessage?.RequestUri ?? uri;
        EnsureOfficialApiUri(finalUri);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is long length &&
            (length <= 0 || length > MaximumApiResponseBytes))
            throw new InvalidDataException("Ответ Modrinth API превышает лимит 8 МБ.");

        var bytes = await ReadBoundedAsync(
            response.Content,
            MaximumApiResponseBytes,
            cancellationToken);
        return JsonNode.Parse(Encoding.UTF8.GetString(bytes))
            ?? throw new InvalidDataException("Modrinth API вернул пустой JSON.");
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        await using var input = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];

        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            if (read == 0)
                break;
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException("Ответ Modrinth API превышает лимит 8 МБ.");
            output.Write(buffer, 0, read);
        }

        if (output.Length == 0)
            throw new InvalidDataException("Modrinth API вернул пустой ответ.");
        return output.ToArray();
    }

    private static void EnsureOfficialApiUri(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.Equals(uri.Host, "api.modrinth.com", StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Запрос зависимостей разрешён только к официальному HTTPS API Modrinth.");
    }

    private static bool IsCompatible(JsonObject version, string gameVersion, string loader)
    {
        var gameVersions = version["game_versions"] as JsonArray;
        var loaders = version["loaders"] as JsonArray;
        return gameVersions?.Any(item =>
                   string.Equals(item?.ToString(), gameVersion, StringComparison.OrdinalIgnoreCase)) == true &&
               loaders?.Any(item =>
                   string.Equals(item?.ToString(), loader, StringComparison.OrdinalIgnoreCase)) == true;
    }

    private static void EnsureCompatible(
        JsonObject version,
        string gameVersion,
        string loader,
        string projectId)
    {
        if (!IsCompatible(version, gameVersion, loader))
        {
            throw new InvalidDataException(
                $"Закреплённая версия зависимости {projectId} несовместима с Minecraft {gameVersion} / {loader}. " +
                "Лаунчер не будет подменять её другой версией.");
        }
    }

    private static ModrinthInstallableFile CreateInstallableFile(JsonObject version, bool isDependency)
    {
        var projectId = RequiredString(version, "project_id", "В версии Modrinth отсутствует project_id.");
        var versionId = RequiredString(version, "id", "В версии Modrinth отсутствует ID.");
        var versionNumber = ReadString(version, "version_number");
        var files = version["files"] as JsonArray
            ?? throw new InvalidDataException("У версии Modrinth отсутствует список файлов.");

        var file = files
            .OfType<JsonObject>()
            .FirstOrDefault(item => item["primary"]?.GetValue<bool>() == true)
            ?? files.OfType<JsonObject>().FirstOrDefault()
            ?? throw new InvalidDataException("У версии Modrinth отсутствует доступный файл.");

        var fileName = RequiredString(file, "filename", "Modrinth не указал имя файла.");
        ValidateJarFileName(fileName);

        var url = RequiredString(file, "url", "Modrinth не указал ссылку на файл.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var downloadUri) ||
            downloadUri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(downloadUri.UserInfo) ||
            !string.Equals(downloadUri.Host, "cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Файл мода должен загружаться только с официального HTTPS CDN Modrinth.");

        var sha512 = RequiredString(file["hashes"] as JsonObject, "sha512", "У файла отсутствует SHA-512.");
        if (sha512.Length != 128 || !sha512.All(Uri.IsHexDigit))
            throw new InvalidDataException("SHA-512 файла Modrinth имеет некорректный формат.");

        if (!TryReadLong(file["size"], out var size) || size is <= 0 or > MaximumModBytes)
            throw new InvalidDataException("Размер JAR-файла Modrinth отсутствует или превышает 250 МБ.");

        return new ModrinthInstallableFile(
            projectId,
            versionId,
            versionNumber,
            fileName,
            downloadUri,
            sha512.ToLowerInvariant(),
            size,
            isDependency);
    }

    private static void ValidateJarFileName(string fileName)
    {
        if (fileName.Length is 0 or > 240 ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.EndsWith(' ') ||
            fileName.EndsWith('.') ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(Path.GetExtension(fileName), ".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Modrinth вернул небезопасное или неподходящее имя JAR-файла.");

        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                    "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }
            .Contains(stem, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Modrinth вернул зарезервированное Windows-имя файла.");
    }

    private static IReadOnlyList<JsonObject> ReadDependencies(JsonObject version)
    {
        if (version["dependencies"] is null)
            return Array.Empty<JsonObject>();
        if (version["dependencies"] is not JsonArray dependencies)
            throw new InvalidDataException("Поле dependencies версии Modrinth имеет неверный тип.");
        return dependencies
            .OfType<JsonObject>()
            .ToArray();
    }

    private static bool HasProjectOrVersionReference(JsonObject dependency) =>
        !string.IsNullOrWhiteSpace(ReadString(dependency, "project_id")) ||
        !string.IsNullOrWhiteSpace(ReadString(dependency, "version_id"));

    private static bool HasPinnedVersion(JsonObject dependency) =>
        !string.IsNullOrWhiteSpace(ReadString(dependency, "version_id"));

    private static void AddInstalledIncompatibility(
        JsonObject dependency,
        string sourceProjectId,
        IReadOnlyDictionary<string, string> installed,
        ICollection<ModrinthInstalledIncompatibility> conflicts)
    {
        var incompatibleProjectId = NullIfWhiteSpace(ReadString(dependency, "project_id"));
        if (incompatibleProjectId is null
            || !installed.TryGetValue(incompatibleProjectId, out var installedVersionId))
        {
            return;
        }

        conflicts.Add(new ModrinthInstalledIncompatibility(
            incompatibleProjectId,
            FormatDependencyName(dependency),
            sourceProjectId,
            installedVersionId));
    }

    private static ModrinthDependencyIssue CreateIssue(
        JsonObject dependency,
        string dependencyType,
        string reason) =>
        new(
            ReadString(dependency, "project_id"),
            NullIfWhiteSpace(ReadString(dependency, "file_name")),
            dependencyType,
            reason);

    private static string FormatDependencyName(JsonObject dependency)
    {
        var name = NullIfWhiteSpace(ReadString(dependency, "file_name"))
                   ?? NullIfWhiteSpace(ReadString(dependency, "project_id"))
                   ?? NullIfWhiteSpace(ReadString(dependency, "version_id"))
                   ?? "неизвестный проект";
        return name;
    }

    private static InvalidDataException CreateVersionConflict(
        string projectId,
        string existingVersion,
        string requiredVersion) =>
        new(
            $"В графе зависимостей обнаружен конфликт версий проекта {projectId}: " +
            $"{existingVersion} и {requiredVersion}. Автоматический выбор небезопасен.");

    private static void EnsureDepth(int depth)
    {
        if (depth > MaximumDependencyDepth)
            throw new InvalidDataException("Глубина графа зависимостей превышает 24 уровня.");
    }

    private static int VersionTypeRank(string? type) => type?.ToLowerInvariant() switch
    {
        "release" => 3,
        "beta" => 2,
        "alpha" => 1,
        _ => 0
    };

    private static DateTimeOffset ParseDate(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var parsed)
            ? parsed
            : DateTimeOffset.MinValue;

    private static string RequiredString(JsonObject? value, string propertyName, string error)
    {
        var result = ReadString(value, propertyName);
        return string.IsNullOrWhiteSpace(result)
            ? throw new InvalidDataException(error)
            : result;
    }

    private static string ReadString(JsonObject? value, string propertyName) =>
        value?[propertyName]?.ToString() ?? string.Empty;

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool TryReadLong(JsonNode? node, out long value)
    {
        if (node is JsonValue jsonValue && jsonValue.TryGetValue<long>(out value))
            return true;
        if (node is JsonValue number && number.TryGetValue<int>(out var integer))
        {
            value = integer;
            return true;
        }
        value = 0;
        return false;
    }

    private sealed record TraversalItem(JsonObject Version, string ProjectId, int Depth);
}
