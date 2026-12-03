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
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void EmptyOverrideUsesExistingAutomaticRuntime()
    {
        using var temp = new TemporaryDirectory();
        var java = System.IO.Path.Combine(temp.Path, "javaw.exe");
        File.WriteAllBytes(java, new byte[] { 1, 2, 3 });

        Assert.Equal(
            Path.GetFullPath(java),
            JavaRuntimePathService.ResolveForLaunch("", java));
    }

    [Fact]
    public void CustomOverrideTakesPrecedenceOverAutomaticRuntime()
    {
        using var temp = new TemporaryDirectory();
        var custom = System.IO.Path.Combine(temp.Path, "java.exe");
        var automatic = System.IO.Path.Combine(temp.Path, "auto-java.exe");
        File.WriteAllBytes(custom, new byte[] { 1 });
        File.WriteAllBytes(automatic, new byte[] { 2 });

        Assert.Equal(
            Path.GetFullPath(custom),
            JavaRuntimePathService.ResolveForLaunch(custom, automatic));
    }

    [Fact]
    public void CustomPathAcceptsQuotedPathAndNormalizesIt()
    {
        using var temp = new TemporaryDirectory();
        var java = System.IO.Path.Combine(temp.Path, "javaw.exe");
        File.WriteAllBytes(java, new byte[] { 1 });

        var quotedPath = string.Concat((char)34, java, (char)34);
        Assert.Equal(
            Path.GetFullPath(java),
            JavaRuntimePathService.ValidateCustomPath(quotedPath));
    }

    [Fact]
    public void CustomPathRejectsOtherExecutables()
    {
        using var temp = new TemporaryDirectory();
        var notJava = System.IO.Path.Combine(temp.Path, "launcher.exe");
        File.WriteAllBytes(notJava, new byte[] { 1 });

        Assert.Throws<InvalidDataException>(() =>
            JavaRuntimePathService.ValidateCustomPath(notJava));
    }

    [Fact]
    public void CustomPathRejectsMissingExecutable()
    {
        using var temp = new TemporaryDirectory();
        var missing = System.IO.Path.Combine(temp.Path, "java.exe");

        Assert.Throws<FileNotFoundException>(() =>
            JavaRuntimePathService.ValidateCustomPath(missing));
    }

    [Fact]
    public void MissingAutomaticRuntimeFailsInsteadOfReturningAnEmptyJavaPath()
    {
        Assert.Throws<FileNotFoundException>(() =>
            JavaRuntimePathService.ResolveForLaunch(null, null));
    }

    [Fact]
    public void ParseRuntimeOutputReadsVersionVendorArchitectureAndHome()
    {
        const string output = """
            java.version = 21.0.5
            java.specification.version = 21
            java.vendor = Eclipse Adoptium
            os.arch = amd64
            sun.arch.data.model = 64
            java.home = C:\Program Files\Eclipse Adoptium\jdk-21
            """;

        var info = JavaRuntimePathService.ParseRuntimeOutput(
            @"C:\Java\bin\javaw.exe",
            @"C:\Java\bin\java.exe",
            output);

        Assert.Equal(21, info.MajorVersion);
        Assert.Equal("21.0.5", info.Version);
        Assert.Equal("Eclipse Adoptium", info.Vendor);
        Assert.Equal("amd64", info.Architecture);
        Assert.Equal(64, info.DataModelBits);
        Assert.Equal(@"C:\Program Files\Eclipse Adoptium\jdk-21", info.JavaHome);
    }

    [Theory]
    [InlineData("1.8.0_402", 8)]
    [InlineData("8", 8)]
    [InlineData("11.0.24", 11)]
    [InlineData("17.0.13+11", 17)]
    [InlineData("21-ea", 21)]
    [InlineData("25.0.1", 25)]
    public void ParseJavaMajorVersionSupportsLegacyAndModernVersionStrings(
        string version,
        int expected)
    {
        Assert.Equal(expected, JavaRuntimePathService.ParseJavaMajorVersion(version));
    }

    [Fact]
    public void ParseRuntimeOutputReadsLegacyJavaVersionWhenSpecificationPropertyIsMissing()
    {
        const string output = """
            java.version = 1.8.0_402
            java.vendor = Oracle Corporation
            os.arch = x86
            sun.arch.data.model = 32
            """;

        var info = JavaRuntimePathService.ParseRuntimeOutput(
            @"C:\Java8\bin\java.exe",
            @"C:\Java8\bin\java.exe",
            output);

        Assert.Equal(8, info.MajorVersion);
        Assert.Equal(32, info.DataModelBits);
        Assert.Equal("Oracle Corporation", info.Vendor);
    }

    [Fact]
    public void ResolveRequirementPrefersMojangMetadataOverFallbackRules()
    {
        const string metadata = """
            {
              "id": "1.21.1",
              "javaVersion": {
                "component": "java-runtime-delta",
                "majorVersion": 21
              }
            }
            """;

        var requirement = JavaRuntimePathService.ResolveRequirement(metadata, "1.21.1");

        Assert.Equal(21, requirement.MajorVersion);
        Assert.Equal("java-runtime-delta", requirement.Component);
        Assert.Contains("метаданные", requirement.Source, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("1.16.5", 8)]
    [InlineData("1.17.1", 16)]
    [InlineData("1.18.2", 17)]
    [InlineData("1.20.4", 17)]
    [InlineData("1.20.5", 21)]
    [InlineData("1.21.1", 21)]
    public void ResolveRequirementUsesKnownFallbackOnlyWhenMetadataIsMissing(
        string version,
        int expectedMajor)
    {
        var requirement = JavaRuntimePathService.ResolveRequirement(null, version);

        Assert.Equal(expectedMajor, requirement.MajorVersion);
    }

    [Fact]
    public void ResolveRequirementDoesNotGuessUnsupportedYearBasedVersion()
    {
        var requirement = JavaRuntimePathService.ResolveRequirement(null, "26.1");

        Assert.Null(requirement.MajorVersion);
        Assert.Contains(
            "не удалось определить",
            requirement.Source,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CompatibilityBlocksOlderRuntimeAndWarnsForNewerRuntime()
    {
        var oldRuntime = JavaRuntimePathService.ParseRuntimeOutput(
            @"C:\Java17\bin\java.exe",
            @"C:\Java17\bin\java.exe",
            "java.version = 17.0.13\njava.specification.version = 17\nos.arch = amd64\nsun.arch.data.model = 64\n");

        var exactRuntime = JavaRuntimePathService.ParseRuntimeOutput(
            @"C:\Java21\bin\java.exe",
            @"C:\Java21\bin\java.exe",
            "java.version = 21.0.5\njava.specification.version = 21\nos.arch = amd64\nsun.arch.data.model = 64\n");

        var newerRuntime = JavaRuntimePathService.ParseRuntimeOutput(
            @"C:\Java25\bin\java.exe",
            @"C:\Java25\bin\java.exe",
            "java.version = 25.0.1\njava.specification.version = 25\nos.arch = amd64\nsun.arch.data.model = 64\n");

        var requirement = new JavaRuntimeRequirement(21, "java-runtime-delta", "test");
        var oldResult = JavaRuntimePathService.EvaluateCompatibility(oldRuntime, requirement);
        var exactResult = JavaRuntimePathService.EvaluateCompatibility(exactRuntime, requirement);
        var newResult = JavaRuntimePathService.EvaluateCompatibility(newerRuntime, requirement);

        Assert.Equal(JavaRuntimeCompatibilityLevel.TooOld, oldResult.Level);
        Assert.False(oldResult.CanUse);
        Assert.Equal(JavaRuntimeCompatibilityLevel.Exact, exactResult.Level);
        Assert.True(exactResult.CanUse);
        Assert.Equal(JavaRuntimeCompatibilityLevel.NewerThanRequired, newResult.Level);
        Assert.True(newResult.CanUse);
        Assert.True(newResult.RequiresConfirmation);
    }

    [Fact]
    public void DiscoverCandidatesFindsJavaInProvidedJdkRootWithoutExecutingIt()
    {
        using var temp = new TemporaryDirectory();
        var jdk = System.IO.Path.Combine(temp.Path, "jdk-21");
        var bin = System.IO.Path.Combine(jdk, "bin");
        Directory.CreateDirectory(bin);

        var java = System.IO.Path.Combine(bin, "java.exe");
        var javaw = System.IO.Path.Combine(bin, "javaw.exe");
        File.WriteAllBytes(java, new byte[] { 1 });
        File.WriteAllBytes(javaw, new byte[] { 2 });

        var candidates = JavaRuntimePathService.DiscoverCandidates(
            additionalRoots: new[] { jdk });

        Assert.Contains(candidates, candidate =>
            string.Equals(
                candidate.ExecutablePath,
                Path.GetFullPath(java),
                StringComparison.OrdinalIgnoreCase));
        Assert.Contains(candidates, candidate =>
            string.Equals(
                candidate.ExecutablePath,
                Path.GetFullPath(javaw),
                StringComparison.OrdinalIgnoreCase));
    }
}
