using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace NovaCraft.Services;

public sealed record PhysicalMemoryStatus(
    bool Available,
    ulong TotalBytes,
    ulong AvailableBytes,
    string? Error = null)
{
    public int TotalMb => (int)Math.Min(int.MaxValue, TotalBytes / 1024 / 1024);
    public int AvailableMb => (int)Math.Min(int.MaxValue, AvailableBytes / 1024 / 1024);
}

public sealed record HardwareSnapshot(
    PhysicalMemoryStatus Memory,
    IReadOnlyList<string> DisplayAdapters,
    string? OpenGlVersionText,
    Version? OpenGlVersion,
    string? OpenGlVendor,
    string? OpenGlRenderer,
    string? GraphicsError)
{
    public int SuggestedHeapMb =>
        HardwareDiagnosticsService.CalculateSuggestedHeapMb(
            Memory.TotalBytes, Memory.AvailableBytes);
}

public static class HardwareDiagnosticsService
{
    private const uint GlVersion = 0x1F02;
    private const uint GlVendor = 0x1F00;
    private const uint GlRenderer = 0x1F01;
    private const uint PfdDrawToWindow = 0x00000004;
    private const uint PfdSupportOpenGl = 0x00000020;
    private const uint PfdDoubleBuffer = 0x00000001;
    private const byte PfdTypeRgba = 0;
    private const byte PfdMainPlane = 0;
    private const uint DisplayDeviceAttachedToDesktop = 0x00000001;

    public static PhysicalMemoryStatus GetPhysicalMemoryStatus()
    {
        try
        {
            var status = new MemoryStatusEx
            {
                Length = (uint)Marshal.SizeOf<MemoryStatusEx>()
            };
            if (!GlobalMemoryStatusEx(ref status))
                return new PhysicalMemoryStatus(
                    false, 0, 0,
                    "GlobalMemoryStatusEx failed with Win32 error " + Marshal.GetLastWin32Error());

            return new PhysicalMemoryStatus(
                true, status.TotalPhysicalBytes, status.AvailablePhysicalBytes);
        }
        catch (Exception ex)
        {
            return new PhysicalMemoryStatus(false, 0, 0, ex.Message);
        }
    }

    public static HardwareSnapshot Detect()
    {
        var memory = GetPhysicalMemoryStatus();
        var adapters = GetDisplayAdapters();
        var gl = TryProbeOpenGl();
        return new HardwareSnapshot(
            memory, adapters, gl.VersionText, gl.Version,
            gl.Vendor, gl.Renderer, gl.Error);
    }

    public static int CalculateSuggestedHeapMb(ulong totalBytes, ulong availableBytes)
    {
        const long reserveForWindowsAndLauncherMb = 512;
        const long minimumHeapMb = 768;
        const long maximumHeapMb = 4096;

        var totalMb = (long)(totalBytes / 1024 / 1024);
        var availableMb = (long)(availableBytes / 1024 / 1024);
        if (totalMb <= 0 || availableMb <= reserveForWindowsAndLauncherMb)
            return 0;

        var byTotalMemory = totalMb / 2;
        var byCurrentlyAvailable = availableMb - reserveForWindowsAndLauncherMb;
        var candidate = Math.Min(maximumHeapMb, Math.Min(byTotalMemory, byCurrentlyAvailable));
        candidate = candidate / 256 * 256;
        return candidate >= minimumHeapMb ? (int)candidate : 0;
    }

