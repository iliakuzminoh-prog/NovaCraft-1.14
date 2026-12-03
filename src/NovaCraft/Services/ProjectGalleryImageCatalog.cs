using System.Text.Json.Nodes;

namespace NovaCraft.Services;

public enum ProjectImageProvider
{
    Modrinth,
    CurseForge
}

public sealed record ProjectGalleryImage(Uri Uri, string Description);

/// <summary>
/// Extracts real project artwork from provider metadata. This class never
/// invents or guesses image URLs: only exact URLs returned by the provider
/// are accepted.
/// </summary>
public static class ProjectGalleryImageCatalog
{
    public const int MaximumImagesPerProject = 40;

    public static IReadOnlyList<ProjectGalleryImage> FromModrinth(JsonNode? project)
    {
        var images = new List<ProjectGalleryImage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Add(images, seen, ProjectImageProvider.Modrinth, project?["icon_url"]?.ToString(), "Иконка проекта");

        if (project?["gallery"] is JsonArray gallery)
        {
            foreach (var item in gallery)
            {
                if (images.Count >= MaximumImagesPerProject)
                    break;

                var url = item is JsonObject imageObject
                    ? imageObject["url"]?.ToString()
                    : item?.ToString();

                var description = item is JsonObject details
                    ? details["title"]?.ToString()
                        ?? details["description"]?.ToString()
                        ?? "Изображение проекта"
                    : "Изображение проекта";

                Add(images, seen, ProjectImageProvider.Modrinth, url, description);
            }
        }

        return images;
    }

    public static IReadOnlyList<ProjectGalleryImage> FromCurseForge(JsonNode? project)
    {
        var images = new List<ProjectGalleryImage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Add(
            images,
            seen,
            ProjectImageProvider.CurseForge,
            project?["logo"]?["url"]?.ToString(),
            "Логотип проекта");

        if (project?["screenshots"] is JsonArray screenshots)
        {
            foreach (var item in screenshots)
            {
                if (images.Count >= MaximumImagesPerProject)
                    break;

                var originalUrl = item?["url"]?.ToString();
                var thumbnailUrl = item?["thumbnailUrl"]?.ToString();
                var imageUrl = IsAllowedUrl(originalUrl, ProjectImageProvider.CurseForge)
                    ? originalUrl
                    : thumbnailUrl;

                var description = item?["title"]?.ToString()
                    ?? item?["description"]?.ToString()
                    ?? "Скриншот проекта";

                Add(
                    images,
                    seen,
                    ProjectImageProvider.CurseForge,
                    imageUrl,
                    description);
            }
        }

        return images;
    }

    public static bool IsAllowedUrl(string? value, ProjectImageProvider provider)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && IsAllowedUri(uri, provider);
    }

    public static bool IsAllowedUri(Uri? uri, ProjectImageProvider provider)
    {
        if (uri is null
            || !uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        return provider switch
        {
            ProjectImageProvider.Modrinth =>
                uri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("images.modrinth.com", StringComparison.OrdinalIgnoreCase),

            ProjectImageProvider.CurseForge =>
                uri.Host.Equals("media.forgecdn.net", StringComparison.OrdinalIgnoreCase),

            _ => false
        };
    }

    private static void Add(
        ICollection<ProjectGalleryImage> images,
        ISet<string> seen,
        ProjectImageProvider provider,
        string? value,
        string description)
    {
        if (images.Count >= MaximumImagesPerProject
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !IsAllowedUri(uri, provider)
            || !seen.Add(uri.AbsoluteUri))
        {
            return;
        }

        var safeDescription = string.IsNullOrWhiteSpace(description)
            ? "Изображение проекта"
            : description.Trim();

        if (safeDescription.Length > 160)
            safeDescription = safeDescription[..160];

        images.Add(new ProjectGalleryImage(uri, safeDescription));
    }
}
