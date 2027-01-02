using Encspect.Core;
using Encspect.Host;
using Xunit;

namespace Encspect.Tests.Formats.MpegAudio;

// Velvet MP3 writes a constant bitrate file's Info byte count and music length one byte short on purpose, with a music CRC over every byte
// (src/info.rs of github.com/marcoarment/velvet-mp3); these change the committed file so that no longer holds.
public class VelvetTests
{
    private const string Cbr = "layer3/external-velvet-cbr128.mp3";
    private const string ByteCount = "mpeg-audio.vbr-byte-count-mismatch";
    private const string MusicCrc = "mpeg-audio.music-crc-mismatch";
    private const string Short = "mpeg-audio.velvet-byte-count";

    [Fact]
    public void AStatedByteLessIsNoWarning()
    {
        Report report = Analyze(File.ReadAllBytes(Fixtures.Mpeg(Cbr)));

        Assert.Contains(report.Findings, f => f.Code == Short && f.Severity == Severity.Info);
        Assert.DoesNotContain(report.Findings, f => f.Code is ByteCount or MusicCrc);
        Assert.Equal("Velvet MP3", Encoder(report));
    }

    [Fact]
    public void AChangedAudioByteKeepsBothWarnings()
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(Cbr));
        data[^20] ^= 1;

        AssertBothWarnings(Analyze(data));
    }

    // The stream's bytes are then the ones stated, so there is no count to warn about, but the CRC covers a byte that is gone.
    [Fact]
    public void AByteCutOffTheEndKeepsTheWarning()
    {
        Report report = Analyze(File.ReadAllBytes(Fixtures.Mpeg(Cbr))[..^1]);

        Assert.Contains(report.Findings, f => f.Code == MusicCrc);
        Assert.DoesNotContain(report.Findings, f => f.Code == Short);
    }

    [Fact]
    public void TheSameByteCountUnderLameKeepsBothWarnings()
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(Cbr));
        int tag = data.AsSpan().IndexOf("LAME/VMP3"u8);
        "LAME3.100"u8.CopyTo(data.AsSpan(tag));
        int crc = Crc16(data.AsSpan(0, tag + 34));
        data[tag + 34] = (byte)(crc >> 8);
        data[tag + 35] = (byte)crc;

        Report report = Analyze(data);

        AssertBothWarnings(report);
        Assert.Equal("LAME 3.100", Encoder(report));
    }

    [Fact]
    public void JoinedFilesEachStateTheirOwnByteLess()
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(Cbr));

        Report report = Analyze([.. data, .. data]);

        Assert.Equal(2, Assert.Single(report.Findings, f => f.Code == Short).Count);
        Assert.DoesNotContain(report.Findings, f => f.Code is ByteCount or MusicCrc);
        Assert.Equal("Velvet MP3", Encoder(report));
    }

    // Without the Info or Xing frame nothing names Velvet MP3, and the habits of its MPEG-1 frames match Fraunhofer's rule (a listed lookalike,
    // TraitLookalikeTests and docs/formats/mpeg-audio.md).
    [Theory]
    [InlineData(Cbr)]
    [InlineData("layer3/external-velvet-vbr2.mp3")]
    public void WithoutItsHeaderFrameItLooksLikeFraunhofers(string name)
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(name));
        Report whole = Analyze(data);
        long header = Region(whole).Children.First(c => c.Name == "Frame").Length;

        Node encoder = Region(Analyze(data[(int)header..])).Children.Single(c => c.Name == "Encoder");
        Assert.Equal("Fraunhofer", encoder.Value!.ToString());
        Assert.Equal("Low", encoder.Children.Single(c => c.Name == "Confidence").Value!.ToString());
    }

    [Theory]
    [InlineData("layer3/external-velvet-mpeg2-cbr64.mp3")]
    [InlineData("layer3/external-velvet-mpeg25-vbr5.mp3")]
    public void WithoutItsHeaderFrameALowerSamplingFrequencyFileIsNamedNothing(string name)
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(name));
        long header = Region(Analyze(data)).Children.First(c => c.Name == "Frame").Length;

        Assert.Null(Encoder(Analyze(data[(int)header..])));
    }

    private static void AssertBothWarnings(Report report)
    {
        Assert.Contains(report.Findings, f => f.Code == ByteCount);
        Assert.Contains(report.Findings, f => f.Code == MusicCrc);
        Assert.DoesNotContain(report.Findings, f => f.Code == Short);
    }

    private static Report Analyze(byte[] data)
    {
        using var stream = new MemoryStream(data);
        return Analyzer.CreateDefault().Analyze("file", stream, null);
    }

    private static Node Region(Report report) => report.Root.Children.Single(c => c.Name == "MPEG Audio");

    private static string? Encoder(Report report) => Region(report).Children.SingleOrDefault(c => c.Name == "Encoder")?.Value?.ToString();

    private static int Crc16(ReadOnlySpan<byte> data)
    {
        int crc = 0;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
            }
        }

        return crc;
    }
}
