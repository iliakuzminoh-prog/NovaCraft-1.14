using System.Diagnostics;

namespace NovaCraft.Builds;

/// <summary>
/// Copies explicitly selected user-owned folders and client files into a new instance.
/// Reparse points are rejected so a copied link cannot escape the source tree.
/// </summary>
public static class BuildInstanceCloner
{
    private const int BufferSize = 1024 * 1024;
    private const long MinimumFreeSpaceReserve = 8L * 1024 * 1024;

    public static BuildCloneEstimate EstimateSelected(
        string sourceGameDirectory,
        string destinationGameDirectory,
        BuildCloneOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var (sourceRoot, destinationRoot) = ValidatePaths(
            sourceGameDirectory,
            destinationGameDirectory);

        if (File.Exists(sourceRoot))
            throw new IOException("Source game directory points to a file, not a directory.");
        if (!Directory.Exists(sourceRoot))
            return new BuildCloneEstimate(0, 0);

        EnsureNotReparsePoint(sourceRoot);
        ValidateDestination(destinationRoot);

        var plan = CreatePlan(sourceRoot, options, cancellationToken);
        EnsureFreeSpace(destinationRoot, plan.TotalBytes);
        return new BuildCloneEstimate(plan.Files.Count, plan.TotalBytes);
    }

    public static BuildCloneResult CopySelected(
        string sourceGameDirectory,
        string destinationGameDirectory,
        BuildCloneOptions options,
        CancellationToken cancellationToken = default,
        IProgress<BuildCloneProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var (sourceRoot, destinationRoot) = ValidatePaths(
            sourceGameDirectory,
            destinationGameDirectory);

        if (File.Exists(sourceRoot))
            throw new IOException("Source game directory points to a file, not a directory.");
        if (!Directory.Exists(sourceRoot))
            return new BuildCloneResult(0, 0, Array.Empty<string>());

        EnsureNotReparsePoint(sourceRoot);
        ValidateDestination(destinationRoot);

        // Build the full copy plan before writing anything. A bad link, inaccessible file
        // or insufficient disk space fails before the destination receives partial content.
        var plan = CreatePlan(sourceRoot, options, cancellationToken);
        EnsureFreeSpace(destinationRoot, plan.TotalBytes);
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(destinationRoot);

        try
        {
            var copiedFiles = 0;
            long copiedBytes = 0;
            var copiedItems = new List<string>();
            var copiedItemSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var buffer = new byte[BufferSize];
            var lastProgressTimestamp = Stopwatch.GetTimestamp();

            void ReportProgress(string currentItem, bool force = false)
            {
                if (progress is null)
                    return;

                var elapsed = Stopwatch.GetElapsedTime(lastProgressTimestamp);
                if (!force && elapsed.TotalMilliseconds < 150)
                    return;

                progress.Report(new BuildCloneProgress(
                    copiedFiles,
                    plan.Files.Count,
                    copiedBytes,
                    plan.TotalBytes,
                    currentItem));
                lastProgressTimestamp = Stopwatch.GetTimestamp();
            }

            ReportProgress("Подготовка файлов", force: true);

            foreach (var item in plan.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureNotReparsePoint(item.SourcePath);

                var destination = Path.Combine(destinationRoot, item.RelativePath);
                var destinationDirectory = Path.GetDirectoryName(destination);
                if (string.IsNullOrEmpty(destinationDirectory))
                    throw new InvalidDataException("The destination file path is invalid: " + item.RelativePath);

                Directory.CreateDirectory(destinationDirectory);

                using (var source = new FileStream(
                           item.SourcePath,
                           FileMode.Open,
                           FileAccess.Read,
                           FileShare.Read,
                           BufferSize,
                           FileOptions.SequentialScan))
                {
                    if (source.Length != item.Length)
                        throw new IOException(
                            "A selected source file changed after the preflight scan: " + item.RelativePath);

                    using var target = new FileStream(
                           destination,
                           FileMode.CreateNew,
                           FileAccess.Write,
                           FileShare.None,
                           BufferSize,
                           FileOptions.SequentialScan);
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var read = source.Read(buffer, 0, buffer.Length);
                        if (read == 0)
                            break;

                        target.Write(buffer, 0, read);
                        copiedBytes = checked(copiedBytes + read);
                        ReportProgress(item.RelativePath);
                    }

                    target.Flush();
                }

                File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(item.SourcePath));
                copiedFiles++;

                var topLevelItem = GetTopLevelItem(item.RelativePath);
                if (copiedItemSet.Add(topLevelItem))
                    copiedItems.Add(topLevelItem);

                ReportProgress(item.RelativePath, force: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            ReportProgress("Готово", force: true);
            return new BuildCloneResult(copiedFiles, copiedBytes, copiedItems);
        }
        catch (Exception copyError)
        {
            try
            {
                if (Directory.Exists(destinationRoot))
                    Directory.Delete(destinationRoot, recursive: true);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(
                    "The copy failed and the partial destination could not be removed.",
                    copyError,
                    cleanupError);
            }

            throw;
        }
    }

