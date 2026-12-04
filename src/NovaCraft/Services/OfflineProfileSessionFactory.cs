using CmlLib.Core.Auth;

namespace NovaCraft.Services;

/// <summary>
/// Creates a local-only Minecraft session using CmlLib's supported offline-session
/// factory, while preserving NovaCraft's deterministic profile UUID.
/// This performs no login, token refresh, HTTP request or Microsoft authentication.
/// </summary>
public static class OfflineProfileSessionFactory
{
    public static MSession Create(string username, string uuid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(uuid);

        if (!Guid.TryParseExact(uuid, "D", out _))
            throw new ArgumentException("UUID офлайн-профиля должен быть корректным GUID.", nameof(uuid));

        var session = MSession.CreateOfflineSession(username);
        session.UUID = uuid;
        return session;
    }
}
