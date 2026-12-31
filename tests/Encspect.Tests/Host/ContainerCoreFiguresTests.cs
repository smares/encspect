using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Host;

// A container may state what the core's frames state where the output holds more (mp3PRO's doubled rate, MP3 Surround's six channels), or what the output
// holds; any other figure is a warning.
public class ContainerCoreFiguresTests
{
    private const string Surround = "mpeg-audio/layer3/external-fhg-surround-cbr.mp3";
    private const string Pro = "mpeg-audio/mp3pro/external-impload-mp3pro-44k-cbr64.mp3";
    private const string PlusV = "mpeg-audio/mp3v/external-plusv-44k-stereo-cbr64.mp3";
    private const string Surround51 = "mpeg-audio/layer2/external-philips-5-1.mp2";
    private const string Surround21 = "mpeg-audio/layer2/external-philips-2-1.mp2";

    [Theory]
    [InlineData(Surround, 2, 44100, false)]
    [InlineData(Surround, 6, 44100, false)]
    [InlineData(Surround, 1, 44100, true)]
    [InlineData(Surround, 2, 48000, true)]
    [InlineData(Pro, 2, 22050, false)]
    [InlineData(Pro, 2, 44100, false)]
    [InlineData(Pro, 2, 32000, true)]
    [InlineData(Pro, 6, 22050, true)]
    [InlineData(PlusV, 2, 22050, false)]
    [InlineData(PlusV, 2, 32000, true)]
    [InlineData(Surround51, 2, 48000, false)]
    [InlineData(Surround51, 6, 48000, false)]
    [InlineData(Surround51, 4, 48000, true)]
    [InlineData(Surround21, 2, 48000, false)]
    public void The_stated_figures_of_the_core_or_the_output_are_right(string fixture, int channels, int rate, bool isWarned)
    {
        List<byte[]> frames = Frames(fixture);
        Assert.Equal(isWarned, Findings(Wave(frames, channels, rate)).Contains("wav.format-differs-from-stream"));
        IReadOnlyList<string> matroska = Findings(Matroska(frames, channels, rate));
        Assert.Equal(isWarned, matroska.Contains("matroska.channels-differ") || matroska.Contains("matroska.sample-rate-differs"));
        IReadOnlyList<string> asf = Findings(Asf(frames, channels, rate));
        Assert.Equal(isWarned, asf.Contains("asf.channels-differ") || asf.Contains("asf.sample-rate-differs"));
    }

    // The core's rate as the sampling frequency is right with no output rate, the core's or the output's beside it, and with no other.
    [Theory]
    [InlineData(22050, false)]
    [InlineData(44100, false)]
    [InlineData(32000, true)]
    public void A_wrong_output_rate_beside_the_core_rate_is_a_warning(int output, bool isWarned) =>
        Assert.Equal(isWarned, Findings(Matroska(Frames(Pro), 2, 22050, output)).Contains("matroska.sample-rate-differs"));

    // HE-AAC with implicit signaling stated by its core rate alone, as ffmpeg's copy to Matroska states it.
    [Theory]
    [InlineData(22050, false)]
    [InlineData(44100, false)]
    [InlineData(32000, true)]
    public void The_core_rate_of_implicitly_signaled_HE_AAC_is_right(int rate, bool isWarned)
    {
        (byte[] config, List<byte[]> units) = AacUnits("aac/fdkaac-he-implicit.m4a");
        Assert.Equal(isWarned, Findings(Matroska(units, 2, rate, codec: "A_AAC", codecPrivate: config)).Contains("matroska.sample-rate-differs"));
    }

    // ffmpeg's copy of an MP3 Surround or multichannel stream to QuickTime states a stereo layout.
    [Theory]
    [InlineData(Surround, 101, false)]
    [InlineData(Surround51, 101, false)]
    [InlineData(Surround, 100, true)]
    public void A_stereo_chan_box_of_the_core_is_no_warning(string fixture, int layoutTag, bool isWarned)
    {
        List<byte[]> frames = Frames(fixture);
        byte[] chan = Mp4Builder.FullBox("chan", Mp4Builder.U32((layoutTag * 65536L) + (layoutTag == 100 ? 1 : 2)), Mp4Builder.U32(0), Mp4Builder.U32(0));
        byte[] entry = Mp4Builder.Box(".mp3", new byte[6], [0, 1], new byte[8], [0, 2, 0, 16, 0, 0, 0, 0, 0xAC, 0x44, 0, 0], chan);
        byte[] mdat = [.. frames.SelectMany(f => f)];
        byte[] file = Mp4Builder.FileWithMoov(offset => Mp4Builder.Trak(1, entry, Mp4Builder.Stts(frames.Count, 1152), Mp4Builder.Stsc(frames.Count),
            Mp4Builder.Sizes(frames.Select(f => f.Length)), Mp4Builder.ChunkOffsets([offset])), mdat);
        Assert.Equal(isWarned, Findings(file).Contains("mp4.channel-layout-differs"));
    }

