namespace NovaCraft.Services;

public sealed record BuildStorageUsageEstimate(
    long TotalBytes,
    int FilesScanned,
    bool Complete,
    int EntriesSkipped);

/// <summary>
/// Estimates the disk usage of one Minecraft build directory without following
/// symbolic links or junctions outside the selected directory.
/// </summary>
public static class BuildStorageUsageService
{
    public static Task<BuildStorageUsageEstimate> EstimateAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () => Estimate(directory, cancellationToken),
            cancellationToken);
    }

    private static BuildStorageUsageEstimate Estimate(
        string directory,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return new BuildStorageUsageEstimate(0, 0, false, 1);

        string root;
        try
        {
            root = Path.GetFullPath(directory);
        }
        catch (Exception ex) when (ex is ArgumentException
                                   or IOException
                                   or UnauthorizedAccessException
                                   or NotSupportedException)
        {
            return new BuildStorageUsageEstimate(0, 0, false, 1);
        }

        if (!Directory.Exists(root))
            return new BuildStorageUsageEstimate(0, 0, false, 0);

        long totalBytes = 0;
        var filesScanned = 0;
        var entriesSkipped = 0;
        var complete = true;
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentDirectory = pendingDirectories.Pop();

            try
            {
                var attributes = File.GetAttributes(currentDirectory);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    entriesSkipped++;
                    complete = false;
                    continue;
                }

                if ((attributes & FileAttributes.Directory) == 0)
                {
                    entriesSkipped++;
                    complete = false;
                    continue;
                }
            }
            catch (Exception ex) when (IsRecoverableFileSystemException(ex))
            {
                entriesSkipped++;
                complete = false;
                continue;
            }

            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(currentDirectory))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        var attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            entriesSkipped++;
                            complete = false;
                            continue;
                        }

                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            pendingDirectories.Push(entry);
                            continue;
                        }

                        var length = new FileInfo(entry).Length;
                        totalBytes = checked(totalBytes + length);
                        filesScanned++;
                    }
                    catch (OverflowException)
                    {
                        totalBytes = long.MaxValue;
                        entriesSkipped++;
                        complete = false;
                    }
                    catch (Exception ex) when (IsRecoverableFileSystemException(ex))
                    {
                        entriesSkipped++;
                        complete = false;
                    }
                }
            }
            catch (Exception ex) when (IsRecoverableFileSystemException(ex))
            {
                entriesSkipped++;
                complete = false;
            }
        }

        return new BuildStorageUsageEstimate(
            totalBytes,
            filesScanned,
            complete,
            entriesSkipped);
    }

    private static bool IsRecoverableFileSystemException(Exception exception)
    {
        return exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or System.Security.SecurityException;
    }
}
