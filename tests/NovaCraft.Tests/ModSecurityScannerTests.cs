using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NovaCraft.Security;

namespace NovaCraft.Tests;

public sealed class ModSecurityScannerTests
{
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NovaCraftModScannerTests", Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { }
        }
    }

    /// <summary>Builds a syntactically valid class file whose constant pool holds the given values.</summary>
    private static byte[] BuildClass(string[] utf8, string[] classNames, bool longConstantFirst = false)
    {
        using var body = new MemoryStream();
        var slots = 1;

        void U1(int value) => body.WriteByte((byte)value);
        void U2(int value) { U1(value >> 8); U1(value & 0xFF); }
        void Utf8(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            U1(1); U2(bytes.Length); body.Write(bytes);
            slots++;
        }

        if (longConstantFirst)
        {
            U1(5);
            for (var i = 0; i < 8; i++) U1(0x41); // 8 payload bytes that must not be parsed as constants
            slots += 2;
        }

        foreach (var value in utf8) Utf8(value);
        foreach (var name in classNames)
        {
            Utf8(name);
            var nameIndex = slots - 1;
            U1(7); U2(nameIndex);
            slots++;
        }

        using var file = new MemoryStream();
        file.Write([0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 52]);
        file.WriteByte((byte)(slots >> 8));
        file.WriteByte((byte)(slots & 0xFF));
        body.Position = 0;
        body.CopyTo(file);
        return file.ToArray();
    }

    private static byte[] BuildJar(IEnumerable<(string Name, byte[] Data)> entries)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var stream = entry.Open();
                stream.Write(data);
            }
        }

        return output.ToArray();
    }

    private static readonly byte[] FabricJson = Encoding.UTF8.GetBytes("{\"id\":\"test\"}");

    private static string WriteJar(TemporaryDirectory dir, params (string Name, byte[] Data)[] entries)
    {
        var path = System.IO.Path.Combine(dir.Path, Guid.NewGuid().ToString("N") + ".jar");
        File.WriteAllBytes(path, BuildJar(entries));
        return path;
    }

    private static ModScanReport Scan(string path, ModScanOptions? options = null,
        IReadOnlySet<string>? knownBad = null, CancellationToken token = default)
        => new ModSecurityScanner(options).ScanFile(path, knownBad, token);

    [Fact]
    public void BenignModHasNoIndicators()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir,
            ("fabric.mod.json", FabricJson),
            ("com/example/Mod.class", BuildClass(["hello", "world"], ["java/lang/Object"])));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.NoIndicators, report.Level);
        Assert.True(report.Complete);
        Assert.Equal(1, report.ClassesInspected);
        Assert.Empty(report.Findings);
        Assert.Equal(64, report.Sha256!.Length);
    }

    [Fact]
    public void CredentialPathsWithWebhookAreHighAndDoNotLeakTheToken()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir,
            ("fabric.mod.json", FabricJson),
            ("a/B.class", BuildClass(
                ["Login Data", "https://discord.com/api/webhooks/123/SECRETTOKEN123"],
                ["java/net/URL"])));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.High, report.Level);
        Assert.Contains(report.Findings, f => f.RuleId == "CORR-CRED-EXFIL");
        Assert.DoesNotContain(report.Findings.SelectMany(f => f.Evidence), e => e.Contains("SECRETTOKEN123"));
    }

    [Fact]
    public void LongConstantTakesTwoSlotsAndDoesNotBreakParsing()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir,
            ("fabric.mod.json", FabricJson),
            ("a/B.class", BuildClass(
                ["Login Data", "discord.com/api/webhooks/1/x"], ["java/net/URL"], longConstantFirst: true)));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.High, report.Level);
        Assert.True(report.Complete);
    }

    [Fact]
    public void ProcessLaunchWithExecutableUrlIsDropperHigh()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir,
            ("fabric.mod.json", FabricJson),
            ("a/B.class", BuildClass(["https://example.invalid/update.exe"], ["java/lang/ProcessBuilder"])));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.High, report.Level);
        Assert.Contains(report.Findings, f => f.RuleId == "CORR-DROPPER");
    }

    [Fact]
    public void RuntimeExecAloneIsLow()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir,
            ("fabric.mod.json", FabricJson),
            ("a/B.class", BuildClass(["exec"], ["java/lang/Runtime"])));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.Low, report.Level);
        Assert.Contains(report.Findings, f => f.RuleId == "SRC-PROCESS-EXEC");
    }

    [Fact]
    public void NetworkAloneIsOnlyInformational()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir,
            ("fabric.mod.json", FabricJson),
            ("a/B.class", BuildClass(["https://api.modrinth.com/v2"], ["java/net/HttpURLConnection"])));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.Info, report.Level);
        Assert.Contains(report.Findings, f => f.RuleId == "SRC-NETWORK");
    }

    [Fact]
    public void WorstHeuristicResultIsNeverCritical()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir,
            ("fabric.mod.json", FabricJson),
            ("a/B.class", BuildClass(
                ["Login Data", "launcher_accounts.json", "Set-MpPreference", "CurrentVersion\\Run",
                 "https://discord.com/api/webhooks/1/x", "https://x.invalid/a.exe", "exec"],
                ["java/net/URL", "java/lang/ProcessBuilder", "java/lang/Runtime"])));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.High, report.Level);
    }

    [Fact]
    public void ZipPathTraversalIsDetected()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir, ("fabric.mod.json", FabricJson), ("../evil.txt", [1, 2, 3]));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.Medium, report.Level);
        Assert.Contains(report.Findings, f => f.RuleId == "ZIP-PATH-TRAVERSAL");
    }

    [Fact]
    public void EmbeddedExecutableIsMedium()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir, ("fabric.mod.json", FabricJson), ("tools/run.exe", [1, 2, 3]));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.Medium, report.Level);
        Assert.Contains(report.Findings, f => f.RuleId == "EMBEDDED-EXECUTABLE");
    }

    [Fact]
    public void DuplicateEntryNamesAreReported()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir, ("fabric.mod.json", FabricJson), ("a.txt", [1]), ("a.txt", [2]));

        var report = Scan(jar);

        Assert.Contains(report.Findings, f => f.RuleId == "ZIP-DUPLICATE-ENTRIES");
    }

    [Fact]
    public void MissingModMetadataIsInformational()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir, ("a.txt", [1]));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.Info, report.Level);
        Assert.Contains(report.Findings, f => f.RuleId == "NO-MOD-METADATA");
    }

    [Fact]
    public void KnownBadHashIsCritical()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir, ("fabric.mod.json", FabricJson));
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(jar))).ToLowerInvariant();

        var report = Scan(jar, knownBad: new HashSet<string> { hash });

        Assert.Equal(ModRiskLevel.Critical, report.Level);
        Assert.Contains(report.Findings, f => f.RuleId == "HASH-KNOWN-BAD");
    }

    [Fact]
    public void NonZipFileIsReportedAsInvalidAndIncomplete()
    {
        using var dir = new TemporaryDirectory();
        var path = System.IO.Path.Combine(dir.Path, "fake.jar");
        File.WriteAllText(path, "this is not a zip archive");

        var report = Scan(path);

        Assert.Equal(ModRiskLevel.Medium, report.Level);
        Assert.False(report.Complete);
        Assert.Contains(report.Findings, f => f.RuleId == "ARCHIVE-INVALID");
    }

    [Fact]
    public void MalformedClassFileDoesNotCrashTheScan()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir,
            ("fabric.mod.json", FabricJson),
            ("a/B.class", [0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 52, 0, 50, 1, 0xFF, 0xFF]));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.Low, report.Level);
        Assert.False(report.Complete);
        Assert.Contains(report.Findings, f => f.RuleId == "CLASS-UNPARSEABLE");
    }

    [Fact]
    public void NestedJarIsScannedAndEvidenceShowsTheNesting()
    {
        using var dir = new TemporaryDirectory();
        var inner = BuildJar([("x/Y.class", BuildClass(["Login Data", "discord.com/api/webhooks/1/x"], ["java/net/URL"]))]);
        var jar = WriteJar(dir, ("fabric.mod.json", FabricJson), ("META-INF/jars/inner.jar", inner));

        var report = Scan(jar);

        Assert.Equal(ModRiskLevel.High, report.Level);
        Assert.Contains(report.Findings.SelectMany(f => f.Evidence), e => e.Contains("inner.jar!/"));
    }

    [Fact]
    public void NestingDepthLimitIsReportedAsIncomplete()
    {
        using var dir = new TemporaryDirectory();
        var inner = BuildJar([("x/Y.class", BuildClass(["Login Data", "discord.com/api/webhooks/1/x"], ["java/net/URL"]))]);
        var jar = WriteJar(dir, ("fabric.mod.json", FabricJson), ("inner.jar", inner));

        var report = Scan(jar, new ModScanOptions { MaxNestingDepth = 0 });

        Assert.False(report.Complete);
        Assert.NotEqual(ModRiskLevel.High, report.Level);
    }

    [Fact]
    public void OversizedFileIsNotReadAndIsReportedAsIncomplete()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir, ("fabric.mod.json", FabricJson));

        var report = Scan(jar, new ModScanOptions { MaxFileBytes = 10 });

        Assert.False(report.Complete);
        Assert.Null(report.Sha256);
        Assert.Contains(report.Findings, f => f.RuleId == "FILE-TOO-LARGE");
    }

    [Fact]
    public void CancelledTokenStopsTheScan()
    {
        using var dir = new TemporaryDirectory();
        var jar = WriteJar(dir, ("fabric.mod.json", FabricJson), ("a.txt", [1]));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => Scan(jar, token: cts.Token));
    }

    [Fact]
    public void MissingFileThrows()
    {
        Assert.Throws<FileNotFoundException>(() => Scan(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "no-such-mod.jar")));
    }

    [Fact]
    public void ParserRejectsTruncatedConstantPool()
    {
        var bytes = BuildClass(["hello world"], []);
        Assert.False(JavaClassParser.TryParse(bytes.AsSpan(0, bytes.Length - 3), out _));
        Assert.False(JavaClassParser.TryParse([1, 2, 3], out _));
    }
}
