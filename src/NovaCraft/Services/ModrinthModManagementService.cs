using System.Security;
using System.Security.Cryptography;

namespace NovaCraft.Services;

public enum ModrinthManagedFileState
{
    Verified,
    Missing,
    Modified
}

public sealed record ModrinthManagedModInfo(
    ModrinthInstalledMod Mod,
    ModrinthManagedFileState State,
    long FileSize,
    string Detail);

public sealed record ModrinthModRemovalResult(
    ModrinthInstalledMod Mod,
    bool FileDeleted,
    string? CleanupWarning = null);

/// <summary>
/// Inspects and removes only JAR files recorded in an instance-local Modrinth manifest.
/// A JAR whose bytes no longer match the recorded SHA-512 is never deleted automatically.
/// </summary>
public static class ModrinthModManagementService
{
    private static readonly SemaphoreSlim OperationGate = ModrinthModFileOperationGate.Gate;
    private const long MaximumModBytes = 250L * 1024 * 1024;

    public static async Task<IReadOnlyList<ModrinthManagedModInfo>> InspectAsync(
        string modsDirectory,
        string minecraftVersion,
        string loader,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);
        var recoveryRoot = Path.GetFullPath(modsDirectory);
        if (!Directory.Exists(recoveryRoot))
            return Array.Empty<ModrinthManagedModInfo>();
        await ModrinthModUpdateRecoveryService.RecoverAsync(
            recoveryRoot, minecraftVersion, loader, cancellationToken);

        await OperationGate.WaitAsync(cancellationToken);
        try
        {
            var root = Path.GetFullPath(modsDirectory);
            if (!Directory.Exists(root))
                return Array.Empty<ModrinthManagedModInfo>();

            var manifest = ModrinthModManifestStore.Load(root, minecraftVersion, loader);
            var result = new List<ModrinthManagedModInfo>(manifest.Mods.Count);

            foreach (var record in manifest.Mods)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = SafeCombine(root, record.FileName);
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(path);
                }
                catch (FileNotFoundException)
                {
                    result.Add(new ModrinthManagedModInfo(
                        record, ModrinthManagedFileState.Missing, 0, "Файл отсутствует"));
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    result.Add(new ModrinthManagedModInfo(
                        record, ModrinthManagedFileState.Missing, 0, "Файл отсутствует"));
                    continue;
                }

                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                {
                    result.Add(new ModrinthManagedModInfo(
                        record, ModrinthManagedFileState.Modified, 0,
                        "Путь заменён папкой или ссылкой; автоматическое удаление запрещено"));
                    continue;
                }

                var info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > MaximumModBytes)
                {
                    result.Add(new ModrinthManagedModInfo(
                        record, ModrinthManagedFileState.Modified, info.Length,
                        "Размер файла отличается от ожидаемого или недопустим"));
                    continue;
                }

                await using var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var actualHash = await SHA512.HashDataAsync(stream, cancellationToken);
                var valid = CryptographicOperations.FixedTimeEquals(
                    actualHash, Convert.FromHexString(record.Sha512));

                result.Add(new ModrinthManagedModInfo(
                    record,
                    valid ? ModrinthManagedFileState.Verified : ModrinthManagedFileState.Modified,
                    info.Length,
                    valid ? "SHA-512 совпадает с манифестом" : "Файл изменён после установки; SHA-512 не совпадает"));
            }

            return result;
        }
        finally
        {
            OperationGate.Release();
        }
    }

    public static async Task<ModrinthModRemovalResult?> RemoveAsync(
        string modsDirectory,
        string minecraftVersion,
        string loader,
        string projectId,
        bool deleteVerifiedFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);

        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);
        var recoveryRoot = Path.GetFullPath(modsDirectory);
        if (!Directory.Exists(recoveryRoot))
            return null;
        await ModrinthModUpdateRecoveryService.RecoverAsync(
            recoveryRoot, minecraftVersion, loader, cancellationToken);

        await OperationGate.WaitAsync(cancellationToken);
        try
        {
            var root = Path.GetFullPath(modsDirectory);
            if (!Directory.Exists(root))
                return null;

            var manifest = ModrinthModManifestStore.Load(root, minecraftVersion, loader);
            var record = manifest.Mods.FirstOrDefault(item =>
                string.Equals(item.ProjectId, projectId, StringComparison.OrdinalIgnoreCase));
            if (record is null)
                return null;

            var path = SafeCombine(root, record.FileName);
            var fileExists = File.Exists(path) || Directory.Exists(path);
            var fileDeleted = false;
            string? stagedPath = null;

            if (deleteVerifiedFile && fileExists)
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new SecurityException("NovaCraft не удаляет ссылки и папки вместо JAR-файлов.");

                var info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > MaximumModBytes)
                    throw new InvalidDataException("Размер JAR недопустим; файл оставлен без изменений.");

                await using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var actual = await SHA512.HashDataAsync(stream, cancellationToken);
                    if (!CryptographicOperations.FixedTimeEquals(
                        actual, Convert.FromHexString(record.Sha512)))
                    {
                        throw new CryptographicException(
                            "JAR изменён после установки. NovaCraft не будет его удалять. " +
                            "Можно убрать только запись из манифеста, оставив файл на диске.");
                    }
                }

                stagedPath = Path.Combine(
                    root, ".novacraft-remove-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.Move(path, stagedPath, overwrite: false);
            }

            manifest.Mods.Remove(record);
            try
            {
                ModrinthModManifestStore.SaveAtomic(root, manifest);
            }
            catch
            {
                if (stagedPath is not null && File.Exists(stagedPath) && !File.Exists(path))
                    File.Move(stagedPath, path, overwrite: false);
                throw;
            }

            string? cleanupWarning = null;
            if (stagedPath is not null)
            {
                try
                {
                    File.Delete(stagedPath);
                    fileDeleted = true;
                }
                catch (Exception ex)
                {
                    cleanupWarning = "Запись удалена, но временный файл не удалось удалить: " + ex.Message;
                }
            }

            return new ModrinthModRemovalResult(record, fileDeleted, cleanupWarning);
        }
        finally
        {
            OperationGate.Release();
        }
    }

    private static string SafeCombine(string root, string fileName)
    {
        var fullRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = fullRoot + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, fileName));
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Путь мода выходит за пределы папки mods.");
        return fullPath;
    }
}
