using System.Security.Cryptography;
using System.Text;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class OfflineGameReadinessServiceTests
{
    [Fact]
    public async Task CheckAsyncAcceptsExistingFileWithMatchingSizeAndSha1()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "client.jar");
            var bytes = Encoding.UTF8.GetBytes("verified-minecraft-file");
            await File.WriteAllBytesAsync(path, bytes);
            var expectedSha1 = Convert.ToHexString(SHA1.HashData(bytes));

            var result = await OfflineGameReadinessService.CheckAsync(new[]
            {
                new OfflineGameFileRequirement(path, expectedSha1, bytes.Length)
            });

            Assert.True(result.IsReady);
            Assert.Equal(1, result.TotalFileCount);
            Assert.Equal(0, result.MissingFileCount);
            Assert.Equal(0, result.InvalidFileCount);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task CheckAsyncReportsMissingFiles()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "missing.jar");
            var result = await OfflineGameReadinessService.CheckAsync(new[]
            {
                new OfflineGameFileRequirement(path, null, 0)
            });

            Assert.False(result.IsReady);
            Assert.Equal(1, result.MissingFileCount);
            Assert.Equal(0, result.InvalidFileCount);
            Assert.Contains(result.Diagnostics, item => item.Contains("отсутствует", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task CheckAsyncRejectsUnexpectedFileSize()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "library.jar");
            await File.WriteAllTextAsync(path, "small");
            var result = await OfflineGameReadinessService.CheckAsync(new[]
            {
                new OfflineGameFileRequirement(path, null, 100)
            });

            Assert.False(result.IsReady);
            Assert.Equal(1, result.InvalidFileCount);
            Assert.Equal(0, result.MissingFileCount);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task CheckAsyncRejectsChecksumMismatch()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "asset.bin");
            var bytes = Encoding.UTF8.GetBytes("actual-content");
            await File.WriteAllBytesAsync(path, bytes);
            var wrongSha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes("different-content")));

            var result = await OfflineGameReadinessService.CheckAsync(new[]
            {
                new OfflineGameFileRequirement(path, wrongSha1, bytes.Length)
            });

            Assert.False(result.IsReady);
            Assert.Equal(1, result.InvalidFileCount);
            Assert.Equal(0, result.MissingFileCount);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task CheckAsyncRejectsMissingPath()
    {
        var result = await OfflineGameReadinessService.CheckAsync(new[]
        {
            new OfflineGameFileRequirement(null, null, 0)
        });

        Assert.False(result.IsReady);
        Assert.Equal(0, result.MissingFileCount);
        Assert.Equal(1, result.InvalidFileCount);
        Assert.Contains(result.Diagnostics, item => item.Contains("путь", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CheckAsyncRejectsAnEmptyFileSet()
    {
        var result = await OfflineGameReadinessService.CheckAsync(Array.Empty<OfflineGameFileRequirement>());

        Assert.False(result.IsReady);
        Assert.Equal(0, result.TotalFileCount);
        Assert.Equal(1, result.InvalidFileCount);
    }

    [Fact]
    public async Task CheckAsyncHonoursCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var unusedPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            OfflineGameReadinessService.CheckAsync(
                new[] { new OfflineGameFileRequirement(unusedPath, null, 0) },
                cancellation.Token));
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "NovaCraft-OfflineTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
