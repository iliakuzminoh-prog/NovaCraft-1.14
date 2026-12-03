using System.Text.Json.Nodes;
using NovaCraft.Services;
using Xunit;

namespace NovaCraft.Tests;

public sealed class ProjectCatalogDeltaTests
{
    [Fact]
    public void FindNewModrinthProjects_ReturnsOnlyUnseenProjectsInProviderOrder()
    {
        var hits = JsonNode.Parse("""
        [
          { "project_id": "new-a", "title": "New A" },
          { "project_id": "known", "title": "Already visible" },
          { "project_id": "new-b", "title": "New B" },
          { "project_id": "new-a", "title": "Duplicate result" },
          { "title": "Missing identifier" }
        ]
        """)!.AsArray();

        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "modrinth:known"
        };

        var added = ProjectCatalogDelta.FindNewModrinthProjects(hits, known);

        Assert.Equal(new[] { "new-a", "new-b" }, added.Select(project => project["project_id"]!.ToString()));
        Assert.Contains("modrinth:new-a", known);
        Assert.Contains("modrinth:new-b", known);
        Assert.Equal(3, known.Count);
    }

    [Fact]
    public void FindNewCurseForgeProjects_UsesNumericProjectIdsAndSkipsDuplicates()
    {
        var hits = JsonNode.Parse("""
        [
          { "id": 101, "name": "New mod" },
          { "id": 202, "name": "Known mod" },
          { "id": 303, "name": "Another new mod" },
          { "id": 101, "name": "Duplicate" },
          { "name": "Missing id" }
        ]
        """)!.AsArray();

        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "curseforge:202"
        };

        var added = ProjectCatalogDelta.FindNewCurseForgeProjects(hits, known);

        Assert.Equal(new[] { "101", "303" }, added.Select(project => project["id"]!.ToString()));
        Assert.Contains("curseforge:101", known);
        Assert.Contains("curseforge:303", known);
        Assert.Equal(3, known.Count);
    }

    [Fact]
    public void FindNewModrinthProjects_HandlesEmptyFeed()
    {
        var hits = new JsonArray();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var added = ProjectCatalogDelta.FindNewModrinthProjects(hits, known);

        Assert.Empty(added);
        Assert.Empty(known);
    }
}
