using System.Runtime.InteropServices;
using System.Text;

namespace NovaCraft.Services;

internal static class MusicPlaylistRules
{
    private static readonly HashSet<string> SupportedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav" };

    public static bool IsSupported(string? path)
        => !string.IsNullOrWhiteSpace(path) &&
           SupportedExtensions.Contains(Path.GetExtension(path.Trim()));

    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidDataException("Путь к музыкальному файлу пуст.");

        var fullPath = Path.GetFullPath(path.Trim());
        if (!IsSupported(fullPath))
            throw new InvalidDataException("Поддерживаются только локальные файлы MP3 и WAV.");

        return fullPath;
    }

    public static List<string> Normalize(IEnumerable<string>? paths)
    {
        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in paths ?? Enumerable.Empty<string>())
        {
            try
            {
                var fullPath = NormalizePath(candidate);
                if (File.Exists(fullPath) && seen.Add(fullPath))
                    normalized.Add(fullPath);
            }
            catch (Exception)
            {
                // Invalid or missing legacy paths are skipped; they are never opened.
            }
        }

        return normalized;
    }

    public static string ValidateExistingFile(string path)
    {
        var fullPath = NormalizePath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Музыкальный файл не найден. Удали его из плейлиста или добавь заново.", fullPath);
        return fullPath;
    }
}

internal sealed record MusicTrackEntry(string FullPath, bool IsBuiltIn = false)
{
    public override string ToString()
        => IsBuiltIn ? "NovaCraft — оригинальная тема" : Path.GetFileName(FullPath);
}

/// <summary>
/// Small Windows-native player based on Media Control Interface (MCI).
/// It plays files chosen by the user and creates no child processes.
/// </summary>
internal sealed class LocalMusicPlayer : IDisposable
{
    private static int nextAlias;
    private readonly string alias = "novacraft_music_" + Interlocked.Increment(ref nextAlias);
    private string? openPath;
    private bool disposed;

