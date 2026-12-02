using System.Security.Cryptography;
using System.Text;
using CmlLib.Core.Files;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class OfflineGameFilesValidatorTests
{
    [Fact]
    public async Task ValidateAsync_AcceptsExistingFileWithMatchingHashAndSize()
    {
        using var folder = new TemporaryFolder();
        var bytes = Encoding.UTF8.GetBytes("known local minecraft library");
        var path = folder.Write("libraries/test/library.jar", bytes);
        var file = new GameFile("library.jar")
        {
            Path = path,
            Hash = Convert.ToHexString(SHA1.HashData(bytes)),
            Size = bytes.Length
        };

        var result = await OfflineGameFilesValidator.ValidateAsync(new[] { file }, folder.Path);

        Assert.True(result.CanLaunch);
        Assert.Equal(1, result.CheckedFiles);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task ValidateAsync_AcceptsFileInsideExplicitSecondaryStorageRoot()
    {
        using var game = new TemporaryFolder();
        using var shared = new TemporaryFolder();
        var bytes = Encoding.UTF8.GetBytes("shared minecraft library");
        var path = shared.Write("libraries/test/library.jar", bytes);
        var file = new GameFile("library.jar")
        {
            Path = path,
            Hash = Convert.ToHexString(SHA1.HashData(bytes)),
            Size = bytes.Length
        };

        var result = await OfflineGameFilesValidator.ValidateAsync(
            new[] { file },
            new[] { game.Path, shared.Path });

        Assert.True(result.CanLaunch);
        Assert.Equal(1, result.CheckedFiles);
    }

    [Fact]
    public async Task ValidateAsync_RejectsMissingFile()
    {
        using var folder = new TemporaryFolder();
        var path = System.IO.Path.Combine(folder.Path, "libraries", "missing.jar");
        var file = new GameFile("missing.jar") { Path = path };

        var result = await OfflineGameFilesValidator.ValidateAsync(new[] { file }, folder.Path);

        Assert.False(result.CanLaunch);
        Assert.Contains(result.Issues, issue => issue.Reason == "Файл отсутствует.");
    }

    [Fact]
    public async Task ValidateAsync_RejectsCorruptFileEvenWhenLengthMatches()
    {
        using var folder = new TemporaryFolder();
        var expected = Encoding.UTF8.GetBytes("correct bytes");
        var actual = Encoding.UTF8.GetBytes("wrong!!!bytes");
        Assert.Equal(expected.Length, actual.Length);
        var path = folder.Write("versions/test/test.jar", actual);
        var file = new GameFile("test.jar")
        {
            Path = path,
            Hash = Convert.ToHexString(SHA1.HashData(expected)),
            Size = expected.Length
        };

        var result = await OfflineGameFilesValidator.ValidateAsync(new[] { file }, folder.Path);

        Assert.False(result.CanLaunch);
        Assert.Contains(result.Issues, issue => issue.Reason.Contains("SHA-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ValidateAsync_RejectsPathOutsideMinecraftDirectory()
    {
        using var folder = new TemporaryFolder();
        using var outside = new TemporaryFolder();
        var outsideFile = outside.Write("outside.jar", Encoding.UTF8.GetBytes("not inside game"));
        var file = new GameFile("outside.jar") { Path = outsideFile };

        var result = await OfflineGameFilesValidator.ValidateAsync(new[] { file }, folder.Path);

        Assert.False(result.CanLaunch);
        Assert.Contains(result.Issues, issue => issue.Reason.Contains("за пределы", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ValidateAsync_OnlyHashesDuplicatePathOnce()
    {
        using var folder = new TemporaryFolder();
        var bytes = Encoding.UTF8.GetBytes("single file");
        var path = folder.Write("assets/object.bin", bytes);
        var hash = Convert.ToHexString(SHA1.HashData(bytes));
        var files = new[]
        {
            new GameFile("first") { Path = path, Hash = hash, Size = bytes.Length },
            new GameFile("same-path") { Path = path, Hash = hash, Size = bytes.Length }
        };

        var result = await OfflineGameFilesValidator.ValidateAsync(files, folder.Path);

        Assert.True(result.CanLaunch);
        Assert.Equal(1, result.CheckedFiles);
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public TemporaryFolder()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "NovaCraft-Offline-Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string relativePath, byte[] bytes)
        {
            var fullPath = System.IO.Path.Combine(Path, relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
            File.WriteAllBytes(fullPath, bytes);
            return fullPath;
        }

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
