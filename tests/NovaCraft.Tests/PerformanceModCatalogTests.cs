using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class PerformanceModCatalogTests
{
    [Theory]
    [InlineData("fabric", "AANobbMI", "Sodium", "sodium")]
    [InlineData("quilt", "AANobbMI", "Sodium", "sodium")]
    [InlineData("forge", "sk9rgfiA", "Embeddium", "embeddium")]
    [InlineData("neoforge", "sk9rgfiA", "Embeddium", "embeddium")]
    public void ForLoader_ReturnsOfficialProject(string loader, string id, string name, string slug)
    {
        var result = PerformanceModCatalog.ForLoader(loader);

        Assert.Equal(id, result.ProjectId);
        Assert.Equal(name, result.Name);
        Assert.Equal(slug, result.Slug);
    }

    [Theory]
    [InlineData("fabric", "lithium")]
    [InlineData("quilt", "lithium")]
    [InlineData("forge", "modernfix")]
    [InlineData("neoforge", "modernfix")]
    public void ForLegacyOpenGl_ReturnsNonRendererOptimizations(string loader, string loaderSpecificProject)
    {
        var result = PerformanceModCatalog.ForLegacyOpenGl(loader);

        Assert.Contains(result, item => item.ProjectId == "immediatelyfast");
        Assert.Contains(result, item => item.ProjectId == "entityculling");
        Assert.Contains(result, item => item.ProjectId == "ferrite-core");
        Assert.Contains(result, item => item.ProjectId == loaderSpecificProject);
        Assert.DoesNotContain(result, item =>
            item.ProjectId is "AANobbMI" or "sk9rgfiA" or "sodium" or "embeddium");
        Assert.Equal(result.Count, result.Select(item => item.ProjectId).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("vanilla")]
    [InlineData("unknown")]
    [InlineData(null)]
    public void ForLoader_RejectsUnsupportedLoader(string? loader)
    {
        Assert.Throws<NotSupportedException>(() => PerformanceModCatalog.ForLoader(loader));
    }

    [Theory]
    [InlineData("vanilla")]
    [InlineData("unknown")]
    [InlineData(null)]
    public void ForLegacyOpenGl_RejectsUnsupportedLoader(string? loader)
    {
        Assert.Throws<NotSupportedException>(() => PerformanceModCatalog.ForLegacyOpenGl(loader));
    }
}
