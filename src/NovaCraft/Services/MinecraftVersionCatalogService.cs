using System.Text.Json;
using System.Text.Json.Serialization;

namespace NovaCraft.Services;

/// <summary>
/// Reads Mojang's canonical Java Edition version manifest.
/// The manifest is authoritative for the versions exposed by the official launcher;
/// we deliberately do not truncate it to an arbitrary number of recent releases.
/// </summary>
public static class MinecraftVersionCatalogService
{
    public const string ManifestUrl =
        "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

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

        if (response.Content.Headers.ContentLength is long contentLength &&
            contentLength > 8 * 1024 * 1024)
        {
            throw new InvalidDataException("Манифест версий превышает допустимый размер.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var manifest = await JsonSerializer.DeserializeAsync<ManifestDto>(
            stream,
            JsonOptions,
            cancellationToken);

        if (manifest?.Versions is null || manifest.Versions.Count == 0)
        {
            throw new InvalidDataException("Манифест Minecraft не содержит списка версий.");
        }

        var versions = manifest.Versions
            .Where(item =>
                !string.IsNullOrWhiteSpace(item.Id) &&
                !string.IsNullOrWhiteSpace(item.Type))
            .GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Select(item => new MinecraftVersionEntry(
                item.Id!,
                item.Type!,
                item.ReleaseTime,
                item.Url,
                item.Sha1,
                item.ComplianceLevel))
            .ToArray();

        if (versions.Length == 0)
        {
            throw new InvalidDataException("В манифесте нет корректных записей версий.");
        }

        return new MinecraftVersionCatalog(
            manifest.Latest?.Release ?? string.Empty,
            manifest.Latest?.Snapshot ?? string.Empty,
            versions);
    }

    private sealed class ManifestDto
    {
        [JsonPropertyName("latest")]
        public LatestDto? Latest { get; set; }

        [JsonPropertyName("versions")]
        public List<VersionDto>? Versions { get; set; }
    }

    private sealed class LatestDto
    {
        [JsonPropertyName("release")]
        public string? Release { get; set; }

        [JsonPropertyName("snapshot")]
        public string? Snapshot { get; set; }
    }

    private sealed class VersionDto
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("releaseTime")]
        public string? ReleaseTime { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("sha1")]
        public string? Sha1 { get; set; }

        [JsonPropertyName("complianceLevel")]
        public int? ComplianceLevel { get; set; }
    }
}

public sealed record MinecraftVersionCatalog(
    string LatestRelease,
    string LatestSnapshot,
    IReadOnlyList<MinecraftVersionEntry> Versions);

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
