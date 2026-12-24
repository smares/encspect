using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The frame around MP3 Surround's data (docs/formats/mpeg-audio.md, "MP3 Surround elements"): the elements of the encoder's four files, and the fixtures derived
// from one of them.
public class Mp3SurroundTests
{
    private static readonly string[] EncoderFiles = ["cbr", "ofl", "vbr", "vbr-ofl"];

    public static TheoryData<string> Encoded => [.. EncoderFiles];

    public static TheoryData<string> Derived => ["element-crc-changed", "element-length-past-frame", "element-sync-changed", "element-cut"];

    [Theory]
    [MemberData(nameof(Encoded))]
    public void Every_element_of_the_encoders_files_is_read_and_its_crc_holds(string name)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/external-fhg-surround-{name}.mp3");

        ChecksumTally tally = Tally(report);
        Assert.Equal((22L, 22L, 0L), (tally.Stored, tally.Checked, tally.Failed));
        Node[] elements = Elements(report);
        Assert.Equal(22, elements.Length);
        Assert.All(elements, e => Assert.Equal(
            ["Sync Pattern", "Element Length", "Element CRC", "Spatial Data"],
            e.Children.Select(c => c.Name)));
        Assert.DoesNotContain(report.Findings, f => f.Severity != Severity.Info);
        Assert.Contains("Only the stereo downmix is decoded", Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround").Message);
    }

    [Fact]
    public void The_size_series_and_rate_leave_out_the_padding()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/external-fhg-surround-cbr.mp3");

