namespace NovaCraft.Services;

/// <summary>
/// Maps a Minecraft loader to the official Modrinth rendering optimizer project.
/// A release is still selected dynamically for the exact game version and loader.
/// </summary>
public static class PerformanceModCatalog
{
    public static (string ProjectId, string Name, string Slug) ForLoader(string? loader) =>
        loader?.Trim().ToLowerInvariant() switch
        {
            "fabric" => ("AANobbMI", "Sodium", "sodium"),
            "quilt" => ("AANobbMI", "Sodium", "sodium"),
            "forge" => ("sk9rgfiA", "Embeddium", "embeddium"),
            "neoforge" => ("sk9rgfiA", "Embeddium", "embeddium"),
            _ => throw new NotSupportedException(
                "Для Vanilla нет совместимого FPS-мода. Выбери Fabric, Quilt или Forge.")
        };
}
