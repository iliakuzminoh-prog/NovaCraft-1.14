namespace NovaCraft;

internal sealed class LauncherSettings
{
    public int SchemaVersion { get; set; } = 2;
    public string GameDirectory { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCraft", "minecraft");
    public string Username { get; set; } = "NovaPlayer";
    public string ActiveProfileId { get; set; } = "";
    public string ActiveBuildId { get; set; } = "";
    public string ActiveInstanceId { get; set; } = "";
    public List<OfflineProfile> OfflineProfiles { get; set; } = new();
    public int MaximumRamMb { get; set; } = 2048;
    public bool FpsBoost { get; set; }
    public string LastVersion { get; set; } = "1.21.1";
    public string ModLoader { get; set; } = "fabric";
    public int ScreenWidth { get; set; } = 1280;
    public int ScreenHeight { get; set; } = 720;
    public bool FullScreen { get; set; }
    public bool CloseAfterLaunch { get; set; }
    public bool AutoRepair { get; set; } = true;
    public string ExtraJvmArguments { get; set; } = "";
    public string JavaPathOverride { get; set; } = "";
    public List<string> SavedBuilds { get; set; } = new();
    public List<string> FavoriteServers { get; set; } = new();
    public List<string> MusicPlaylist { get; set; } = new();
}