    private static (byte[] Config, List<byte[]> Units) AacUnits(string fixture)
    {
        var collected = new List<byte[]>();
        byte[] config = [];
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        Report report = Analyzer.CreateDefault().Analyze("core.m4a", new MemoryStream(file));
        foreach (Node node in Descendants(report.Root))
        {
            if (node.Name == "Raw Data Block" || node.Name == "Access Unit")
            {
                collected.Add(file.AsSpan((int)node.Offset, (int)node.Length).ToArray());
            }
            else if (node.Name == "AudioSpecificConfig")
            {
                config = file.AsSpan((int)node.Offset, (int)node.Length).ToArray();
            }
        }

        return (config, [.. collected.Take(40)]);
    }

    private static IEnumerable<Node> Descendants(Node node) => node.Children.SelectMany(c => Descendants(c).Prepend(c));

    private static byte[] Asf(List<byte[]> frames, int channels, int rate)
    {
        byte[] data = [.. frames.SelectMany(f => f)];
        byte[] extra = new byte[12];
        BinaryPrimitives.WriteUInt16LittleEndian(extra, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(6), (ushort)frames[0].Length);
        BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(8), 1);
        return AsfBuilder.Build(AsfBuilder.StreamProperties(1, 0x55, channels, rate, 24000, 1, 0, extra), data, 1, 1000);
    }

    private static List<byte[]> Frames(string fixture)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        Report report = Analyzer.CreateDefault().Analyze("core.mp3", new MemoryStream(file));
        return [.. report.Root.Children.First(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").Take(40)
            .Select(n => file.AsSpan((int)n.Offset, (int)n.Length).ToArray())];
    }

    private static IReadOnlyList<string> Findings(byte[] file)
    {
        Report report = Analyzer.CreateDefault().Analyze("core.bin", new MemoryStream(file));
        Assert.Single(report.Streams);
        return [.. report.Findings.Select(f => f.Code)];
    }

    // A WAVE file of the frames with format tag 0x55 and the 12 bytes of the MPEGLAYER3WAVEFORMAT.
    private static byte[] Wave(List<byte[]> frames, int channels, int rate)
    {
        byte[] data = [.. frames.SelectMany(f => f)];
        byte[] format = new byte[30];
        BinaryPrimitives.WriteUInt16LittleEndian(format, 0x55);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(4), (uint)rate);
        BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(8), 24000);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(16), 12);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(18), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(24), (ushort)frames[0].Length);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(26), 1);
        byte[] body = [.. "WAVE"u8, .. Chunk("fmt ", format), .. Chunk("data", data)];
        return [.. Chunk("RIFF", body)];
    }

    private static byte[] Chunk(string id, byte[] payload)
    {
        byte[] head = [.. System.Text.Encoding.ASCII.GetBytes(id), 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), payload.Length);
        return [.. head, .. payload, .. new byte[payload.Length & 1]];
    }

    private static byte[] Matroska(List<byte[]> frames, int channels, int rate, int? output = null, string codec = "A_MPEG/L3", byte[]? codecPrivate = null)
    {
        byte[] audio = MatroskaBuilder.Element(0xE1, Frequency(0xB5, rate), output is { } outputRate ? Frequency(0x78B5, outputRate) : [], MatroskaBuilder.Unsigned(0x9F, (ulong)channels));
        byte[] track = MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2),
            MatroskaBuilder.Text(0x86, codec), codecPrivate is null ? [] : MatroskaBuilder.Element(0x63A2, codecPrivate), audio);
        return MatroskaBuilder.File(MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, track),
            MatroskaBuilder.Cluster(0, [.. frames.Select((f, i) => MatroskaBuilder.SimpleBlock(1, i * 26, f))]));
    }

    private static byte[] Frequency(uint id, int rate)
    {
        byte[] value = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(value, rate);
        return MatroskaBuilder.Element(id, value);
    }
}