    private static (string SourceRoot, string DestinationRoot) ValidatePaths(
        string sourceGameDirectory,
        string destinationGameDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourceGameDirectory) || !Path.IsPathRooted(sourceGameDirectory))
            throw new ArgumentException("Source game directory must be an absolute path.", nameof(sourceGameDirectory));
        if (string.IsNullOrWhiteSpace(destinationGameDirectory) || !Path.IsPathRooted(destinationGameDirectory))
            throw new ArgumentException("Destination game directory must be an absolute path.", nameof(destinationGameDirectory));

        var sourceRoot = Path.GetFullPath(sourceGameDirectory);
        var destinationRoot = Path.GetFullPath(destinationGameDirectory);

        if (IsSameOrInside(sourceRoot, destinationRoot) || IsSameOrInside(destinationRoot, sourceRoot))
            throw new InvalidOperationException("Source and destination game directories must be separate and non-overlapping.");

        return (sourceRoot, destinationRoot);
    }

    private static void ValidateDestination(string destinationRoot)
    {
        if (File.Exists(destinationRoot))
            throw new IOException("Destination game directory path is already occupied by a file.");

        if (!Directory.Exists(destinationRoot))
            return;

        EnsureNotReparsePoint(destinationRoot);
        if (Directory.EnumerateFileSystemEntries(destinationRoot).Any())
            throw new IOException("The destination game directory is not empty.");
    }

    private static CopyPlan CreatePlan(
        string sourceRoot,
        BuildCloneOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var files = new List<CopyFileEntry>();
        long totalBytes = 0;

        void AddFile(string fullPath)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureNotReparsePoint(fullPath);

            var relativePath = Path.GetRelativePath(sourceRoot, fullPath);
            if (Path.IsPathRooted(relativePath) || IsRelativePathOutsideRoot(relativePath))
                throw new InvalidDataException("A selected file resolved outside the source game directory.");

            var length = new FileInfo(fullPath).Length;
            totalBytes = checked(totalBytes + length);
            files.Add(new CopyFileEntry(fullPath, relativePath, length));
        }

        void AddDirectory(string fullPath)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureNotReparsePoint(fullPath);

            foreach (var entry in Directory.EnumerateFileSystemEntries(fullPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureNotReparsePoint(entry);

                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.Directory) != 0)
                    AddDirectory(entry);
                else
                    AddFile(entry);
            }
        }

        void AddSelectedFolder(string relativePath)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = Path.Combine(sourceRoot, relativePath);
            if (File.Exists(fullPath))
                throw new IOException("Expected a folder but found a file: " + relativePath);
            if (Directory.Exists(fullPath))
                AddDirectory(fullPath);
        }

        void AddSelectedFile(string fileName)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = Path.Combine(sourceRoot, fileName);
            if (Directory.Exists(fullPath))
                throw new IOException("Expected a file but found a folder: " + fileName);
            if (File.Exists(fullPath))
                AddFile(fullPath);
        }

        if (options.CopyMods)
            AddSelectedFolder("mods");

        if (options.CopyConfigs)
        {
            AddSelectedFolder("config");
            AddSelectedFolder("defaultconfigs");
            AddSelectedFolder("kubejs");
            AddSelectedFolder("scripts");
        }

        if (options.CopyResourcePacks)
            AddSelectedFolder("resourcepacks");

        if (options.CopyShaderPacks)
            AddSelectedFolder("shaderpacks");

        if (options.CopyWorlds)
            AddSelectedFolder("saves");

        if (options.CopyScreenshots)
            AddSelectedFolder("screenshots");

        if (options.CopyClientSettings)
        {
            AddSelectedFile("options.txt");
            AddSelectedFile("optionsof.txt");
            AddSelectedFile("optionsshaders.txt");
        }

        if (options.CopyServerList)
            AddSelectedFile("servers.dat");

        return new CopyPlan(files, totalBytes);
    }

    private static void EnsureFreeSpace(string destinationRoot, long bytesToCopy)
    {
        if (bytesToCopy <= 0)
            return;

        var volumeRoot = Path.GetPathRoot(destinationRoot);
        if (string.IsNullOrWhiteSpace(volumeRoot))
            throw new IOException("Unable to determine the destination drive.");

        var reserve = Math.Max(MinimumFreeSpaceReserve, bytesToCopy / 100);
        var required = checked(bytesToCopy + reserve);
        var drive = new DriveInfo(volumeRoot);

        if (!drive.IsReady)
            throw new IOException("The destination drive is not ready.");

        var available = drive.AvailableFreeSpace;
        if (available < required)
        {
            throw new IOException(
                $"Not enough free space for this copy. Files require {FormatSize(bytesToCopy)}, " +
                $"available space is {FormatSize(available)} and a safety reserve of {FormatSize(reserve)} is required.");
        }
    }

    private static bool IsRelativePathOutsideRoot(string relativePath)
    {
        if (relativePath == "..")
            return true;

        var prefix = ".." + Path.DirectorySeparatorChar;
        var alternatePrefix = ".." + Path.AltDirectorySeparatorChar;
        return relativePath.StartsWith(prefix, StringComparison.Ordinal) ||
               relativePath.StartsWith(alternatePrefix, StringComparison.Ordinal);
    }

    private static string GetTopLevelItem(string relativePath)
    {
        var separator = relativePath.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        return separator < 0 ? relativePath : relativePath[..separator];
    }

    private static void EnsureNotReparsePoint(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Copying symbolic links, junctions or other reparse points is not supported: " + path);
    }

    private static bool IsSameOrInside(string parent, string candidate)
    {
        if (string.Equals(parent, candidate, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = Path.EndsInDirectorySeparator(parent)
            ? parent
            : parent + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        var value = (double)Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }

    private sealed record CopyFileEntry(string SourcePath, string RelativePath, long Length);

    private sealed record CopyPlan(IReadOnlyList<CopyFileEntry> Files, long TotalBytes);
}
