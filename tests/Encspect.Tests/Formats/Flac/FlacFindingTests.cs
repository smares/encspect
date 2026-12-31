using System.Buffers.Binary;
using System.Text;
using Encspect.Core;
using Encspect.Formats.Flac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Flac;

// One crafted file for each finding the FLAC parsers emit that no fixture's manifest lists, and the finding that must come out.
// FindingCoverageTests checks that every code the parsers emit is asserted somewhere.
public class FlacFindingTests
{
    private const uint Serial = 0x464C4143;

    private static byte[] Comment(string vendor, params string[] fields)
    {
        using var stream = new MemoryStream();
        void Text(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            stream.Write(BitConverter.GetBytes(bytes.Length));
            stream.Write(bytes);
        }

        Text(vendor);
        stream.Write(BitConverter.GetBytes(fields.Length));
        foreach (string field in fields)
        {
            Text(field);
        }

        return stream.ToArray();
    }

    // The packets of an Ogg FLAC stream: the mapping header with STREAMINFO, further header packets, then frames.
    private static byte[] OggFlac(int major = 1, int headerPackets = 0, byte[]? first = null, byte[][]? frames = null, long? granule = null, byte[][]? headers = null, long granuleOffset = 0)
    {
        frames ??= [.. Enumerable.Range(0, 3).Select(i => FlacBuilder.ConstantFrame(i, 4096, 44100, 2, 16))];
        byte[] info = FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 4096L * frames.Length), isLast: headers is null);
        first ??= [0x7F, .. "FLAC"u8, (byte)major, 0, (byte)(headerPackets >> 8), (byte)headerPackets, .. "fLaC"u8, .. info];
        var ogg = new OggBuilder();
        ogg.Page(Serial, 0, 2, first);
        if (headers is not null)
        {
            ogg.Page(Serial, 0, 0, headers);
        }

        long position = 0;
        for (int i = 0; i < frames.Length; i++)
        {
            position += 4096;
            ogg.Page(Serial, i == frames.Length - 1 ? granule ?? position + granuleOffset : position + granuleOffset, (byte)(i == frames.Length - 1 ? 4 : 0), frames[i]);
        }

        return ogg.Bytes;
    }

    // A mono stream of one frame of 16 samples whose subframe the body writes.
    private static byte[] OneFrameStream(Action<List<bool>> body) =>
        FlacBuilder.Concat(FlacBuilder.Marker, FlacBuilder.Block(0, FlacBuilder.StreamInfo(16, 44100, 1, 16, 16), isLast: true), FlacBuilder.Frame(0, 16, 44100, 1, 16, false, body));

    // A subframe of 16 samples whose partition order leaves one sample to each partition.
    private static void PartitionOrderTooHigh(List<bool> body)
    {
        FlacBuilder.Bits(body, 0, 1);
        FlacBuilder.Bits(body, 9, 6);
        FlacBuilder.Bits(body, 0, 1);
        FlacBuilder.Bits(body, 5, 16);
        FlacBuilder.Bits(body, 0, 2);
        FlacBuilder.Bits(body, 4, 4);
        for (int i = 0; i < 16; i++)
        {
            FlacBuilder.Bits(body, 0, 4);
            if (i > 0)
            {
                FlacBuilder.Bits(body, 1, 1);
            }
        }
    }

    // A subframe of 16 samples whose first residual is -2^31.
    private static void ResidualOutOfRange(List<bool> body)
    {
        FlacBuilder.Bits(body, 0, 1);
        FlacBuilder.Bits(body, 8, 6);
        FlacBuilder.Bits(body, 0, 1);
        FlacBuilder.Bits(body, 1, 2);
        FlacBuilder.Bits(body, 0, 4);
        FlacBuilder.Bits(body, 30, 5);
        FlacBuilder.Bits(body, 1, 4);
        FlacBuilder.Bits(body, 0x3FFFFFFF, 30);
        for (int i = 1; i < 16; i++)
        {
            FlacBuilder.Bits(body, 1, 1);
            FlacBuilder.Bits(body, 0, 30);
        }
    }

    // An APPLICATION block of FLAC's foreign metadata that holds a WAVE fact chunk with the text.
    private static byte[] RiffFact(string text)
    {
        byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(text), 0, 0];
        return [.. "riff"u8, .. "fact"u8, (byte)body.Length, 0, 0, 0, .. body];
    }

    private static readonly Dictionary<string, Func<(byte[] File, Analyzer? Analyzer)>> Crafts = new()
    {
        ["flac.riff-fact-text-unrecognized"] = () => (LossyWavFiles.WithoutTimeSeparator("flac/external-lossyflac-b512-foreign.flac"), null),
        ["flac.processor-claim-differs"] = () => (FlacBuilder.Stream(3, null,
            FlacBuilder.Block(2, RiffFact("lossyWAV 1.4.2 @ 08/11/2026 08:37:19, --quality standard\r\n")),
            FlacBuilder.Block(2, RiffFact("lossyWAV 9.9.9 @ 08/11/2026 08:37:19, --quality standard\r\n"), isLast: true)), null),
        // Without a tag parser the route has nobody to hand the Vorbis comment to.
        ["flac.comment-not-read"] = () => (FlacBuilder.Stream(3, null, FlacBuilder.Block(4, Comment("vendor"), isLast: true)), new Analyzer([new FlacParser()])),
        ["flac.encoder-other-format"] = () => (FlacBuilder.Stream(3, null, FlacBuilder.Block(4, Comment("reference libFLAC 1.4.3 20230623", "ENCODER=Lavc60.31.102 libmp3lame"), isLast: true)), null),
        ["flac.writer-claim-differs"] = () => ([.. TestFiles.Id3v23(("TSSE", "Lavf60.16.100")), .. FlacBuilder.Stream(3), .. TestFiles.ApeText("Encoder", "LAME 3.100")], null),
        ["flac.writer-other-format"] = () => ([.. FlacBuilder.Stream(3), .. TestFiles.ApeText("Encoder", "LAME 3.100")], null),
        ["flac.resync-limit"] = () =>
        {
            byte[] stream = FlacBuilder.Stream(4);
            byte[] bad = [.. stream[..(stream.Length - 2 * FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16).Length)], .. new byte[100], .. stream[^(2 * FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16).Length)..]];
            return (bad, new Analyzer([new FlacParser { ProbeAllowance = -(10L << 20) }]));
        },
        ["flac.sample-rate-zero"] = () => (FlacBuilder.Concat(FlacBuilder.Marker, FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 8192), isLast: true),
            FlacBuilder.ConstantFrame(0, 4096, 0, 2, 16), FlacBuilder.ConstantFrame(1, 4096, 0, 2, 16)), null),
        ["flac.partition-order-too-high"] = () => (OneFrameStream(PartitionOrderTooHigh), null),
        ["flac.residual-out-of-range"] = () => (OneFrameStream(ResidualOutOfRange), null),
        ["flac.ogg-version"] = () => (OggFlac(major: 2), null),
        ["flac.ogg-header-count"] = () => (OggFlac(headerPackets: 3), null),
        ["flac.ogg-header-invalid"] = () => (OggFlac(first: [0x7F, .. "FLAC"u8, 1, 0, 0, 0, .. "fLaC"u8]), null),
        ["flac.ogg-granule-mismatch"] = () => (OggFlac(granule: 5000), null),
        ["flac.ogg-packet-trailing"] = () => (OggFlac(frames: [FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16), [.. FlacBuilder.ConstantFrame(1, 4096, 44100, 2, 16), 1, 2, 3, 4, 5]]), null),
        ["flac.ogg-packet-invalid"] = () => (OggFlac(frames: [FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16), [1, 2, 3, 4, 5, 6, 7, 8], FlacBuilder.ConstantFrame(2, 4096, 44100, 2, 16)]), null),
        ["flac.metadata-no-last-block"] = () => (OggFlac(headers: [FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16)], frames: [FlacBuilder.ConstantFrame(1, 4096, 44100, 2, 16)]), null),
    };

    public static TheoryData<string> Codes => [.. Crafts.Keys.Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Codes))]
    public void CraftedFileRaisesTheFinding(string code)
    {
        (byte[] file, Analyzer? custom) = Crafts[code]();
        Analyzer analyzer = custom ?? Analyzer.CreateDefault();
        Report report = analyzer.Analyze("crafted.flac", new MemoryStream(file));

        Assert.Contains(report.Findings, f => f.Code == code);
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
        TestFiles.CheckInsideParents(report.Root);
    }

    // Both findings count frames: a stereo frame whose two subframes have the fault is one.
    [Theory]
    [InlineData("flac.partition-order-too-high", 1)]
    [InlineData("flac.partition-order-too-high", 2)]
    [InlineData("flac.residual-out-of-range", 1)]
    [InlineData("flac.residual-out-of-range", 2)]
    public void ResidualFindingsCountFramesNotSubframes(string code, int frames)
    {
        Action<List<bool>> subframe = code == "flac.partition-order-too-high" ? PartitionOrderTooHigh : ResidualOutOfRange;
        var file = new List<byte>(FlacBuilder.Marker);
        file.AddRange(FlacBuilder.Block(0, FlacBuilder.StreamInfo(16, 44100, 2, 16, 16 * frames), isLast: true));
        for (int i = 0; i < frames; i++)
        {
            file.AddRange(FlacBuilder.Frame(i, 16, 44100, 2, 16, false, body =>
            {
                subframe(body);
                subframe(body);
            }));
        }

        Report report = Analyzer.CreateDefault().Analyze("stereo.flac", new MemoryStream([.. file]));

        Finding finding = Assert.Single(report.Findings, f => f.Code == code);
        Assert.Equal(frames, finding.Count);
        if (frames == 1)
        {
            Assert.DoesNotContain("more frame", finding.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("(1 more frame)", finding.Message, StringComparison.Ordinal);
        }
    }

    // Variable block sizes of before July 2007 in Ogg: the second packet is missing, so only a later pair of frames can say that the numbers count samples.
    [Fact]
    public void OldVariableBlockSizesAreReadThroughALostPacket()
    {
        byte[] info = FlacBuilder.StreamInfo(4096, 44100, 2, 16, 16384);
        info[0] = 0;
        info[1] = 16;
        byte[] first = [0x7F, .. "FLAC"u8, 1, 0, 0, 0, .. "fLaC"u8, .. FlacBuilder.Block(0, info, isLast: true)];
        byte[] file = OggFlac(first: first, frames: [.. new long[] { 0, 8192, 12288 }.Select(n => FlacBuilder.ConstantFrame(n, 4096, 44100, 2, 16))]);
        Report report = Analyzer.CreateDefault().Analyze("crafted.oga", new MemoryStream(file));
        Assert.Single(report.Findings, f => f.Code == "flac.unmarked-variable-block-size");
        Finding gap = Assert.Single(report.Findings, f => f.Code == "flac.sample-number-discontinuity");
        Assert.Equal(1, gap.Count);
        Assert.Contains("4,096 samples are missing", gap.Message.Replace("4096", "4,096", StringComparison.Ordinal));
    }

    // A fixed Ogg FLAC stream whose STREAMINFO block sizes differ, joined at frame 5: the pages are judged once the numbers are known to count frames.
    [Fact]
    public void PagesAreJudgedOnceTheNumberingIsSettled()
    {
        byte[] file = UnequalSizesOgg([.. Enumerable.Range(5, 3).Select(i => FlacBuilder.ConstantFrame(i, 4096, 44100, 2, 16))], granuleOffset: 5 * 4096);
        Report report = Analyzer.CreateDefault().Analyze("crafted.oga", new MemoryStream(file));
        Assert.DoesNotContain(report.Findings, f => f.Code is "flac.ogg-granule-mismatch" or "flac.sample-number-discontinuity");
    }

    // Old variable block sizes, where the second page's granule position counts 4,096 samples for a frame of 2,048, before two pairs have settled the numbering.
    [Fact]
    public void APageThatDiffersWhileTheNumberingIsOpenIsReported()
    {
        byte[] file = UnequalSizesOgg([.. new (long Number, int Size)[] { (0, 4096), (4096, 2048), (6144, 4096) }.Select(f => FlacBuilder.ConstantFrame(f.Number, f.Size, 44100, 2, 16))]);
        Report report = Analyzer.CreateDefault().Analyze("crafted.oga", new MemoryStream(file));
        Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.ogg-granule-mismatch");
        Assert.StartsWith("A page's granule position is 8192, but the frames up to its last packet hold 6144 samples", Fixtures.Plain(finding.Message));
    }

    // Ogg FLAC whose STREAMINFO gives 16 and 4,096 as the smallest and largest block size.
    private static byte[] UnequalSizesOgg(byte[][] frames, long granuleOffset = 0)
    {
        byte[] info = FlacBuilder.StreamInfo(4096, 44100, 2, 16, 0);
        info[0] = 0;
        info[1] = 16;
        byte[] first = [0x7F, .. "FLAC"u8, 1, 0, 0, 0, .. "fLaC"u8, .. FlacBuilder.Block(0, info, isLast: true)];
        return OggFlac(first: first, frames: frames, granuleOffset: granuleOffset);
    }

    [Fact]
    public void ACodecHandedOnePayloadIsNotAnalyzed()
    {
        var parent = new Node("Parent", 0, 100);
        var payload = new ByteReader(new MemoryStream(new byte[100]));
        var context = new CodecContext(parent, payload);
        new FlacCodecParser().Parse(context);

        Finding finding = Assert.Single(context.Findings);
        Assert.Equal("flac.payload-not-analyzed", finding.Code);
        Assert.Empty(context.Streams);
    }

    // The findings of blocks past the 1,024 the tree lists point to the node that stands for them, which is in the tree.
    [Fact]
    public void FindingsOnBlocksThatAreNotListedPointToTheNodeThatStandsForThem()
    {
        var blocks = new List<byte>();
        blocks.AddRange(FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 4096 * 2)));
        for (int i = 0; i < 1100; i++)
        {
            blocks.AddRange(FlacBuilder.Block(1, new byte[4]));
        }

        blocks.AddRange(FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 4096 * 2)));
        blocks.AddRange(FlacBuilder.Block(3, new byte[18]));
        blocks.AddRange(FlacBuilder.Block(3, new byte[18]));
        blocks.AddRange(FlacBuilder.Block(1, [1, 2, 3, 4], isLast: true));
        byte[] file = [.. FlacBuilder.Marker, .. blocks, .. FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16), .. FlacBuilder.ConstantFrame(1, 4096, 44100, 2, 16)];

        Report report = Analyzer.CreateDefault().Analyze("many.flac", new MemoryStream(file));

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
        foreach (string code in (string[])["flac.streaminfo-misplaced", "flac.metadata-block-repeated", "flac.padding-not-zero"])
        {
            Finding finding = Assert.Single(report.Findings, f => f.Code == code);
            Assert.Equal("Further Metadata Blocks", finding.Node!.Name);
        }

        TestFiles.CheckInsideParents(report.Root);
    }

    // RFC 9639, section 10.1: a stream joined mid-way may start its granule positions above the samples counted.
    [Fact]
    public void AGranuleOffsetFromTheFirstAudioPageIsNotAMismatch()
    {
        Report offset = Analyzer.CreateDefault().Analyze("live.oga", new MemoryStream(OggFlac(granuleOffset: 100000)));
        Assert.DoesNotContain(offset.Findings, f => f.Code == "flac.ogg-granule-mismatch");

        Report broken = Analyzer.CreateDefault().Analyze("broken.oga", new MemoryStream(OggFlac(granuleOffset: 100000, granule: 5000)));
        Assert.Contains(broken.Findings, f => f.Code == "flac.ogg-granule-mismatch");
    }

    // The faults of the syntax that no fixture reaches: a predictor order above the block size, and a frame that is not over after 16 MiB.
    [Fact]
    public void AnOrderAboveTheBlockSizeMakesTheFrameUnreadable()
    {
        byte[] file = [.. OneFrameStream(body =>
        {
            FlacBuilder.Bits(body, 0, 1);
            FlacBuilder.Bits(body, 32 + 19, 6);
            FlacBuilder.Bits(body, 0, 1);
        }), .. FlacBuilder.ConstantFrame(1, 16, 44100, 1, 16)];

        Report report = Analyzer.CreateDefault().Analyze("order.flac", new MemoryStream(file));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.subframe-invalid");
        Assert.Contains("has the predictor order 20, which is above the block size", finding.Message, StringComparison.Ordinal);
    }

    // Bytes 2 and 3 of a frame header that states one code no header may (RFC 9639, section 9.1), with a CRC-8 that holds or does not.
    [Theory]
    [InlineData(0x19, 0x09, true, "the bit after the sample size")]
    [InlineData(0x09, 0x08, true, "the block size code 0")]
    [InlineData(0x1F, 0x08, true, "the sample rate code 15")]
    [InlineData(0x19, 0xB8, true, "the channel assignment code 11")]
    [InlineData(0x19, 0x06, true, "the bit depth code 3")]
    [InlineData(0x19, 0xB8, false, null)]
    public void SkippedBytesThatBeginWithAnInvalidHeaderNameTheField(int second, int third, bool isCrcRight, string? named)
    {
        byte[] header = [0xFF, 0xF8, (byte)second, (byte)third, 0x00];
        byte crc = FlacBuilder.Crc8(header);
        byte[] file = [.. FlacBuilder.Marker, .. FlacBuilder.Block(0, FlacBuilder.StreamInfo(16, 44100, 1, 16, 32), isLast: true), .. header, (byte)(isCrcRight ? crc : crc ^ 1),
            .. new byte[8], .. FlacBuilder.ConstantFrame(1, 16, 44100, 1, 16), .. FlacBuilder.ConstantFrame(2, 16, 44100, 1, 16)];

        Report report = Analyzer.CreateDefault().Analyze("header.flac", new MemoryStream(file));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.data-skipped");
        if (named is null)
        {
            Assert.DoesNotContain("frame header", finding.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(named, finding.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SkippedBytesThatStateABlockOf65536SamplesNameIt()
    {
        byte[] header = [0xFF, 0xF8, 0x79, 0x08, 0x00, 0xFF, 0xFF];
        byte[] file = [.. FlacBuilder.Marker, .. FlacBuilder.Block(0, FlacBuilder.StreamInfo(16, 44100, 1, 16, 16), isLast: true), .. header, FlacBuilder.Crc8(header),
            .. new byte[8], .. FlacBuilder.ConstantFrame(1, 16, 44100, 1, 16)];

        Report report = Analyzer.CreateDefault().Analyze("block.flac", new MemoryStream(file));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.data-skipped");
        Assert.Contains("a block of 65,536 samples", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "hold no frame; no frame follows them.")]
    [InlineData(2, "hold no frame; frames are found again after them.")]
    public void SkippedBytesSayWhetherAFrameFollows(int framesAfter, string said)
    {
        // With 1, the zeros close the file.
        byte[] first = FlacBuilder.ConstantFrame(0, 16, 44100, 1, 16);
        byte[] zeros = new byte[20];
        byte[] file = [.. FlacBuilder.Marker, .. FlacBuilder.Block(0, FlacBuilder.StreamInfo(16, 44100, 1, 16, 32), isLast: true), .. first, .. zeros,
            .. framesAfter == 2 ? FlacBuilder.ConstantFrame(1, 16, 44100, 1, 16) : []];

        Report report = Analyzer.CreateDefault().Analyze("end.flac", new MemoryStream(file));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.data-skipped");
        Assert.Contains(said, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFrameThatIsNotOverAfter16MebibytesIsSkipped()
    {
        byte[] head = FlacBuilder.Frame(0, 16, 44100, 1, 16, false, body =>
        {
            FlacBuilder.Bits(body, 0, 1);
            FlacBuilder.Bits(body, 9, 6);
            FlacBuilder.Bits(body, 0, 1);
            FlacBuilder.Bits(body, 0, 16);
            FlacBuilder.Bits(body, 0, 2);
            FlacBuilder.Bits(body, 0, 4);
            FlacBuilder.Bits(body, 0, 4);
        })[..14];
        byte[] file = [.. FlacBuilder.Marker, .. FlacBuilder.Block(0, FlacBuilder.StreamInfo(16, 44100, 1, 16, 16), isLast: true), .. head, .. new byte[(17 << 20)]];

        Report report = Analyzer.CreateDefault().Analyze("long.flac", new MemoryStream(file));

        // No frame follows within 16 MiB, so the walk that never ends is not a frame and the bytes are skipped.
        Assert.Contains(report.Findings, f => f.Code == "flac.data-skipped");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    private static Node OggFlacStream(Node root) => Find(root) ?? throw new InvalidOperationException("No FLAC stream in the tree.");

    private static Node? Find(Node node)
    {
        if (node.Children.Any(c => c.Name == "Mapping Header"))
        {
            return node;
        }

        return node.Children.Select(Find).FirstOrDefault(n => n is not null);
    }

    // A constant frame whose first subframe header says verbatim instead: the frame's header is intact, its subframes read past the end of the data.
    private static byte[] Overrunning(long number)
    {
        byte[] frame = FlacBuilder.ConstantFrame(number, 4096, 44100, 2, 16);
        frame[10] = 0x02;
        return frame;
    }

    // A damaged frame whose walk runs past the end of the file must not take the frames after it: they are found by searching.
    [Fact]
    public void ADamagedFrameThatRunsPastTheEndOfTheFileKeepsTheFramesAfterIt()
    {
        byte[] file = FlacBuilder.Concat(FlacBuilder.Marker, FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 4096 * 6), isLast: true),
            FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16), FlacBuilder.ConstantFrame(1, 4096, 44100, 2, 16), Overrunning(2),
            FlacBuilder.ConstantFrame(3, 4096, 44100, 2, 16), FlacBuilder.ConstantFrame(4, 4096, 44100, 2, 16), FlacBuilder.ConstantFrame(5, 4096, 44100, 2, 16));

        Report report = Analyzer.CreateDefault().Analyze("swallow.flac", new MemoryStream(file));

        Assert.DoesNotContain(report.Findings, f => f.Code is "flac.frame-cut" or "parse.failed");
        Assert.Contains(report.Findings, f => f.Code == "flac.subframe-invalid");
        Assert.Contains(report.Findings, f => f.Code == "flac.crc16-mismatch");
        Assert.Equal(4096L * 6, report.Streams.Single().Samples);
    }

    [Fact]
    public void AFrameThatReallyIsCutByTheEndOfTheFileStaysCut()
    {
        byte[] file = FlacBuilder.Concat(FlacBuilder.Marker, FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 4096 * 2), isLast: true),
            FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16), Overrunning(1));

        Report report = Analyzer.CreateDefault().Analyze("cut.flac", new MemoryStream(file));

        Assert.Contains(report.Findings, f => f.Code == "flac.frame-cut");
    }

    // RFC 9639, section 10.1: a packet is one frame, so a walk that overruns its packet is damaged syntax and the CRC-16 at the packet's end is compared.
    [Fact]
    public void AnOggPacketWhoseFrameOverrunsItIsUnreadableAndItsCrcIsCompared()
    {
        Report report = Analyzer.CreateDefault().Analyze("overrun.oga", new MemoryStream(OggFlac(frames:
            [FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16), Overrunning(1), FlacBuilder.ConstantFrame(2, 4096, 44100, 2, 16)])));

        Assert.DoesNotContain(report.Findings, f => f.Code is "flac.frame-cut" or "parse.failed");
        Assert.Contains(report.Findings, f => f.Code == "flac.subframe-invalid");
        Assert.Contains(report.Findings, f => f.Code == "flac.crc16-mismatch");
    }

    // The header packets past the 1,024th block are counted under one node, as in a native file, whatever their number.
    [Fact]
    public void OggHeaderPacketsPastTheCapAreCountedAndNotListed()
    {
        const int Headers = 3000;
        byte[] info = FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 4096 * 2), isLast: false);
        var ogg = new OggBuilder();
        ogg.Page(Serial, 0, 2, [0x7F, .. "FLAC"u8, 1, 0, 0, 0, .. "fLaC"u8, .. info]);
        for (int at = 0; at < Headers; at += 200)
        {
            int count = Math.Min(200, Headers - at);
            ogg.Page(Serial, 0, 0, [.. Enumerable.Range(at, count).Select(i => FlacBuilder.Block(1, [], isLast: i == Headers - 1))]);
        }

        ogg.Page(Serial, 4096, 0, FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16));
        ogg.Page(Serial, 8192, 4, FlacBuilder.ConstantFrame(1, 4096, 44100, 2, 16));

        Report report = Analyzer.CreateDefault().Analyze("headers.oga", new MemoryStream(ogg.Bytes));

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Node stream = OggFlacStream(report.Root);
        Node further = Assert.Single(stream.Children, c => c.Name == "Further Metadata Blocks");
        Assert.Equal(NodeValue.Integer(Headers + 1 - Encspect.Formats.Flac.Metadata.MaxListedBlocks, "blocks", "block"), further.Value);
        Assert.Equal(Encspect.Formats.Flac.Metadata.MaxListedBlocks, stream.Children.Count(c => c.Name == "Metadata Block"));
        Assert.Contains(report.Findings, f => f.Code == "flac.metadata-blocks-not-listed");
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
        TestFiles.CheckInsideParents(report.Root);
    }

    // Bytes after a frame in a packet are one finding with a count and one node, not a node for each packet.
    [Fact]
    public void TrailingBytesInManyOggPacketsAreOneFindingAndOneNode()
    {
        byte[][] frames = [.. Enumerable.Range(0, 300).Select(i => (byte[])[.. FlacBuilder.ConstantFrame(i, 4096, 44100, 2, 16), 1])];
        var ogg = new OggBuilder();
        byte[] info = FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 4096L * frames.Length), isLast: true);
        ogg.Page(Serial, 0, 2, [0x7F, .. "FLAC"u8, 1, 0, 0, 0, .. "fLaC"u8, .. info]);
        for (int at = 0; at < frames.Length; at += 100)
        {
            ogg.Page(Serial, 4096L * (at + 100), (byte)(at + 100 == frames.Length ? 4 : 0), frames[at..(at + 100)]);
        }

        Report report = Analyzer.CreateDefault().Analyze("trailing.oga", new MemoryStream(ogg.Bytes));

        Node stream = OggFlacStream(report.Root);
        Assert.Single(stream.Children, c => c.Name == "Trailing Data");
        Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.ogg-packet-trailing");
        Assert.Equal(300, finding.Count);
        Assert.Equal("Trailing Data", finding.Node!.Name);
    }

    // Bytes after a metadata block in a header packet, the mapping packet's included, are reported as after a frame.
    [Fact]
    public void BytesAfterAMetadataBlockInAHeaderPacketAreAFinding()
    {
        byte[] info = FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 4096 * 2), isLast: false);
        foreach (bool inMapping in new[] { true, false })
        {
            var ogg = new OggBuilder();
            ogg.Page(Serial, 0, 2, [0x7F, .. "FLAC"u8, 1, 0, 0, 0, .. "fLaC"u8, .. info, .. inMapping ? new byte[] { 9, 9, 9 } : []]);
            ogg.Page(Serial, 0, 0, [.. FlacBuilder.Block(1, [0, 0], isLast: true), .. inMapping ? [] : new byte[] { 7 }]);
            ogg.Page(Serial, 4096, 0, FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16));
            ogg.Page(Serial, 8192, 4, FlacBuilder.ConstantFrame(1, 4096, 44100, 2, 16));

            Report report = Analyzer.CreateDefault().Analyze("block.oga", new MemoryStream(ogg.Bytes));

            Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.ogg-packet-trailing");
            Assert.Contains("metadata block", finding.Message, StringComparison.Ordinal);
            Assert.NotNull(finding.Path);
        }
    }

    // A metadata block over the 1 MiB that is read, in a packet that spans pages, is a node over the whole block.
    [Theory]
    [InlineData(1, "padding")]
    [InlineData(3, "comment")]
    [InlineData(6, "picture")]
    public void AnOggMetadataBlockOverOneMebibyteIsOneNodeOverAllOfIt(int type, string kind)
    {
        byte[] data = new byte[(1 << 20) + 5000];
        byte[] body = kind switch
        {
            "comment" => [.. new byte[4], .. BitConverter.GetBytes(0), .. data],
            // Picture type 3, no MIME type, no description, 1x1, 8 bits, no palette, then the data.
            "picture" => [0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 8, 0, 0, 0, 0, .. BitConverter.GetBytes(data.Length).Reverse(), .. data],
            _ => data,
        };
        byte[] info = FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 4096 * 2), isLast: false);
        var ogg = new OggBuilder();
        ogg.Page(Serial, 0, 2, [0x7F, .. "FLAC"u8, 1, 0, 0, 0, .. "fLaC"u8, .. info]);
        ogg.SpanningPacket(Serial, FlacBuilder.Block(type, body, isLast: true), 0);
        ogg.Page(Serial, 4096, 0, FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16));
        ogg.Page(Serial, 8192, 4, FlacBuilder.ConstantFrame(1, 4096, 44100, 2, 16));

        Report report = Analyzer.CreateDefault().Analyze("big.oga", new MemoryStream(ogg.Bytes));

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Node stream = OggFlacStream(report.Root);
        Node block = stream.Children.Where(c => c.Name == "Metadata Block").ElementAt(1);
        Assert.True(block.Length > body.Length);
        Assert.NotNull(block.Ranges);
        Assert.Equal(block.Offset + block.Length, block.Ranges![^1].End);
        TestFiles.CheckInsideParents(report.Root);
    }

    // Pages the Ogg layer lost before the first frame are named as a cause of its starting above sample 0. A page that fails its CRC is not lost (its
    // packets are handed over), so the second page is taken out whole and the sequence numbers show the gap.
    [Fact]
    public void AFirstFrameAfterLostPagesIsNamedForBothCauses()
    {
        byte[] file = OggFlac();
        int page = 0;
        int at = -1;
        for (int i = 0; i + 4 <= file.Length && page < 2; i++)
        {
            if (file.AsSpan(i, 4).SequenceEqual("OggS"u8))
            {
                page++;
                at = i;
            }
        }

        int segments = file[at + 26];
        int length = 27 + segments + file.AsSpan(at + 27, segments).ToArray().Sum(b => b);
        file = [.. file[..at], .. file[(at + length)..]];

        Report report = Analyzer.CreateDefault().Analyze("lost.oga", new MemoryStream(file));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.first-sample-not-zero");
        Assert.Contains("lost", finding.Message, StringComparison.Ordinal);
        Assert.Contains("cut out", finding.Message, StringComparison.Ordinal);
    }

    // A frame packet that lacks only its CRC-16 bytes is damaged syntax in Ogg, where the pages that would cut a packet are dropped with it.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AnOggPacketThatLacksItsCrcIsUnreadableNotCut(int missing)
    {
        byte[] frame = FlacBuilder.ConstantFrame(1, 4096, 44100, 2, 16);
        Report report = Analyzer.CreateDefault().Analyze("short.oga", new MemoryStream(OggFlac(frames:
            [FlacBuilder.ConstantFrame(0, 4096, 44100, 2, 16), frame[..^missing], FlacBuilder.ConstantFrame(2, 4096, 44100, 2, 16)])));

        Assert.DoesNotContain(report.Findings, f => f.Code is "flac.frame-cut" or "parse.failed");
        Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.subframe-invalid");
        Assert.Contains("before the CRC-16", finding.Message, StringComparison.Ordinal);
    }

    // A frame whose subframes read but whose data ends before the CRC-16, with a chained frame inside its bytes: unreadable, as one that breaks the syntax.
    [Fact]
    public void ANativeFrameThatEndsBeforeItsCrcWithAFrameInsideItIsUnreadable()
    {
        byte[] inner = FlacBuilder.ConstantFrame(1, 16, 44100, 1, 16);
        byte[] outer = FlacBuilder.Frame(0, 16, 44100, 1, 16, false, body =>
        {
            FlacBuilder.Bits(body, 0, 1);
            FlacBuilder.Bits(body, 1, 6);
            FlacBuilder.Bits(body, 0, 1);
            foreach (byte b in new byte[32 - inner.Length].Concat(inner))
            {
                FlacBuilder.Bits(body, b, 8);
            }
        })[..^2];
        byte[] file = FlacBuilder.Concat(FlacBuilder.Marker, FlacBuilder.Block(0, FlacBuilder.StreamInfo(16, 44100, 1, 16, 32), isLast: true), outer);

        Report report = Analyzer.CreateDefault().Analyze("early.flac", new MemoryStream(file));

        Assert.DoesNotContain(report.Findings, f => f.Code is "flac.frame-cut" or "parse.failed");
        Finding finding = Assert.Single(report.Findings, f => f.Code == "flac.subframe-invalid");
        Assert.Contains("before the CRC-16", finding.Message, StringComparison.Ordinal);
    }

    // STREAMINFO states mono while the frames are stereo: after a damaged frame the search goes on with the layout of the last intact frame.
    [Fact]
    public void AFrameIsFoundAgainAfterDamageWhereStreamInfoStatesOtherChannelsThanTheFrames()
    {
        byte[][] frames = [.. Enumerable.Range(0, 4).Select(i => FlacBuilder.ConstantFrame(i, 256, 44100, 2, 16, i))];
        frames[2][0] = 0;
        byte[] file = FlacBuilder.Concat([FlacBuilder.Marker, FlacBuilder.Block(0, FlacBuilder.StreamInfo(256, 44100, 1, 16, 1024), isLast: true), .. frames]);

        Report report = Analyzer.CreateDefault().Analyze("damaged.flac", new MemoryStream(file));

        Assert.Single(report.Findings, f => f.Code == "flac.data-skipped");
        Assert.Equal(3, report.Streams.Single().Verification!.Checksums.Single(c => c.Name == "frame CRC-16").Stored);
    }

    private static byte[] Stereo(int number) => FlacBuilder.ConstantFrame(number, 256, 44100, 2, 16, number);

    private static byte[] Mono(int number) => FlacBuilder.ConstantFrame(number, 256, 44100, 1, 16, number);

    // A frame whose first subframe has a reserved type: the header reads, the frame does not.
    private static byte[] Unreadable(byte[] frame)
    {
        frame[10] = 0x04;
        return frame;
    }

    private static byte[] Damaged(byte[] frame)
    {
        frame[^1] ^= 1;
        return frame;
    }

    private static Report Analyze(params byte[][] parts) =>
        Analyzer.CreateDefault().Analyze("stream.flac", new MemoryStream(FlacBuilder.Concat(parts)), new AnalysisOptions { Decoding = new DecodeOptions() });

    // STREAMINFO is right and two frames in the middle are mono, the second of them damaged: the stereo frames after it are found again.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StreamInfosLayoutIsStillFoundAfterADamagedFrameOfAnotherOne(bool isUnreadable)
    {
        Func<byte[], byte[]> damage = isUnreadable ? Unreadable : Damaged;
        byte[] info = FlacBuilder.Block(0, FlacBuilder.StreamInfo(256, 44100, 2, 16, 2048), isLast: true);

        Report report = Analyze(FlacBuilder.Marker, info, Stereo(0), Stereo(1), Mono(2), damage(Mono(3)), Stereo(4), Stereo(5), Stereo(6), Stereo(7));

        Assert.Equal(8, report.Streams.Single().Verification!.Checksums.Single(c => c.Name == "frame CRC-16").Stored);
        Assert.DoesNotContain(report.Findings, f => f.Code == "flac.data-skipped");
    }

    [Fact]
    public void AMarkerlessStreamWhoseEveryByteIsReadIsVerifiedByItsFrameChecks()
    {
        Report report = Analyze(Stereo(0), Stereo(1), Stereo(2));

        Assert.True(report.Streams.Single().Verification!.IsVerified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStreamWithASkippedLastFrameIsNotVerified(bool isUnreadable)
    {
        byte[] last = Stereo(5);
        if (isUnreadable)
        {
            Unreadable(last);
        }
        else
        {
            last[0] = 0;
            last[1] = 0;
        }

        Report marker = Analyze(Stereo(0), Stereo(1), Stereo(2), Stereo(3), Stereo(4), last);
        Report unstated = Analyze(FlacBuilder.Marker, FlacBuilder.Block(0, FlacBuilder.StreamInfo(256, 44100, 2, 16, 0), isLast: true), Stereo(0), Stereo(1), last);

        Assert.All([marker, unstated], report =>
        {
            Assert.Contains(report.Findings, f => f.Code == "flac.data-skipped");
            Assert.Null(report.Streams.Single().Verification!.IsVerified);
        });
    }

    // Bytes that no frame or block accounts for: with no total and no MD5 stored, the frame checks alone would otherwise vouch for the stream.
    [Fact]
    public void AStreamWithBytesAfterATagInsideItIsNotVerified()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "flac", "built-seek-tag-between-frames.flac"));
        Span<byte> info = file.AsSpan(file.AsSpan().IndexOf("fLaC"u8) + 8);
        info[13] &= 0xF0;
        info[14..34].Clear();

        Report report = Analyze(file);

        Assert.Contains(report.Findings, f => f.Code == "flac.data-after-tag");
        StreamVerification verification = report.Streams.Single().Verification!;
        Assert.Null(verification.IsVerified);
        Assert.Contains("not every byte of the stream was read", VerificationText.Describe(verification));
    }

    [Fact]
    public void AStreamWithAFrameAfterAnotherInOnePacketIsNotVerified()
    {
        byte[] info = FlacBuilder.Block(0, FlacBuilder.StreamInfo(256, 44100, 2, 16, 0), isLast: true);
        byte[] first = [0x7F, .. "FLAC"u8, 1, 0, 0, 0, .. "fLaC"u8, .. info];

        Report report = Analyzer.CreateDefault().Analyze("two.oga", new MemoryStream(OggFlac(first: first, frames: [FlacBuilder.Concat(Stereo(0), Stereo(1))], granule: 256)),
            new AnalysisOptions { Decoding = new DecodeOptions() });

        Assert.Contains(report.Findings, f => f.Code == "flac.ogg-packet-trailing");
        Assert.Null(report.Streams.Single().Verification!.IsVerified);
    }

    // STREAMINFO says mono, the frames are stereo and the first is damaged: the layout is that of the first frame whose checksums hold.
    [Fact]
    public void TheLayoutIsThatOfTheFirstIntactFrameAndNotOfADamagedFirstOne()
    {
        byte[] info = [.. "fLaC"u8, .. FlacBuilder.Block(0, FlacBuilder.StreamInfo(256, 44100, 1, 16, 1024), isLast: true)];
        byte[] rate = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(rate, 44100);
        byte[] track = MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_FLAC"),
            MatroskaBuilder.Element(0x63A2, info), MatroskaBuilder.Element(0xE1, MatroskaBuilder.Element(0xB5, rate), MatroskaBuilder.Unsigned(0x9F, 2)));
        byte[][] blocks = [.. new[] { Damaged(Stereo(0)), Stereo(1), Stereo(2), Stereo(3) }.Select((frame, i) => MatroskaBuilder.SimpleBlock(1, i * 6, frame))];
        byte[] file = MatroskaBuilder.File(MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, track), MatroskaBuilder.Cluster(0, blocks));

        Report report = Analyzer.CreateDefault().Analyze("stream.mka", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions() });

        Assert.Equal(2, report.Streams.Single().Channels);
        Assert.Equal(1024, report.Streams.Single().Verification!.DecodedSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code is "matroska.channels-differ" or "flac.layout-changed");
    }
}
