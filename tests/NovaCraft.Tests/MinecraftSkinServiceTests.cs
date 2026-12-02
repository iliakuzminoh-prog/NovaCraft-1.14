using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class MinecraftSkinServiceTests
{
    [Theory]
    [InlineData("Steve", true)]
    [InlineData("Player_123", true)]
    [InlineData("abc", true)]
    [InlineData("ab", false)]
    [InlineData("two words", false)]
    [InlineData("name.with.dot", false)]
    [InlineData("кириллица", false)]
    [InlineData("12345678901234567", false)]
    public void IsValidUsername_EnforcesJavaNameRules(string username, bool expected) =>
        Assert.Equal(expected, MinecraftSkinService.IsValidUsername(username));

    [Fact]
    public async Task DownloadByUsernameAsync_ResolvesOfficialProfileAndSlimSkin()
    {
        var png = CreatePng();
        var textureHash = new string('a', 64);
        var handler = new SkinHttpHandler(png, textureHash, slim: true);
        using var http = new HttpClient(handler);

        var result = await MinecraftSkinService.DownloadByUsernameAsync(http, "Steve");

        Assert.Equal("Steve", result.ProfileName);
        Assert.Equal(SkinHttpHandler.ProfileId, result.ProfileId);
        Assert.True(result.Slim);
        Assert.Equal("https://textures.minecraft.net/texture/" + textureHash, result.TextureUri.AbsoluteUri);
        Assert.Equal(png, result.PngBytes);
        Assert.Equal(3, handler.RequestCount);
    }

    [Fact]
    public async Task DownloadByUsernameAsync_RejectsExternalTextureHostBeforeDownloading()
    {
        var handler = new SkinHttpHandler(
            CreatePng(),
            new string('b', 64),
            slim: false,
            textureUrl: "https://example.invalid/texture/" + new string('b', 64));
        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<SecurityException>(() =>
            MinecraftSkinService.DownloadByUsernameAsync(http, "Steve"));
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task DownloadByUsernameAsync_RejectsProfileWithoutSkin()
    {
        var handler = new SkinHttpHandler(CreatePng(), new string('c', 64), slim: false, includeSkin: false);
        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            MinecraftSkinService.DownloadByUsernameAsync(http, "Steve"));
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task DownloadByUsernameAsync_RejectsInvalidNicknameWithoutNetworkRequest()
    {
        var handler = new SkinHttpHandler(CreatePng(), new string('d', 64), slim: false);
        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            MinecraftSkinService.DownloadByUsernameAsync(http, "bad name"));
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public void ValidateSkinPng_RejectsNonPngBytes()
    {
        Assert.Throws<InvalidDataException>(() =>
            MinecraftSkinService.ValidateSkinPng(Encoding.UTF8.GetBytes("not a PNG")));
    }

    [Fact]
    public void SavePngAtomically_WritesValidSkinAndRejectsDirectoryTarget()
    {
        using var folder = new TemporaryFolder();
        var png = CreatePng();
        var target = Path.Combine(folder.Path, "profile.png");

        MinecraftSkinService.SavePngAtomically(png, target);
        Assert.Equal(png, File.ReadAllBytes(target));

        var directory = Path.Combine(folder.Path, "folder.png");
        Directory.CreateDirectory(directory);
        Assert.Throws<IOException>(() => MinecraftSkinService.SavePngAtomically(png, directory));
        Assert.True(Directory.Exists(directory));
    }

    private static byte[] CreatePng()
    {
        using var bitmap = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.MediumPurple);
            using var brush = new SolidBrush(Color.White);
            graphics.FillRectangle(brush, 8, 8, 8, 8);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private sealed class SkinHttpHandler : HttpMessageHandler
    {
        public const string ProfileId = "0123456789abcdef0123456789abcdef";
        private readonly byte[] png;
        private readonly string textureHash;
        private readonly bool slim;
        private readonly string? textureUrl;
        private readonly bool includeSkin;

        public SkinHttpHandler(
            byte[] png,
            string textureHash,
            bool slim,
            string? textureUrl = null,
            bool includeSkin = true)
        {
            this.png = png;
            this.textureHash = textureHash;
            this.slim = slim;
            this.textureUrl = textureUrl;
            this.includeSkin = includeSkin;
        }

        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            var uri = request.RequestUri ?? throw new InvalidOperationException("Request URI missing.");

            if (uri.Host == "api.mojang.com")
            {
                return Task.FromResult(JsonResponse(
                    "{\"id\":\"" + ProfileId + "\",\"name\":\"Steve\"}"));
            }

            if (uri.Host == "sessionserver.mojang.com")
            {
                var textures = includeSkin
                    ? "{\"textures\":{\"SKIN\":{\"url\":\"" +
                      (textureUrl ?? "https://textures.minecraft.net/texture/" + textureHash) +
                      "\",\"metadata\":{\"model\":\"" + (slim ? "slim" : "classic") + "\"}}}}"
                    : "{\"textures\":{}}";
                var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(textures));
                var json = "{\"id\":\"" + ProfileId +
                           "\",\"properties\":[{\"name\":\"textures\",\"value\":\"" + encoded + "\"}]}";
                return Task.FromResult(JsonResponse(json));
            }

            if (uri.Host == "textures.minecraft.net")
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(png)
                };
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
                return Task.FromResult(response);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage JsonResponse(string json)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            return response;
        }
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public TemporaryFolder()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "NovaCraft-Skin-Tests",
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

