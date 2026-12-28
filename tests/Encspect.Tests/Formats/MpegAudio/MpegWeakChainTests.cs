using Encspect.Core;
using Encspect.Formats.MpegAudio;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// A chain of frames further in than the start of the data identifies a file only where its frames are well-formed: data such as the
// tables of program files holds headers that chain. A genuine stream after other data is still found, in every layer.
public class MpegWeakChainTests
{
    private static SniffResult Sniff(byte[] data) => new MpegAudioParser().Sniff(new SniffContext(new ByteReader(new MemoryStream(data)), "mpeg"));

    private static byte[] Junk(int length)
    {
        var random = new Random(length);
        return random.GetItems(Enumerable.Range(0, 255).Select(i => (byte)i).ToArray(), length);
    }

    public static TheoryData<string> Streams() =>
    [
        "mpeg1-layer1-audio-data.mp1",
        "layer2/dual-channel.mp2",
        "external-lame-mpeg2-mono.mp3",
        "external-twolame-crc-stereo.mp2",
        "layer3/main-data-overflow.mp3",
    ];

    [Theory]
    [MemberData(nameof(Streams))]
    public void AStreamAfterOtherDataIsFound(string name)
    {
        byte[] stream = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        foreach (int length in new[] { 1, 300, 100_000 })
        {
            SniffResult result = Sniff([.. Junk(length), .. stream]);
            Assert.Equal(90, result.Class);
            Assert.Equal(length, result.Offset);
        }
    }

    // All-zero frames are silence in every layer, and well-formed.
    [Theory]
    [InlineData(0xFF, 312)]
    [InlineData(0xFD, 522)]
    [InlineData(0xFB, 417)]
    public void SilentFramesAfterOtherDataAreAStream(int layerByte, int length)
    {
        var frame = new byte[length];
        (frame[0], frame[1], frame[2]) = (0xFF, (byte)layerByte, 0x90);
        SniffResult result = Sniff([.. Junk(300), .. Enumerable.Range(0, 6).SelectMany(_ => frame)]);
        Assert.Equal((90, 300L), (result.Class, result.Offset));
    }

