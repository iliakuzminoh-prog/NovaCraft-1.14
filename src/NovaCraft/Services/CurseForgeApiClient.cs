using System.Net;
using System.Security;
using System.Text.Json.Nodes;

namespace NovaCraft.Services;

/// <summary>
/// Thin, non-caching client for the official CurseForge Minecraft API.
/// Every API call uses the user's own approved key in the x-api-key header.
/// </summary>
public sealed class CurseForgeApiClient
{
    public const int MinecraftGameId = 432;
    public const string ApiRoot = "https://api.curseforge.com";
    private const int MaximumJsonBytes = 8 * 1024 * 1024;
    private readonly HttpClient http;

    public CurseForgeApiClient(HttpClient http)
    {
        this.http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public async Task<JsonArray> SearchAsync(
        string apiKey,
        string searchFilter,
        bool modpacks,
        string? gameVersion,
        string loader,
        int index = 0,
        int pageSize = 24,
        int sortField = 2,
        CancellationToken cancellationToken = default)
    {
        var classId = await GetProjectClassIdAsync(apiKey, modpacks, cancellationToken);
        var query = new List<string>
        {
            "gameId=" + MinecraftGameId,
            "classId=" + classId,
            "index=" + Math.Max(0, index),
            "pageSize=" + Math.Clamp(pageSize, 1, 50),
            "sortField=" + (sortField is 2 or 3 or 11 ? sortField : 2),
            "sortOrder=desc"
        };

        if (!string.IsNullOrWhiteSpace(searchFilter))
            query.Add("searchFilter=" + Uri.EscapeDataString(searchFilter.Trim()));
        if (!string.IsNullOrWhiteSpace(gameVersion))
            query.Add("gameVersion=" + Uri.EscapeDataString(gameVersion.Trim()));

        var loaderId = LoaderTypeId(loader);
        if (loaderId > 0)
            query.Add("modLoaderType=" + loaderId);

        var node = await GetJsonAsync(apiKey, "/v1/mods/search?" + string.Join("&", query), cancellationToken);
        return node["data"] as JsonArray ?? new JsonArray();
    }

    public async Task<JsonArray> GetModFilesAsync(
        string apiKey,
        int modId,
        string? gameVersion,
        string loader,
        int index = 0,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (modId <= 0) throw new ArgumentOutOfRangeException(nameof(modId));
        var query = new List<string>
        {
            "index=" + Math.Max(0, index),
            "pageSize=" + Math.Clamp(pageSize, 1, 50)
        };
        if (!string.IsNullOrWhiteSpace(gameVersion))
            query.Add("gameVersion=" + Uri.EscapeDataString(gameVersion.Trim()));
        var loaderId = LoaderTypeId(loader);
        if (loaderId > 0)
            query.Add("modLoaderType=" + loaderId);

        var node = await GetJsonAsync(
            apiKey,
            $"/v1/mods/{modId}/files?{string.Join("&", query)}",
            cancellationToken);
        return node["data"] as JsonArray ?? new JsonArray();
    }

    public async Task<JsonObject> GetModFileAsync(
        string apiKey,
        int modId,
        int fileId,
        CancellationToken cancellationToken = default)
    {
        if (modId <= 0) throw new ArgumentOutOfRangeException(nameof(modId));
        if (fileId <= 0) throw new ArgumentOutOfRangeException(nameof(fileId));
        var node = await GetJsonAsync(apiKey, $"/v1/mods/{modId}/files/{fileId}", cancellationToken);
        return node["data"] as JsonObject
            ?? throw new InvalidDataException("CurseForge не вернул описание файла.");
    }

    public async Task<Uri> GetDownloadUrlAsync(
        string apiKey,
        int modId,
        int fileId,
        CancellationToken cancellationToken = default)
    {
        var node = await GetJsonAsync(
            apiKey,
            $"/v1/mods/{modId}/files/{fileId}/download-url",
            cancellationToken);
        var value = node["data"]?.ToString();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !IsAllowedCdnHost(uri.Host))
            throw new SecurityException("CurseForge вернул ссылку не с разрешённого HTTPS CDN.");
        return uri;
    }

    public async Task<bool> ValidateKeyAsync(
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        var node = await GetJsonAsync(apiKey, "/v1/games/" + MinecraftGameId, cancellationToken);
        return node["data"] is JsonObject;
    }

    public static int LoaderTypeId(string? loader) =>
        loader?.Trim().ToLowerInvariant() switch
        {
            "forge" => 1,
            "fabric" => 4,
            "quilt" => 5,
            "neoforge" => 6,
            _ => 0
        };

    public static bool IsAllowedCdnHost(string? host)
    {
        return string.Equals(host, "edge.forgecdn.net", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<int> GetProjectClassIdAsync(
        string apiKey,
        bool modpacks,
        CancellationToken cancellationToken)
    {
        var categories = await GetJsonAsync(
            apiKey,
            "/v1/categories?gameId=" + MinecraftGameId + "&classesOnly=true",
            cancellationToken);
        var classes = categories["data"] as JsonArray
            ?? throw new InvalidDataException("CurseForge не вернул классы проектов.");
        var expected = modpacks ? "modpacks" : "mods";
        foreach (var category in classes)
        {
            if (category?["isClass"]?.GetValue<bool>() != true)
                continue;
            var name = category["name"]?.ToString();
            var slug = category["slug"]?.ToString();
            if (string.Equals(name, expected, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(slug, expected, StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(category["id"]?.ToString(), out var id) && id > 0)
                    return id;
            }
        }

        throw new InvalidDataException(
            "CurseForge API не вернул класс " + (modpacks ? "Modpacks" : "Mods") + ".");
    }

    private async Task<JsonObject> GetJsonAsync(
        string apiKey,
        string relativePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Сначала добавь свой API-ключ CurseForge в настройках.");
        if (apiKey.Length > 4096 || apiKey.Any(char.IsControl))
            throw new InvalidDataException("API-ключ CurseForge имеет недопустимый формат.");

        var uri = new Uri(new Uri(ApiRoot), relativePath);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        request.Headers.Accept.ParseAdd("application/json");

        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        // A 3xx response is rejected. The application also uses a handler with
        // AllowAutoRedirect=false so x-api-key can never be forwarded off-domain.
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new SecurityException("CurseForge API вернул перенаправление. Запрос с API-ключом остановлен.");

        var finalUri = response.RequestMessage?.RequestUri ?? uri;
        if (!string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(finalUri.Host, new Uri(ApiRoot).Host, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Запрос CurseForge API вышел за официальный домен.");

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException(
                "CurseForge отклонил API-ключ. Проверь, что ключ выдан для одобренного приложения и ещё действует.");
        if ((int)response.StatusCode == 429)
            throw new HttpRequestException("CurseForge ограничил частоту запросов. Подожди и повтори поиск.");
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is long length &&
            (length <= 0 || length > MaximumJsonBytes))
            throw new InvalidDataException("Ответ CurseForge API превышает лимит 8 МБ.");

        var bytes = await ReadBoundedAsync(response.Content, MaximumJsonBytes, cancellationToken);
        return JsonNode.Parse(bytes) as JsonObject
            ?? throw new InvalidDataException("CurseForge вернул некорректный JSON.");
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
            if (read == 0) break;
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException("Ответ CurseForge API превышает допустимый размер.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
