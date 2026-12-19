using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NovaCraft.Services;

/// <summary>
/// Stores the Ely.by session (access token, client token, selected profile) protected by Windows DPAPI
/// for the current user. The account password is never passed to this class and is never written.
/// </summary>
public sealed class ElySessionStore
{
    private readonly string filePath;

    public ElySessionStore(string? filePath = null)
    {
        this.filePath = Path.GetFullPath(filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft", "secrets", "elyby.session"));
    }

    public bool HasSession => File.Exists(filePath);

    public ElyBySession? Read()
    {
        if (!File.Exists(filePath))
            return null;

        var protectedBytes = File.ReadAllBytes(filePath);
        if (protectedBytes.Length is 0 or > 64 * 1024)
            throw new InvalidDataException("Сохранённая сессия Ely.by имеет недопустимый размер.");

        byte[]? clearBytes = null;
        try
        {
            clearBytes = ProtectedData.Unprotect(protectedBytes, OptionalEntropy(), DataProtectionScope.CurrentUser);
            var stored = JsonSerializer.Deserialize<StoredSession>(clearBytes);
            if (stored is null
                || string.IsNullOrWhiteSpace(stored.AccessToken)
                || string.IsNullOrWhiteSpace(stored.ClientToken))
            {
                throw new InvalidDataException("Сохранённая сессия Ely.by повреждена.");
            }

            ElyByProfile? profile = null;
            if (!string.IsNullOrWhiteSpace(stored.ProfileId) && !string.IsNullOrWhiteSpace(stored.ProfileName))
                profile = new ElyByProfile(stored.ProfileId, stored.ProfileName);

            return new ElyBySession(stored.AccessToken, stored.ClientToken, profile);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidDataException("Не удалось расшифровать сессию Ely.by для текущей учётной записи Windows.", ex);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Сохранённая сессия Ely.by повреждена.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            if (clearBytes is not null)
                CryptographicOperations.ZeroMemory(clearBytes);
        }
    }

    public void Save(ElyBySession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.AccessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.ClientToken);

        var stored = new StoredSession
        {
            AccessToken = session.AccessToken,
            ClientToken = session.ClientToken,
            ProfileId = session.SelectedProfile?.Id,
            ProfileName = session.SelectedProfile?.Name,
        };
        var clearBytes = JsonSerializer.SerializeToUtf8Bytes(stored);
        byte[]? protectedBytes = null;
        try
        {
            protectedBytes = ProtectedData.Protect(clearBytes, OptionalEntropy(), DataProtectionScope.CurrentUser);

            var directory = Path.GetDirectoryName(filePath)
                ?? throw new InvalidOperationException("Не удалось определить папку хранения сессии.");
            Directory.CreateDirectory(directory);
            var temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(protectedBytes);
                    output.Flush(flushToDisk: true);
                }
                File.Move(temporary, filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clearBytes);
            if (protectedBytes is not null)
                CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }

    public void Delete()
    {
        if (File.Exists(filePath))
            File.Delete(filePath);
    }

    private static byte[] OptionalEntropy() =>
        Encoding.UTF8.GetBytes("NovaCraft|Ely.by|session|v1");

    internal sealed class StoredSession
    {
        public string? AccessToken { get; set; }
        public string? ClientToken { get; set; }
        public string? ProfileId { get; set; }
        public string? ProfileName { get; set; }
    }
}
