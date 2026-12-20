using System.Net;
using System.Text;
using System.Text.Json;

namespace NovaCraft.Services;

/// <summary>Ely.by profile as returned by the authentication server.</summary>
public sealed record ElyByProfile(string Id, string Name);

/// <summary>
/// Session tokens issued by Ely.by. The account password is never part of this record and must not be stored.
/// </summary>
public sealed record ElyBySession(string AccessToken, string ClientToken, ElyByProfile? SelectedProfile);

public enum ElyByAuthErrorKind
{
    InvalidCredentials,
    TwoFactorRequired,
    TokenInvalid,
    Network,
    Unexpected,
}

public sealed class ElyByAuthException : Exception
{
    public ElyByAuthException(ElyByAuthErrorKind kind, string message) : base(message)
    {
        Kind = kind;
    }

    public ElyByAuthErrorKind Kind { get; }
}

/// <summary>
/// Client for the Ely.by authentication server (Yggdrasil-compatible endpoints under /auth/*).
/// It uses no client secret, so it is safe to ship in a desktop application. The password is sent only
/// to <see cref="AuthenticateAsync"/> and <see cref="SignOutAsync"/>; the launcher keeps the returned tokens.
/// </summary>
public sealed class ElyByAuthClient
{
    public const string DefaultBaseUrl = "https://authserver.ely.by";

    private readonly HttpClient http;
    private readonly Uri baseUri;

    public ElyByAuthClient(HttpClient http, Uri? baseUri = null)
    {
        this.http = http ?? throw new ArgumentNullException(nameof(http));
        this.baseUri = baseUri ?? new Uri(DefaultBaseUrl);
    }

    /// <summary>
    /// Logs in with a nickname or email. For accounts with two-factor auth, pass the password as
    /// "password:totp". <paramref name="clientToken"/> identifies this launcher installation and must stay the same.
    /// </summary>
    public async Task<ElyBySession> AuthenticateAsync(
        string login,
        string password,
        string clientToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientToken);

        var body = new Dictionary<string, object?>
        {
            ["username"] = login,
            ["password"] = password,
            ["clientToken"] = clientToken,
            ["requestUser"] = false,
        };
        var root = await PostAsync("/auth/authenticate", body, ElyByAuthErrorKind.InvalidCredentials, cancellationToken);
        return ParseSession(root, clientToken);
    }

    /// <summary>Exchanges a valid access token for a new one. Throws <see cref="ElyByAuthErrorKind.TokenInvalid"/> when the old token is expired.</summary>
    public async Task<ElyBySession> RefreshAsync(ElyBySession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        var body = new Dictionary<string, object?>
        {
            ["accessToken"] = session.AccessToken,
            ["clientToken"] = session.ClientToken,
            ["requestUser"] = false,
        };
        var root = await PostAsync("/auth/refresh", body, ElyByAuthErrorKind.TokenInvalid, cancellationToken);
        return ParseSession(root, session.ClientToken);
    }

    /// <summary>Returns true when the access token is still valid. Does not extend its lifetime.</summary>
    public async Task<bool> ValidateAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);

        try
        {
            await PostAsync("/auth/validate", new Dictionary<string, object?> { ["accessToken"] = accessToken }, ElyByAuthErrorKind.TokenInvalid, cancellationToken);
            return true;
        }
        catch (ElyByAuthException ex) when (ex.Kind == ElyByAuthErrorKind.TokenInvalid)
        {
            return false;
        }
    }

    /// <summary>
    /// Отзывает только эту сессию (accessToken + clientToken, пароль не нужен).
    /// Если токен уже недействителен, считаем выход выполненным.
    /// </summary>
    public async Task InvalidateAsync(ElyBySession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        var body = new Dictionary<string, object?>
        {
            ["accessToken"] = session.AccessToken,
            ["clientToken"] = session.ClientToken,
        };
        try
        {
            await PostAsync("/auth/invalidate", body, ElyByAuthErrorKind.TokenInvalid, cancellationToken);
        }
        catch (ElyByAuthException ex) when (ex.Kind == ElyByAuthErrorKind.TokenInvalid)
        {
            // Токен уже отозван или истёк: выход на сервере уже не нужен.
        }
    }

    /// <summary>Invalidates every token issued to this account. Requires the password once more.</summary>
    public async Task SignOutAsync(string login, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        var body = new Dictionary<string, object?> { ["username"] = login, ["password"] = password };
        await PostAsync("/auth/signout", body, ElyByAuthErrorKind.InvalidCredentials, cancellationToken);
    }

    private async Task<JsonElement?> PostAsync(
        string path,
        IDictionary<string, object?> body,
        ElyByAuthErrorKind authFailureKind,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, path))
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new ElyByAuthException(ElyByAuthErrorKind.Network, "Нет связи с Ely.by: " + ex.Message);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                if (string.IsNullOrWhiteSpace(text)) return null;
                using var document = JsonDocument.Parse(text);
                return document.RootElement.Clone();
            }

            throw MapError(response.StatusCode, text, authFailureKind);
        }
    }

    private static ElyByAuthException MapError(HttpStatusCode status, string text, ElyByAuthErrorKind authFailureKind)
    {
        var message = ReadErrorMessage(text);

        if (message.Contains("two factor", StringComparison.OrdinalIgnoreCase))
            return new ElyByAuthException(ElyByAuthErrorKind.TwoFactorRequired,
                "Для этого аккаунта включена двухфакторная защита. Введите пароль и код через двоеточие: пароль:код.");

        if (message.Contains("token", StringComparison.OrdinalIgnoreCase) && message.Contains("expired", StringComparison.OrdinalIgnoreCase)
            || message.Contains("invalid token", StringComparison.OrdinalIgnoreCase))
            return new ElyByAuthException(ElyByAuthErrorKind.TokenInvalid, "Сессия Ely.by истекла. Войдите снова.");

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest
            && authFailureKind == ElyByAuthErrorKind.InvalidCredentials)
            return new ElyByAuthException(ElyByAuthErrorKind.InvalidCredentials, "Неверный логин или пароль Ely.by.");

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest)
            return new ElyByAuthException(ElyByAuthErrorKind.TokenInvalid, "Сессия Ely.by недействительна. Войдите снова.");

        return new ElyByAuthException(ElyByAuthErrorKind.Unexpected,
            $"Ely.by вернул ошибку {(int)status}: {(message.Length > 0 ? message : "без описания")}");
    }

    private static string ReadErrorMessage(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.TryGetProperty("errorMessage", out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? string.Empty;
        }
        catch (JsonException)
        {
            // Not JSON: fall through and report no description.
        }

        return string.Empty;
    }

    private static ElyBySession ParseSession(JsonElement? root, string requestedClientToken)
    {
        if (root is not { ValueKind: JsonValueKind.Object } element
            || !element.TryGetProperty("accessToken", out var tokenElement)
            || tokenElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(tokenElement.GetString()))
        {
            throw new ElyByAuthException(ElyByAuthErrorKind.Unexpected, "Ely.by вернул ответ без токена доступа.");
        }

        var clientToken = requestedClientToken;
        if (element.TryGetProperty("clientToken", out var clientElement) && clientElement.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(clientElement.GetString()))
        {
            clientToken = clientElement.GetString()!;
        }

        ElyByProfile? profile = null;
        if (element.TryGetProperty("selectedProfile", out var profileElement) && profileElement.ValueKind == JsonValueKind.Object
            && profileElement.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
            && profileElement.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
        {
            profile = new ElyByProfile(idElement.GetString()!, nameElement.GetString()!);
        }

        return new ElyBySession(tokenElement.GetString()!, clientToken, profile);
    }
}
