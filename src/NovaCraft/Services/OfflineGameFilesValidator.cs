using System.Security.Cryptography;
using CmlLib.Core.Files;

namespace NovaCraft.Services;

public sealed record OfflineFileIssue(string FileName, string Reason);

public sealed record OfflineFileValidationResult(
    int CheckedFiles,
    IReadOnlyList<OfflineFileIssue> Issues)
{
    public bool CanLaunch => Issues.Count == 0;
}

/// <summary>
/// Validates an already-installed game file set without downloading or modifying files.
/// This is used only for the local/offline launch path.
/// </summary>
public static class OfflineGameFilesValidator
{
    private const int MaximumFiles = 100_000;
    private const int MaximumReportedIssues = 20;

    public static Task<OfflineFileValidationResult> ValidateAsync(
        IEnumerable<GameFile> files,
        string gameDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        return ValidateAsync(files, new[] { gameDirectory }, cancellationToken);
    }

    public static async Task<OfflineFileValidationResult> ValidateAsync(
        IEnumerable<GameFile> files,
        IEnumerable<string> allowedDirectories,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(allowedDirectories);

        var allowedRoots = allowedDirectories
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Select(directory => Path.GetFullPath(directory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (allowedRoots.Length == 0)
            throw new ArgumentException("Нужно указать хотя бы одну разрешённую папку.", nameof(allowedDirectories));

        var allowedPrefixes = allowedRoots
            .Select(root => root + Path.DirectorySeparatorChar)
            .ToArray();
        var uniquePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var issues = new List<OfflineFileIssue>();
        var checkedFiles = 0;

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (checkedFiles + issues.Count >= MaximumFiles)
                throw new InvalidDataException(
                    $"Офлайн-проверка остановлена: в метаданных больше {MaximumFiles:N0} файлов.");

            if (string.IsNullOrWhiteSpace(file.Path))
            {
                AddIssue(file.Name, "В локальных метаданных отсутствует путь.");
                continue;
            }

            string fullPath;
            try
            {
                if (!Path.IsPathRooted(file.Path))
                {
                    AddIssue(file.Name, "Путь к файлу не является абсолютным.");
                    continue;
                }

                fullPath = Path.GetFullPath(file.Path);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                AddIssue(file.Name, "Некорректный путь: " + ex.Message);
                continue;
            }

            if (!allowedPrefixes.Any(prefix =>
                fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                AddIssue(file.Name, "Путь выходит за пределы разрешённых папок Minecraft.");
                continue;
            }

            if (!uniquePaths.Add(fullPath))
                continue;

            FileInfo info;
            try
            {
                info = new FileInfo(fullPath);
                if (!info.Exists)
                {
                    AddIssue(file.Name, "Файл отсутствует.");
                    continue;
                }

                if (file.Size > 0 && info.Length != file.Size)
                {
                    AddIssue(file.Name,
                        $"Размер отличается: ожидалось {file.Size:N0}, найдено {info.Length:N0} байт.");
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AddIssue(file.Name, "Не удалось проверить файл: " + ex.Message);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(file.Hash))
            {
                if (file.Hash.Length != 40 || !file.Hash.All(Uri.IsHexDigit))
                {
                    AddIssue(file.Name, "В метаданных указан некорректный SHA-1.");
                    continue;
                }

                try
                {
                    await using var stream = new FileStream(
                        fullPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: 64 * 1024,
                        options: FileOptions.Asynchronous | FileOptions.SequentialScan);
                    var actual = await SHA1.HashDataAsync(stream, cancellationToken);
                    var expected = Convert.FromHexString(file.Hash);
                    if (!CryptographicOperations.FixedTimeEquals(actual, expected))
                    {
                        AddIssue(file.Name, "Контрольная сумма SHA-1 не совпадает.");
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AddIssue(file.Name, "Не удалось проверить контрольную сумму: " + ex.Message);
                    continue;
                }
                catch (FormatException)
                {
                    AddIssue(file.Name, "В метаданных указан некорректный SHA-1.");
                    continue;
                }
            }

            checkedFiles++;
        }

        return new OfflineFileValidationResult(checkedFiles, issues);

        void AddIssue(string? fileName, string reason)
        {
            if (issues.Count < MaximumReportedIssues)
                issues.Add(new OfflineFileIssue(
                    string.IsNullOrWhiteSpace(fileName) ? "(без имени)" : fileName,
                    reason));
        }
    }
}
