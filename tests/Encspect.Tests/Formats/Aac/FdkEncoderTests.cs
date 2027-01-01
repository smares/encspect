using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// The two FDK encoder rules of FdkEncoder: ADTS streams built here for the AAC rule (each condition broken alone, and damaged frames), and hand-made UsacConfig layouts
// for the Extended HE-AAC rule. The encoder-written files are in the fixtures (fdkaac-*, ezcd-*, xhe-fdk-*).
public class FdkEncoderTests
{
    private const string Aac = "Fraunhofer FDK AAC encoder (fdk-aac)";

    private const string Xhe = "Fraunhofer FDK xHE-AAC encoder (libfdk-xhe-aac)";

    private const int Long = 0;

    private const int Start = 1;

    private const int Short = 2;

    private const int Stop = 3;

    // The encoder's window shapes: Kaiser-Bessel derived (1) in only long and long stop, sine (0) in long start and eight short.
    private static readonly Block[] Sequences = [new(Long, 1), new(Start, 0), new(Short, 0), new(Stop, 1)];

    private static readonly Block Silent = new(Long, 1, Gain: 160);

    [Fact]
    public void ASilentElementWithTheWindowShapesIsNamed()
    {
        StreamInfo stream = Analyze([.. Sequences, Silent]);
        Assert.Equal((Aac, Confidence.Medium), (stream.Encoder, stream.EncoderConfidence));
        Assert.Equal(Aac, Analyze([.. Sequences.Select(b => b with { Partner = 100 }), Silent with { Partner = 160 }]).Encoder);
    }

    // Coding Technologies' aacPlus writes the silent partner of a sounding channel with the same gain.
    [Theory]
    [InlineData(160, 100)]
    [InlineData(100, 160)]
    public void APairWithOneSilentChannelNamesNothing(int first, int second) =>
        Assert.Null(Analyze([.. Sequences.Select(b => b with { Partner = 100 }), Silent with { Gain = first, Partner = second }]).Encoder);

    [Theory]
    [InlineData(Long, 0)]
    [InlineData(Start, 1)]
    [InlineData(Short, 1)]
    [InlineData(Stop, 0)]
    public void OneWindowOfTheOtherShapeIsEnough(int sequence, int shape) =>
        Assert.Null(Analyze([.. Sequences, Silent, new Block(sequence, shape)]).Encoder);

    [Fact]
    public void TheLfeChannelIsLeftOut()
    {
        Block[] blocks = [.. Sequences, Silent, new Block(Long, 0, IsLfe: true)];
        Assert.Equal(Aac, Analyze(blocks).Encoder);
    }

    [Fact]
    public void OneExtFillPayloadIsEnough() =>
        Assert.Null(Analyze([.. Sequences, Silent, new Block(Long, 1, Fill: PlainFill)]).Encoder);

    // A stream cut past its first block, padded to a constant bitrate, holds no silent element.
    [Fact]
    public void FillDataWithoutASilentElementNamesNothing()
    {
        Assert.Null(Analyze([.. Sequences, .. Repeat(new Block(Long, 1, Fill: FillData), 20)]).Encoder);
        Assert.Null(Analyze(Sequences).Encoder);
    }

    [Theory]
    [InlineData(159, 5)]
    [InlineData(161, 5)]
    [InlineData(160, 4)]
    [InlineData(160, 6)]
    public void AnotherSilentChannelIsNotTheEncoders(int gain, int maxSfb) =>
        Assert.Null(Analyze([.. Sequences, new Block(Long, 1, Gain: gain, MaxSfb: maxSfb)]).Encoder);

    [Fact]
    public void AnotherObjectTypeIsNotNamed() =>
        Assert.Null(Analyze([.. Sequences, Silent], profile: 3).Encoder);

    // A block that does not read to its end is counted up to where it breaks, as for the other rules: its channel stream is not.
    [Fact]
    public void ADamagedBlocksUnreadChannelStreamIsNotCounted()
    {
        Block[] blocks = [.. Sequences, Silent, new Block(Long, 0, Broken: true), new Block(Long, 1)];
        Report report = AnalyzeReport(blocks, profile: 1);
        Assert.Contains(report.Findings, f => f.Code == "aac.codebook-reserved");
        Assert.Equal(Aac, Assert.Single(report.Streams).Encoder);
    }

    [Fact]
    public void ADamagedBlockBeforeAWrongShapeDoesNotHideIt() =>
        Assert.Null(Analyze([.. Sequences, new Block(Long, 1, Broken: true), new Block(Long, 0), Silent]).Encoder);