public sealed class SkinLibraryStoreTests
{
    [Fact]
    public void Add_DeduplicatesSameSkinBytesAndPreservesModel()
    {
        using var folder = new TemporaryFolder();
        var store = new SkinLibraryStore(folder.Path);
        var png = CreatePng();

        var first = store.Add(png, "Мой скин", slim: true, sourceUsername: "Steve");
        var duplicate = store.Add(png, "Другой заголовок", slim: false, sourceUsername: "Alex");

        Assert.Equal(first.Id, duplicate.Id);
        var saved = Assert.Single(store.Load());
        Assert.Equal("Мой скин", saved.Name);
        Assert.True(saved.Slim);
        Assert.Equal("Steve", saved.SourceUsername);
        Assert.True(File.Exists(Path.Combine(folder.Path, "skins", "library", first.FileName)));
    }

    [Fact]
    public void Apply_VerifiesHashAndCopiesIntoProfileFile()
    {
        using var folder = new TemporaryFolder();
        var store = new SkinLibraryStore(folder.Path);
        var png = CreatePng();
        var entry = store.Add(png, "Steve", slim: false, sourceUsername: "Steve");
        var destination = Path.Combine(folder.Path, "skins", "active", "profile.png");

        var applied = store.Apply(entry.Id, destination);

        Assert.Equal(entry.Id, applied.Id);
        Assert.Equal(png, File.ReadAllBytes(destination));

        var libraryFile = Path.Combine(folder.Path, "skins", "library", entry.FileName);
        File.WriteAllBytes(libraryFile, CreatePng(Color.Red));
        Assert.Throws<CryptographicException>(() => store.Apply(entry.Id, destination));
        Assert.Equal(png, File.ReadAllBytes(destination));
    }

    [Fact]
    public void Delete_RemovesEntryAndLibraryFile()
    {
        using var folder = new TemporaryFolder();
        var store = new SkinLibraryStore(folder.Path);
        var entry = store.Add(CreatePng(), "Steve", slim: false);
        var file = Path.Combine(folder.Path, "skins", "library", entry.FileName);

        Assert.True(store.Delete(entry.Id));
        Assert.Empty(store.Load());
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Load_RejectsPathTraversalEntry()
    {
        using var folder = new TemporaryFolder();
        var skins = Path.Combine(folder.Path, "skins");
        Directory.CreateDirectory(skins);
        var id = Guid.NewGuid().ToString("N");
        var json = "[{\"id\":\"" + id + "\",\"name\":\"bad\",\"fileName\":\"..\\outside.png\",\"slim\":false,\"sourceUsername\":\"\",\"sha256\":\"" + new string('0', 64) + "\",\"addedUtc\":\"2026-12-02T00:00:00Z\"}]";
        File.WriteAllText(Path.Combine(skins, "library.json"), json);
        var store = new SkinLibraryStore(folder.Path);

        Assert.Throws<InvalidDataException>(() => store.Load());
    }

    private static byte[] CreatePng(Color? color = null)
    {
        using var bitmap = new Bitmap(64, 64);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.Clear(color ?? Color.MediumPurple);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public TemporaryFolder()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "NovaCraft-Skin-Library-Tests",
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
