using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The MPEG-2 extension bitstream (ISO/IEC 13818-3 2.5; docs/design/mpeg2-extension.md): the fixtures of tests/fixtures/mpeg-audio/extension, the file
// alone, and damaged pairs made from the Philips pair at 448 kbps over 384, whose extension frames are 192 bytes each.
public class ExtensionBitstreamTests
{
    private const string Folder = "mpeg-audio/extension";
    private const string Pair = "philips-448-384";
    private const int Frames = 16;
    private const int FrameBytes = 192;
    private const int BaseFrameBytes = 1152;

    public static TheoryData<string> Pairs => new() { "built-frame-sizes", "philips-448-384", "philips-384-192" };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void APairIsReadTogether(string name)
    {
        string file = $"{Folder}/{name}.mp2";
        Report report = Fixtures.AnalyzeMpeg(file);
        JsonElement manifest = Fixtures.LoadMpegManifest(file);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(manifest.GetProperty("extension").GetProperty("status").GetString(), ExtensionText.Word(stream.Extension!.Status));
        Assert.True(stream.Extension.IsUsed);
        Assert.Empty(stream.Extension.Problems);
        CompanionReport companion = Assert.Single(report.Companions);
        Assert.Equal(CompanionReport.Extension, companion.Role);
        Assert.Equal("Extension Bitstream", companion.Report.Root.Name);
        Node frames = Assert.Single(companion.Report.Root.Children);
        Assert.Equal(manifest.GetProperty("extension").GetProperty("frames").GetInt32(), frames.Children.Count);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("mpeg-audio.extension-", StringComparison.Ordinal)
            || f.Code is "mpeg-audio.multichannel-in-extension" or "mpeg-audio.multichannel-unverified");
        ChecksumTally crc = stream.Verification!.Checksums.Single(c => c.Name == "extension CRC-16");
        Assert.Equal((0, crc.Stored), (crc.Failed, crc.Checked));
    }

    // Every frame's multichannel side information continues in the extension at 384 kbps over 192: the fields past the break are in the companion's tree,
    // and the field the break cuts is in both.
    [Fact]
    public void FieldsPastTheBreakAreShownInTheExtensionsTree()
    {
        Report report = Fixtures.AnalyzeMpeg($"{Folder}/philips-384-192.mp2");

        Node frame = Fixtures.Resolve(report.Root, "MPEG Audio/Frame[0]").Single();
        Node first = report.Companions[0].Report.Root.Children[0].Children[0];
        Node continued = first.Children.Single(c => c.Name == "Extension Data").Children.Single(c => c.Name == "Multichannel");
        Assert.NotEmpty(Fixtures.Resolve(frame, "Multichannel/Header/HasLfe"));
        Assert.NotEmpty(Walk(continued));
        Assert.All(Walk(continued), n => Assert.True(n.Offset >= first.Offset + 5 && n.Offset + n.Length <= first.Offset + first.Length));
        Assert.All(Walk(frame), n => Assert.True(n.Offset + n.Length <= frame.Offset + frame.Length));
        Assert.Contains(report.Streams[0].Series, s => s.Name == "Extension Bitrate");
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void TheExtensionAloneIsListedAndChecked(string name)
    {
        string file = $"{Folder}/{name}-ext.ext";
        Report report = Fixtures.AnalyzeMpeg(file);
        JsonElement manifest = Fixtures.LoadMpegManifest(file);

        Assert.Equal("MPEG-2 Extension Bitstream", report.Root.Value!.ToString());
        Assert.Equal(manifest.GetProperty("findings").EnumerateArray().Select(f => f.GetString()!).Order(), report.Findings.Select(f => f.Code).Order());
        Assert.Equal(manifest.GetProperty("frames").GetInt32(), report.Root.Children.Single(c => c.Name == "Extension Frames").Children.Count);
        Assert.Equal(StreamKind.Other, Assert.Single(report.Streams).Kind);
    }

    [Theory]
    [InlineData("built-frame-sizes.mp2")]
    [InlineData("built-frame-sizes-ext.ext")]
    [InlineData("philips-448-384.mp2")]
    [InlineData("philips-384-192.mp2")]
    [InlineData("philips-448-384-ext.ext")]
    [InlineData("philips-384-192-ext.ext")]
    [InlineData("philips-392-384.mp2")]
    [InlineData("philips-392-384-ext.ext")]
    [InlineData("built-tagged-ext.ext")]
    [InlineData("built-front-cut.mp2")]
    [InlineData("built-multilingual.mp2")]
    [InlineData("built-multilingual-layer3.mp2")]
    [InlineData("philips-ml-1.mp2")]
    [InlineData("philips-ml-7.mp2")]
    [InlineData("philips-ml-7-ext.ext")]
    [InlineData("philips-ml-2-half.mp2")]
    [InlineData("philips-ml-2-441.mp2")]
    [InlineData("philips-ml-2-16.mp2")]
    public void ReportMatchesGoldenFile(string name)
    {
        string file = $"{Folder}/{name}";
        string actual = Fixtures.ToGoldenJson(file, Fixtures.AnalyzeMpeg(file));
        string path = Fixtures.MpegCompanion(file, ".report.json");

        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
        }

        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    public static TheoryData<string, ExtensionStatus, bool, string[]> Damaged => new()
    {
        // A flipped bit the extension CRC covers: the pair is still read.
        { "crc-reach", ExtensionStatus.Inconsistent, true, ["mpeg-audio.extension-crc-mismatch"] },
        // A flipped bit past what the CRC covers: nothing can tell.
        { "past-crc", ExtensionStatus.Consistent, true, [] },
        // A destroyed sync word leaves a gap of one frame, which is counted.
        { "sync", ExtensionStatus.Inconsistent, true, ["mpeg-audio.extension-frames-missing", "mpeg-audio.extension-junk"] },
        // Bytes between two frames that are no whole frames: nothing after them is paired.
        { "junk", ExtensionStatus.Inconsistent, true, ["mpeg-audio.extension-frames-missing", "mpeg-audio.extension-junk"] },
        { "junk-early", ExtensionStatus.Inconsistent, false, ["mpeg-audio.extension-mismatch"] },
        { "cut", ExtensionStatus.Inconsistent, true, ["mpeg-audio.extension-truncated"] },
        { "fewer", ExtensionStatus.Inconsistent, true, ["mpeg-audio.extension-frames-missing"] },
        { "left-over", ExtensionStatus.Inconsistent, true, ["mpeg-audio.extension-frames-left"] },
        // A lost base frame and its extension frame are passed over together.
        { "base-gap", ExtensionStatus.Consistent, true, [] },
        { "empty", ExtensionStatus.Inconsistent, false, ["mpeg-audio.extension-mismatch"] },
        { "other", ExtensionStatus.Inconsistent, false, ["mpeg-audio.extension-mismatch"] },
        { "zeros", ExtensionStatus.Inconsistent, false, ["mpeg-audio.extension-mismatch"] },
    };

    [Theory]
    [MemberData(nameof(Damaged))]
    public void DamagedPairs(string kind, ExtensionStatus status, bool isUsed, string[] codes)
    {
        byte[] main = File.ReadAllBytes(PathOf($"{Pair}.mp2"));
        byte[] extension = File.ReadAllBytes(PathOf($"{Pair}-ext.ext"));
        switch (kind)
        {
            case "crc-reach":
                extension[(5 * FrameBytes) + 8] ^= 0x10;
                break;
            case "past-crc":
                extension[(5 * FrameBytes) + 100] ^= 0x10;
                break;
            case "sync":
                extension[9 * FrameBytes] = 0;
                break;
            case "junk":
                extension = [.. extension[..(9 * FrameBytes)], .. new byte[100], .. extension[(9 * FrameBytes)..]];
                break;
            case "junk-early":
                extension = [.. extension[..(2 * FrameBytes)], .. new byte[100], .. extension[(2 * FrameBytes)..]];
                break;
            case "cut":
                extension = extension[..^50];
                break;
            case "fewer":
                extension = extension[..(12 * FrameBytes)];
                break;
            case "left-over":
                extension = [.. extension, .. extension[..(2 * FrameBytes)]];
                break;
            case "base-gap":
                main.AsSpan(7 * BaseFrameBytes, 4).Clear();
                break;
            case "empty":
                extension = [];
                break;
            case "other":
                // Another stream's extension, too short for this one's data. A longer one can pass every check where the side information ends in the base frame.
                main = File.ReadAllBytes(PathOf("philips-384-192.mp2"));
                break;
            case "zeros":
                extension = new byte[4000];
                break;
        }

        Report report = Analyze(main, extension);

        ExtensionPairing pairing = report.Streams[0].Extension!;
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal(codes.Order(), report.Findings.Select(f => f.Code).Where(c => c.StartsWith("mpeg-audio.extension-", StringComparison.Ordinal)).Distinct().Order());
        Assert.Equal((status, isUsed), (pairing.Status, pairing.IsUsed));
    }

    // The base file damaged: what comes before the first frame, gaps whose frames can or cannot be counted, and frames cut or removed. 384 kbps over 192 has
    // base frames of 576 bytes, 448 over 384 of 1,152, and a stream of the first eight of one and the last eight of the other is a stream of two bitrates.
    public static TheoryData<string, ExtensionStatus, bool, ExtensionProblemKind[]> DamagedBase => new()
    {
        { "cut-last", ExtensionStatus.Consistent, true, [] },
        { "no-multichannel-data", ExtensionStatus.Consistent, true, [] },
        { "front-cut-inside", ExtensionStatus.Inconsistent, false, [ExtensionProblemKind.PairingLost] },
        { "front-junk", ExtensionStatus.Inconsistent, false, [ExtensionProblemKind.PairingLost] },
        // All-zero bytes are padding: the zeroed first frame leaves one extension frame over.
        { "front-zeros", ExtensionStatus.Inconsistent, true, [ExtensionProblemKind.FramesLeft] },
        { "front-padding", ExtensionStatus.Consistent, true, [] },
        { "front-cut-whole", ExtensionStatus.Inconsistent, true, [ExtensionProblemKind.FramesLeft] },
        { "middle-removed", ExtensionStatus.Inconsistent, true, [ExtensionProblemKind.FramesLeft] },
        { "extension-removed", ExtensionStatus.Inconsistent, true, [ExtensionProblemKind.FramesShort] },
        { "two-bitrates", ExtensionStatus.Consistent, true, [] },
        { "two-bitrates-lost", ExtensionStatus.Inconsistent, true, [ExtensionProblemKind.PairingLost] },
    };

    [Theory]
    [MemberData(nameof(DamagedBase))]
    public void DamagedBaseFiles(string kind, ExtensionStatus status, bool isUsed, ExtensionProblemKind[] problems)
    {
        byte[] main = File.ReadAllBytes(PathOf($"{Pair}.mp2"));
        byte[] extension = File.ReadAllBytes(PathOf($"{Pair}-ext.ext"));
        byte[] low = File.ReadAllBytes(PathOf("philips-384-192.mp2"));
        byte[] lowExtension = File.ReadAllBytes(PathOf("philips-384-192-ext.ext"));
        const int low8 = 8 * BaseFrameBytes / 2;
        switch (kind)
        {
            case "cut-last":
                main = main[..^600];
                break;
            case "no-multichannel-data":
                main.AsSpan((5 * BaseFrameBytes) + 4, 36).Fill(0xFF);
                break;
            case "front-cut-inside":
                main = main[(BaseFrameBytes / 2)..];
                break;
            case "front-junk":
                main = [.. Enumerable.Repeat((byte)0x55, BaseFrameBytes), .. main];
                break;
            case "front-zeros":
                main.AsSpan(0, BaseFrameBytes).Clear();
                break;
            case "front-padding":
                main = [.. new byte[4096], .. main];
                break;
            case "front-cut-whole":
                main = main[BaseFrameBytes..];
                break;
            case "middle-removed":
                main = [.. main[..(6 * BaseFrameBytes)], .. main[(7 * BaseFrameBytes)..]];
                break;
            case "extension-removed":
                extension = [.. extension[..(4 * FrameBytes)], .. extension[(5 * FrameBytes)..]];
                break;
            case "two-bitrates":
            case "two-bitrates-lost":
                byte[] high = main[(8 * BaseFrameBytes)..];
                if (kind == "two-bitrates-lost")
                {
                    // The first 1,152-byte frame destroyed: it could be one frame of 1,152 bytes or two of 576.
                    high.AsSpan(0, BaseFrameBytes).Fill(0x01);
                }

                main = [.. low[..low8], .. high];
                extension = [.. lowExtension[..ExtensionBytes(lowExtension, 8)], .. extension[(8 * FrameBytes)..]];
                break;
        }

        Report report = Analyze(main, extension);

        ExtensionPairing pairing = report.Streams[0].Extension!;
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal(problems, pairing.Problems.Select(p => p.Kind));
        Assert.Equal((status, isUsed), (pairing.Status, pairing.IsUsed));
    }

    // Philips' pair of 24-byte extension frames: the data end before the 128 bits the CRC covers, and the encoder covers them all.
    [Fact]
    public void TheExtensionCrcCoversTheBitsPastTheEndOfTheData()
    {
        Report report = Analyze(File.ReadAllBytes(PathOf("philips-392-384.mp2")), File.ReadAllBytes(PathOf("philips-392-384-ext.ext")));

        Assert.Equal(ExtensionStatus.Consistent, report.Streams[0].Extension!.Status);
        Assert.Equal((16L, 0L), report.Streams[0].Verification!.Checksums.Where(c => c.Name.Contains("extension", StringComparison.OrdinalIgnoreCase)).Select(c => (c.Checked, c.Failed)).Single());
        Assert.Equal(24 * 16, new FileInfo(PathOf("philips-392-384-ext.ext")).Length);
    }

    // A long pair with a bad start is the stream's own: the probe looks past it, and the rule of half keeps it.
    [Theory]
    [InlineData("damaged-side-information", 40)]
    [InlineData("no-multichannel-data", 100)]
    public void ALongPairWithABadStartIsUsed(string kind, int bad)
    {
        byte[] main = [.. Enumerable.Repeat(File.ReadAllBytes(PathOf($"{Pair}.mp2")), 20).SelectMany(b => b)];
        byte[] extension = [.. Enumerable.Repeat(File.ReadAllBytes(PathOf($"{Pair}-ext.ext")), 20).SelectMany(b => b)];
        Report whole = Analyzer.CreateDefault().Analyze($"{Pair}.mp2", new MemoryStream(File.ReadAllBytes(PathOf($"{Pair}.mp2"))));
        for (int i = 0; i < bad; i++)
        {
            // The multichannel header follows the base frame's samples; these positions break its CRC, or take all of it away.
            Span<byte> frame = main.AsSpan(i * BaseFrameBytes, BaseFrameBytes);
            if (kind == "no-multichannel-data")
            {
                frame[4..40].Fill(0xFF);
            }
            else
            {
                Node multichannel = Fixtures.Resolve(whole.Root, $"MPEG Audio/Frame[{i % Frames}]/Multichannel").Single();
                frame[(int)(multichannel.Offset % BaseFrameBytes) + 3] ^= 0x55;
            }
        }

        Report report = Analyze(main, extension);

        Assert.True(report.Streams[0].Extension!.IsUsed, ExtensionText.Describe(report.Streams[0].Extension!));
    }

    // The finding of a missing file counts the frames that are lost to it, where all others are decoded to every main channel.
    [Theory]
    [InlineData("mc-in-extension", "except in 2 frames")]
    [InlineData("mc-ancillary-overflow", "except in 1 frame ")]
    public void AMissingFileNamesTheFramesItCosts(string name, string words)
    {
        byte[] main = File.ReadAllBytes(PathOf($"../layer2/{name}.mp2"));

        Report report = Analyzer.CreateDefault().Analyze($"{name}.mp2", new MemoryStream(main), new AnalysisOptions { Companions = CompanionSource.From(_ => null) });

        Assert.Contains(words, Assert.Single(report.Findings, f => f.Code == "mpeg-audio.extension-missing").Message);
    }

    // Pairs that may be shifted are not decoded from; where every frame's data fit its base frame, all channels are decoded all the same.
    [Theory]
    [InlineData("philips-392-384", 6, "all main channels are decoded from the base frames alone")]
    [InlineData("philips-448-384", 2, "decoded as its stereo base alone")]
    public void PairsThatMayBeShiftedKeepWhatTheBaseFramesHold(string name, int channels, string words)
    {
        byte[] main = File.ReadAllBytes(PathOf($"{name}.mp2"));
        byte[] extension = File.ReadAllBytes(PathOf($"{name}-ext.ext"));
        int frame = extension.Length / Frames;
        extension = [.. extension[..(5 * frame)], .. extension[(6 * frame)..]];
        var sink = new VorbisStreams.RecordingSink();

        Report report = Analyzer.CreateDefault().Analyze($"{name}.mp2", new MemoryStream(main), new AnalysisOptions
        {
            Companions = CompanionSource.From(_ => new MemoryStream(extension)),
            Decoding = new DecodeOptions { Output = _ => sink },
        });

        Assert.Equal(channels, sink.Blocks[0].Channels.Length);
        Assert.Contains(words, Assert.Single(report.Findings, f => f.Code == "mpeg-audio.extension-frames-missing").Message, StringComparison.Ordinal);
    }

    // An unused file says why.
    [Theory]
    [InlineData("ends-early", ExtensionProblemKind.FramesShort, "ends early")]
    [InlineData("long-hole", ExtensionProblemKind.FramesShort, "more than 1 MiB without a frame")]
    [InlineData("first-frame-destroyed", ExtensionProblemKind.PairingLost, "before its first one")]
    [InlineData("foreign", ExtensionProblemKind.Mismatch, "fits")]
    public void AnUnusedFileSaysWhy(string kind, ExtensionProblemKind problem, string words)
    {
        byte[] main = File.ReadAllBytes(PathOf($"{Pair}.mp2"));
        byte[] extension = File.ReadAllBytes(PathOf($"{Pair}-ext.ext"));
        switch (kind)
        {
            case "ends-early":
                extension = extension[..(5 * FrameBytes)];
                break;
            case "long-hole":
                // The rest of the file follows the hole, so it does not end early.
                extension = [.. extension[..(5 * FrameBytes)], .. new byte[2 << 20], .. extension[(5 * FrameBytes)..]];
                break;
            case "first-frame-destroyed":
                extension[0] = 0;
                break;
            case "foreign":
                extension = File.ReadAllBytes(PathOf("built-frame-sizes-ext.ext"));
                break;
        }

        Report report = Analyze(main, extension);

        ExtensionPairing pairing = report.Streams[0].Extension!;
        Assert.False(pairing.IsUsed);
        Assert.Equal(problem, Assert.Single(pairing.Problems).Kind);
        Assert.Contains(words, Assert.Single(report.Findings, f => f.Code == "mpeg-audio.extension-mismatch").Message, StringComparison.Ordinal);
    }

    // Ancillary data that are no multichannel extension never cause a lookup, whatever the second file beside the stream holds.
    [Theory]
    [InlineData("random")]
    [InlineData("ones")]
    [InlineData("alternating")]
    [InlineData("text")]
    public void AnOrdinaryStreamAsksForNoFile(string filling)
    {
        byte[] main = File.ReadAllBytes(PathOf($"{Pair}.mp2"));
        Report whole = Analyzer.CreateDefault().Analyze($"{Pair}.mp2", new MemoryStream(main));
        var random = new Random(7);
        for (int i = 0; i < Frames; i++)
        {
            Node multichannel = Fixtures.Resolve(whole.Root, $"MPEG Audio/Frame[{i}]/Multichannel").Single();
            Span<byte> ancillary = main.AsSpan((int)multichannel.Offset + 1, ((i + 1) * BaseFrameBytes) - (int)multichannel.Offset - 1);
            switch (filling)
            {
                case "random":
                    random.NextBytes(ancillary);
                    break;
                case "ones":
                    ancillary.Fill(0xFF);
                    break;
                case "alternating":
                    ancillary.Fill(0xAA);
                    break;
                case "text":
                    for (int k = 0; k < ancillary.Length; k++)
                    {
                        ancillary[k] = (byte)"Encoder stuffing \u0080"[k % 18];
                    }

                    break;
            }
        }

        int asked = 0;
        Report report = Analyzer.CreateDefault().Analyze($"{Pair}.mp2", new MemoryStream(main), new AnalysisOptions
        {
            Companions = CompanionSource.From(_ =>
            {
                asked++;
                return new MemoryStream(File.ReadAllBytes(PathOf($"{Pair}-ext.ext")));
            }),
        });

        Assert.Equal(0, asked);
        Assert.Null(report.Streams[0].Extension);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("mpeg-audio.extension-", StringComparison.Ordinal));
    }

    [Fact]
    public void LaterStreamsThatAnnounceAnExtensionSayWhyTheyHaveNone()
    {
        byte[] main = File.ReadAllBytes(PathOf($"{Pair}.mp2"));
        byte[] between = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "layer2", "external-mctoolame-2-1.mp2"));
        byte[] two = [.. main, .. between, .. main];
        byte[] extension = File.ReadAllBytes(PathOf($"{Pair}-ext.ext"));

        Report with = Analyze(two, extension);
        Report without = Analyzer.CreateDefault().Analyze("two.mp2", new MemoryStream(two), new AnalysisOptions { Companions = CompanionSource.From(_ => null) });

        Assert.Equal([ExtensionStatus.Consistent, ExtensionStatus.Unchecked], with.Streams.Where(s => s.Extension is not null).Select(s => s.Extension!.Status));
        Assert.Equal([ExtensionStatus.Missing, ExtensionStatus.Missing], without.Streams.Where(s => s.Extension is not null).Select(s => s.Extension!.Status));
    }

    // A file of another stream is read as far as its first frames show, however long it is.
    [Theory]
    [InlineData("zeros")]
    [InlineData("headers")]
    public void ALongForeignFileIsNotReadWhole(string kind)
    {
        byte[] main = File.ReadAllBytes(PathOf($"{Pair}.mp2"));
        byte[] built = File.ReadAllBytes(PathOf("built-frame-sizes-ext.ext"));
        byte[] extension = kind == "zeros" ? new byte[4 << 20] : [.. Enumerable.Range(0, 100_000).SelectMany(_ => built[..5])];

        Report report = Analyze(main, extension);

        Report companion = Assert.Single(report.Companions).Report;
        Assert.Contains(companion.Root.Children, c => c.Name == "Unread Bytes");
        Assert.All(companion.Root.Children.Where(c => c.Name == "Extension Frames"), c => Assert.True(c.Children.Count <= (2 * Frames) + 64));
    }

    private static int ExtensionBytes(byte[] extension, int frames)
    {
        int at = 0;
        for (int i = 0; i < frames; i++)
        {
            at += ((extension[at + 3] & 0x0F) << 7) | (extension[at + 4] >> 1);
        }

        return at;
    }

    [Fact]
    public void WithoutTheFileTheStreamSaysSo()
    {
        byte[] main = File.ReadAllBytes(PathOf($"{Pair}.mp2"));

        Report missing = Analyzer.CreateDefault().Analyze($"{Pair}.mp2", new MemoryStream(main), new AnalysisOptions { Companions = CompanionSource.From(_ => null) });
        Report stream = Analyzer.CreateDefault().Analyze($"{Pair}.mp2", new MemoryStream(main));

        var closed = new MemoryStream();
        closed.Dispose();
        Report unreadable = Analyzer.CreateDefault().Analyze($"{Pair}.mp2", new MemoryStream(main), new AnalysisOptions { Companions = CompanionSource.From(_ => closed) });

        Assert.Contains(unreadable.Findings, f => f.Code == "mpeg-audio.extension-unreadable");
        Assert.Equal(ExtensionStatus.Missing, missing.Streams[0].Extension!.Status);
        Assert.Contains(missing.Findings, f => f.Code == "mpeg-audio.extension-missing");
        Assert.Equal(ExtensionStatus.Unchecked, stream.Streams[0].Extension!.Status);
        Assert.Contains(stream.Findings, f => f.Code == "mpeg-audio.extension-unchecked");
        Assert.Contains("Extension bitstream: missing", Text(missing), StringComparison.Ordinal);
    }

    // Damage anywhere in either file is a finding, never an exception.
    [Fact]
    public void RandomDamageNeverFailsTheParsers()
    {
        byte[] main = File.ReadAllBytes(PathOf($"{Pair}.mp2"));
        byte[] extension = File.ReadAllBytes(PathOf($"{Pair}-ext.ext"));
        var random = new Random(1234);
        for (int round = 0; round < 200; round++)
        {
            byte[] a = (byte[])main.Clone();
            byte[] b = (byte[])extension.Clone();
            byte[] target = round % 2 == 0 ? a : b;
            for (int i = 0; i < 1 + (round % 7); i++)
            {
                target[random.Next(target.Length)] ^= (byte)(1 << random.Next(8));
            }

            if (round % 5 == 0)
            {
                b = b[..random.Next(b.Length)];
            }

            foreach (Report report in new[] { Analyze(a, b), Analyzer.CreateDefault().Analyze("x.ext", new MemoryStream(b)) })
            {
                Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
                Assert.All(report.Companions.SelectMany(c => c.Report.Findings), f => Assert.NotEqual("parse.failed", f.Code));
                _ = Text(report);
            }
        }
    }

    private static string Text(Report report)
    {
        using var writer = new StringWriter();
        ReportTextWriter.Write(report, writer, showOffsets: false);
        return writer.ToString();
    }

    private static Report Analyze(byte[] main, byte[] extension) =>
        Analyzer.CreateDefault().Analyze($"{Pair}.mp2", new MemoryStream(main), new AnalysisOptions { Companions = CompanionSource.From(_ => new MemoryStream(extension)) });

    private static string PathOf(string name) => Path.Combine(Fixtures.FixtureDirectory, Folder, name);

    private static IEnumerable<Node> Walk(Node node)
    {
        foreach (Node child in node.Children)
        {
            yield return child;
            foreach (Node below in Walk(child))
            {
                yield return below;
            }
        }
    }
}
