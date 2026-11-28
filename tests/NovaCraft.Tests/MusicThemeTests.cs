using System.Text;
using NovaCraft.Services;

namespace NovaCraft.Tests;

public sealed class MusicThemeTests
{
    [Fact]
    public void GeneratedThemeIsAValidPcmWaveWithAudibleSamples()
    {
        var folder = Path.Combine(Path.GetTempPath(), "NovaCraft-MusicTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "theme.wav");

        try
        {
            OriginalThemeGenerator.GenerateToFile(path);

            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(reader.ReadBytes(4)));
            var riffLength = reader.ReadInt32();
            Assert.Equal("WAVE", Encoding.ASCII.GetString(reader.ReadBytes(4)));
            Assert.Equal("fmt ", Encoding.ASCII.GetString(reader.ReadBytes(4)));
            Assert.Equal(16, reader.ReadInt32());
            Assert.Equal((short)1, reader.ReadInt16());
            Assert.Equal((short)1, reader.ReadInt16());
            var sampleRate = reader.ReadInt32();
            var byteRate = reader.ReadInt32();
            Assert.Equal((short)2, reader.ReadInt16());
            Assert.Equal((short)16, reader.ReadInt16());
            Assert.Equal("data", Encoding.ASCII.GetString(reader.ReadBytes(4)));
            var dataLength = reader.ReadInt32();

            Assert.Equal(22050, sampleRate);
            Assert.Equal(sampleRate * 2, byteRate);
            Assert.Equal(stream.Length - 8, (long)riffLength);
            Assert.Equal(stream.Length - 44, (long)dataLength);
            Assert.InRange(dataLength / (double)byteRate, 19.9, 20.1);

            var samples = reader.ReadBytes(dataLength);
            var peak = 0;
            for (var i = 0; i + 1 < samples.Length; i += 2)
                peak = Math.Max(peak, Math.Abs(BitConverter.ToInt16(samples, i)));

            Assert.InRange(peak, 2000, 30000);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PlaylistNormalizationKeepsOnlyExistingUniqueMp3AndWavFiles()
    {
        var folder = Path.Combine(Path.GetTempPath(), "NovaCraft-PlaylistTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var mp3 = Path.Combine(folder, "one.mp3");
        var wav = Path.Combine(folder, "two.wav");
        var unsupported = Path.Combine(folder, "three.ogg");
        File.WriteAllBytes(mp3, new byte[] { 1 });
        File.WriteAllBytes(wav, new byte[] { 2 });
        File.WriteAllBytes(unsupported, new byte[] { 3 });

        try
        {
            var normalized = MusicPlaylistRules.Normalize(new[] { mp3, mp3, wav, unsupported, Path.Combine(folder, "missing.mp3") });
            Assert.Equal(2, normalized.Count);
            Assert.Equal(Path.GetFullPath(mp3), normalized[0]);
            Assert.Equal(Path.GetFullPath(wav), normalized[1]);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }
}