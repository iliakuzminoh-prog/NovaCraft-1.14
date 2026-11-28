using System.Security;

namespace NovaCraft.Services;

/// <summary>
/// Stores one local skin source per offline profile. Migration copies data and never
/// deletes the original source; same-path calls are idempotent.
/// </summary>
public static class ProfileSkinStore
{
    public static string GetCanonicalPath(string skinsRoot, string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skinsRoot);
        ValidateProfileId(profileId);

        var root = Path.GetFullPath(skinsRoot);
        var prefix = root.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var destination = Path.GetFullPath(Path.Combine(root, profileId + ".png"));

        if (!destination.StartsWith(prefix, GetPathComparison()))
            throw new SecurityException("Путь скина выходит за пределы папки профилей.");

        return destination;
    }

    public static string EnsureCanonicalPath(
        string skinsRoot,
        string profileId,
        string currentSkinPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentSkinPath);

        var destination = GetCanonicalPath(skinsRoot, profileId);
        var source = Path.GetFullPath(currentSkinPath);
        var sourceAttributes = File.GetAttributes(source);

        if ((sourceAttributes & FileAttributes.Directory) != 0 ||
            (sourceAttributes & FileAttributes.ReparsePoint) != 0)
            throw new SecurityException("Исходный скин не должен быть папкой или ссылкой.");

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        if (string.Equals(source, destination, GetPathComparison()))
            return destination;

        if (File.Exists(destination))
        {
            var destinationAttributes = File.GetAttributes(destination);
            if ((destinationAttributes & FileAttributes.Directory) != 0 ||
                (destinationAttributes & FileAttributes.ReparsePoint) != 0)
                throw new SecurityException("Целевой скин не должен быть папкой или ссылкой.");
        }

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(source, temporary, overwrite: false);
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }

        return destination;
    }

    private static void ValidateProfileId(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId) ||
            profileId.Length > 128 ||
            profileId is "." or ".." ||
            profileId.Any(character =>
                !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
            throw new SecurityException("ID профиля содержит недопустимые символы.");
    }

    private static StringComparison GetPathComparison() =>
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
}
