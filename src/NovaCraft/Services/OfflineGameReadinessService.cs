using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace NovaCraft.Services;

public sealed record OfflineGameFileRequirement(
    string? Path,
    string? ExpectedSha1,
    long ExpectedSize);

public sealed record OfflineGameReadiness(
    int TotalFileCount,
    int MissingFileCount,
    int InvalidFileCount,
    IReadOnlyList<string> Diagnostics)
{
    public bool IsReady =>
        TotalFileCount > 0 &&
        MissingFileCount == 0 &&
        InvalidFileCount == 0;
}

/// <summary>
/// Verifies the complete local file set emitted by CmlLib's file extractors.
/// It never downloads, creates, deletes or repairs files. Missing or corrupt files
/// are reported so the caller can decide whether an online install is required.
/// </summary>
public static class OfflineGameReadinessService
{
    private const int MaximumDiagnosticEntries = 20;
    private const int MaximumParallelChecks = 4;

    public static async Task<OfflineGameReadiness> CheckAsync(
        IEnumerable<OfflineGameFileRequirement> requirements,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requirements);

        var files = requirements.ToArray();
        if (files.Length == 0)
        {
            return new OfflineGameReadiness(
                0,
                0,
                1,
                new[] { "CmlLib не вернул список обязательных файлов Minecraft." });
        }

        var diagnostics = new ConcurrentQueue<string>();
        var missingCount = 0;
        var invalidCount = 0;
        var diagnosticCount = 0;

        void AddDiagnostic(string message)
        {
            if (Interlocked.Increment(ref diagnosticCount) <= MaximumDiagnosticEntries)
                diagnostics.Enqueue(message);
        }

        await Parallel.ForEachAsync(
            files,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, MaximumParallelChecks)
            },
            async (file, token) =>
            {
                var filePath = file.Path;
                string displayName = string.IsNullOrWhiteSpace(filePath)
                    ? "(путь не задан)"
                    : Path.GetFileName(filePath) ?? "(имя файла неизвестно)";

                try
                {
                    if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath))
                    {
                        Interlocked.Increment(ref invalidCount);
                        AddDiagnostic(displayName + ": путь файла не является абсолютным.");
                        return;
                    }

                    var fullPath = Path.GetFullPath(filePath);
                    var info = new FileInfo(fullPath);
                    if (!info.Exists)
                    {
                        Interlocked.Increment(ref missingCount);
                        AddDiagnostic(displayName + ": файл отсутствует.");
                        return;
                    }

                    if (file.ExpectedSize > 0 && info.Length != file.ExpectedSize)
                    {
                        Interlocked.Increment(ref invalidCount);
                        AddDiagnostic(displayName + ": размер не совпадает с метаданными.");
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(file.ExpectedSha1))
                        return;

                    if (file.ExpectedSha1.Length != 40 ||
                        !file.ExpectedSha1.All(Uri.IsHexDigit))
                    {
                        Interlocked.Increment(ref invalidCount);
                        AddDiagnostic(displayName + ": некорректная SHA-1 в метаданных.");
                        return;
                    }

                    await using var stream = new FileStream(
                        fullPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        128 * 1024,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);

                    var actualHash = await SHA1.HashDataAsync(stream, token);
                    var expectedHash = Convert.FromHexString(file.ExpectedSha1);
                    if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                    {
                        Interlocked.Increment(ref invalidCount);
                        AddDiagnostic(displayName + ": SHA-1 не совпадает с метаданными.");
                    }
                }
                catch (FileNotFoundException)
                {
                    Interlocked.Increment(ref missingCount);
                    AddDiagnostic(displayName + ": файл исчез во время проверки.");
                }
                catch (DirectoryNotFoundException)
                {
                    Interlocked.Increment(ref missingCount);
                    AddDiagnostic(displayName + ": каталог файла отсутствует.");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref invalidCount);
                    AddDiagnostic(displayName + ": " + ex.Message);
                }
            });

        return new OfflineGameReadiness(
            files.Length,
            missingCount,
            invalidCount,
            diagnostics.ToArray());
    }
}
