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

        if (!Directory.Exists(sourceRoot))
            return new BuildCloneResult(0, 0, Array.Empty<string>());

        EnsureNotReparsePoint(sourceRoot);
        if (Directory.Exists(destinationRoot) && Directory.EnumerateFileSystemEntries(destinationRoot).Any())
            throw new IOException("The destination game directory is not empty.");

        Directory.CreateDirectory(destinationRoot);

        var filesCopied = 0;
        long bytesCopied = 0;
        var copiedItems = new List<string>();

        void CopyFolder(string relativePath)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Path.Combine(sourceRoot, relativePath);
            if (!Directory.Exists(source))
                return;

            var destination = Path.Combine(destinationRoot, relativePath);
            var before = filesCopied;
            CopyDirectory(source, destination, cancellationToken, ref filesCopied, ref bytesCopied);
            if (filesCopied > before)
                copiedItems.Add(relativePath);
        }

        void CopyFile(string fileName)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Path.Combine(sourceRoot, fileName);
            if (!File.Exists(source))
                return;

            EnsureNotReparsePoint(source);
            var destination = Path.Combine(destinationRoot, fileName);
            var size = new FileInfo(source).Length;
            File.Copy(source, destination, overwrite: false);
            filesCopied++;
            bytesCopied += size;
            copiedItems.Add(fileName);
        }

        if (options.CopyMods)
            CopyFolder("mods");

        if (options.CopyConfigs)
        {
            CopyFolder("config");
            CopyFolder("defaultconfigs");
            CopyFolder("kubejs");
            CopyFolder("scripts");
        }

        if (options.CopyResourcePacks)
            CopyFolder("resourcepacks");

        if (options.CopyShaderPacks)
            CopyFolder("shaderpacks");

        if (options.CopyWorlds)
            CopyFolder("saves");

        if (options.CopyScreenshots)
            CopyFolder("screenshots");

        if (options.CopyClientSettings)
        {
            CopyFile("options.txt");
            CopyFile("optionsof.txt");
            CopyFile("optionsshaders.txt");
        }

        if (options.CopyServerList)
            CopyFile("servers.dat");

        return new BuildCloneResult(filesCopied, bytesCopied, copiedItems);
    }

    private static void CopyDirectory(
        string sourceDirectory,
        string destinationDirectory,
        CancellationToken cancellationToken,
        ref int filesCopied,
        ref long bytesCopied)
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
                CopyDirectory(entry, target, cancellationToken, ref filesCopied, ref bytesCopied);
                continue;
            }

            var size = new FileInfo(entry).Length;
            File.Copy(entry, target, overwrite: false);
            filesCopied++;
            bytesCopied += size;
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
}
