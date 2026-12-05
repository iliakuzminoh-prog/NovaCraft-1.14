using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class BuildStorageUsageServiceTests
{
    [Fact]
    public async Task EstimateAsync_RecursivelyCountsRegularFilesAndBytes()
    {
        using var temp = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "mods", "nested"));
        await File.WriteAllBytesAsync(Path.Combine(temp.Path, "options.txt"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(temp.Path, "mods", "one.jar"), [4, 5]);
        await File.WriteAllBytesAsync(Path.Combine(temp.Path, "mods", "nested", "two.jar"), [6, 7, 8, 9]);

        var usage = await BuildStorageUsageService.EstimateAsync(temp.Path);

        Assert.Equal(9, usage.TotalBytes);
        Assert.Equal(3, usage.FilesScanned);
        Assert.Equal(0, usage.EntriesSkipped);
        Assert.True(usage.Complete);
    }

    [Fact]
    public async Task EstimateAsync_MissingDirectoryReturnsIncompleteZeroEstimate()
    {
        using var temp = new TemporaryDirectory();
        var missing = Path.Combine(temp.Path, "not-created");

        var usage = await BuildStorageUsageService.EstimateAsync(missing);

        Assert.Equal(new BuildStorageUsage(0, 0, 1, Complete: false), usage);
    }

    [Fact]
    public async Task EstimateAsync_EmptyDirectoryReturnsCompleteZeroEstimate()
    {
        using var temp = new TemporaryDirectory();

        var usage = await BuildStorageUsageService.EstimateAsync(temp.Path);

        Assert.Equal(new BuildStorageUsage(0, 0, 0, Complete: true), usage);
    }

    [Fact]
    public async Task EstimateAsync_ThrowsWhenCancellationIsRequestedBeforeScan()
    {
        using var temp = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BuildStorageUsageService.EstimateAsync(temp.Path, cancellation.Token));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "NovaCraft-Storage-Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
