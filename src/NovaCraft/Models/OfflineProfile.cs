namespace NovaCraft;

public sealed class OfflineProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = "NovaPlayer";
    public string Uuid { get; set; } = Guid.NewGuid().ToString();
    public string SkinPath { get; set; } = "";
    public bool Slim { get; set; }

    // Retains the old value when a migration is required, even when the canonical UUID is selected.
    public string LegacyUuid { get; set; } = "";
    public bool LegacyUuidDecisionMade { get; set; }
}