    public static Version? ParseOpenGlVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Contains("OpenGL ES", StringComparison.OrdinalIgnoreCase)) return null;

        var match = Regex.Match(value, @"(?<!\d)(\d+)\.(\d+)");
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out var major) ||
            !int.TryParse(match.Groups[2].Value, out var minor))
            return null;

        return new Version(major, minor);
    }

    public static string? GetModernRendererCompatibilityIssue(HardwareSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var adapters = snapshot.DisplayAdapters
            .Concat(new[] { snapshot.OpenGlRenderer ?? string.Empty })
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToArray();

        if (adapters.Any(IsLegacyAmdHd6000))
            return "Обнаружена AMD Radeon HD 6000 Series. Sodium официально указывает Radeon HD 7000 Series (GCN 1) или новее и драйвер OpenGL 4.5+. Для HD 6000 совместимость не подтверждена.";

        if (snapshot.OpenGlVersion is null)
            return "NovaCraft не смог определить версию OpenGL. Установка Sodium/Embeddium заблокирована, пока совместимость графики не подтверждена.";

        if (snapshot.OpenGlVersion < new Version(4, 5))
            return "Обнаружен OpenGL " + snapshot.OpenGlVersion +
                   ". Для выбранного рендер-мода требуется OpenGL 4.5 или новее; установка заблокирована.";

        return null;
    }

    public static IReadOnlyList<string> FindModernRendererMods(string modsDirectory)
    {
        if (string.IsNullOrWhiteSpace(modsDirectory) || !Directory.Exists(modsDirectory))
            return Array.Empty<string>();

        return Directory.EnumerateFiles(modsDirectory, "*.jar", SearchOption.TopDirectoryOnly)
            .Where(path =>
            {
                var name = Path.GetFileName(path);
                return name.StartsWith("sodium", StringComparison.OrdinalIgnoreCase) ||
                       name.StartsWith("embeddium", StringComparison.OrdinalIgnoreCase);
            })
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Cast<string>()
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsLegacyAmdHd6000(string value) =>
        Regex.IsMatch(value, @"Radeon\s+HD\s+6\d{2,3}", RegexOptions.IgnoreCase);

    private static IReadOnlyList<string> GetDisplayAdapters()
    {
        var result = new List<string>();
        try
        {
            for (uint index = 0; index < 32; index++)
            {
                var device = new DisplayDevice
                {
                    Size = Marshal.SizeOf<DisplayDevice>()
                };
                if (!EnumDisplayDevices(null, index, ref device, 0))
                    break;

                if ((device.StateFlags & DisplayDeviceAttachedToDesktop) == 0)
                    continue;

                var name = device.DeviceString?.Trim();
                if (!string.IsNullOrWhiteSpace(name) &&
                    !result.Contains(name, StringComparer.OrdinalIgnoreCase))
                    result.Add(name);
            }
        }
        catch
        {
            // GPU name detection is optional; the OpenGL probe remains independent.
        }

        return result;
    }

    private static OpenGlProbeResult TryProbeOpenGl()
    {
        IntPtr deviceContext = IntPtr.Zero;
        IntPtr renderingContext = IntPtr.Zero;
        IntPtr windowHandle = IntPtr.Zero;
        try
        {
            using var control = new Control();
            windowHandle = control.Handle;
            deviceContext = GetDC(windowHandle);
            if (deviceContext == IntPtr.Zero)
                return OpenGlProbeResult.Failed("Не удалось получить Windows device context.");

            var descriptor = new PixelFormatDescriptor
            {
                Size = (ushort)Marshal.SizeOf<PixelFormatDescriptor>(),
                Version = 1,
                Flags = PfdDrawToWindow | PfdSupportOpenGl | PfdDoubleBuffer,
                PixelType = PfdTypeRgba,
                ColorBits = 32,
                DepthBits = 24,
                LayerType = PfdMainPlane
            };

            var pixelFormat = ChoosePixelFormat(deviceContext, ref descriptor);
            if (pixelFormat == 0 || !SetPixelFormat(deviceContext, pixelFormat, ref descriptor))
                return OpenGlProbeResult.Failed("Windows не предоставил OpenGL pixel format.");

            renderingContext = WglCreateContext(deviceContext);
            if (renderingContext == IntPtr.Zero || !WglMakeCurrent(deviceContext, renderingContext))
                return OpenGlProbeResult.Failed("Не удалось создать временный OpenGL context.");

            var versionText = ReadGlString(GlVersion);
            var parsedVersion = ParseOpenGlVersion(versionText);
            if (parsedVersion is null)
                return OpenGlProbeResult.Failed("OpenGL вернул неизвестную версию: " + (versionText ?? "пустой ответ"));

            return new OpenGlProbeResult(
                versionText, parsedVersion,
                ReadGlString(GlVendor), ReadGlString(GlRenderer), null);
        }
        catch (Exception ex)
        {
            return OpenGlProbeResult.Failed(ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            if (renderingContext != IntPtr.Zero)
            {
                WglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
                WglDeleteContext(renderingContext);
            }

            if (deviceContext != IntPtr.Zero && windowHandle != IntPtr.Zero)
                ReleaseDC(windowHandle, deviceContext);
        }
    }

    private static string? ReadGlString(uint name)
    {
        var pointer = GlGetString(name);
        return pointer == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(pointer);
    }

    private sealed record OpenGlProbeResult(
        string? VersionText,
        Version? Version,
        string? Vendor,
        string? Renderer,
        string? Error)
    {
        public static OpenGlProbeResult Failed(string error) =>
            new(null, null, null, null, error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysicalBytes;
        public ulong AvailablePhysicalBytes;
        public ulong TotalPageFileBytes;
        public ulong AvailablePageFileBytes;
        public ulong TotalVirtualBytes;
        public ulong AvailableVirtualBytes;
        public ulong AvailableExtendedVirtualBytes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelFormatDescriptor
    {
        public ushort Size;
        public ushort Version;
        public uint Flags;
        public byte PixelType;
        public byte ColorBits;
        public byte RedBits;
        public byte RedShift;
        public byte GreenBits;
        public byte GreenShift;
        public byte BlueBits;
        public byte BlueShift;
        public byte AlphaBits;
        public byte AlphaShift;
        public byte AccumBits;
        public byte AccumRedBits;
        public byte AccumGreenBits;
        public byte AccumBlueBits;
        public byte AccumAlphaBits;
        public byte DepthBits;
        public byte StencilBits;
        public byte AuxBuffers;
        public byte LayerType;
        public byte Reserved;
        public uint LayerMask;
        public uint VisibleMask;
        public uint DamageMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(
        string? device,
        uint deviceNumber,
        ref DisplayDevice displayDevice,
        uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern int ChoosePixelFormat(IntPtr deviceContext, ref PixelFormatDescriptor descriptor);

    [DllImport("gdi32.dll")]
    private static extern bool SetPixelFormat(IntPtr deviceContext, int format, ref PixelFormatDescriptor descriptor);

    [DllImport("opengl32.dll")]
    private static extern IntPtr WglCreateContext(IntPtr deviceContext);

    [DllImport("opengl32.dll")]
    private static extern bool WglMakeCurrent(IntPtr deviceContext, IntPtr renderingContext);

    [DllImport("opengl32.dll")]
    private static extern bool WglDeleteContext(IntPtr renderingContext);

    [DllImport("opengl32.dll")]
    private static extern IntPtr GlGetString(uint name);
}
