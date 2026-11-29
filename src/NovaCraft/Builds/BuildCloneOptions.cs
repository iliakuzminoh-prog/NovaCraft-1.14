namespace NovaCraft.Builds;

/// <summary>
/// Selects which user-owned game files are included when creating a separate build instance.
/// Authentication data and launcher profile files are intentionally never copied.
/// </summary>
public sealed class BuildCloneOptions
{
    public bool CopyMods { get; init; } = true;
    public bool CopyConfigs { get; init; } = true;
    public bool CopyResourcePacks { get; init; } = true;
    public bool CopyShaderPacks { get; init; }
    public bool CopyWorlds { get; init; }
    public bool CopyScreenshots { get; init; }
    public bool CopyClientSettings { get; init; } = true;
    public bool CopyServerList { get; init; }

    public bool HasSelectedContent =>
        CopyMods || CopyConfigs || CopyResourcePacks || CopyShaderPacks ||
        CopyWorlds || CopyScreenshots || CopyClientSettings || CopyServerList;
}

/// <summary>Preflight estimate of the selected files before copying starts.</summary>
public sealed record BuildCloneEstimate(int FilesToCopy, long BytesToCopy);

/// <summary>Live progress while copying selected build content.</summary>
public sealed record BuildCloneProgress(
    int FilesCopied,
    int TotalFiles,
    long BytesCopied,
    long TotalBytes,
    string CurrentItem)
{
    public int Percent
    {
        get
        {
            if (TotalFiles <= 0 || FilesCopied >= TotalFiles)
                return 100;

            if (TotalBytes <= 0)
                return (int)Math.Clamp(FilesCopied * 100d / TotalFiles, 0d, 100d);

            return (int)Math.Clamp(BytesCopied * 100d / TotalBytes, 0d, 100d);
        }
    }
}

/// <summary>Summary of user files copied into the new instance.</summary>
public sealed record BuildCloneResult(
    int FilesCopied,
    long BytesCopied,
    IReadOnlyList<string> CopiedItems);
