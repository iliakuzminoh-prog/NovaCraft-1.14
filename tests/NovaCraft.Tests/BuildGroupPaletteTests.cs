using System.Drawing;
using NovaCraft.Builds;

namespace NovaCraft.Tests;

public sealed class BuildGroupPaletteTests
{
    [Fact]
    public void AccentFor_IsStableForTheSameGroupName()
    {
        var first = BuildGroupPalette.AccentFor("Выживание");
        var second = BuildGroupPalette.AccentFor("Выживание");

        Assert.Equal(first, second);
    }

    [Fact]
    public void AccentFor_IgnoresLeadingAndTrailingWhitespaceAndCase()
    {
        Assert.Equal(
            BuildGroupPalette.AccentFor("  MODDED "),
            BuildGroupPalette.AccentFor("modded"));
    }

    [Fact]
    public void AccentFor_UsesNeutralColorForAnEmptyGroup()
    {
        Assert.Equal(
            Color.FromArgb(145, 158, 180),
            BuildGroupPalette.AccentFor("   "));
    }

    [Fact]
    public void BackgroundFor_ReturnsDarkReadableColor()
    {
        var background = BuildGroupPalette.BackgroundFor("Тесты");
        var accent = BuildGroupPalette.AccentFor("Тесты");

        Assert.NotEqual(accent, background);
        Assert.InRange(background.R, 0, 63);
        Assert.InRange(background.G, 0, 63);
        Assert.InRange(background.B, 0, 63);
    }
}