    public static TheoryData<string, string[]> OtherLayouts => new()
    {
        { "no pre-roll element", ["drc", "cpe", "fill"] },
        { "no DRC element", ["pre", "cpe", "fill"] },
        { "no fill element", ["pre", "drc", "cpe"] },
        { "DRC before the pre-roll", ["drc", "pre", "cpe", "fill"] },
        { "DRC after the channel element", ["pre", "cpe", "drc", "fill"] },
        { "fill before the channel element", ["pre", "drc", "fill", "cpe"] },
        { "two channel elements", ["pre", "drc", "cpe", "cpe", "fill"] },
        { "an LFE element", ["pre", "drc", "lfe", "fill"] },
        { "another DRC configuration", ["pre", "other", "cpe", "fill"] },
        { "the mono configuration with a pair", ["pre", "mono", "cpe", "fill"] },
        { "the stereo configuration with one channel", ["pre", "drc", "sce", "fill"] },
        { "no default length", ["pre", "nodefault", "cpe", "fill"] },
        { "a default length of 3", ["pre", "length3", "cpe", "fill"] },
    };

    [Fact]
    public void TheXheAacLayoutIsNamedForStereoAndMono()
    {
        Assert.True(FdkEncoder.IsXheLayout(Layout("pre", "drc", "cpe", "fill")));
        Assert.True(FdkEncoder.IsXheLayout(Layout("pre", "mono", "sce", "fill")));
        Node? encoder = AacEncoder.Detect(null, [], Cover, (_, _, _) => { }, Layout("pre", "drc", "cpe", "fill"));
        Assert.Equal(Xhe, encoder?.Value?.ToString());
        Assert.Equal("Medium", encoder!.Children.Single(c => c.Name == "Confidence").Value?.ToString());
    }

    [Theory]
    [MemberData(nameof(OtherLayouts))]
    public void OtherXheAacLayoutsAreNotNamed(string what, string[] elements) => Assert.False(FdkEncoder.IsXheLayout(Layout(elements)), what);

    [Theory]
    [InlineData(2, 51)]
    [InlineData(1, 43)]
    public void TheDrcConfigurationCountsByEveryByte(int channels, int length)
    {
        byte[] config = Convert.FromHexString(channels == 2
            ? "00000124b66810204060b5c880209020809080009fc0180011080055fc0180c2819080081ff200602860842002064006020000"
            : "000000a4b264880209020809080009fc0100221000abf80230a064200207fc801143042100103200220000");
        Assert.Equal(length, config.Length);
        Assert.Equal(channels, FdkEncoder.DrcChannels(config));
        Assert.Equal(0, FdkEncoder.DrcChannels(config.AsSpan(0, config.Length - 1)));
        for (int i = 0; i < config.Length; i++)
        {
            byte[] changed = [.. config];
            changed[i] ^= 1;
            Assert.Equal(0, FdkEncoder.DrcChannels(changed));
        }
    }

    // A claim of the same encoder is more evidence and supplies the version; one of another is a difference, and FFmpeg's text in the stream stays first.
    [Fact]
    public void ClaimsCombineAsWithTheOtherStructuralRules()
    {
        CodingTally tally = new() { FdkShapedStreams = 100, FdkSilentStreams = 2 };
        var source = new Node("©too", 0x40, 8);
        Node? named = AacEncoder.Detect(null, [new EncoderClaim("fdkaac 1.0.0, libfdk-aac 4.0.1, CBR", source, "MP4 ©too atom", ClaimRole.Encoder)], Cover, (_, _, _) => { }, tally: tally);
        Assert.Equal("fdkaac 1.0.0 (libfdk-aac 4.0.1)", named?.Value?.ToString());
        var differences = new List<string>();
        Node? other = AacEncoder.Detect(null, [new EncoderClaim("Nero AAC codec 1.5.4.0", source, "MP4 ©too atom", ClaimRole.Encoder)], Cover, (_, text, _) => differences.Add(text), tally: tally);
        Assert.Equal(Aac, other?.Value?.ToString());
        Assert.Single(differences);
        Node? signed = AacEncoder.Detect(new AacEncoder.Signature("Lavc60.31.102", source, 0), [], Cover, (_, _, _) => { }, tally: tally);
        Assert.Equal("FFmpeg (Lavc60.31.102)", signed?.Value?.ToString());
    }

    private static Node Cover(string name, NodeValue? value, string description) => new(name, 0, 0, value) { Description = description };

    private static UsacLayout Layout(params string[] elements) => new(new Node("UsacConfig", 0, 0), 1, [.. elements.Select(Element)], []);

