using System.Text.Json.Serialization;

namespace NovaCraft.Builds;

public sealed class BuildProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Новая сборка";
    public string MinecraftVersion { get; set; } = "1.21.1";
    public string Loader { get; set; } = "vanilla";
    public string LoaderVersion { get; set; } = "";
    public string GameDirectory { get; set; } = "";
    public int MaximumRamMb { get; set; } = 2048;
    public bool FpsBoost { get; set; }
    public bool Favorite { get; set; }
    public bool Pinned { get; set; }
    public string Group { get; set; } = "";
    public DateTimeOffset? LastPlayedUtc { get; set; }
    public long TotalPlayTimeSeconds { get; set; }
    public string JavaPathOverride { get; set; } = "";
    public string ExtraJvmArguments { get; set; } = "";
    public int ScreenWidth { get; set; } = 1280;
    public int ScreenHeight { get; set; } = 720;
    public bool FullScreen { get; set; }
    public bool RuntimeSettingsInitialized { get; set; }
    public string AccountProfileId { get; set; } = "";
    public bool AccountProfileInitialized { get; set; }

    [JsonIgnore]
    public string DisplayLoader => Loader switch
    {
        "fabric" => "Fabric",
        "forge" => "Forge",
        "quilt" => "Quilt",
        "neoforge" => "NeoForge",
        _ => "Vanilla"
    };
}
