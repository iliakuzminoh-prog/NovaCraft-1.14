using System.IO.Compression;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class InstalledContentPackServiceTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftInstalledPacks", Guid.NewGuid().ToString("N"));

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
    public async Task ListAsync_FindsResourcePackZipAndDirectory_AndIgnoresUnrelatedFiles()
    {
        using var temp = new TemporaryDirectory();
        var root = Path.Combine(temp.Path, "resourcepacks");
        var folder = Path.Combine(root, "Example Folder");
        Directory.CreateDirectory(Path.Combine(folder, "assets"));
        await File.WriteAllTextAsync(Path.Combine(folder, "pack.mcmeta"),
            "{\"pack\":{\"pack_format\":34,\"description\":\"test\"}}");
        await File.WriteAllTextAsync(Path.Combine(folder, "assets", "hello.txt"), "asset");

        CreateZip(
            Path.Combine(root, "Example.zip"),
            ("pack.mcmeta", "{\"pack\":{\"pack_format\":34,\"description\":\"test\"}}"),
            ("assets/example.txt", "asset"));

        await File.WriteAllTextAsync(Path.Combine(root, "notes.txt"), "not a pack");

        var packs = await InstalledContentPackService.ListAsync(
            root,
            InstalledContentPackKind.ResourcePack);

        Assert.Equal(2, packs.Count);
        Assert.All(packs, item => Assert.Equal(InstalledContentPackValidation.Valid, item.Validation));
        Assert.Contains(packs, item => item.Name == "Example Folder" && item.IsDirectory);
        Assert.Contains(packs, item => item.Name == "Example.zip" && !item.IsDirectory);
    }

    [Fact]
    public async Task ListAsync_FindsShaderZipAndFolder()
    {
        using var temp = new TemporaryDirectory();
        var root = Path.Combine(temp.Path, "shaderpacks");
        var folder = Path.Combine(root, "Example Shader");
        Directory.CreateDirectory(Path.Combine(folder, "shaders"));
        await File.WriteAllTextAsync(Path.Combine(folder, "shaders", "final.fsh"), "void main(){}");

        CreateZip(
            Path.Combine(root, "Example.zip"),
            ("shaders/final.fsh", "void main(){}"),
            ("shaders/composite.fsh", "void main(){}"));

        var packs = await InstalledContentPackService.ListAsync(
            root,
            InstalledContentPackKind.ShaderPack);

        Assert.Equal(2, packs.Count);
        Assert.All(packs, item => Assert.Equal(InstalledContentPackValidation.Valid, item.Validation));
    }

    [Fact]
    public async Task DisableAndRestoreAsync_MovesZipWithoutChangingItsBytes()
    {
        using var temp = new TemporaryDirectory();
        var root = Path.Combine(temp.Path, "resourcepacks");
        Directory.CreateDirectory(root);
        var packPath = Path.Combine(root, "Vanilla.zip");
        CreateZip(packPath, ("pack.mcmeta", "metadata"), ("assets/a.txt", "content"));
        var originalBytes = await File.ReadAllBytesAsync(packPath);

        var disabled = await InstalledContentPackService.DisableAsync(
            root,
            "Vanilla.zip",
            InstalledContentPackKind.ResourcePack);

        Assert.Equal(InstalledContentPackStorage.Disabled, disabled.Storage);
        Assert.False(File.Exists(packPath));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(disabled.FullPath));

        var restored = await InstalledContentPackService.RestoreAsync(
            root,
            "Vanilla.zip",
            InstalledContentPackKind.ResourcePack);

        Assert.Equal(InstalledContentPackStorage.Enabled, restored.Storage);
        Assert.True(File.Exists(packPath));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(packPath));
        Assert.False(Directory.Exists(Path.Combine(root, InstalledContentPackService.DisabledFolderName)));
    }

    [Fact]
    public async Task DisableAndRestoreAsync_MovesDirectoryWithoutChangingNestedFiles()
    {
        using var temp = new TemporaryDirectory();
        var root = Path.Combine(temp.Path, "shaderpacks");
        var pack = Path.Combine(root, "Complementary");
        Directory.CreateDirectory(Path.Combine(pack, "shaders", "lib"));
        await File.WriteAllTextAsync(Path.Combine(pack, "shaders", "final.fsh"), "main");
        await File.WriteAllTextAsync(Path.Combine(pack, "shaders", "lib", "common.glsl"), "shared");

        await InstalledContentPackService.DisableAsync(
            root,
            "Complementary",
            InstalledContentPackKind.ShaderPack);

        var restored = await InstalledContentPackService.RestoreAsync(
            root,
            "Complementary",
            InstalledContentPackKind.ShaderPack);

        Assert.True(restored.IsDirectory);
        Assert.Equal("main", await File.ReadAllTextAsync(
            Path.Combine(root, "Complementary", "shaders", "final.fsh")));
        Assert.Equal("shared", await File.ReadAllTextAsync(
            Path.Combine(root, "Complementary", "shaders", "lib", "common.glsl")));
    }

    [Fact]
    public async Task RestoreAsync_RefusesToOverwriteExistingPack()
    {
        using var temp = new TemporaryDirectory();
        var root = Path.Combine(temp.Path, "resourcepacks");
        Directory.CreateDirectory(root);
        var disabled = Path.Combine(root, InstalledContentPackService.DisabledFolderName);
        Directory.CreateDirectory(disabled);

        CreateZip(Path.Combine(disabled, "Pack.zip"), ("pack.mcmeta", "disabled"));
        CreateZip(Path.Combine(root, "Pack.zip"), ("pack.mcmeta", "active"));

        await Assert.ThrowsAsync<IOException>(() =>
            InstalledContentPackService.RestoreAsync(
                root,
                "Pack.zip",
                InstalledContentPackKind.ResourcePack));

        Assert.True(File.Exists(Path.Combine(disabled, "Pack.zip")));
        Assert.True(File.Exists(Path.Combine(root, "Pack.zip")));
    }

    [Fact]
    public async Task ListAsync_ShowsInvalidZipInsteadOfCrashingTheWholeList()
    {
        using var temp = new TemporaryDirectory();
        var root = Path.Combine(temp.Path, "resourcepacks");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "Broken.zip"), "not a zip");
        CreateZip(Path.Combine(root, "Good.zip"), ("pack.mcmeta", "ok"));

        var packs = await InstalledContentPackService.ListAsync(
            root,
            InstalledContentPackKind.ResourcePack);

        Assert.Equal(2, packs.Count);
        Assert.Contains(packs, item => item.Name == "Broken.zip" &&
            item.Validation is InstalledContentPackValidation.Unsafe);
        Assert.Contains(packs, item => item.Name == "Good.zip" &&
            item.Validation == InstalledContentPackValidation.Valid);
    }

    [Theory]
    [InlineData("../outside.zip")]
    [InlineData(@"..\outside.zip")]
    [InlineData("folder/pack.zip")]
    [InlineData(@"folder\pack.zip")]
    [InlineData("CON.zip")]
    public async Task DisableAsync_RejectsUnsafeEntryName(string name)
    {
        using var temp = new TemporaryDirectory();
        var root = Path.Combine(temp.Path, "resourcepacks");
        Directory.CreateDirectory(root);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            InstalledContentPackService.DisableAsync(
                root,
                name,
                InstalledContentPackKind.ResourcePack));
    }

    [Fact]
    public async Task ListAsync_RejectsZipTraversalEntries()
    {
        using var temp = new TemporaryDirectory();
        var root = Path.Combine(temp.Path, "resourcepacks");
        Directory.CreateDirectory(root);
        CreateZip(
            Path.Combine(root, "Unsafe.zip"),
            ("../outside.txt", "escape"),
            ("pack.mcmeta", "metadata"));

        var packs = await InstalledContentPackService.ListAsync(
            root,
            InstalledContentPackKind.ResourcePack);

        var unsafeEntry = Assert.Single(packs);
        Assert.Equal(InstalledContentPackValidation.Unsafe, unsafeEntry.Validation);
        Assert.False(File.Exists(Path.Combine(temp.Path, "outside.txt")));
    }

    private static void CreateZip(string path, params (string Entry, string Content)[] entries)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }
}
