namespace NovaCraft.Builds;

/// <summary>
/// Compares Minecraft version identifiers by their numeric runs, so 1.10 sorts
/// after 1.9 and 1.21.10 sorts after 1.21.9.
/// </summary>
public sealed class MinecraftVersionComparer : IComparer<string>
{
    public static MinecraftVersionComparer Instance { get; } = new();

    private MinecraftVersionComparer()
    {
    }

    public int Compare(string? left, string? right)
    {
        if (ReferenceEquals(left, right))
            return 0;
        if (left is null)
            return -1;
        if (right is null)
            return 1;

        var leftIndex = 0;
        var rightIndex = 0;

        while (leftIndex < left.Length && rightIndex < right.Length)
        {
            var leftIsDigit = char.IsDigit(left[leftIndex]);
            var rightIsDigit = char.IsDigit(right[rightIndex]);

            if (leftIsDigit && rightIsDigit)
            {
                var leftStart = leftIndex;
                var rightStart = rightIndex;

                while (leftIndex < left.Length && char.IsDigit(left[leftIndex]))
                    leftIndex++;
                while (rightIndex < right.Length && char.IsDigit(right[rightIndex]))
                    rightIndex++;

                var leftSignificant = leftStart;
                var rightSignificant = rightStart;
                while (leftSignificant < leftIndex && left[leftSignificant] == '0')
                    leftSignificant++;
                while (rightSignificant < rightIndex && right[rightSignificant] == '0')
                    rightSignificant++;

                var leftDigits = leftIndex - leftSignificant;
                var rightDigits = rightIndex - rightSignificant;
                var lengthCompare = leftDigits.CompareTo(rightDigits);
                if (lengthCompare != 0)
                    return lengthCompare;

                var digitsCompare = string.Compare(
                    left, leftSignificant, right, rightSignificant,
                    leftDigits, StringComparison.Ordinal);
                if (digitsCompare != 0)
                    return digitsCompare;

                // Numerically equal runs compare by their original width to keep
                // the comparer deterministic for unusual zero-padded identifiers.
                var widthCompare = (leftIndex - leftStart).CompareTo(rightIndex - rightStart);
                if (widthCompare != 0)
                    return widthCompare;
                continue;
            }

            var leftCharacter = char.ToUpperInvariant(left[leftIndex]);
            var rightCharacter = char.ToUpperInvariant(right[rightIndex]);
            var characterCompare = leftCharacter.CompareTo(rightCharacter);
            if (characterCompare != 0)
                return characterCompare;

            leftIndex++;
            rightIndex++;
        }

        var remainingCompare =
            (left.Length - leftIndex).CompareTo(right.Length - rightIndex);
        if (remainingCompare != 0)
            return remainingCompare;

        return StringComparer.OrdinalIgnoreCase.Compare(left, right);
    }
}
