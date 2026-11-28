using System.Security.Cryptography;
using System.Text;

namespace NovaCraft.Services;

/// <summary>
/// Stores the user's own CurseForge API key protected by Windows DPAPI.
/// The clear-text key is never written to settings.json or application logs.
/// </summary>
public sealed class CurseForgeApiKeyStore
{
    private readonly string filePath;

    public CurseForgeApiKeyStore(string? filePath = null)
    {
        this.filePath = Path.GetFullPath(filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft", "secrets", "curseforge.apikey"));
    }

    public bool HasKey => File.Exists(filePath);

    public string? ReadKey()
    {
        if (!File.Exists(filePath))
            return null;

        var protectedBytes = File.ReadAllBytes(filePath);
        if (protectedBytes.Length is 0 or > 64 * 1024)
            throw new InvalidDataException("Зашифрованный ключ CurseForge имеет недопустимый размер.");

        byte[]? clearBytes = null;
        try
        {
            clearBytes = ProtectedData.Unprotect(
                protectedBytes,
                OptionalEntropy(),
                DataProtectionScope.CurrentUser);
            var key = Encoding.UTF8.GetString(clearBytes).Trim();
            if (key.Length is < 16 or > 4096)
                throw new InvalidDataException("Сохранённый ключ CurseForge имеет недопустимую длину.");
            return key;
        }
        catch (CryptographicException ex)
        {
            throw new InvalidDataException(
                "Не удалось расшифровать ключ CurseForge для текущей учётной записи Windows.",
                ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            if (clearBytes is not null)
                CryptographicOperations.ZeroMemory(clearBytes);
        }
    }

    public void Save(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var normalized = key.Trim();
        if (normalized.Length is < 16 or > 4096 || normalized.Any(char.IsControl))
            throw new ArgumentException("Ключ CurseForge имеет недопустимый формат.", nameof(key));

        var clearBytes = Encoding.UTF8.GetBytes(normalized);
        byte[]? protectedBytes = null;
        try
        {
            protectedBytes = ProtectedData.Protect(
                clearBytes,
                OptionalEntropy(),
                DataProtectionScope.CurrentUser);

            var directory = Path.GetDirectoryName(filePath)
                ?? throw new InvalidOperationException("Не удалось определить папку хранения ключа.");
            Directory.CreateDirectory(directory);
            var temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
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
        Encoding.UTF8.GetBytes("NovaCraft|CurseForge|API-key|v1");
}
