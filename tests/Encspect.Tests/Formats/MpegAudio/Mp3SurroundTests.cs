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

    // The files Fraunhofer's encoder 1.5 wrote from the signals of make_mp3_surround_encoder_fixtures.py.
    public static TheoryData<string> Signals =>
        ["external-fhg-moving-voices", "external-fhg-moving-voices-48k-vbr", "external-fhg-channels-in-turn", "external-fhg-quiet-tones", "external-fhg-noise-bursts", "external-fhg-lfe-sweep", "external-fhg-coherence-pairs"];

    public static TheoryData<string> Derived => ["element-crc-changed", "element-length-past-frame", "element-sync-changed", "element-cut"];

    public static TheoryData<string> Converted =>
        ["external-mp3sx-fhg-cbr128-gaps", "external-mp3sx-lame-cbr128-levels", "external-mp3sx-fhg-vbr-vbri", "external-mp3sx-lame-cbr192-info-gaps", "external-mp3sx-lame-v2-xing"];

    [Theory]
    [MemberData(nameof(Encoded))]
    public void Every_element_of_the_encoders_files_is_read_and_its_crc_holds(string name)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/external-fhg-surround-{name}.mp3");

        ChecksumTally tally = Tally(report);
        Assert.Equal((22L, 22L, 0L), (tally.Stored, tally.Checked, tally.Failed));
        Node[] elements = Elements(report);
        Assert.Equal(22, elements.Length);
        Assert.All(elements, e =>
        {
            Assert.Equal(["Sync Pattern", "Element Length", "Element CRC"], e.Children.Take(3).Select(c => c.Name));
            Assert.Contains(e.Children, c => c.Name == "Parameter Block");
        });
        Assert.DoesNotContain(report.Findings, f => f.Severity != Severity.Info);
        Assert.Contains("They are decoded and measured here", Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround").Message);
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
        Assert.StartsWith("15674 bit/s", Fixtures.Plain(rate.Value!.ToString()));
    }

    // The levels of one converter file's first element, stated in its manifest: no golden holds them, since they are nodes of the frames, which the goldens hide.
    [Fact]
    public void The_first_elements_levels_of_a_converters_file_are_the_manifests()
    {
        const string Name = "external-mp3sx-lame-v2-xing";
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3-surround", $"{Name}.expected.json")));

        Node first = Elements(Fixtures.AnalyzeMpeg($"mpeg-audio/mp3-surround/{Name}.mp3"))[0];

        Node block = first.Children.Single(c => c.Name == "Parameter Block");
        foreach (JsonProperty channel in manifest.RootElement.GetProperty("first_element_levels").EnumerateObject())
        {
            Node levels = block.Children.Single(c => c.Name == $"Level Differences, {channel.Name}");
            Assert.Equal(channel.Value.EnumerateArray().Select(v => v.GetString()), levels.Children.Select(c => c.Value!.ToString()));
        }
    }

    // The files of Fraunhofer's MP3 SX converter: version 2 with its default gain and a flag of the converter's own in every element.
    [Theory]
    [MemberData(nameof(Converted))]
    public void Every_element_of_the_converters_files_is_read_and_carries_its_flag(string name)
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3-surround", $"{name}.expected.json")));

        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3-surround/{name}.mp3");

        ChecksumTally tally = Tally(report);
        Assert.Equal(0L, tally.Failed);
        Node[] elements = Elements(report);
        Assert.Equal(manifest.RootElement.GetProperty("elements").GetInt32(), elements.Length);
        Assert.All(elements, e => Assert.Equal(NodeValue.Boolean(true).ToString(), Assert.Single(e.Children, c => c.Name == "Converter Flag").Value!.ToString()));
        Assert.Equal(
            manifest.RootElement.GetProperty("findings").EnumerateArray().Select(f => f.GetString()!).Order(),
            report.Findings.Select(f => f.Code).Distinct().Order());
    }

    [Theory]
    [MemberData(nameof(Signals))]
    public void Every_element_of_the_encoders_files_is_read_and_applied_to_six_channels(string name)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3-surround/{name}.mp3");

        Assert.Equal(0L, Tally(report).Failed);
        Assert.Equal(Elements(report).Length, (int)Tally(report).Checked);
        Assert.Equal(["mpeg-audio.mp3-surround"], report.Findings.Select(f => f.Code));
        Assert.Equal(6, Assert.Single(report.Streams).Channels);
    }

    [Theory]
    [MemberData(nameof(Signals))]
    [MemberData(nameof(Derived))]
    [MemberData(nameof(Converted))]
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

    // Eight elements with a right CRC-12 name the stream where they are at least one in a thousand segments; the other frames are one finding.
    [Fact]
    public void Eight_verified_elements_name_the_stream_above_one_in_a_thousand()
    {
        byte[] data = [.. SurroundBuilder.Frames(8, SurroundBuilder.Element()), .. SurroundBuilder.Frames(92, [])];

        Report report = Analyze(data);

        Finding missing = Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-element-missing");
        Assert.StartsWith("92 frames have no MP3 Surround element", missing.Message);
        Assert.Equal("92 frames (92.0%)", Find(report.Root, "Without Surround data").Single().Value!.ToString());
    }

    [Fact]
    public void Verified_elements_in_fewer_than_one_segment_in_a_thousand_are_chance()
    {
        byte[] data = [.. SurroundBuilder.Frames(8, SurroundBuilder.Element()), .. SurroundBuilder.Frames(8_100, [])];

        AssertNotNamed(Analyze(data));
    }

    // Files another program converted: the element follows LAME's string, and a chance sync pattern does not hide it.
    [Theory]
    [InlineData("LAME3.99.5")]
    [InlineData("\u00cf\u0030\u0040")]
    public void An_element_behind_other_ancillary_bytes_is_found(string before)
    {
        byte[] ancillary = [.. System.Text.Encoding.Latin1.GetBytes(before), .. SurroundBuilder.Element()];

        Report report = Analyze(SurroundBuilder.Frames(20, ancillary));

        Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround");
        Assert.Equal(20, Elements(report).Length);
        Assert.Contains("hold 20 elements of spatial data, 20 of them", Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround").Message);
        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-element-missing");
        bool isLame = before.StartsWith("LAME", StringComparison.Ordinal);
        Assert.Equal(!isLame, report.Streams[0].Encoder == "Fraunhofer MP3 Surround encoder");
    }

    [Fact]
    public void Elements_of_another_configuration_name_no_encoder()
    {
        Report report = Analyze(SurroundBuilder.Frames(20, SurroundBuilder.Element(configuration: 0x503)));

        Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround");
        Assert.NotEqual("Fraunhofer MP3 Surround encoder", report.Streams[0].Encoder);
    }

    [Fact]
    public void A_mono_stream_is_not_MP3_Surround() => AssertNotNamed(Analyze(SurroundBuilder.Frames(20, SurroundBuilder.Element(), isMono: true)));

    // A converter writes an element behind the header frame's own bytes: checked and counted in the tally only.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_header_frames_element_counts_in_the_checksum_tally_only(bool hasElement)
    {
        byte[] ancillary = [.. "Xing"u8, 0, 0, 0, 0, .. hasElement ? SurroundBuilder.Element() : []];
        byte[] data = [.. SurroundBuilder.Frame(ancillary), .. SurroundBuilder.Frames(20, SurroundBuilder.Element())];

        Report report = Analyze(data);

        Assert.Equal(20, Elements(report).Length);
        int expected = hasElement ? 21 : 20;
        Assert.Equal(expected, report.Streams[0].Verification!.Checksums.Single(c => c.Name.StartsWith("MP3 Surround", StringComparison.Ordinal)).Stored);
        Assert.Equal(hasElement ? 1 : 0, Find(report.Root, "Surround Element").Count(n => n.Description!.Contains("header frame", StringComparison.Ordinal)));
        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-element-missing");
    }

    // In joined files a header frame stands between audio frames: its element is not that of the frame before it, and each header frame's counts.
    [Fact]
    public void A_header_frame_in_the_middle_keeps_its_element()
    {
        byte[] header = SurroundBuilder.Frame([.. "Xing"u8, 0, 0, 0, 0, .. SurroundBuilder.Element()]);
        byte[] one = [.. header, .. SurroundBuilder.Frames(10, SurroundBuilder.Element()), .. SurroundBuilder.Frame([])];
        Report report = Analyze([.. one, .. one]);

        Assert.Equal(20, Elements(report).Length);
        Assert.Equal(22, Tally(report).Stored);
        Assert.Equal(2, Find(report.Root, "Surround Element").Count(n => n.Description!.Contains("header frame", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(8, "MP3 Surround")]
    [InlineData(7, "MP3+V (PlusV)")]
    public void Verified_elements_win_over_mp3v(int surround, string name)
    {
        byte[] plusV = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3v/external-plusv-44k-full-rate.mp3"));

        Report report = Analyze([.. plusV, .. SurroundBuilder.Frames(surround, SurroundBuilder.Element())]);

        Assert.Equal(name, Assert.Single(Find(report.Root, "Enhancement")).Value!.ToString());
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

    // A stream too short for 8 elements is named where every frame, of at least 3, has a verified element (the encoder's frames of 626 bytes).
    [Theory]
    [InlineData(2, -1, false)]
    [InlineData(3, -1, true)]
    [InlineData(7, -1, true)]
    [InlineData(7, 3, false)]
    public void A_short_stream_is_named_where_every_frame_has_an_element(int frames, int broken, bool named)
    {
        const int FrameBytes = 626;
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "external-fhg-surround-cbr.mp3"))[..(frames * FrameBytes)];
        if (broken >= 0)
        {
            int at = broken * FrameBytes;
            while (data[at] != 0xCF || data[at + 1] >> 4 != 3)
            {
                at++;
            }

            data[at] ^= 0x10;
        }

        Report report = Analyze(data);

        Assert.Equal(named ? 6 : 2, Assert.Single(report.Streams).Channels);
        if (!named)
        {
            AssertNotNamed(report);
        }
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
