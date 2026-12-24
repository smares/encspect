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

    public static TheoryData<string> Pairs => new() { "crafted-frame-sizes", "philips-448-384", "philips-384-192" };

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

        Assert.Equal("MPEG-2 extension bitstream", report.Root.Value!.ToString());
        Assert.Equal(manifest.GetProperty("findings").EnumerateArray().Select(f => f.GetString()!).Order(), report.Findings.Select(f => f.Code).Order());
        Assert.Equal(manifest.GetProperty("frames").GetInt32(), report.Root.Children.Single(c => c.Name == "Extension Frames").Children.Count);
        Assert.Equal(StreamKind.Other, Assert.Single(report.Streams).Kind);
    }

    [Theory]
    [InlineData("crafted-frame-sizes.mp2")]
    [InlineData("crafted-frame-sizes-ext.ext")]
    [InlineData("philips-448-384.mp2")]
    [InlineData("philips-384-192.mp2")]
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
