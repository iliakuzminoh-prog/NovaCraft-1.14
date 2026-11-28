using System.IO.Compression;
using System.Security;
using System.Text;
using NovaCraft.Services;
using Imazen.WebP;

namespace NovaCraft.Tests;

public sealed class CurseForgePackServiceTests
{
    [Fact]
    public void EmbeddedHeroArtwork_IsPresentAndDecodesAsAWideImage()
    {
        var assembly = typeof(CurseForgePackService).Assembly;
        var resourceName = assembly.GetManifestResourceNames().SingleOrDefault(name =>
            name.EndsWith("novacraft-hero.webp", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(resourceName);

        using var stream = assembly.GetManifestResourceStream(resourceName!);
        Assert.NotNull(stream);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var bytes = memory.ToArray();
        Assert.InRange(bytes.Length, 1, 5 * 1024 * 1024);

        using var bitmap = new SimpleDecoder().DecodeFromBytes(bytes, bytes.LongLength);
        Assert.InRange(bitmap.Width, 320, 4096);
        Assert.InRange(bitmap.Height, 90, 2048);
        Assert.InRange((double)bitmap.Width / bitmap.Height, 2.8, 3.6);
    }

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
    public async Task Import_RejectsOverridesThatReplaceSkippedOptionalFiles()
    {
        using var temp = new TemporaryDirectory();
        var archivePath = Path.Combine(temp.Path, "optional-pack.zip");
        CreatePack(
            archivePath,
            Manifest(
                """[{ "projectID": 12, "fileID": 34, "required": false, "path": "mods/optional.jar" }]""",
                "[]"),
            ("overrides/mods/optional.jar", "unverified override"));

        var destination = Path.Combine(temp.Path, "instances", "optional-pack");
        using var apiHttp = new HttpClient(new UnexpectedRequestHandler());
        using var downloadHttp = new HttpClient(new UnexpectedRequestHandler());
        var api = new CurseForgeApiClient(apiHttp);

        await Assert.ThrowsAsync<SecurityException>(() =>
            CurseForgePackService.ImportAsync(
                api,
                downloadHttp,
                "unused-test-key",
                archivePath,
                destination,
                includeOptionalFiles: false));

        Assert.False(Directory.Exists(destination));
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

    private static void CreatePack(
        string path,
        string manifest,
        params (string Path, string Content)[] additionalEntries)
    {
        using var file = File.Create(path);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        var manifestEntry = archive.CreateEntry("manifest.json");
        using (var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false)))
            writer.Write(manifest);

        foreach (var item in additionalEntries)
        {
            var entry = archive.CreateEntry(item.Path);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(item.Content);
        }
    }

    private sealed class UnexpectedRequestHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            throw new InvalidOperationException(
                "The optional-file override regression test must not make HTTP requests.");
        }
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
