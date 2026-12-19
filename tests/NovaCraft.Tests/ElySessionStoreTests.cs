using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ElySessionStoreTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftElySessionTests", Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }

    [Fact]
    public void ReadReturnsNullWhenNothingSaved()
    {
        using var dir = new TemporaryDirectory();
        var store = new ElySessionStore(System.IO.Path.Combine(dir.Path, "elyby.session"));

        Assert.False(store.HasSession);
        Assert.Null(store.Read());
    }

    [Fact]
    public void SaveThenReadRoundTripsTokensAndProfile()
    {
        using var dir = new TemporaryDirectory();
        var store = new ElySessionStore(System.IO.Path.Combine(dir.Path, "elyby.session"));
        var session = new ElyBySession("access-xyz", "client-abc",
            new ElyByProfile("0123456789abcdef0123456789abcdef", "Steve"));

        store.Save(session);
        var loaded = store.Read();

        Assert.NotNull(loaded);
        Assert.Equal("access-xyz", loaded!.AccessToken);
        Assert.Equal("client-abc", loaded.ClientToken);
        Assert.NotNull(loaded.SelectedProfile);
        Assert.Equal("Steve", loaded.SelectedProfile!.Name);
    }

    [Fact]
    public void SavedFileDoesNotContainTokenInClearText()
    {
        using var dir = new TemporaryDirectory();
        var path = System.IO.Path.Combine(dir.Path, "elyby.session");
        var store = new ElySessionStore(path);

        store.Save(new ElyBySession("access-xyz-visible", "client-abc", null));

        var bytes = File.ReadAllBytes(path);
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("access-xyz-visible", text);
        Assert.DoesNotContain("client-abc", text);
    }

    [Fact]
    public void DeleteRemovesSession()
    {
        using var dir = new TemporaryDirectory();
        var store = new ElySessionStore(System.IO.Path.Combine(dir.Path, "elyby.session"));
        store.Save(new ElyBySession("access-1", "client-1", null));

        store.Delete();

        Assert.False(store.HasSession);
        Assert.Null(store.Read());
    }

    [Fact]
    public void CorruptFileIsReportedAsInvalidData()
    {
        using var dir = new TemporaryDirectory();
        var path = System.IO.Path.Combine(dir.Path, "elyby.session");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5 });
        var store = new ElySessionStore(path);

        Assert.Throws<InvalidDataException>(() => store.Read());
    }
}
