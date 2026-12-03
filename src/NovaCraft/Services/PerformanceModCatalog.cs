namespace NovaCraft.Services;

/// <summary>
/// Maps a Minecraft loader to rendering and legacy-hardware optimization choices.
/// The legacy profile deliberately avoids renderer replacements that require newer OpenGL.
/// Every suggested project is still resolved against the exact Minecraft version and loader
/// through the Modrinth API before installation.
/// </summary>
public static class PerformanceModCatalog
{
    public sealed record Recommendation(string ProjectId, string Name, string Benefit);

    private static readonly Recommendation ImmediateFast =
        new("immediatelyfast", "ImmediatelyFast", "Сокращает стоимость отрисовки интерфейса, частиц и сущностей.");
    private static readonly Recommendation EntityCulling =
        new("entityculling", "Entity Culling", "Пропускает отрисовку объектов, скрытых стенами и другими блоками.");
    private static readonly Recommendation FerriteCore =
        new("ferrite-core", "FerriteCore", "Снижает расход оперативной памяти.");
    private static readonly Recommendation Lithium =
        new("lithium", "Lithium", "Оптимизирует игровую логику и обработку мира.");
    private static readonly Recommendation ModernFix =
        new("modernfix", "ModernFix", "Оптимизирует загрузку и расход памяти.");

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

    /// <summary>
    /// Returns conservative client-side optimizations that do not replace Minecraft's renderer.
    /// The caller must still check each project against Modrinth's exact version metadata.
    /// </summary>
    public static IReadOnlyList<Recommendation> ForLegacyOpenGl(string? loader) =>
        loader?.Trim().ToLowerInvariant() switch
        {
            "fabric" or "quilt" =>
                new[] { ImmediateFast, EntityCulling, FerriteCore, Lithium },
            "forge" or "neoforge" =>
                new[] { ImmediateFast, EntityCulling, FerriteCore, ModernFix },
            _ => throw new NotSupportedException(
                "Для профиля старой видеокарты нужен Fabric, Quilt, Forge или NeoForge.")
        };
}
