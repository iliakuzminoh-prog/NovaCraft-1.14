using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class ModrinthModManifestStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsInstalledModIdentity()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        var manifest = new ModrinthInstalledModManifest
        {
            MinecraftVersion = "1.21.1",
            Loader = "Fabric"
        };
        var file = new ModrinthInstallableFile(
            "project-a",
            "version-a",
            "1.2.3",
            "example.jar",
            new Uri("https://cdn.modrinth.com/example.jar"),
            new string('a', 128),
            1024,
            false);

        ModrinthModManifestStore.Upsert(manifest, new[] { file });
        ModrinthModManifestStore.SaveAtomic(mods, manifest);

        var loaded = ModrinthModManifestStore.Load(mods, "1.21.1", "fabric");
        var record = Assert.Single(loaded.Mods);

        Assert.Equal("project-a", record.ProjectId);
        Assert.Equal("version-a", record.VersionId);
        Assert.Equal("example.jar", record.FileName);
        Assert.Equal(new string('a', 128), record.Sha512);
        Assert.False(record.InstalledAsDependency);
        Assert.Equal("1.2.3", record.VersionNumber);
        Assert.Equal(
            "version-a",
            ModrinthModManifestStore.GetInstalledVersions(loaded)["project-a"]);
    }

    [Fact]
    public void Load_RejectsManifestFromAnotherGameVersionOrLoader()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        var manifest = new ModrinthInstalledModManifest
        {
            MinecraftVersion = "1.20.1",
            Loader = "fabric"
        };
        ModrinthModManifestStore.SaveAtomic(mods, manifest);

        Assert.Throws<InvalidDataException>(() =>
            ModrinthModManifestStore.Load(mods, "1.21.1", "fabric"));
        Assert.Throws<InvalidDataException>(() =>
            ModrinthModManifestStore.Load(mods, "1.20.1", "forge"));
    }

    [Theory]
    [InlineData("../outside.jar")]
    [InlineData(@"..\outside.jar")]
    [InlineData("CON.jar")]
    [InlineData("nul.jar")]
    [InlineData("folder/mod.jar")]
    [InlineData("mod.txt")]
    public void SaveAtomic_RejectsUnsafeManifestFileNames(string fileName)
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        var manifest = CreateManifest();
        manifest.Mods.Add(new ModrinthInstalledMod(
            "project-a",
            "version-a",
            fileName,
            new string('a', 128),
            false,
            "1.0"));

        Assert.Throws<InvalidDataException>(() =>
            ModrinthModManifestStore.SaveAtomic(mods, manifest));
    }

    [Fact]
    public void Upsert_RejectsReplacingARecordedProjectVersionWithoutAnUpdateTransaction()
    {
        var manifest = CreateManifest();
        var first = new ModrinthInstallableFile(
            "project-a",
            "version-a",
            "1.0",
            "first.jar",
            new Uri("https://cdn.modrinth.com/first.jar"),
            new string('a', 128),
            1024,
            false);
        var second = first with
        {
            VersionId = "version-b",
            VersionNumber = "2.0",
            FileName = "second.jar",
            Sha512 = new string('b', 128)
        };

        ModrinthModManifestStore.Upsert(manifest, new[] { first });

        Assert.Throws<InvalidOperationException>(() =>
            ModrinthModManifestStore.Upsert(manifest, new[] { second }));
    }

    [Fact]
    public void Upsert_RejectsTwoProjectsClaimingTheSameJarFile()
    {
        var manifest = CreateManifest();
        var first = new ModrinthInstallableFile(
            "project-a",
            "version-a",
            "1.0",
            "shared.jar",
            new Uri("https://cdn.modrinth.com/shared.jar"),
            new string('a', 128),
            1024,
            false);
        var second = first with
        {
            ProjectId = "project-b",
            VersionId = "version-b"
        };

        Assert.Throws<InvalidDataException>(() =>
            ModrinthModManifestStore.Upsert(manifest, new[] { first, second }));
    }

    [Fact]
    public void Load_RejectsCorruptManifestInsteadOfTreatingItAsEmpty()
    {
        using var temp = new TemporaryDirectory();
        var mods = Path.Combine(temp.Path, "mods");
        Directory.CreateDirectory(mods);
        File.WriteAllText(
            ModrinthModManifestStore.GetManifestPath(mods),
            "{ this is not valid JSON }");

        Assert.Throws<System.Text.Json.JsonException>(() =>
            ModrinthModManifestStore.Load(mods, "1.21.1", "fabric"));
    }

    private static ModrinthInstalledModManifest CreateManifest() =>
        new()
        {
            MinecraftVersion = "1.21.1",
            Loader = "fabric"
        };

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftModManifestTests", Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }
}
