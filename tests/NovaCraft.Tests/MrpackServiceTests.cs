using System.IO.Compression;
using System.Security;
using System.Text;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class MrpackServiceTests
{
    [Fact]
    public void Inspect_ReadsVersionAndExactFabricLoader()
    {
        using var temp = new TemporaryDirectory();
        var pack = Path.Combine(temp.Path, "test.mrpack");
        CreatePack(pack, CreateIndex(
            files: """
            [
              {
                "path": "mods/example.jar",
                "hashes": { "sha1": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "sha512": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" },
                "downloads": [ "https://cdn.modrinth.com/test.jar" ],
                "fileSize": 12,
                "env": { "client": "required" }
              },
              {
                "path": "mods/optional.jar",
                "hashes": { "sha1": "cccccccccccccccccccccccccccccccccccccccc", "sha512": "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd" },
                "downloads": [ "https://cdn.modrinth.com/optional.jar" ],
                "fileSize": 0,
                "env": { "client": "optional" }
              }
            ]
            """,
            dependencies: """{ "minecraft": "1.21.1", "fabric-loader": "0.16.9" }"""));

        var metadata = MrpackService.Inspect(pack);

        Assert.Equal("Example Pack", metadata.Name);
        Assert.Equal("1.21.1", metadata.MinecraftVersion);
        Assert.Equal("fabric", metadata.Loader);
        Assert.Equal("0.16.9", metadata.LoaderVersion);
        Assert.Equal(1, metadata.RequiredFiles);
        Assert.Equal(1, metadata.OptionalFiles);
    }

    [Theory]
    [InlineData("../outside.jar")]
    [InlineData("mods/../../outside.jar")]
    [InlineData("C:/outside.jar")]
    [InlineData("/rooted.jar")]
    [InlineData(@"mods\windows-path.jar")]
    public void Inspect_RejectsUnsafeManifestPaths(string path)
    {
        using var temp = new TemporaryDirectory();
        var pack = Path.Combine(temp.Path, "unsafe.mrpack");
        var files = $$"""
        [
          {
            "path": {{System.Text.Json.JsonSerializer.Serialize(path)}},
            "hashes": { "sha1": "{{new string('a', 40)}}", "sha512": "{{new string('b', 128)}}" },
            "downloads": [ "https://cdn.modrinth.com/file.jar" ],
            "fileSize": 1
          }
        ]
        """;
        CreatePack(pack, CreateIndex(files, """{ "minecraft": "1.21.1" }"""));

        Assert.Throws<SecurityException>(() => MrpackService.Inspect(pack));
    }

    [Fact]
    public void Inspect_RejectsUnapprovedDownloadHost()
    {
        using var temp = new TemporaryDirectory();
        var pack = Path.Combine(temp.Path, "untrusted.mrpack");
        var files = $$"""
        [
          {
            "path": "mods/example.jar",
            "hashes": { "sha1": "{{new string('a', 40)}}", "sha512": "{{new string('b', 128)}}" },
            "downloads": [ "https://example.org/example.jar" ],
            "fileSize": 1
          }
        ]
        """;
        CreatePack(pack, CreateIndex(files, """{ "minecraft": "1.21.1" }"""));

        Assert.Throws<SecurityException>(() => MrpackService.Inspect(pack));
    }

    [Fact]
    public async Task ImportAsync_CopiesOverridesIntoNewInstance()
    {
        using var temp = new TemporaryDirectory();
        var pack = Path.Combine(temp.Path, "overrides.mrpack");
        CreatePack(pack, CreateIndex("[]", """{ "minecraft": "1.21.1" }"""),
            ("overrides/config/example.txt", "safe-settings"));

        var destination = Path.Combine(temp.Path, "instances", "new-pack", "game");
        var result = await MrpackService.ImportAsync(
            new HttpClient(),
            pack,
            destination,
            includeOptionalFiles: false);

        Assert.Equal("Example Pack", result.Metadata.Name);
        Assert.Equal("1.21.1", result.Metadata.MinecraftVersion);
        Assert.Equal(0, result.InstalledFiles);
        Assert.Equal("safe-settings", File.ReadAllText(Path.Combine(destination, "config", "example.txt")));
    }

    [Fact]
    public async Task ExportAsync_WritesValidManifestAndCopiesFilesToOverrides()
    {
        using var temp = new TemporaryDirectory();
        var game = Path.Combine(temp.Path, "game");
        Directory.CreateDirectory(Path.Combine(game, "mods"));
        File.WriteAllText(Path.Combine(game, "mods", "example.jar"), "fake-mod-content");
        var target = Path.Combine(temp.Path, "exported.mrpack");

        await MrpackService.ExportAsync(
            game,
            target,
            "Exported Pack",
            "1.21.1",
            "vanilla",
            "");

        var metadata = MrpackService.Inspect(target);
        Assert.Equal("Exported Pack", metadata.Name);
        Assert.Equal("vanilla", metadata.Loader);

        using var file = File.OpenRead(target);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        var copied = Assert.IsType<ZipArchiveEntry>(archive.GetEntry("overrides/mods/example.jar"));
        using var reader = new StreamReader(copied.Open(), Encoding.UTF8);
        Assert.Equal("fake-mod-content", await reader.ReadToEndAsync());
    }

    [Theory]
    [InlineData("https://cdn.modrinth.com/file.jar", true)]
    [InlineData("https://github.com/user/repo/file.jar", true)]
    [InlineData("https://example.org/file.jar", false)]
    [InlineData("http://cdn.modrinth.com/file.jar", false)]
    [InlineData("https://user:pass@cdn.modrinth.com/file.jar", false)]
    public void IsAllowedDownloadUri_EnforcesHttpsAllowlist(string value, bool expected)
    {
        Assert.Equal(expected, MrpackService.IsAllowedDownloadUri(value));
    }

    private static string CreateIndex(string files, string dependencies) => $$"""
    {
      "formatVersion": 1,
      "game": "minecraft",
      "versionId": "pack-123",
      "name": "Example Pack",
      "files": {{files}},
      "dependencies": {{dependencies}}
    }
    """;

    private static void CreatePack(
        string path,
        string index,
        params (string Path, string Content)[] entries)
    {
        using var file = File.Create(path);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        var manifest = archive.CreateEntry("modrinth.index.json");
        using (var writer = new StreamWriter(manifest.Open(), new UTF8Encoding(false)))
            writer.Write(index);

        foreach (var item in entries)
        {
            var entry = archive.CreateEntry(item.Path);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(item.Content);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftMrpackTests", Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { }
        }
    }
}
