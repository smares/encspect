using System.Buffers.Binary;
using System.Text;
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

    // The four conditions of the one byte: each of these breaks one of them and nothing else.
    [Fact]
    public void ATagCrcThatFailsKeepsBothWarnings()
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(Cbr));
        data[Tag(data) + 10] ^= 1;

        AssertBothWarnings(Analyze(data));
    }

    [Fact]
    public void AXingHeaderKeepsBothWarnings()
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(Cbr));
        "Xing"u8.CopyTo(data.AsSpan(data.AsSpan().IndexOf("Info"u8)));
        SetTagCrc(data);

        AssertBothWarnings(Analyze(data));
    }

    [Fact]
    public void AByteCountThatDiffersFromTheMusicLengthKeepsTheCrcWarning()
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(Cbr));
        Span<byte> count = data.AsSpan(data.AsSpan().IndexOf("Info"u8) + 12, 4);
        BinaryPrimitives.WriteUInt32BigEndian(count, BinaryPrimitives.ReadUInt32BigEndian(count) + 1);
        SetTagCrc(data);

        Report report = Analyze(data);

        Assert.Contains(report.Findings, f => f.Code == MusicCrc);
        Assert.DoesNotContain(report.Findings, f => f.Code == Short);
    }

    // Frames joined behind the file without a header of their own: the CRC is right all the same, but the counts no longer are.
    [Fact]
    public void FramesJoinedBehindKeepTheByteCountWarningOnly()
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(Cbr));
        int header = (int)Region(Analyze(data)).Children.First(c => c.Name == "Frame").Length;

        Report report = Analyze([.. data, .. data[header..]]);

        Assert.Contains(report.Findings, f => f.Code == ByteCount);
        Assert.DoesNotContain(report.Findings, f => f.Code is MusicCrc or Short);
    }

    [Fact]
    public void AStoredCrcThatEndsInsideAFrameKeepsTheWarning()
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(Cbr));
        int header = (int)Region(Analyze(data)).Children.First(c => c.Name == "Frame").Length;
        int tag = Tag(data);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(tag + 28)) - 100;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(tag + 28), length);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(data.AsSpan().IndexOf("Info"u8) + 12), length);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(tag + 32), (ushort)Crc16(data.AsSpan(header, (int)length + 1 - header)));
        SetTagCrc(data);

        Report report = Analyze(data);

        Assert.Contains(report.Findings, f => f.Code == MusicCrc);
        Assert.DoesNotContain(report.Findings, f => f.Code == Short);
    }

    [Fact]
    public void AnId3v1TagBehindEachFileChangesNothing()
    {
        byte[] tag = new byte[128];
        "TAG"u8.CopyTo(tag);
        byte[] file = [.. File.ReadAllBytes(Fixtures.Mpeg(Cbr)), .. tag];

        Report report = Analyze([.. file, .. file]);

        Assert.Equal(2, Assert.Single(report.Findings, f => f.Code == Short).Count);
        Assert.DoesNotContain(report.Findings, f => f.Code is ByteCount or MusicCrc);
    }

    [Theory]
    [InlineData(Cbr, true)]
    [InlineData("layer3/external-velvet-vbr2.mp3", true)]
    [InlineData("layer3/external-velvet-mpeg2-cbr64.mp3", false)]
    public void TheNoteBehindTheTagIsShownWhereTheFrameHasRoom(string name, bool hasRoom)
    {
        Node[] nodes = HeaderFrame(Analyze(File.ReadAllBytes(Fixtures.Mpeg(name))));

        Assert.Equal(hasRoom, nodes.Any(n => n.Name == "Encoder Note"));
        if (hasRoom)
        {
            Node tag = nodes.Single(n => n.Name == "LAME Tag");
            Node note = nodes.Single(n => n.Name == "Encoder Note");
            Assert.Equal(tag.Offset + tag.Length, note.Offset);
            Assert.Equal(20, note.Length);
            Assert.Equal("Velvet MP3: LAME tag", note.Value!.ToString());
        }
    }

    [Theory]
    [InlineData("Velvet MP3: LAME tag", "Velvet MP4: LAME tag")]
    [InlineData("LAME/VMP3", "LAME3.100")]
    public void TheNoteIsOnlyTheExactTextUnderVelvetsName(string old, string changed)
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(Cbr));
        Encoding.ASCII.GetBytes(changed).CopyTo(data.AsSpan(data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(old))));
        SetTagCrc(data);

        Node[] nodes = HeaderFrame(Analyze(data));

        Assert.DoesNotContain(nodes, n => n.Name == "Encoder Note");
        Assert.Contains(nodes, n => n.Name == "Unused");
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
        int tag = Tag(data);
        "LAME3.100"u8.CopyTo(data.AsSpan(tag));
        SetTagCrc(data);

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
    [InlineData("layer3/external-velvet-mono-mpeg2-cbr16.mp3")]
    public void WithoutItsHeaderFrameALowerSamplingFrequencyFileIsNamedNothing(string name)
    {
        byte[] data = File.ReadAllBytes(Fixtures.Mpeg(name));
        long header = Region(Analyze(data)).Children.First(c => c.Name == "Frame").Length;

        Assert.Null(Encoder(Analyze(data[(int)header..])));
    }

    // The LAME tag's first byte: the encoder string, whatever name is written there.
    private static int Tag(byte[] data) => data.AsSpan().IndexOf("LAME"u8);

    // The tag CRC, over the header frame up to it (36 bytes behind the tag's start, the CRC being its last two).
    private static void SetTagCrc(byte[] data)
    {
        int at = Tag(data) + 34;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)Crc16(data.AsSpan(0, at)));
    }

    private static Node[] HeaderFrame(Report report) => [.. Region(report).Children.First(c => c.Name == "Frame").Children];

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
