using System.Text.Json.Nodes;

namespace NovaCraft.Services;

/// <summary>
/// Identifies new provider projects without removing or reordering cards
/// already displayed in the user's live catalog.
/// </summary>
public static class ProjectCatalogDelta
{
    public static IReadOnlyList<JsonNode> FindNewModrinthProjects(
        JsonArray searchResults,
        ISet<string> knownProjectKeys)
    {
        ArgumentNullException.ThrowIfNull(searchResults);
        ArgumentNullException.ThrowIfNull(knownProjectKeys);

        var newProjects = new List<JsonNode>();

        foreach (var project in searchResults)
        {
            var projectId = project?["project_id"]?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(projectId))
                continue;

            var key = "modrinth:" + projectId;
            if (knownProjectKeys.Add(key) && project is not null)
                newProjects.Add(project);
        }

        return newProjects;
    }

    public static IReadOnlyList<JsonObject> FindNewCurseForgeProjects(
        JsonArray searchResults,
        ISet<string> knownProjectKeys)
    {
        ArgumentNullException.ThrowIfNull(searchResults);
        ArgumentNullException.ThrowIfNull(knownProjectKeys);

        var newProjects = new List<JsonObject>();

        foreach (var node in searchResults)
        {
            if (node is not JsonObject project)
                continue;

            var projectId = project["id"]?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(projectId))
                continue;

            var key = "curseforge:" + projectId;
            if (knownProjectKeys.Add(key))
                newProjects.Add(project);
        }

        return newProjects;
    }
}
