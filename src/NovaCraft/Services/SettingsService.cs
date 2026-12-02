using System.Text.Json;
using NovaCraft.Services;

namespace NovaCraft;

static class SettingsService
{
    static readonly string PathName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft", "settings.json");

    public static LauncherSettings Load()
    {
        if (!File.Exists(PathName)) return new LauncherSettings();
        try
        {
            var loaded = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(PathName)) ?? new LauncherSettings();
            loaded.SchemaVersion = Math.Max(loaded.SchemaVersion, 2);
            if (string.IsNullOrWhiteSpace(loaded.GameDirectory))
                loaded.GameDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft", "minecraft");
            loaded.MaximumRamMb = Math.Clamp(loaded.MaximumRamMb, 512, 32768);
            loaded.ScreenWidth = Math.Clamp(loaded.ScreenWidth, 800, 7680);
            loaded.ScreenHeight = Math.Clamp(loaded.ScreenHeight, 600, 4320);
            if (loaded.ModLoader is not ("vanilla" or "fabric" or "forge" or "quilt" or "neoforge"))
                loaded.ModLoader = "fabric";
            if (string.IsNullOrWhiteSpace(loaded.Username))
                loaded.Username = "NovaPlayer";
            loaded.SavedBuilds ??= new List<string>();
            loaded.MusicPlaylist = MusicPlaylistRules.Normalize(loaded.MusicPlaylist);
            loaded.OfflineProfiles ??= new List<OfflineProfile>();
            if (loaded.OfflineProfiles.Count == 0)
            {
                var profileName = string.IsNullOrWhiteSpace(loaded.Username) ? "NovaPlayer" : loaded.Username;
                loaded.OfflineProfiles.Add(new OfflineProfile { Username = profileName, Uuid = OfflineProfileRules.OfflineUuid(profileName) });
            }
            if (string.IsNullOrWhiteSpace(loaded.ActiveProfileId) || !loaded.OfflineProfiles.Any(x => x.Id == loaded.ActiveProfileId))
                loaded.ActiveProfileId = loaded.OfflineProfiles[0].Id;
            loaded.Username = loaded.OfflineProfiles.First(x => x.Id == loaded.ActiveProfileId).Username;
            var profilesChanged = OfflineProfileMigrationService.MigrateProfiles(loaded.OfflineProfiles);
            if (profilesChanged)
                Save(loaded);

            return loaded;
        }
        catch (Exception ex)
        {
            var backupMessage = "Не удалось сохранить резервную копию.";
            try
            {
                var backup = PathName + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(PathName, backup, false);
                backupMessage = "Повреждённый файл сохранён как " + backup;
            }
            catch { }
            MessageBox.Show("Файл настроек повреждён или имеет неверный формат. NovaCraft запустится с настройками по умолчанию.\n" + backupMessage + "\n\nПричина: " + ex.Message,
                "Восстановление настроек", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return new LauncherSettings();
        }
    }

    public static void Save(LauncherSettings s)
    {
        var directory = Path.GetDirectoryName(PathName)!;
        Directory.CreateDirectory(directory);
        var temporary = PathName + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, PathName, true);
    }
}
