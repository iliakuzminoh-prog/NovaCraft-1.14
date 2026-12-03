using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace NovaCraft.Services;

public sealed record ModrinthModUpdate(
    string ProjectId,
    string CurrentVersionId,
    string CurrentVersionNumber,
    string CurrentFileName,
    string NewVersionId,
    string NewVersionNumber,
    string NewFileName,
    Uri DownloadUri,
    string Sha512,
    long Size,
    string? Changelog);

public sealed record ModrinthModUpdateCheckResult(
    int CheckedMods,
    IReadOnlyList<ModrinthModUpdate> Updates,
    IReadOnlyList<string> MissingFiles);

/// <summary>
/// Read-only update discovery for files explicitly tracked by novacraft-mods.json.
/// It does not replace or delete installed files.
/// </summary>
public static class ModrinthModUpdateChecker
{
    private static readonly Uri UpdateEndpoint = new("https://api.modrinth.com/v2/version_files/update");
    private const int BatchSize = 64;
    private const int MaximumResponseBytes = 8 * 1024 * 1024;
    private const long MaximumModBytes = 250L * 1024 * 1024;

    public static async Task<ModrinthModUpdateCheckResult> CheckAsync(
        HttpClient http,
        string modsDirectory,
        string minecraftVersion,
        string loader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);

        var root = Path.GetFullPath(modsDirectory);
        var normalizedLoader = loader.Trim().ToLowerInvariant();
        if (normalizedLoader is not ("fabric" or "forge" or "neoforge" or "quilt"))
            throw new ArgumentException(
                "Для проверки модов выбери Fabric, Forge, NeoForge или Quilt.",
                nameof(loader));

        await ModrinthModUpdateRecoveryService.RecoverAsync(
            root, minecraftVersion, normalizedLoader, cancellationToken);

        var verified = new List<ModrinthInstalledMod>();
        var missing = new List<string>();

        // Snapshot and hash-check local files under the same gate as install/update/remove.
        // Release it before remote API calls so a slow network cannot block local actions.
        await ModrinthModFileOperationGate.Gate.WaitAsync(cancellationToken);
        try
        {
            var manifest = ModrinthModManifestStore.Load(root, minecraftVersion, normalizedLoader);
            if (manifest.Mods.Count == 0)
                return new ModrinthModUpdateCheckResult(
                    0, Array.Empty<ModrinthModUpdate>(), Array.Empty<string>());

            if (!Directory.Exists(root))
                return new ModrinthModUpdateCheckResult(
                    0, Array.Empty<ModrinthModUpdate>(),
                    manifest.Mods.Select(item => item.FileName).ToArray());

            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Папка mods не может быть ссылкой.");

            var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;

            foreach (var mod in manifest.Mods)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fullPath = Path.GetFullPath(Path.Combine(root, mod.FileName));
                if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new SecurityException("Путь JAR вышел за пределы папки mods.");

                if (!File.Exists(fullPath))
                {
                    missing.Add(mod.FileName);
                    continue;
                }

                var attributes = File.GetAttributes(fullPath);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new UnauthorizedAccessException(
                        "Файл мода не должен быть ссылкой или папкой: " + mod.FileName);

                var info = new FileInfo(fullPath);
                if (info.Length <= 0 || info.Length > MaximumModBytes)
                    throw new InvalidDataException("Размер установленного мода недопустим: " + mod.FileName);

                await using var stream = new FileStream(
                    fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var actualHash = await SHA512.HashDataAsync(stream, cancellationToken);
                var expectedHash = Convert.FromHexString(mod.Sha512);
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                    throw new CryptographicException(
                        "Файл " + mod.FileName +
                        " не совпадает с SHA-512 в манифесте. Проверка обновлений остановлена.");

                verified.Add(mod);
            }
        }
        finally
        {
            ModrinthModFileOperationGate.Gate.Release();
        }

