using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class JavaRuntimePathServiceTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftJavaTests", Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }

    [Fact]
    public void EmptyOverrideUsesExistingAutomaticRuntime()
    {
        using var temp = new TemporaryDirectory();
        var java = System.IO.Path.Combine(temp.Path, "javaw.exe");
        File.WriteAllBytes(java, new byte[] { 1, 2, 3 });

        Assert.Equal(Path.GetFullPath(java), JavaRuntimePathService.ResolveForLaunch("", java));
    }

    [Fact]
    public void CustomOverrideTakesPrecedenceOverAutomaticRuntime()
    {
        using var temp = new TemporaryDirectory();
        var custom = System.IO.Path.Combine(temp.Path, "java.exe");
        var automatic = System.IO.Path.Combine(temp.Path, "auto-java.exe");
        File.WriteAllBytes(custom, new byte[] { 1 });
        File.WriteAllBytes(automatic, new byte[] { 2 });

        Assert.Equal(Path.GetFullPath(custom), JavaRuntimePathService.ResolveForLaunch(custom, automatic));
    }

    [Fact]
    public void CustomPathAcceptsQuotedPathAndNormalizesIt()
    {
        using var temp = new TemporaryDirectory();
        var java = System.IO.Path.Combine(temp.Path, "javaw.exe");
        File.WriteAllBytes(java, new byte[] { 1 });

        var quotedPath = string.Concat((char)34, java, (char)34);
        Assert.Equal(Path.GetFullPath(java), JavaRuntimePathService.ValidateCustomPath(quotedPath));
    }

    [Fact]
    public void CustomPathRejectsOtherExecutables()
    {
        using var temp = new TemporaryDirectory();
        var notJava = System.IO.Path.Combine(temp.Path, "launcher.exe");
        File.WriteAllBytes(notJava, new byte[] { 1 });

        Assert.Throws<InvalidDataException>(() => JavaRuntimePathService.ValidateCustomPath(notJava));
    }

    [Fact]
    public void CustomPathRejectsMissingExecutable()
    {
        using var temp = new TemporaryDirectory();
        var missing = System.IO.Path.Combine(temp.Path, "java.exe");

        Assert.Throws<FileNotFoundException>(() => JavaRuntimePathService.ValidateCustomPath(missing));
    }

    [Fact]
    public void MissingAutomaticRuntimeFailsInsteadOfReturningAnEmptyJavaPath()
    {
        Assert.Throws<FileNotFoundException>(() =>
            JavaRuntimePathService.ResolveForLaunch(null, null));
    }
}