    private static UsacElementLayout Element(string kind)
    {
        UsacElementLayout drc = new() { Kind = "EXT", ExtensionType = 4, HasDefaultLength = true, DefaultLength = 2, FdkDrcChannels = 2 };
        return kind switch
        {
            "pre" => new() { Kind = "EXT", ExtensionType = 3 },
            "drc" => drc,
            "mono" => drc with { FdkDrcChannels = 1 },
            "other" => drc with { FdkDrcChannels = 0 },
            "nodefault" => drc with { HasDefaultLength = false, DefaultLength = 0 },
            "length3" => drc with { DefaultLength = 3 },
            "cpe" => new() { Kind = "CPE" },
            "sce" => new() { Kind = "SCE" },
            "lfe" => new() { Kind = "LFE" },
            _ => new() { Kind = "EXT", ExtensionType = 0 },
        };
    }

    private const int PlainFill = 0;

    private const int FillData = 1;

    // One raw data block of a single channel (or LFE) element, or with Partner (the second channel's gain) a pair without a common window, whose bands are all in codebook 0, then a
    // fill element of extension type Fill where it is 0 or 1. Broken reserves the codebook of its section, so the channel stream is not read to its end.
    private sealed record Block(int Sequence, int Shape, int Gain = 100, int MaxSfb = 5, int Fill = -1, bool IsLfe = false, bool Broken = false, int? Partner = null);

    private static Block[] Repeat(Block block, int count) => [.. Enumerable.Repeat(block, count)];

    private static StreamInfo Analyze(Block[] blocks, int profile = 1) => Assert.Single(AnalyzeReport(blocks, profile).Streams);

    private static Report AnalyzeReport(Block[] blocks, int profile)
    {
        byte[] file = [.. blocks.SelectMany(b => Frame(b, profile))];
        using var stream = new MemoryStream(file);
        return Analyzer.CreateDefault().Analyze("fdk.aac", stream);
    }

    // An individual_channel_stream (4.4.2.7) with all bands in codebook 0 and no pulse, TNS or gain control data.
    private static void ChannelStream(BitWriter bits, Block block, int gain)
    {
        bool eight = block.Sequence == Short;
        bits.Put(gain, 8).Put(0, 1).Put(block.Sequence, 2).Put(block.Shape, 1).Put(block.MaxSfb, eight ? 4 : 6);
        if (eight)
        {
            bits.Put(127, 7);
        }
        else
        {
            bits.Put(0, 1);
        }

        bits.Put(block.Broken ? 12 : 0, 4).Put(block.MaxSfb, eight ? 3 : 5).Put(0, 3);
    }

    // An ADTS frame of MPEG-4 (ISO/IEC 14496-3 1.A.3) at 44100 Hz, mono or for a pair stereo, with a variable bitrate's buffer fullness, around the block.
    private static byte[] Frame(Block block, int profile)
    {
        var bits = new BitWriter();
        bits.Put(block.Partner is null ? block.IsLfe ? 3 : 0 : 1, 3).Put(0, 4);
        if (block.Partner is null)
        {
            ChannelStream(bits, block, block.Gain);
        }
        else
        {
            bits.Put(0, 1);
            ChannelStream(bits, block, block.Gain);
            ChannelStream(bits, block, block.Partner.Value);
        }

        if (block.Fill >= 0)
        {
            bits.Put(6, 3).Put(3, 4).Put(block.Fill, 4).Put(0, 4).Put(block.Fill == FillData ? 0xA5A5 : 0, 16);
        }

        bits.Put(7, 3);
        byte[] payload = bits.ToArray();
        int length = payload.Length + 7;
        var header = new BitWriter().Put(0xFFF, 12).Put(0, 1).Put(0, 2).Put(1, 1).Put(profile, 2).Put(4, 4).Put(0, 1).Put(block.Partner is null ? 1 : 2, 3).Put(0, 4).Put(length, 13).Put(0x7FF, 11).Put(0, 2);
        return [.. header.ToArray(), .. payload];
    }

    private sealed class BitWriter
    {
        private readonly List<bool> bits = [];

        public BitWriter Put(long value, int width)
        {
            for (int i = width - 1; i >= 0; i--)
            {
                bits.Add(((value >> i) & 1) != 0);
            }

            return this;
        }

        public byte[] ToArray()
        {
            var bytes = new byte[(bits.Count + 7) / 8];
            for (int i = 0; i < bits.Count; i++)
            {
                if (bits[i])
                {
                    bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
                }
            }

            return bytes;
        }
    }
}
