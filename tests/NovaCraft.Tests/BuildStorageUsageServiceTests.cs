using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class BuildStorageUsageServiceTests
{
    [Fact]
    public async Task EstimateAsync_RecursivelyCountsFilesAndBytes()
    {
        using var temp = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "mods"));
        Directory.CreateDirectory(Path.Combine(temp.Path, "saves", "world"));
        File.WriteAllBytes(Path.Combine(temp.Path, "options.txt"), new byte[8]);
        File.WriteAllBytes(Path.Combine(temp.Path, "mods", "test.jar"), new byte[128]);
        File.WriteAllBytes(Path.Combine(temp.Path, "saves", "world", "level.dat"), new byte[64]);

        var result = await BuildStorageUsageService.EstimateAsync(temp.Path);

        Assert.Equal(3, result.FilesScanned);
        Assert.Equal(200, result.TotalBytes);
        Assert.True(result.Complete);
        Assert.Equal(0, result.EntriesSkipped);
    }

    [Fact]
    public async Task EstimateAsync_ReportsMissingDirectoryAsIncomplete()
    {
        using var temp = new TemporaryDirectory();
        var missing = Path.Combine(temp.Path, "not-installed");

        var result = await BuildStorageUsageService.EstimateAsync(missing);

        Assert.False(result.Complete);
        Assert.Equal(0, result.TotalBytes);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "NovaCraft-Build-Usage-Tests",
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