    [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MciSendString(string command, StringBuilder? returnValue, int returnLength, IntPtr callback);

    [DllImport("winmm.dll", EntryPoint = "mciGetErrorStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool MciGetErrorString(int errorCode, StringBuilder errorText, int errorTextSize);

    public bool IsOpen => !string.IsNullOrWhiteSpace(openPath);
    public string? CurrentPath => openPath;

    public void Open(string path)
    {
        ThrowIfDisposed();
        var fullPath = MusicPlaylistRules.ValidateExistingFile(path);
        CloseCore();

        var type = Path.GetExtension(fullPath).Equals(".wav", StringComparison.OrdinalIgnoreCase)
            ? "waveaudio"
            : "mpegvideo";

        Send($"open \"{fullPath}\" type {type} alias {alias}");
        openPath = fullPath;
    }

    public void Play()
    {
        EnsureOpen();
        Send($"play {alias}");
    }

    public void Pause()
    {
        EnsureOpen();
        Send($"pause {alias}");
    }

    public void Resume()
    {
        EnsureOpen();
        Send($"resume {alias}");
    }

    public void Stop()
    {
        if (IsOpen)
            Send($"stop {alias}");
    }

    public void SetVolume(int volumePercent)
    {
        EnsureOpen();
        var value = Math.Clamp(volumePercent, 0, 100) * 10;
        Send($"setaudio {alias} volume to {value}");
    }

    public string GetMode()
    {
        EnsureOpen();
        var result = new StringBuilder(64);
        var code = MciSendString($"status {alias} mode", result, result.Capacity, IntPtr.Zero);
        if (code != 0)
            throw CreateMciException(code);
        return result.ToString().Trim();
    }

    private void Send(string command)
    {
        var code = MciSendString(command, null, 0, IntPtr.Zero);
        if (code != 0)
            throw CreateMciException(code);
    }

    private static InvalidOperationException CreateMciException(int errorCode)
    {
        var buffer = new StringBuilder(256);
        var message = MciGetErrorString(errorCode, buffer, buffer.Capacity)
            ? buffer.ToString()
            : $"Windows MCI error {errorCode}.";
        return new InvalidOperationException("Не удалось управлять аудио: " + message);
    }

    private void EnsureOpen()
    {
        ThrowIfDisposed();
        if (!IsOpen)
            throw new InvalidOperationException("Сначала выбери музыкальный файл.");
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(disposed, this);

    private void CloseCore()
    {
        if (!IsOpen)
            return;

        try { MciSendString($"stop {alias}", null, 0, IntPtr.Zero); } catch { }
        try { MciSendString($"close {alias}", null, 0, IntPtr.Zero); } catch { }
        openPath = null;
    }

    public void Dispose()
    {
        if (disposed)
            return;

        CloseCore();
        disposed = true;
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// Creates a short original instrumental menu theme locally as PCM WAV.
/// No remote audio, copied songs, executable child process or external codec is used.
/// </summary>
internal static class OriginalThemeGenerator
{
    private const int SampleRate = 22050;
    private const int Tempo = 96;
    private const int Bars = 8;
    private const int BitsPerSample = 16;
    private const int Channels = 1;
    private const double SecondsPerBeat = 60.0 / Tempo;
    private const double SecondsPerBar = SecondsPerBeat * 4.0;
    private const double DurationSeconds = SecondsPerBar * Bars;

    private static readonly int[][] Chords =
    {
        new[] { 50, 57, 61, 66 }, // Dmaj7
        new[] { 47, 54, 57, 62 }, // Bm7
        new[] { 43, 50, 54, 59 }, // Gmaj7
        new[] { 45, 52, 59, 64 }  // Asus2
    };

    private static readonly int[] Roots = { 50, 47, 43, 45 };

    private static readonly int[] Melody =
    {
        66, 69, 74, 71,
        69, 66, 64, 62,
        67, 71, 74, 76,
        74, 71, 69, 66,
        66, 69, 74, 76,
        78, 76, 74, 71,
        67, 71, 74, 76,
        74, 69, 66, 62
    };

    public static string EnsureCreated()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft",
            "Music");
        Directory.CreateDirectory(folder);

        var destination = Path.Combine(folder, "NovaCraft-original-theme.wav");
        if (IsValidWave(destination))
            return destination;

        var temporary = destination + ".tmp";
        try
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
            GenerateToFile(temporary);
            File.Move(temporary, destination, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }

        return destination;
    }

    internal static void GenerateToFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("Не удалось определить папку для встроенной темы.");

        Directory.CreateDirectory(directory);

        var frameCount = checked((int)Math.Round(SampleRate * DurationSeconds));
        var dataLength = checked(frameCount * Channels * (BitsPerSample / 8));

        using var stream = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)Channels);
        writer.Write(SampleRate);
        writer.Write(SampleRate * Channels * (BitsPerSample / 8));
        writer.Write((short)(Channels * (BitsPerSample / 8)));
        writer.Write((short)BitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);

        for (var frame = 0; frame < frameCount; frame++)
        {
            var time = frame / (double)SampleRate;
            var beatPosition = time / SecondsPerBeat;
            var absoluteBeat = (int)Math.Floor(beatPosition);
            var bar = Math.Min(Bars - 1, absoluteBeat / 4);
            var beatInBar = absoluteBeat % 4;
            var positionInBar = time - bar * SecondsPerBar;

            var chordEnvelope =
                Smooth01(positionInBar / 0.22) *
                Smooth01((SecondsPerBar - positionInBar) / 0.34);

            var pad = 0.0;
            foreach (var note in Chords[bar % Chords.Length])
            {
                var phase = 2.0 * Math.PI * MidiToFrequency(note) * time;
                pad += Math.Sin(phase) * 0.46 + Math.Sin(phase * 2.002) * 0.065;
            }
            pad *= 0.043 * chordEnvelope;

            var beatAge = (beatPosition - absoluteBeat) * SecondsPerBeat;
            var bass = 0.0;
            if ((beatInBar == 0 || beatInBar == 2) && beatAge < 0.72)
            {
                var bassEnvelope = Smooth01(beatAge / 0.018) * Math.Exp(-beatAge * 3.3);
                var bassPhase = 2.0 * Math.PI * MidiToFrequency(Roots[bar % Roots.Length] - 12) * beatAge;
                bass = Math.Sin(bassPhase) * 0.12 * bassEnvelope;
            }

            var melody = 0.0;
            if (beatAge < 0.72)
            {
                var melodyEnvelope = Smooth01(beatAge / 0.012) * Math.Exp(-beatAge * 3.7);
                var frequency = MidiToFrequency(Melody[(bar * 4 + beatInBar) % Melody.Length]);
                var phase = 2.0 * Math.PI * frequency * beatAge;
                melody = (Math.Sin(phase) + 0.19 * Math.Sin(phase * 2.0) + 0.045 * Math.Sin(phase * 3.0))
                         * 0.105 * melodyEnvelope;
            }

            var fadeIn = Smooth01(time / 0.32);
            var fadeOut = Smooth01((DurationSeconds - time) / 0.42);
            var sample = Math.Clamp((pad + bass + melody) * fadeIn * fadeOut, -0.92, 0.92);
            writer.Write((short)Math.Round(sample * short.MaxValue));
        }
    }

    private static bool IsValidWave(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length < 44)
                return false;

            Span<byte> header = stackalloc byte[44];
            using var stream = File.OpenRead(path);
            if (stream.Read(header) != header.Length)
                return false;

            return Encoding.ASCII.GetString(header[..4]) == "RIFF" &&
                   Encoding.ASCII.GetString(header[8..12]) == "WAVE" &&
                   Encoding.ASCII.GetString(header[12..16]) == "fmt " &&
                   BitConverter.ToInt16(header[20..22]) == 1 &&
                   BitConverter.ToInt16(header[22..24]) == Channels &&
                   BitConverter.ToInt32(header[24..28]) == SampleRate &&
                   BitConverter.ToInt16(header[34..36]) == BitsPerSample &&
                   Encoding.ASCII.GetString(header[36..40]) == "data" &&
                   BitConverter.ToInt32(header[40..44]) == stream.Length - 44;
        }
        catch
        {
            return false;
        }
    }

    private static double MidiToFrequency(int note)
        => 440.0 * Math.Pow(2.0, (note - 69) / 12.0);

    private static double Smooth01(double value)
    {
        var x = Math.Clamp(value, 0.0, 1.0);
        return x * x * (3.0 - 2.0 * x);
    }
}