        StreamInfo stream = Assert.Single(report.Streams);
        Series size = stream.Series.Single(s => s.Name == "Surround Data Size");
        Assert.Equal(22, size.Values.Length);
        Assert.Equal(29, size.Values.Span[0]);
        Assert.Contains(stream.Series, s => s.Name == "Surround Data Size Over Time");
        Node rate = Find(report.Root, "Surround Data Rate").Single();
        Assert.StartsWith("15674 bit/s", rate.Value!.ToString());
    }

    [Theory]
    [MemberData(nameof(Derived))]
    public void The_report_matches_the_golden_file(string name)
    {
        string fixture = $"mpeg-audio/mp3-surround/{name}.mp3";
        string actual = Fixtures.ToGoldenJson(fixture, Fixtures.AnalyzeMpeg(fixture));
        string path = Fixtures.MpegCompanion(fixture, ".report.json");

        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    // Two streams in one region, the first with five failed CRCs: each has its own elements, tally and size series, and the region's statistics count both.
    [Fact]
    public void Two_joined_streams_keep_their_own_figures()
    {
        byte[] first =
        [
            .. SurroundBuilder.Frames(17, SurroundBuilder.Element()),
            .. SurroundBuilder.Frames(5, SurroundBuilder.Element(hasRightCrc: false)),
        ];
        byte[] data = [.. first, .. SurroundBuilder.Frames(60, SurroundBuilder.Element(40), is48Khz: true)];

        Report report = Analyze(data);

        Assert.Equal(2, report.Streams.Count);
        Assert.Equal(
            [(22L, 22L, 5L), (60L, 60L, 0L)],
            report.Streams.Select(s => s.Verification!.Checksums.Single(c => c.Name == "MP3 Surround CRC-12")).Select(t => (t.Stored, t.Checked, t.Failed)));
        Assert.Equal([22, 60], report.Streams.Select(s => s.Series.Single(x => x.Name == "Surround Data Size").Values.Length));
        Assert.Equal("82 frames", Find(report.Root, "Surround Frames").Single().Value!.ToString());
        Assert.Equal("5 elements", Find(report.Root, "Failed Surround Checksums").Single().Value!.ToString());
    }

    // The signature alone (every first byte keeps 0xCF, every second 0x30), and filler that has those bits too, name nothing.
    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFF })]
    [InlineData(new byte[] { 0xEF, 0xBF })]
    [InlineData(new byte[] { 0xDF, 0x7F })]
    public void Filler_with_the_signatures_bits_names_nothing(byte[] filler)
    {
        AssertNotNamed(Analyze(SurroundBuilder.Frames(300, filler)));
    }

    [Fact]
    public void The_signature_without_elements_names_nothing() => AssertNotNamed(Fixtures.AnalyzeMpeg("mpeg-audio/layer3/mp3-surround-signature.mp3"));

    // Eight elements with a right CRC-12 name the stream whatever their share; the other frames are one finding.
    [Fact]
    public void Eight_verified_elements_name_the_stream_in_any_share()
    {
        byte[] data = [.. SurroundBuilder.Frames(8, SurroundBuilder.Element()), .. SurroundBuilder.Frames(92, [])];

        Report report = Analyze(data);

        Finding missing = Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-element-missing");
        Assert.StartsWith("92 frames have no MP3 Surround element", missing.Message);
        Assert.Equal("92 frames (92.0%)", Find(report.Root, "Without Surround data").Single().Value!.ToString());
    }

    [Fact]
    public void Markers_and_lengths_in_most_segments_name_the_stream_though_no_crc_holds()
    {
        byte[] data = [.. SurroundBuilder.Frames(20, SurroundBuilder.Element(hasRightCrc: false))];

        Report report = Analyze(data);

        Assert.Contains("laid out in a way the analyzer does not know", Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-crc-mismatch").Message);
        Assert.Equal(20, Elements(report).Length);
        Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround");
    }

    [Fact]
    public void Markers_in_few_segments_without_a_right_crc_name_nothing()
    {
        byte[] data = [.. SurroundBuilder.Frames(20, SurroundBuilder.Element(hasRightCrc: false)), .. SurroundBuilder.Frames(20, [])];

        AssertNotNamed(Analyze(data));
    }

    private static Report Analyze(byte[] data) => Analyzer.CreateDefault().Analyze("surround.mp3", new MemoryStream(data));

    private static void AssertNotNamed(Report report)
    {
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("mpeg-audio.mp3-surround", StringComparison.Ordinal));
        Assert.Empty(Find(report.Root, "Surround Elements"));
        Assert.Empty(Find(report.Root, "Enhancement"));
    }

    [Theory]
    [InlineData("element-crc-changed", "mpeg-audio.mp3-surround-crc-mismatch")]
    [InlineData("element-length-past-frame", "mpeg-audio.mp3-surround-element-length")]
    public void The_kind_of_damage_is_named(string name, string code)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3-surround/{name}.mp3");

        Assert.Contains(report.Findings, f => f.Code == code);
    }

    [Theory]
    [MemberData(nameof(Derived))]
    public void The_damage_is_found(string name)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3-surround", name + ".expected.json");
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(path));
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3-surround/{name}.mp3");

        string[] expected = [.. manifest.RootElement.GetProperty("findings").EnumerateArray().Select(e => e.GetString()!)];
        Assert.Equal(expected, report.Findings.Where(f => f.Severity != Severity.Info).Select(f => f.Code));
        Assert.Equal(manifest.RootElement.GetProperty("elements").GetInt32(), Elements(report).Length);
    }

    [Fact]
    public void A_failed_crc_is_counted_and_an_unchecked_element_is_stored_but_not_checked()
    {
        ChecksumTally failed = Tally(Fixtures.AnalyzeMpeg("mpeg-audio/mp3-surround/element-crc-changed.mp3"));
        Assert.Equal((22L, 22L, 1L), (failed.Stored, failed.Checked, failed.Failed));

        ChecksumTally length = Tally(Fixtures.AnalyzeMpeg("mpeg-audio/mp3-surround/element-length-past-frame.mp3"));
        Assert.Equal((22L, 21L, 0L), (length.Stored, length.Checked, length.Failed));
    }

    private static ChecksumTally Tally(Report report) => Assert.Single(report.Streams).Verification!.Checksums.Single(c => c.Name == "MP3 Surround CRC-12");

    private static Node[] Elements(Report report) => [.. Find(report.Root, "Surround Elements").Single().Children];

    private static IEnumerable<Node> Find(Node node, string name) =>
        (node.Name == name ? [node] : Enumerable.Empty<Node>()).Concat(node.Children.Where(c => c.Name != "Frame").SelectMany(c => Find(c, name)));
}
