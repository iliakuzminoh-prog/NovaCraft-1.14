using System.Text;
using System.Text.RegularExpressions;

namespace NovaCraft.Services;

public sealed record LegacyGraphicsPresetApplyResult(
    string OptionsPath,
    string BackupPath,
    int UpdatedSettings,
    bool BackupCreated);

/// <summary>
/// Applies a conservative, reversible Minecraft video preset by editing only options.txt.
/// It does not change drivers, JVM arguments, worlds, mods, or launcher authentication.
/// </summary>
public static class LegacyGraphicsPresetService
{
    private const long MaximumOptionsBytes = 2 * 1024 * 1024;
    private const string BackupSuffix = ".novacraft-backup";

    public static LegacyGraphicsPresetApplyResult Apply(string gameDirectory, string minecraftVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);

        var root = Path.GetFullPath(gameDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Папка активной сборки Minecraft не найдена.");

        var optionsPath = Path.Combine(root, "options.txt");
        var backupPath = optionsPath + BackupSuffix;
        var absentMarkerPath = optionsPath + ".novacraft-absent";
        RejectReparsePoint(optionsPath, "options.txt");
        RejectReparsePoint(backupPath, "резервная копия options.txt");
        RejectReparsePoint(absentMarkerPath, "маркер отсутствовавшего options.txt");
        var existed = File.Exists(optionsPath);
        string original = string.Empty;

        if (existed)
        {
            var info = new FileInfo(optionsPath);
            if (info.Length > MaximumOptionsBytes)
                throw new InvalidDataException("options.txt больше 2 МБ; файл не изменён.");

            original = File.ReadAllText(optionsPath, new UTF8Encoding(false, true));
        }

        var newline = original.Contains("\r\n", StringComparison.Ordinal)
            ? "\r\n"
            : original.Contains('\n')
                ? "\n"
                : Environment.NewLine;
        var hadTrailingNewline = original.EndsWith('\n') || original.EndsWith('\r');
        var lines = string.IsNullOrEmpty(original)
            ? new List<string>()
            : original.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n').ToList();

        if (hadTrailingNewline && lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);

        var desired = BuildSettings(minecraftVersion);
        var remaining = new HashSet<string>(desired.Keys, StringComparer.Ordinal);
        for (var index = 0; index < lines.Count; index++)
        {
            var separator = lines[index].IndexOf(':');
            if (separator <= 0)
                continue;

            var key = lines[index][..separator];
            if (desired.TryGetValue(key, out var value))
            {
                lines[index] = key + ":" + value;
                remaining.Remove(key);
            }
        }

        foreach (var key in desired.Keys)
        {
            if (remaining.Contains(key))
                lines.Add(key + ":" + desired[key]);
        }

        var updated = string.Join(newline, lines);
        if (hadTrailingNewline || lines.Count > 0)
            updated += newline;

        var backupCreated = false;
        if (existed && !File.Exists(backupPath) && !File.Exists(absentMarkerPath))
        {
            File.Copy(optionsPath, backupPath, overwrite: false);
            backupCreated = true;
        }
        else if (!existed && !File.Exists(backupPath) && !File.Exists(absentMarkerPath))
        {
            using var marker = new FileStream(
                absentMarkerPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var markerBytes = Encoding.UTF8.GetBytes("NovaCraft: options.txt did not exist before the first preset application.");
            marker.Write(markerBytes, 0, markerBytes.Length);
        }

        WriteAtomically(optionsPath, updated);
        return new LegacyGraphicsPresetApplyResult(
            optionsPath,
            backupPath,
            desired.Count,
            backupCreated);
    }

    /// <summary>
    /// Restores the first untouched backup created by Apply. The backup is retained so
    /// another restore remains possible after Minecraft has rewritten options.txt.
    /// </summary>
    public static bool Restore(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var root = Path.GetFullPath(gameDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Папка активной сборки Minecraft не найдена.");

        var optionsPath = Path.Combine(root, "options.txt");
        var backupPath = optionsPath + BackupSuffix;
        var absentMarkerPath = optionsPath + ".novacraft-absent";
        RejectReparsePoint(optionsPath, "options.txt");
        RejectReparsePoint(backupPath, "резервная копия options.txt");
        RejectReparsePoint(absentMarkerPath, "маркер отсутствовавшего options.txt");

        if (File.Exists(backupPath))
        {
            var info = new FileInfo(backupPath);
            if (info.Length > MaximumOptionsBytes)
                throw new InvalidDataException("Резервная копия options.txt больше 2 МБ; восстановление отменено.");

            var original = File.ReadAllText(backupPath, new UTF8Encoding(false, true));
            WriteAtomically(optionsPath, original);
            return true;
        }

        if (File.Exists(absentMarkerPath))
        {
            if (File.Exists(optionsPath))
                File.Delete(optionsPath);
            return true;
        }

        return false;
    }

    private static Dictionary<string, string> BuildSettings(string versionId)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["particles"] = "2",
            ["mipmapLevels"] = "0"
        };

        var match = Regex.Match(
            versionId,
            @"^(?:1\.(?<minor>\d+)(?:\.(?<patch>\d+))?|(?<year>2[6-9])\.(?<yearDrop>\d+))",
            RegexOptions.CultureInvariant);

        if (!match.Success)
        {
            settings["renderDistance"] = "6";
            return settings;
        }

        // Mojang switched Java Edition to year-based versioning in 2026.
        // 26.x keeps the modern video-options schema introduced by late 1.21.x.
        var yearVersion = match.Groups["year"].Success;
        var minor = yearVersion
            ? 21
            : int.Parse(match.Groups["minor"].Value, System.Globalization.CultureInfo.InvariantCulture);
        var patch = yearVersion
            ? 11
            : match.Groups["patch"].Success
                ? int.Parse(match.Groups["patch"].Value, System.Globalization.CultureInfo.InvariantCulture)
                : 0;

        settings[minor < 7 ? "viewDistance" : "renderDistance"] = "6";

        if (minor >= 8)
        {
            settings["entityShadows"] = "false";
            settings["renderClouds"] = "false";
        }
        else
        {
            settings["clouds"] = "false";
        }

        if (minor < 16)
        {
            settings["fancyGraphics"] = "false";
            settings["ao"] = "0";
        }
        else
        {
            settings["ao"] = "false";
            if (minor > 21 || (minor == 21 && patch >= 11))
                settings["graphicsPreset"] = "fast";
            else
                settings["graphicsMode"] = "0";
            settings["entityDistanceScaling"] = "0.5";
        }

        if (minor >= 13)
            settings["biomeBlendRadius"] = "0";
        if (minor >= 18)
            settings["simulationDistance"] = "5";

        return settings;
    }

    private static void RejectReparsePoint(string path, string displayName)
    {
        if (Directory.Exists(path))
            throw new IOException(
                "NovaCraft не изменил " + displayName +
                ": вместо обычного файла обнаружена папка.");

        if (!File.Exists(path))
            return;

        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException(
                "NovaCraft не изменил " + displayName +
                ": обнаружена символическая ссылка или точка повторной обработки.");
    }

    private static void WriteAtomically(string destination, string content)
    {
        var directory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("Не удалось определить папку options.txt.");
        var temporary = Path.Combine(
            directory,
            ".novacraft-options-" + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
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
}