    [Theory]
    [InlineData("unprotected-weak-chain-layer1.mp1")]
    [InlineData("unprotected-weak-chain-layer2.mp2")]
    [InlineData("unprotected-weak-chain-layer3.mp3")]
    public void FramesThatAreNotWellFormedIdentifyNothingAndAreNamed(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        SniffResult result = Sniff(data);
        Assert.Equal((SniffResult.WeakClass, "frames not well-formed"), (result.Class, result.Note));

        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(data));
        Assert.Empty(report.Streams);
        Assert.Equal(["format.unrecognized", "format.weak-candidate"], report.Findings.Select(f => f.Code));
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));

    // Frames of one header over zero bytes, with bytes of their own from an offset in the frame.
    private static byte[] Frames(string header, int length, params (int At, byte[] Bytes)[] fields)
    {
        var frame = new byte[length];
        Convert.FromHexString(header).CopyTo(frame, 0);
        foreach ((int at, byte[] bytes) in fields)
        {
            bytes.CopyTo(frame, at);
        }

        return [.. Enumerable.Range(0, 6).SelectMany(_ => frame)];
    }

    private static byte[] Repeat(byte value, int count) => [.. Enumerable.Repeat(value, count)];

    // Each pair differs in what one rule asks for: a sample code of all ones (Layer I, and ungrouped samples of Layer II), samples
    // that fit the frame (Layer I allocation 14 in every subband does not), and Layer III main data that fits (part2_3_length 4095).
    public static TheoryData<string, byte[], byte[]> Rules() => new()
    {
        {
            "Layer I sample code",
            Frames("FFFF9000", 312, (4, [0x10])),
            Frames("FFFF9000", 312, (4, [0x10]), (36, Repeat(0xFF, 6)))
        },
        {
            "Layer II sample code",
            Frames("FFFD9000", 522, (4, [0x20])),
            Frames("FFFD9000", 522, (4, [0x20]), (26, Repeat(0xFF, 24)))
        },
        {
            "Layer I samples that fit",
            Frames("FFFF9000", 312, (4, [0x10])),
            Frames("FFFF9000", 312, (4, Repeat(0xEE, 32)))
        },
        {
            "Layer III main data that fits",
            Frames("FFFB9000", 417),
            Frames("FFFB9000", 417, (6, [0x0F, 0xFF]))
        },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void AFrameThatBreaksARuleIdentifiesNothing(string rule, byte[] holds, byte[] breaks)
    {
        Assert.True(Sniff([.. Junk(300), .. holds]).Class == 90, rule);
        Assert.True(Sniff([.. Junk(300), .. breaks]).Class == SniffResult.WeakClass, rule);
    }

    [Fact]
    public void AFreeFormatLayer2ChainWithAllOnesCodesIdentifiesNothing()
    {
        Assert.Equal(90, Sniff(Frames("FFFD0400", 1000, (4, [0x20]))).Class);
        Assert.Equal(SniffResult.WeakClass, Sniff(Frames("FFFD0400", 1000, (4, [0x20]), (26, Repeat(0xFF, 24)))).Class);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OneOrTwoWellFormedFramesAreNotEnough(int good)
    {
        byte[] silent = Frames("FFFF9000", 312)[..312];
        byte[] bad = Frames("FFFF9000", 312, (4, Repeat(0xEE, 32)))[..312];
        SniffResult result = Sniff([.. Junk(300), .. Enumerable.Range(0, 6).SelectMany(i => i < good ? silent : bad)]);
        Assert.Equal(SniffResult.WeakClass, result.Class);
    }

    [Fact]
    public void AStreamBehindAChainThatIsNotCredibleIsFound()
    {
        byte[] weak = Fixture("unprotected-weak-chain-layer1.mp1");
        SniffResult result = Sniff([.. weak, .. Fixture("layer2/dual-channel.mp2")]);
        Assert.Equal((90, (long)weak.Length), (result.Class, result.Offset));
    }

    // A one-color bitmap: every pixel of 10,100 holds a header that chains, more than are judged one offset after the other. The last
    // of those chains ends inside the stream, which is found from its next frame.
    [Fact]
    public void AStreamBehindMoreChainsThanAreJudgedOneByOneIsFound()
    {
        byte[] before = [.. Enumerable.Range(1, 199).Select(i => (byte)i), .. Enumerable.Repeat(new byte[] { 0xFF, 0xFF, 0x99 }, 10_100).SelectMany(p => p)];
        SniffResult result = Sniff([.. before, .. Fixture("external-lame-mpeg2-mono.mp3")]);
        Assert.Equal(90, result.Class);
        Assert.InRange(result.Offset, before.Length + 1, before.Length + 2000);
    }

    // Xing's encoder writes the Layer I allocation 15 in runs of frames (frames 3 to 77 of this file).
    [Fact]
    public void XingsFramesWithAllocation15AreAStream()
    {
        byte[] file = Fixture("external-xing-layer1.mp1");
        var offsets = new List<int> { 0 };
        while (offsets.Count < 79)
        {
            int at = offsets[^1];
            offsets.Add(at + (((12 * 384_000 / 44_100) + ((file[at + 2] >> 1) & 1)) * 4));
        }

        SniffResult result = Sniff([.. Junk(300), .. file[offsets[3]..offsets[78]]]);
        Assert.Equal((90, 300L), (result.Class, result.Offset));
    }

    // The length of an unpadded MPEG-1 Layer II frame.
    private static int FrameLength(byte[] stream) =>
        144_000 * new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 }[stream[2] >> 4] / new[] { 44_100, 48_000, 32_000 }[(stream[2] >> 2) & 3];

    // A program stream or a chunked transfer cuts the third frame of every chain with bytes that are not audio.
    [Fact]
    public void AStreamInPiecesOfLessThanThreeFramesIsFound()
    {
        byte[] stream = Fixture("layer2/dual-channel.mp2");
        int frame = FrameLength(stream);
        int piece = (frame * 9) / 4;
        byte[] pieces = [.. Junk(300), .. stream.Chunk(piece).SelectMany(c => (byte[])[.. c, .. Repeat(0xFF, frame)])];
        SniffResult result = Sniff(pieces);
        Assert.Equal((90, 300L), (result.Class, result.Offset));
    }

    // Stereo block types that differ, which only libmad rejects, are in nearly every frame of this stream.
    [Fact]
    public void AStreamOfDifferingBlockTypesIsFound()
    {
        byte[] file = Fixture("mp3hd/built-mp3hd-block-types-st48.mp3");
        int tag = 10 + ((file[6] << 21) | (file[7] << 14) | (file[8] << 7) | file[9]);
        SniffResult result = Sniff([.. Junk(300), .. file[tag..]]);
        Assert.Equal((90, 300L), (result.Class, result.Offset));
    }

    // The parser starts where the sniff accepted the chain: the weak chain before it is junk, not a first stream.
    [Fact]
    public void TheStreamBehindAChainThatIsNotCredibleIsTheOnlyOne()
    {
        byte[] weak = Fixture("unprotected-weak-chain-layer1.mp1");
        byte[] stream = Fixture("layer2/dual-channel.mp2");
        Analyzer analyzer = Analyzer.CreateDefault();
        Report report = analyzer.Analyze("after.mp2", new MemoryStream([.. weak, .. stream]));
        StreamInfo found = Assert.Single(report.Streams);
        Assert.Equal(Assert.Single(analyzer.Analyze("alone.mp2", new MemoryStream(stream)).Streams).Samples, found.Samples);
        Assert.Contains("Layer II", found.Codec);
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.leading-junk");

        // Without a credible chain the forced parser still reads the weak one.
        Report forced = analyzer.Analyze("weak.mp1", new MemoryStream(weak), new AnalysisOptions { ForcedFormat = "mpeg" });
        Assert.Contains("Layer I", Assert.Single(forced.Streams).Codec);
    }

    private static StreamInfo[] Streams(byte[] data, string? forced = null) =>
        [.. Analyzer.CreateDefault().Analyze("streams.mp3", new MemoryStream(data), new AnalysisOptions { ForcedFormat = forced }).Streams];

    // Damaged first frames and a lost header: the chain before the lost header holds no well-formed frame, and is the stream's all the
    // same.
    [Fact]
    public void ADamagedStartOfTheStreamIsNotJunk()
    {
        byte[] stream = Fixture("layer2/dual-channel.mp2");
        int frame = FrameLength(stream);
        for (int i = 0; i < 3; i++)
        {
            Array.Fill(stream, (byte)0xFF, (i * frame) + frame / 8, frame - (frame / 8) - 4);
        }

        stream[3 * frame] = 0;
        long whole = Assert.Single(Streams(stream)).Samples;
        Assert.Equal(whole, Assert.Single(Streams([.. Junk(300), .. stream])).Samples);
    }

    // A first stream the sniff does not accept, before one it does, is read: a protected one whose CRCs never hold, and a free-format
    // one without a CRC.
    public static TheoryData<string, byte[]> FirstStreams() => new()
    {
        { "protected, no CRC holds", Fixture("external-plugger-flags.mp3") },
        { "free format", Frames("FFFF0000", 1000) },
    };

    [Theory]
    [MemberData(nameof(FirstStreams))]
    public void AFirstStreamBeforeAnotherIsRead(string kind, byte[] first)
    {
        byte[] second = Fixture("layer2/dual-channel.mp2");
        StreamInfo[] streams = Streams([.. Junk(100), .. first, .. second]);
        Assert.True(streams.Length == 2, kind);
        // Alone, neither of them identifies the file.
        Assert.Equal(Assert.Single(Streams(first, "mpeg")).Samples, streams[0].Samples);
        Assert.Equal(Assert.Single(Streams(second)).Samples, streams[1].Samples);
    }

    // Behind a one-color fill of more chains than the sniff judges one by one, the parser reads the stream from its first frame.
    [Fact]
    public void AStreamBehindAFillIsReadWhole()
    {
        byte[] stream = Fixture("external-lame-mpeg2-mono.mp3");
        byte[] before = [.. Enumerable.Range(1, 199).Select(i => (byte)i), .. Enumerable.Repeat(new byte[] { 0xFF, 0xFF, 0x99 }, 10_100).SelectMany(p => p)];
        Assert.Equal(Assert.Single(Streams(stream)).Samples, Assert.Single(Streams([.. before, .. stream])).Samples);
    }

    // The same frames at the start of the data are MPEG audio, as before.
    [Fact]
    public void ChainsAtTheStartOfTheDataAreTaken()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "unprotected-weak-chain-layer1.mp1"));
        Assert.Equal(90, Sniff(data[300..]).Class);
        Assert.Equal(90, Sniff([0, 0, 0, .. data[300..]]).Class);
    }
}
