namespace NovaCraft.Services;

public sealed record BuildStorageUsage(
    long TotalBytes,
    int FilesScanned,
    int EntriesSkipped,
    bool Complete);

/// <summary>
/// Read-only storage accounting for an isolated build.
/// Directory junctions and symbolic links are never followed.
/// </summary>
public static class BuildStorageUsageService
{
    private const int MaximumEntries = 250_000;
    private static readonly SemaphoreSlim Gate = new(2, 2);

    public static async Task<BuildStorageUsage> EstimateAsync(
        string gameDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(
                () => Estimate(gameDirectory, cancellationToken),
                cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static BuildStorageUsage Estimate(
        string gameDirectory,
        CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(gameDirectory);
        if (!Directory.Exists(root))
            return new BuildStorageUsage(0, 0, 1, Complete: false);

        var rootAttributes = File.GetAttributes(root);
        if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
            return new BuildStorageUsage(0, 0, 1, Complete: false);

        var pending = new Stack<string>();
        pending.Push(root);
        long totalBytes = 0;
        var filesScanned = 0;
        var skipped = 0;
        var entriesSeen = 0;
        var complete = true;

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            IEnumerable<string> entries;

            try
            {
                entries = Directory.EnumerateFileSystemEntries(directory).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
                complete = false;
                continue;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                entriesSeen++;
                if (entriesSeen > MaximumEntries)
                    return new BuildStorageUsage(totalBytes, filesScanned, skipped + 1, Complete: false);

                try
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        skipped++;
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                        continue;
                    }

                    var info = new FileInfo(entry);
                    if (!info.Exists || info.Length < 0)
                    {
                        skipped++;
                        complete = false;
                        continue;
                    }

                    totalBytes = checked(totalBytes + info.Length);
                    filesScanned++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException)
                {
                    skipped++;
                    complete = false;
                }
            }
        }

        return new BuildStorageUsage(totalBytes, filesScanned, skipped, complete);
    }
}
