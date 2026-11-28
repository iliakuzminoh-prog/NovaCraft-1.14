using System.IO.Compression;
using System.Security;
using System.Text;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class CurseForgePackServiceTests
{
    [Fact]
    public void Inspect_ReadsManifestAndExactNeoForgeVersion()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "pack.zip");
        CreatePack(path, Manifest(
            """[{ "projectID": 12, "fileID": 34, "required": true, "path": "mods/example.jar" }]""",
            """[{ "id": "neoforge-20.4.237", "primary": true }]"""));

        var result = CurseForgePackService.Inspect(path);

        Assert.Equal("Example Pack", result.Name);
        Assert.Equal("1.21.1", result.MinecraftVersion);
        Assert.Equal("neoforge", result.Loader);
        Assert.Equal("20.4.237", result.LoaderVersion);
        Assert.Equal(1, result.RequiredFiles);
        Assert.Equal(0, result.OptionalFiles);
    }

    [Fact]
    public void Inspect_AllowsVanillaManifestWithoutLoader()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "vanilla.zip");
        CreatePack(path, Manifest("[]", "[]"));

        var result = CurseForgePackService.Inspect(path);

        Assert.Equal("vanilla", result.Loader);
        Assert.Equal("", result.LoaderVersion);
    }

    [Theory]
    [InlineData("../escape.jar")]
    [InlineData("mods/../../escape.jar")]
    [InlineData("C:/escape.jar")]
    [InlineData("/escape.jar")]
    [InlineData(@"mods\windows.jar")]
    public void Inspect_RejectsUnsafeManifestPaths(string value)
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "unsafe.zip");
        var json = Manifest(
            $$"""[{ "projectID": 12, "fileID": 34, "path": {{System.Text.Json.JsonSerializer.Serialize(value)}} }]""",
            "[]");
        CreatePack(path, json);

        Assert.Throws<SecurityException>(() => CurseForgePackService.Inspect(path));
    }

    [Fact]
    public void Inspect_RejectsNonMinecraftModpackManifest()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "bad.zip");
        CreatePack(path, Manifest("[]", "[]").Replace("minecraftModpack", "other", StringComparison.Ordinal));

        Assert.Throws<InvalidDataException>(() => CurseForgePackService.Inspect(path));
    }

    [Fact]
    public void Inspect_RejectsUnknownLoaderInsteadOfPretendingItIsForge()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "loader.zip");
        CreatePack(path, Manifest("[]", """[{ "id": "liteloader-1.12.2", "primary": true }]"""));

        Assert.Throws<NotSupportedException>(() => CurseForgePackService.Inspect(path));
    }

    private static string Manifest(string files, string loaders) => $$"""
    {
      "manifestType": "minecraftModpack",
      "manifestVersion": 1,
      "name": "Example Pack",
      "version": "1.0.0",
      "author": "NovaCraft Tests",
      "overrides": "overrides",
      "minecraft": {
        "version": "1.21.1",
        "modLoaders": {{loaders}}
      },
      "files": {{files}}
    }
    """;

    private static void CreatePack(string path, string manifest)
    {
        using var file = File.Create(path);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("manifest.json");
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(manifest);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftCurseForgeTests", Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { }
        }
    }
}
