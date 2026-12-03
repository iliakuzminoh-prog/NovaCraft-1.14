using System.Drawing;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NovaCraft.Services;

public sealed record DownloadedMinecraftSkin(
    string RequestedName,
    string ProfileName,
    string ProfileId,
    bool Slim,
    Uri TextureUri,
    byte[] PngBytes);

/// <summary>
/// Downloads public Java Edition skin textures through Mojang's profile/session services.
/// No account token is requested or stored; only skins already published by their owner
/// are returned. The final texture URL is restricted to textures.minecraft.net.
/// </summary>
public static class MinecraftSkinService
{
    private static readonly Uri ProfileApi = new("https://api.mojang.com/");
    private static readonly Uri SessionApi = new("https://sessionserver.mojang.com/");
    private static readonly Uri TextureHost = new("https://textures.minecraft.net/");
    private static readonly Regex UsernamePattern = new("^[A-Za-z0-9_]{3,16}$", RegexOptions.CultureInvariant);
    private static readonly Regex UuidPattern = new("^[0-9a-fA-F]{32}$", RegexOptions.CultureInvariant);
    private static readonly Regex TexturePathPattern = new("^/texture/[0-9a-fA-F]{32,64}$", RegexOptions.CultureInvariant);

    private const int MaximumJsonBytes = 512 * 1024;
    private const int MaximumTextureBytes = 2 * 1024 * 1024;

    public static bool IsValidUsername(string? username) =>
        !string.IsNullOrWhiteSpace(username) &&
        UsernamePattern.IsMatch(username.Trim());

