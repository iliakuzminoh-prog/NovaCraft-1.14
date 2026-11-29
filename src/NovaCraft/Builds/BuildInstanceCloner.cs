namespace NovaCraft.Builds;

/// <summary>
/// Copies explicitly selected user-owned folders and client files into a new instance.
/// Reparse points are rejected so a copied link cannot escape the source tree.
/// </summary>
public static class BuildInstanceCloner
{
    public static BuildCloneResult CopySelected(
        string sourceGameDirectory,
        string destinationGameDirectory,
        BuildCloneOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(sourceGameDirectory) || !Path.IsPathRooted(sourceGameDirectory))
            throw new ArgumentException("Source game directory must be an absolute path.", nameof(sourceGameDirectory));
        if (string.IsNullOrWhiteSpace(destinationGameDirectory) || !Path.IsPathRooted(destinationGameDirectory))
            throw new ArgumentException("Destination game directory must be an absolute path.", nameof(destinationGameDirectory));

        var sourceRoot = Path.GetFullPath(sourceGameDirectory);
        var destinationRoot = Path.GetFullPath(destinationGameDirectory);
        if (IsSameOrInside(sourceRoot, destinationRoot) || IsSameOrInside(destinationRoot, sourceRoot))
            throw new InvalidOperationException("Source and destination game directories must be separate and non-overlapping.");

        if (File.Exists(sourceRoot))
            throw new IOException("Source game directory points to a file, not a directory.");
        if (!Directory.Exists(sourceRoot))
            return new BuildCloneResult(0, 0, Array.Empty<string>());

        EnsureNotReparsePoint(sourceRoot);
        if (Directory.Exists(destinationRoot) && Directory.EnumerateFileSystemEntries(destinationRoot).Any())
            throw new IOException("The destination game directory is not empty.");

        Directory.CreateDirectory(destinationRoot);
        var stats = new CopyStats();

        if (options.CopyMods)
            CopyFolder(sourceRoot, destinationRoot, "mods", cancellationToken, stats);

        if (options.CopyConfigs)
        {
            CopyFolder(sourceRoot, destinationRoot, "config", cancellationToken, stats);
            CopyFolder(sourceRoot, destinationRoot, "defaultconfigs", cancellationToken, stats);
            CopyFolder(sourceRoot, destinationRoot, "kubejs", cancellationToken, stats);
            CopyFolder(sourceRoot, destinationRoot, "scripts", cancellationToken, stats);
        }

        if (options.CopyResourcePacks)
            CopyFolder(sourceRoot, destinationRoot, "resourcepacks", cancellationToken, stats);

        if (options.CopyShaderPacks)
            CopyFolder(sourceRoot, destinationRoot, "shaderpacks", cancellationToken, stats);

        if (options.CopyWorlds)
            CopyFolder(sourceRoot, destinationRoot, "saves", cancellationToken, stats);

        if (options.CopyScreenshots)
            CopyFolder(sourceRoot, destinationRoot, "screenshots", cancellationToken, stats);

        if (options.CopyClientSettings)
        {
            CopyFile(sourceRoot, destinationRoot, "options.txt", cancellationToken, stats);
            CopyFile(sourceRoot, destinationRoot, "optionsof.txt", cancellationToken, stats);
            CopyFile(sourceRoot, destinationRoot, "optionsshaders.txt", cancellationToken, stats);
        }

        if (options.CopyServerList)
            CopyFile(sourceRoot, destinationRoot, "servers.dat", cancellationToken, stats);

        return new BuildCloneResult(stats.FilesCopied, stats.BytesCopied, stats.CopiedItems);
    }

    private static void CopyFolder(
        string sourceRoot,
        string destinationRoot,
        string relativePath,
        CancellationToken cancellationToken,
        CopyStats stats)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = Path.Combine(sourceRoot, relativePath);
        if (!Directory.Exists(source))
            return;

        var destination = Path.Combine(destinationRoot, relativePath);
        var before = stats.FilesCopied;
        CopyDirectory(source, destination, cancellationToken, stats);
        if (stats.FilesCopied > before)
            stats.CopiedItems.Add(relativePath);
    }

    private static void CopyFile(
        string sourceRoot,
        string destinationRoot,
        string fileName,
        CancellationToken cancellationToken,
        CopyStats stats)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = Path.Combine(sourceRoot, fileName);
        if (!File.Exists(source))
            return;

        EnsureNotReparsePoint(source);
        var destination = Path.Combine(destinationRoot, fileName);
        File.Copy(source, destination, overwrite: false);
        stats.FilesCopied++;
        stats.BytesCopied += new FileInfo(destination).Length;
        stats.CopiedItems.Add(fileName);
    }

    private static void CopyDirectory(
        string sourceDirectory,
        string destinationDirectory,
        CancellationToken cancellationToken,
        CopyStats stats)
    {
        EnsureNotReparsePoint(sourceDirectory);
        Directory.CreateDirectory(destinationDirectory);

        foreach (var entry in Directory.EnumerateFileSystemEntries(sourceDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureNotReparsePoint(entry);

            var target = Path.Combine(destinationDirectory, Path.GetFileName(entry));
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                CopyDirectory(entry, target, cancellationToken, stats);
                continue;
            }

            File.Copy(entry, target, overwrite: false);
            stats.FilesCopied++;
            stats.BytesCopied += new FileInfo(target).Length;
        }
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

    private sealed class CopyStats
    {
        public int FilesCopied { get; set; }
        public long BytesCopied { get; set; }
        public List<string> CopiedItems { get; } = new();
    }
}