        var updates = new List<ModrinthModUpdate>();
        for (var offset = 0; offset < verified.Count; offset += BatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = verified.Skip(offset).Take(BatchSize).ToArray();
            var requestBody = new JsonObject
            {
                ["hashes"] = new JsonArray(
                    batch.Select(item => (JsonNode?)JsonValue.Create(item.Sha512)).ToArray()),
                ["algorithm"] = "sha512",
                ["loaders"] = new JsonArray(JsonValue.Create(normalizedLoader)),
                ["game_versions"] = new JsonArray(JsonValue.Create(minecraftVersion.Trim())),
                ["version_types"] = new JsonArray(JsonValue.Create("release"))
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, UpdateEndpoint)
            {
                Content = new StringContent(
                    requestBody.ToJsonString(), Encoding.UTF8, "application/json")
            };
            using var response = await http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Modrinth API вернул {(int)response.StatusCode} ({response.ReasonPhrase}) при проверке обновлений.");

            var responseNode = await ReadBoundedJsonAsync(response, cancellationToken);
            if (responseNode is not JsonObject updateMap)
                throw new InvalidDataException("Modrinth вернул неожиданный формат списка обновлений.");

            var versionsByHash = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in updateMap)
                if (pair.Value is JsonObject versionObject)
                    versionsByHash[pair.Key] = versionObject;

            foreach (var installed in batch)
            {
                if (!versionsByHash.TryGetValue(installed.Sha512, out var versionObject))
                    continue;

                var newVersionId = RequiredString(versionObject, "id");
                var projectId = RequiredString(versionObject, "project_id");
                var newVersionNumber = RequiredString(versionObject, "version_number");
                if (!string.Equals(projectId, installed.ProjectId, StringComparison.Ordinal))
                    throw new InvalidDataException("Modrinth вернул обновление для другого проекта.");
                if (string.Equals(newVersionId, installed.VersionId, StringComparison.Ordinal))
                    continue;

                var files = versionObject["files"] as JsonArray
                    ?? throw new InvalidDataException("Обновление Modrinth не содержит файлов.");
                var selectedFile = files.FirstOrDefault(node =>
                        node is JsonObject &&
                        bool.TryParse(node["primary"]?.ToString(), out var primary) &&
                        primary)
                    ?? files.FirstOrDefault();
                if (selectedFile is not JsonObject file)
                    throw new InvalidDataException("Обновление Modrinth не содержит основного JAR-файла.");

                var fileName = RequiredString(file, "filename");
                ValidateJarFileName(fileName);

                var urlText = RequiredString(file, "url");
                if (!Uri.TryCreate(urlText, UriKind.Absolute, out var downloadUri) ||
                    !string.Equals(downloadUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(downloadUri.Host, "cdn.modrinth.com", StringComparison.OrdinalIgnoreCase) ||
                    !string.IsNullOrEmpty(downloadUri.UserInfo))
                    throw new SecurityException(
                        "Ссылка обновления не принадлежит официальному CDN Modrinth.");

                var hash = file["hashes"]?["sha512"]?.ToString() ?? "";
                if (hash.Length != 128 || !hash.All(Uri.IsHexDigit))
                    throw new InvalidDataException("У обновления отсутствует корректный SHA-512.");

                if (!long.TryParse(file["size"]?.ToString(), out var size) ||
                    size <= 0 || size > MaximumModBytes)
                    throw new InvalidDataException("Размер файла обновления недопустим.");

                if (string.Equals(hash, installed.Sha512, StringComparison.OrdinalIgnoreCase))
                    continue;

                updates.Add(new ModrinthModUpdate(
                    installed.ProjectId,
                    installed.VersionId,
                    installed.VersionNumber,
                    installed.FileName,
                    newVersionId,
                    newVersionNumber,
                    fileName,
                    downloadUri,
                    hash.ToLowerInvariant(),
                    size,
                    versionObject["changelog"]?.ToString()));
            }
        }

        return new ModrinthModUpdateCheckResult(
            verified.Count,
            updates.OrderBy(item => item.ProjectId, StringComparer.OrdinalIgnoreCase).ToArray(),
            missing);
    }

    private static async Task<JsonNode> ReadBoundedJsonAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaximumResponseBytes)
            throw new InvalidDataException("Ответ Modrinth превышает допустимый размер 8 МБ.");

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
                break;
            if (output.Length + read > MaximumResponseBytes)
                throw new InvalidDataException("Ответ Modrinth превышает допустимый размер 8 МБ.");
            output.Write(buffer, 0, read);
        }

        return JsonNode.Parse(output.ToArray())
            ?? throw new InvalidDataException("Ответ Modrinth не содержит JSON.");
    }

    private static string RequiredString(JsonNode node, string propertyName)
    {
        var value = node[propertyName]?.ToString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512)
            throw new InvalidDataException("Modrinth не вернул корректное поле " + propertyName + ".");
        return value;
    }

    private static void ValidateJarFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Length > 240 ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.EndsWith(' ') ||
            fileName.EndsWith('.') ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(Path.GetExtension(fileName), ".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Modrinth вернул небезопасное имя JAR-файла.");
    }
}