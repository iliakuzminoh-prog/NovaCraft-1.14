using System.Globalization;
using System.Text.Json;

namespace NovaCraft.Services;

/// <summary>
/// Reads Mojang's canonical Java Edition version manifest without truncating
/// historical releases, snapshots, old beta or old alpha entries.
/// </summary>
public static class MinecraftVersionCatalogService
{
    public const string ManifestUrl =
        "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    public static async Task<MinecraftVersionCatalog> FetchAsync(
        HttpClient http,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);

        using var response = await http.GetAsync(
            ManifestUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is long length &&
            length > 8 * 1024 * 1024)
        {
            throw new InvalidDataException("Манифест версий превышает допустимый размер.");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (System.Text.Encoding.UTF8.GetByteCount(json) > 8 * 1024 * 1024)
            throw new InvalidDataException("Манифест версий превышает допустимый размер.");

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var latestRelease = ReadString(root, "latest", "release");
        var latestSnapshot = ReadString(root, "latest", "snapshot");
        var versions = MinecraftVersionCatalog.ParseManifest(json);

        return new MinecraftVersionCatalog(latestRelease, latestSnapshot, versions);
    }

    private static string ReadString(JsonElement root, string parentName, string propertyName)
    {
        if (root.TryGetProperty(parentName, out var parent) &&
            parent.ValueKind == JsonValueKind.Object &&
            parent.TryGetProperty(propertyName, out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            return value.GetString() ?? string.Empty;
        }

        return string.Empty;
    }
}

public sealed record MinecraftVersionCatalog(
    string LatestRelease,
    string LatestSnapshot,
    IReadOnlyList<MinecraftVersionEntry> Versions)
{
    /// <summary>
    /// Parses the official manifest, retaining every valid version type.
    /// Duplicate IDs are collapsed; records are ordered newest-first by releaseTime.
    /// </summary>
    public static IReadOnlyList<MinecraftVersionEntry> ParseManifest(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("Манифест Minecraft пуст.");

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("versions", out var versionsElement) ||
            versionsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("В манифесте отсутствует корректный массив versions.");
        }

        var entries = new List<MinecraftVersionEntry>();
        foreach (var item in versionsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var id = ReadString(item, "id");
            var type = ReadString(item, "type");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(type))
                continue;

            entries.Add(new MinecraftVersionEntry(
                id,
                type,
                ReadNullableString(item, "releaseTime"),
                ReadNullableString(item, "url"),
                ReadNullableString(item, "sha1"),
                ReadNullableInt(item, "complianceLevel")));
        }

        var unique = entries
            .GroupBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderByDescending(entry => ParseReleaseTime(entry.ReleaseTime))
            .ToArray();

        if (unique.Length == 0)
            throw new InvalidDataException("В манифесте нет корректных записей версий.");

        return unique;
    }

    private static string ReadString(JsonElement element, string propertyName) =>
        ReadNullableString(element, propertyName) ?? string.Empty;

    private static string? ReadNullableString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int? ReadNullableInt(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) &&
               value.ValueKind == JsonValueKind.Number &&
               value.TryGetInt32(out var number)
            ? number
            : null;
    }

    private static DateTimeOffset ParseReleaseTime(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var date)
            ? date
            : DateTimeOffset.MinValue;
}

public sealed record MinecraftVersionEntry(
    string Id,
    string Type,
    string? ReleaseTime,
    string? MetadataUrl,
    string? Sha1,
    int? ComplianceLevel)
{
    public string TypeLabel => Type switch
    {
        "release" => "Релиз",
        "snapshot" => "Снапшот",
        "old_beta" => "Старая бета",
        "old_alpha" => "Старая альфа",
        _ => Type
    };
}
