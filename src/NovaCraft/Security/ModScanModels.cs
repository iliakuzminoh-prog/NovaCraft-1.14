namespace NovaCraft.Security;

/// <summary>
/// Risk levels of a static mod scan. <see cref="Critical"/> is reserved for confirmed
/// matches (a hash from the user's own known-bad list); heuristics never exceed <see cref="High"/>.
/// </summary>
public enum ModRiskLevel
{
    /// <summary>No configured indicator was found. This is not a statement that the file is safe.</summary>
    NoIndicators = 0,
    Info = 1,
    Low = 2,
    Medium = 3,
    High = 4,
    Critical = 5,
}

public sealed record ModScanFinding(
    string RuleId,
    ModRiskLevel Level,
    string Title,
    string Explanation,
    IReadOnlyList<string> Evidence);

public sealed record ModScanReport(
    string FilePath,
    string? Sha256,
    long SizeBytes,
    ModRiskLevel Level,
    bool Complete,
    int ClassesInspected,
    IReadOnlyList<ModScanFinding> Findings,
    IReadOnlyList<string> Limitations);

public sealed class ModScanOptions
{
    public long MaxFileBytes { get; init; } = 250L * 1024 * 1024;
    public int MaxEntriesPerArchive { get; init; } = 50_000;
    public int MaxClassBytes { get; init; } = 4 * 1024 * 1024;
    public long MaxTotalInspectedBytes { get; init; } = 512L * 1024 * 1024;
    public int MaxNestedArchiveBytes { get; init; } = 64 * 1024 * 1024;
    public int MaxNestingDepth { get; init; } = 2;
    public int MaxEvidencePerFinding { get; init; } = 5;
}
