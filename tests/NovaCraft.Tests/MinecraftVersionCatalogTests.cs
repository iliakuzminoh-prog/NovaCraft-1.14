using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class MinecraftVersionCatalogTests
{
    [Fact]
    public void ParseManifestKeepsReleasesSnapshotsAndLegacyVersions()
    {
        const string json = """
        {
          "versions": [
            { "id": "26.1", "type": "release", "releaseTime": "2026-03-01T10:00:00+00:00", "complianceLevel": 1 },
            { "id": "26.1-snapshot-1", "type": "snapshot", "releaseTime": "2026-02-20T10:00:00+00:00", "complianceLevel": 1 },
            { "id": "b1.7.3", "type": "old_beta", "releaseTime": "2011-07-08T10:00:00+00:00", "complianceLevel": 0 },
            { "id": "a1.2.6", "type": "old_alpha", "releaseTime": "2010-09-19T10:00:00+00:00", "complianceLevel": 0 }
          ]
        }
        """;

        var versions = MinecraftVersionCatalog.ParseManifest(json);

        Assert.Equal(4, versions.Count);
        Assert.Contains(versions, version => version.Id == "26.1" && version.Type == "release");
        Assert.Contains(versions, version => version.Id == "26.1-snapshot-1" && version.Type == "snapshot");
        Assert.Contains(versions, version => version.Id == "b1.7.3" && version.Type == "old_beta");
        Assert.Contains(versions, version => version.Id == "a1.2.6" && version.Type == "old_alpha");
    }

    [Fact]
    public void ParseManifestIgnoresDuplicateIdsAndOrdersByReleaseTime()
    {
        const string json = """
        {
          "versions": [
            { "id": "older", "type": "release", "releaseTime": "2020-01-01T00:00:00+00:00" },
            { "id": "newer", "type": "release", "releaseTime": "2021-01-01T00:00:00+00:00" },
            { "id": "newer", "type": "snapshot", "releaseTime": "2022-01-01T00:00:00+00:00" }
          ]
        }
        """;

        var versions = MinecraftVersionCatalog.ParseManifest(json);

        Assert.Equal(2, versions.Count);
        Assert.Equal("newer", versions[0].Id);
        Assert.Equal("older", versions[1].Id);
    }

    [Theory]
    [InlineData("{ \"other\": [] }")]
    [InlineData("{ \"versions\": \"not-an-array\" }")]
    public void ParseManifestRejectsInvalidManifest(string json)
    {
        Assert.Throws<InvalidDataException>(() => MinecraftVersionCatalog.ParseManifest(json));
    }
}
