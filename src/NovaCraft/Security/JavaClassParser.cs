using System.Text;

namespace NovaCraft.Security;

/// <summary>Strings and class references found in a Java class file constant pool.</summary>
internal sealed class JavaClassInfo
{
    public JavaClassInfo(IReadOnlyList<string> utf8Strings, IReadOnlySet<string> classNames)
    {
        Utf8Strings = utf8Strings;
        ClassNames = classNames;
    }

    public IReadOnlyList<string> Utf8Strings { get; }
    public IReadOnlySet<string> ClassNames { get; }
}

/// <summary>
/// Minimal, bounds-checked reader of the constant pool of a Java class file (JVMS chapter 4).
/// It never executes or loads the class; it only reads the constant pool.
/// </summary>
internal static class JavaClassParser
{
    private const uint Magic = 0xCAFEBABE;
    private const int MaxStringBytes = 4096;

    public static bool TryParse(ReadOnlySpan<byte> data, out JavaClassInfo? info)
    {
        info = null;
        if (data.Length < 10) return false;
        var magic = ((uint)data[0] << 24) | ((uint)data[1] << 16) | ((uint)data[2] << 8) | data[3];
        if (magic != Magic) return false;

        var count = (data[8] << 8) | data[9];
        if (count < 1) return false;

        var pos = 10;
        var utf8 = new string?[count];
        var classIndexes = new List<int>();

        for (var i = 1; i < count; i++)
        {
            if (pos >= data.Length) return false;
            var tag = data[pos++];
            switch (tag)
            {
                case 1: // CONSTANT_Utf8
                {
                    if (pos + 2 > data.Length) return false;
                    var length = (data[pos] << 8) | data[pos + 1];
                    pos += 2;
                    if (pos + length > data.Length) return false;
                    if (length <= MaxStringBytes)
                        utf8[i] = Encoding.UTF8.GetString(data.Slice(pos, length));
                    pos += length;
                    break;
                }
                case 3: // Integer
                case 4: // Float
                    if (!Skip(ref pos, 4, data.Length)) return false;
                    break;
                case 5: // Long
                case 6: // Double (both occupy two constant pool slots)
                    if (!Skip(ref pos, 8, data.Length)) return false;
                    i++;
                    break;
                case 7: // Class
                {
                    if (pos + 2 > data.Length) return false;
                    classIndexes.Add((data[pos] << 8) | data[pos + 1]);
                    pos += 2;
                    break;
                }
                case 8:  // String
                case 16: // MethodType
                case 19: // Module
                case 20: // Package
                    if (!Skip(ref pos, 2, data.Length)) return false;
                    break;
                case 9:  // Fieldref
                case 10: // Methodref
                case 11: // InterfaceMethodref
                case 12: // NameAndType
                case 17: // Dynamic
                case 18: // InvokeDynamic
                    if (!Skip(ref pos, 4, data.Length)) return false;
                    break;
                case 15: // MethodHandle
                    if (!Skip(ref pos, 3, data.Length)) return false;
                    break;
                default:
                    return false;
            }
        }

        var strings = new List<string>(count);
        foreach (var value in utf8)
            if (value is not null) strings.Add(value);

        var classNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var index in classIndexes)
        {
            if (index > 0 && index < utf8.Length && utf8[index] is { } name)
                classNames.Add(name);
        }

        info = new JavaClassInfo(strings, classNames);
        return true;
    }

    private static bool Skip(ref int pos, int count, int length)
    {
        if (pos + count > length) return false;
        pos += count;
        return true;
    }
}
