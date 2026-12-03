using System.Drawing;

namespace NovaCraft.Builds;

/// <summary>
/// Stable group color mapping for build cards. The same group name always maps
/// to the same accent across launches and machines, independent of randomized
/// runtime string hash values.
/// </summary>
public static class BuildGroupPalette
{
    private static readonly Color[] Accents =
    {
        Color.FromArgb(190, 160, 255),
        Color.FromArgb(112, 190, 232),
        Color.FromArgb(126, 207, 162),
        Color.FromArgb(232, 169, 116),
        Color.FromArgb(231, 138, 164),
        Color.FromArgb(224, 203, 112),
        Color.FromArgb(140, 163, 232),
        Color.FromArgb(112, 203, 195)
    };

    public static Color AccentFor(string? group)
    {
        var normalized = group?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalized.Length == 0)
            return Color.FromArgb(145, 158, 180);

        uint hash = 2166136261;
        unchecked
        {
            foreach (var character in normalized)
            {
                hash ^= character;
                hash *= 16777619;
            }
        }

        return Accents[(int)(hash % (uint)Accents.Length)];
    }

    public static Color BackgroundFor(string? group)
    {
        var accent = AccentFor(group);
        return Color.FromArgb(
            16 + accent.R / 9,
            17 + accent.G / 9,
            25 + accent.B / 8);
    }
}