    public static async Task<DownloadedMinecraftSkin> DownloadByUsernameAsync(
        HttpClient http,
        string username,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        var normalizedName = username?.Trim() ?? string.Empty;
        if (!IsValidUsername(normalizedName))
            throw new ArgumentException(
                "Ник должен содержать от 3 до 16 латинских букв, цифр или подчёркиваний.",
                nameof(username));

        var profileUri = new Uri(
            ProfileApi,
            "users/profiles/minecraft/" + Uri.EscapeDataString(normalizedName));

        using var profileResponse = await http.GetAsync(
            profileUri,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (profileResponse.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
            throw new KeyNotFoundException(
                "Публичный Java-профиль «" + normalizedName + "» не найден.");

        if (!profileResponse.IsSuccessStatusCode)
            throw new HttpRequestException(
                "Mojang API не смог найти профиль: HTTP " +
                (int)profileResponse.StatusCode + " (" + profileResponse.ReasonPhrase + ").");

        using var profileDocument = JsonDocument.Parse(
            await ReadBoundedAsync(profileResponse, MaximumJsonBytes, cancellationToken),
            new JsonDocumentOptions { MaxDepth = 16 });

        var profile = profileDocument.RootElement;
        var profileId = RequiredString(profile, "id");
        var profileName = RequiredString(profile, "name");

        if (!UuidPattern.IsMatch(profileId))
            throw new InvalidDataException("Mojang вернул некорректный UUID профиля.");

        var sessionUri = new Uri(
            SessionApi,
            "session/minecraft/profile/" + profileId.ToLowerInvariant() + "?unsigned=false");

        using var sessionResponse = await http.GetAsync(
            sessionUri,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (!sessionResponse.IsSuccessStatusCode)
            throw new HttpRequestException(
                "Не удалось получить публичные текстуры Minecraft: HTTP " +
                (int)sessionResponse.StatusCode + " (" + sessionResponse.ReasonPhrase + ").");

        using var sessionDocument = JsonDocument.Parse(
            await ReadBoundedAsync(sessionResponse, MaximumJsonBytes, cancellationToken),
            new JsonDocumentOptions { MaxDepth = 20 });

        var session = sessionDocument.RootElement;
        var sessionId = RequiredString(session, "id");
        if (!string.Equals(sessionId, profileId, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Session Server вернул другой UUID профиля.");

        if (!session.TryGetProperty("properties", out var properties) ||
            properties.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("У профиля отсутствует список опубликованных текстур.");

        string? textureValue = null;
        foreach (var property in properties.EnumerateArray())
        {
            if (property.ValueKind != JsonValueKind.Object ||
                !property.TryGetProperty("name", out var propertyName) ||
                !string.Equals(propertyName.GetString(), "textures", StringComparison.Ordinal))
                continue;

            if (property.TryGetProperty("value", out var value) &&
                value.ValueKind == JsonValueKind.String)
            {
                textureValue = value.GetString();
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(textureValue) || textureValue.Length > MaximumJsonBytes)
            throw new InvalidDataException("У этого профиля нет публичного скина для загрузки.");

        byte[] texturePayload;
        try
        {
            texturePayload = Convert.FromBase64String(textureValue);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("Mojang вернул повреждённые данные текстуры.", ex);
        }

        if (texturePayload.Length is 0 or > MaximumJsonBytes)
            throw new InvalidDataException("Размер метаданных текстуры недопустим.");

        using var texturesDocument = JsonDocument.Parse(
            texturePayload,
            new JsonDocumentOptions { MaxDepth = 16 });
        var textures = texturesDocument.RootElement;

        if (!textures.TryGetProperty("textures", out var textureSet) ||
            !textureSet.TryGetProperty("SKIN", out var skin))
            throw new InvalidDataException("У этого профиля не опубликована текстура SKIN.");

        var textureUrl = RequiredString(skin, "url");
        var textureUri = ValidateTextureUri(textureUrl);
        var model = "classic";
        if (skin.TryGetProperty("metadata", out var metadata) &&
            metadata.ValueKind == JsonValueKind.Object &&
            metadata.TryGetProperty("model", out var modelProperty) &&
            modelProperty.ValueKind == JsonValueKind.String &&
            string.Equals(modelProperty.GetString(), "slim", StringComparison.OrdinalIgnoreCase))
            model = "slim";

        using var textureResponse = await http.GetAsync(
            textureUri,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (!textureResponse.IsSuccessStatusCode)
            throw new HttpRequestException(
                "Не удалось скачать PNG-текстуру: HTTP " +
                (int)textureResponse.StatusCode + " (" + textureResponse.ReasonPhrase + ").");

        var finalUri = textureResponse.RequestMessage?.RequestUri ?? textureUri;
        _ = ValidateTextureUri(finalUri.AbsoluteUri);

        var mediaType = textureResponse.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null &&
            !string.Equals(mediaType, "image/png", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(mediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Texture Server вернул не PNG-файл.");

        var pngBytes = await ReadBoundedAsync(
            textureResponse, MaximumTextureBytes, cancellationToken);
        ValidateSkinPng(pngBytes);

        return new DownloadedMinecraftSkin(
            normalizedName,
            profileName,
            profileId.ToLowerInvariant(),
            model == "slim",
            textureUri,
            pngBytes);
    }

    public static void ValidateSkinPng(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length is < 24 or > MaximumTextureBytes)
            throw new InvalidDataException("Скин должен быть PNG размером не более 2 МБ.");

        ReadOnlySpan<byte> signature = stackalloc byte[]
            { 137, 80, 78, 71, 13, 10, 26, 10 };
        if (!bytes.AsSpan(0, 8).SequenceEqual(signature))
            throw new InvalidDataException("Файл не является корректным PNG.");

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            if (!((image.Width == 64 && image.Height == 64) ||
                  (image.Width == 64 && image.Height == 32)))
                throw new InvalidDataException(
                    $"Размер скина {image.Width}×{image.Height}; нужен PNG 64×64 или 64×32.");
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("PNG скина повреждён или не читается.", ex);
        }
        catch (ExternalException ex)
        {
            throw new InvalidDataException("PNG скина не удалось декодировать.", ex);
        }
    }

    public static void SavePngAtomically(byte[] pngBytes, string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ValidateSkinPng(pngBytes);

        var destination = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("Не удалось определить папку сохранения скина.");
        Directory.CreateDirectory(directory);

        RejectReparsePoint(destination);
        var temporary = Path.Combine(
            directory,
            ".skin-" + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(pngBytes, 0, pngBytes.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static Uri ValidateTextureUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Host, TextureHost.Host, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !TexturePathPattern.IsMatch(uri.AbsolutePath) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new SecurityException(
                "Ссылка текстуры не принадлежит официальному textures.minecraft.net.");

        // Older profile payloads may still contain HTTP URLs. Upgrade only the
        // already-validated official host to HTTPS; never follow another host.
        return uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
    }

    private static void RejectReparsePoint(string path)
    {
        if (Directory.Exists(path))
            throw new IOException("По пути скина уже существует папка.");

        if (!File.Exists(path))
            return;

        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("NovaCraft не заменяет файл скина, если он является символической ссылкой.");
    }

    private static string RequiredString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(property.GetString()))
            throw new InvalidDataException("Mojang не вернул корректное поле " + propertyName + ".");

        return property.GetString()!;
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpResponseMessage response,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is long length &&
            (length <= 0 || length > maximumBytes))
            throw new InvalidDataException("Ответ сервера превышает допустимый размер.");

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var destination = new MemoryStream();
        var buffer = new byte[32 * 1024];

        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                break;

            if (destination.Length + read > maximumBytes)
                throw new InvalidDataException("Ответ сервера превышает допустимый размер.");

            destination.Write(buffer, 0, read);
        }

        if (destination.Length == 0)
            throw new InvalidDataException("Сервер вернул пустой ответ.");

        return destination.ToArray();
    }
}
