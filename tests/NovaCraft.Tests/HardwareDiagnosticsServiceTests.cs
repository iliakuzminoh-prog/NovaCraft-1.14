using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class HardwareDiagnosticsServiceTests
{
    private static ulong Mb(ulong value) => value * 1024 * 1024;

    [Theory]
    [InlineData("4.1.0 - Build 20.19.15", 4, 1)]
    [InlineData("4.6.0 NVIDIA 560.00", 4, 6)]
    [InlineData("3.3 Mesa", 3, 3)]
    public void ParseOpenGlVersion_ReturnsMajorAndMinor(string text, int major, int minor)
    {
        Assert.Equal(new Version(major, minor), HardwareDiagnosticsService.ParseOpenGlVersion(text));
    }

    [Theory]
    [InlineData("OpenGL ES 3.2", false)]
    [InlineData("unknown", false)]
    [InlineData(null, false)]
    public void ParseOpenGlVersion_RejectsUnsupportedOrUnknownText(string? text, bool _)
    {
        Assert.Null(HardwareDiagnosticsService.ParseOpenGlVersion(text));
    }

    [Theory]
    [InlineData(4096, 1536, 1024)]
    [InlineData(4096, 1024, 0)]
    [InlineData(8192, 4096, 3584)]
    [InlineData(16384, 8192, 4096)]
    public void CalculateSuggestedHeapMb_ReservesMemoryAndCapsAtFourGb(
        int totalMb, int availableMb, int expected)
    {
        var result = HardwareDiagnosticsService.CalculateSuggestedHeapMb(
            Mb((ulong)totalMb), Mb((ulong)availableMb));
        Assert.Equal(expected, result);
    }

    [Fact]
    public void CompatibilityPolicy_RejectsOpenGl41()
    {
        var snapshot = new HardwareSnapshot(
            new PhysicalMemoryStatus(true, Mb(8192), Mb(4096)),
            new[] { "NVIDIA GeForce" },
            "4.1.0", new Version(4, 1), "NVIDIA", "NVIDIA", null);

        Assert.Contains("OpenGL 4.1", HardwareDiagnosticsService.GetModernRendererCompatibilityIssue(snapshot));
    }

    [Fact]
    public void CompatibilityPolicy_RejectsRadeonHd6000EvenIfVersionStringIsNewer()
    {
        var snapshot = new HardwareSnapshot(
            new PhysicalMemoryStatus(true, Mb(8192), Mb(4096)),
            new[] { "AMD Radeon HD 6900 Series" },
            "4.6", new Version(4, 6), "ATI", "AMD Radeon HD 6900 Series", null);

        Assert.Contains("HD 6000", HardwareDiagnosticsService.GetModernRendererCompatibilityIssue(snapshot));
    }

    [Fact]
    public void CompatibilityPolicy_RejectsUnknownOpenGlRatherThanAssumingCompatibility()
    {
        var snapshot = new HardwareSnapshot(
            new PhysicalMemoryStatus(true, Mb(8192), Mb(4096)),
            new[] { "Unknown Display Adapter" },
            null, null, null, null, "probe failed");

        Assert.Contains("не смог определить", HardwareDiagnosticsService.GetModernRendererCompatibilityIssue(snapshot));
    }

    [Fact]
    public void CompatibilityPolicy_AllowsOpenGl45OnACompatibleGeneration()
    {
        var snapshot = new HardwareSnapshot(
            new PhysicalMemoryStatus(true, Mb(8192), Mb(4096)),
            new[] { "AMD Radeon RX 7600" },
            "4.6", new Version(4, 6), "ATI", "AMD Radeon RX 7600", null);

        Assert.Null(HardwareDiagnosticsService.GetModernRendererCompatibilityIssue(snapshot));
    }
}
