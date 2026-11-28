using System.Globalization;
using System.Text.Json;

namespace NovaCraft.Services;

public sealed record MinecraftVersionEntry(
    string Id,
    string Type,
    DateTimeOffset ReleaseTime,
    int ComplianceLevel);

/// <summary>
/// Loads the complete public Java Edition version catalog from Mojang's v2 manifest.
/// No local cap is applied: snapshots, pre-releases and legacy beta/alpha entries stay visible.
/// </summary>
public static class MinecraftVersionCatalog
{
    public static readonly Uri ManifestUri =
        new("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json");

    private const int MaximumManifestBytes = 16 * 1024 * 1024;

    public static async Task<IReadOnlyList<MinecraftVersionEntry>> FetchAsync(
        HttpClient http,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);

        using var request = new HttpRequestMessage(HttpMethod.Get, ManifestUri);
        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is long length &&
            length > MaximumManifestBytes)
        {
            throw new InvalidDataException("Манифест версий Mojang превышает допустимый размер.");
        }

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[32 * 1024];

        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
                break;

            if (output.Length + read > MaximumManifestBytes)
                throw new InvalidDataException("Манифест версий Mojang превышает допустимый размер.");

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return ParseManifest(System.Text.Encoding.UTF8.GetString(output.ToArray()));
    }

    public static IReadOnlyList<MinecraftVersionEntry> ParseManifest(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using var document = JsonDocument.Parse(
            json,
            new JsonDocumentOptions { MaxDepth = 32 });

        if (!document.RootElement.TryGetProperty("versions", out var versionsElement) ||
            versionsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("В манифесте Mojang отсутствует массив versions.");
        }

        if (versionsElement.GetArrayLength() > 20_000)
            throw new InvalidDataException("Манифест содержит неправдоподобно много записей версий.");

        var result = new List<MinecraftVersionEntry>(versionsElement.GetArrayLength());
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in versionsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("id", out var idElement) ||
                !item.TryGetProperty("type", out var typeElement))
            {
                continue;
            }

            var id = idElement.GetString()?.Trim();
            var type = typeElement.GetString()?.Trim();

            if (string.IsNullOrWhiteSpace(id) ||
                string.IsNullOrWhiteSpace(type) ||
                !seenIds.Add(id))
            {
                continue;
            }

            var releaseTime = DateTimeOffset.MinValue;
            if (item.TryGetProperty("releaseTime", out var timeElement) &&
                timeElement.ValueKind == JsonValueKind.String)
            {
                DateTimeOffset.TryParse(
                    timeElement.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out releaseTime);
            }

            var complianceLevel = 1;
            if (item.TryGetProperty("complianceLevel", out var complianceElement) &&
                complianceElement.TryGetInt32(out var parsedCompliance))
            {
                complianceLevel = parsedCompliance;
            }

            result.Add(new MinecraftVersionEntry(id, type, releaseTime, complianceLevel));
        }

        if (result.Count == 0)
            throw new InvalidDataException("Манифест Mojang не содержит распознаваемых версий.");

        return result
            .OrderByDescending(entry => entry.ReleaseTime)
            .ThenBy(entry => entry.Id, StringComparer.Ordinal)
            .ToArray();
    }
}
