using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class PerformanceModCatalogTests
{
    [Theory]
    [InlineData("fabric", "AANobbMI", "Sodium", "sodium")]
    [InlineData("quilt", "AANobbMI", "Sodium", "sodium")]
    [InlineData("forge", "sk9rgfiA", "Embeddium", "embeddium")]
    public void ForLoader_ReturnsOfficialProject(string loader, string id, string name, string slug)
    {
        var result = PerformanceModCatalog.ForLoader(loader);

        Assert.Equal(id, result.ProjectId);
        Assert.Equal(name, result.Name);
        Assert.Equal(slug, result.Slug);
    }

    [Theory]
    [InlineData("vanilla")]
    [InlineData("unknown")]
    [InlineData(null)]
    public void ForLoader_RejectsUnsupportedLoader(string? loader)
    {
        Assert.Throws<NotSupportedException>(() => PerformanceModCatalog.ForLoader(loader));
    }
}
