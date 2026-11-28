using System.Security;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ProfileSkinStoreTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "NovaCraftProfileSkinTests",
            Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch { }
        }
    }

    [Fact]
    public void EnsureCanonicalPath_SamePathIsIdempotent()
    {
        using var temp = new TemporaryDirectory();
        var skins = System.IO.Path.Combine(temp.Path, "skins");
        var expected = ProfileSkinStore.GetCanonicalPath(skins, "profile-123");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(expected)!);
        var bytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3 };
        File.WriteAllBytes(expected, bytes);

        var result = ProfileSkinStore.EnsureCanonicalPath(skins, "profile-123", expected);

        Assert.Equal(expected, result);
        Assert.Equal(bytes, File.ReadAllBytes(expected));
        Assert.Single(Directory.GetFiles(skins));
    }

    [Fact]
    public void EnsureCanonicalPath_CopiesLegacySkinAndKeepsSource()
    {
        using var temp = new TemporaryDirectory();
        var skins = System.IO.Path.Combine(temp.Path, "skins");
        Directory.CreateDirectory(skins);
        var legacy = System.IO.Path.Combine(temp.Path, "old-skin.png");
        var bytes = new byte[] { 1, 4, 9, 16, 25 };
        File.WriteAllBytes(legacy, bytes);

        var canonical = ProfileSkinStore.EnsureCanonicalPath(skins, "profile-456", legacy);

        Assert.Equal(bytes, File.ReadAllBytes(canonical));
        Assert.Equal(bytes, File.ReadAllBytes(legacy));
        Assert.NotEqual(System.IO.Path.GetFullPath(legacy), canonical);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData(@"..\\outside")]
    [InlineData("profile/name")]
    [InlineData("profile:name")]
    [InlineData("")]
    public void GetCanonicalPath_RejectsUnsafeProfileIds(string profileId)
    {
        using var temp = new TemporaryDirectory();
        Assert.Throws<SecurityException>(() =>
            ProfileSkinStore.GetCanonicalPath(
                System.IO.Path.Combine(temp.Path, "skins"),
                profileId));
    }
}
