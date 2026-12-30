using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;

namespace Encspect.Tests.Formats.MpegAudio;

// The elements of mp3PRO's band replication data (docs/formats/mpeg-audio.md, "mp3PRO elements"): their framing and CRC on elements of Nero's files, the
// verdict on the stream, and the fixtures derived from them.
public class Mp3ProElementTests
{
    // The elements of frames 100 and 38 of external-nero-rom-mp3pro-cbr64.mp3 and frames 100 and 0 of external-nero-rom-mp3pro-mono-cbr32.mp3 (header frames have a header),
    // with the CRC they store.
    public static TheoryData<string, bool, bool, int, int> Elements => new()
    {
        { "c0789821ffa0000000", false, false, 7, 9 },
        { "e0ba1352018428a001c6001800", true, false, 11, 33 },
        { "d05c083f000000", false, true, 5, 64 },
        { "f08b52d20041080000e0", true, true, 8, 53 },
    };

    [Theory]
    [MemberData(nameof(Elements))]
    public void The_element_is_framed_and_its_stored_crc_is_the_computed_one(string hex, bool hasHeader, bool isMono, int length, int crc)
    {
        byte[] segment = Convert.FromHexString(hex);

        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, isMono);

        Assert.True(framing.HasElement);
        Assert.Equal(hasHeader, framing.HasHeader);
        Assert.Equal(isMono, framing.IsMono);
        Assert.Equal(length, framing.Length);
        Assert.Equal(12, framing.BodyBit);
        Assert.Equal(segment.Length, framing.SegmentBytes);
        (int stored, int computed) = Mp3ProElement.Crc(segment, framing);
        Assert.Equal(crc, stored);
        Assert.Equal(crc, computed);
    }

    [Fact]
    public void A_bit_the_crc_covers_changes_it_and_one_beyond_the_covered_bits_does_not()
    {
        byte[] segment = Convert.FromHexString("c0789821ffa0000000");
        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, 4), segment.Length, false);

        segment[4] ^= 0x01;
        Assert.NotEqual(Mp3ProElement.Crc(segment, framing).Stored, Mp3ProElement.Crc(segment, framing).Computed);

        // A stereo element without a header has 108 covered bits: the 52 bits of this one end the cover, and the segment holds no more.
        Assert.Equal(52, Mp3ProElement.CoveredBits(false, false, 52));
    }

    [Theory]
    [InlineData(true, false, 60)]
    [InlineData(true, true, 92)]
    [InlineData(false, false, 108)]
    [InlineData(false, true, 140)]
    public void The_covered_bits_follow_the_prefix_and_end_with_the_element(bool isMono, bool hasHeader, int covered)
    {
        Assert.Equal(covered, Mp3ProElement.CoveredBits(isMono, hasHeader, 1000));
        Assert.Equal(7, Mp3ProElement.CoveredBits(isMono, hasHeader, 7));
        Assert.Equal(0, Mp3ProElement.CoveredBits(isMono, hasHeader, 0));
    }

    [Fact]
    public void Bytes_that_are_no_element_say_why()
    {
        Assert.Equal(SbrNoElement.NoRange, Mp3ProElement.Frame([0xC0], 1, false).Reason);
        Assert.Equal(SbrNoElement.Prefix, Mp3ProElement.Frame([0x00, 0x78, 0x98, 0x21], 9, false).Reason);
        Assert.Equal(SbrNoElement.MonoFlag, Mp3ProElement.Frame([0xD0, 0x78, 0x98, 0x21], 9, false).Reason);
        Assert.Equal(SbrNoElement.RunsPast, Mp3ProElement.Frame([0xC0, 0x78, 0x98, 0x21], 8, false).Reason);
        Assert.Equal(SbrNoElement.NoCrcBit, Mp3ProElement.Frame([0xC0, 0x70, 0x98, 0x21], 9, false).Reason);
        Assert.Equal(SbrNoElement.TooShort, Mp3ProElement.Frame([0xC0, 0x18, 0x98, 0x21], 3, false).Reason);
    }

    [Fact]
    public void A_length_of_255_takes_8_more_bits_and_moves_the_body()
    {
        // Prefix 1100, length 0xFF, then 8 more bits (4 here), the CRC-present bit at bit 20.
        SbrFraming framing = Mp3ProElement.Frame([0xCF, 0xF4, 0x08, 0x00], 322, false);

        Assert.True(framing.HasElement);
        Assert.Equal(319, framing.Length);
        Assert.Equal(20, framing.BodyBit);
        Assert.Equal(322, framing.SegmentBytes);
    }

    [Fact]
    public void A_stream_with_elements_in_its_first_frames_is_mp3pro_at_twice_the_core_rate()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3");

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(44100, stream.SampleRate);
        Assert.Equal(386L * 1152, stream.Samples);
        Assert.DoesNotContain(report.Findings, f => f.Severity != Severity.Info && f.Code.StartsWith("mpeg-audio.mp3pro-", StringComparison.Ordinal));
        Assert.Contains(stream.Verification!.Checksums, c => c.Name == "SBR CRC-7" && c.Stored == 386 && c.Failed == 0);
    }

    [Fact]
    public void The_stream_without_elements_in_its_first_frames_is_decoded_as_its_core()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-decoded-as-core.mp3");

        Assert.Equal(22050, Assert.Single(report.Streams).SampleRate);
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-decoded-as-core" && f.Severity == Severity.Info);
    }

    [Fact]
    public void The_last_frames_of_a_stream_have_no_element_and_raise_no_finding()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/sample-kit/external-nero-rom-mp3pro-vbr-low.mp3");

        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3pro-element-missing");
    }

    [Theory]
    [InlineData("damaged-elements", "mpeg-audio.mp3pro-crc-mismatch")]
    [InlineData("damaged-elements", "mpeg-audio.mp3pro-continuity-mismatch")]
    [InlineData("damaged-elements", "mpeg-audio.mp3pro-continuity-bit-clear")]
    [InlineData("damaged-elements", "mpeg-audio.mp3pro-data-invalid")]
    [InlineData("damaged-elements", "mpeg-audio.mp3pro-envelope-out-of-range")]
    [InlineData("damaged-elements", "mpeg-audio.mp3pro-element-missing")]
    [InlineData("damaged-elements", "mpeg-audio.mp3pro-element-overlaps-main-data")]
    [InlineData("damaged-headers", "mpeg-audio.mp3pro-header-rejected")]
    [InlineData("damaged-headers", "mpeg-audio.mp3pro-reserved-bits")]
    [InlineData("before-header", "mpeg-audio.mp3pro-before-header")]
    [InlineData("stereo-after-mono", "mpeg-audio.mp3pro-channels-changed")]
    [InlineData("element-type-changed", "mpeg-audio.mp3pro-element-type-changed")]
    public void Each_edit_of_an_element_raises_its_finding_on_a_node_of_the_report(string fixture, string code)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-{fixture}.mp3");

        Finding finding = Assert.Single(report.Findings, f => f.Code == code);
        Assert.NotNull(finding.Node);
    }

    [Theory]
    [InlineData("44k-cbr18", 16000, 143)]
    [InlineData("44k-cbr24", 16000, 143)]
    [InlineData("44k-cbr32", 22050, 195)]
    [InlineData("44k-cbr40", 22050, 195)]
    [InlineData("44k-cbr64", 22050, 195)]
    [InlineData("44k-cbr96", 22050, 195)]
    [InlineData("44k-cbr64-dual", 22050, 195)]
    [InlineData("44k-vbr-q25", 22050, 195)]
    [InlineData("48k-cbr32", 24000, 212)]
    [InlineData("48k-cbr64", 24000, 212)]
    public void MusicMatchs_encodes_state_twice_their_core_rate_and_every_frame_decodes(string name, int coreRate, int frames)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3pro/external-musicmatch10-mp3pro-{name}.mp3");

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(coreRate * 2, stream.SampleRate);
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro");
        Assert.DoesNotContain(report.Findings, f => f.Severity != Severity.Info);
        Assert.Contains(stream.Verification!.Checksums, c => c.Name == "SBR CRC-7" && c.Failed == 0 && c.Stored >= frames - 4);
        Node statistics = Assert.Single(Descendants(report.Root), n => n.Name == "SBR" && n.Children.Count > 0);
        Assert.Equal($"{coreRate} Hz", Fixtures.Plain(Child(statistics, "Core Sample Rate").Value?.ToString()));
        Assert.StartsWith(frames.ToString(System.Globalization.CultureInfo.InvariantCulture) + " frames", Fixtures.Plain(Child(Child(statistics, "SBR Decisions"), "Decoded").Value?.ToString()));
    }

    [Theory]
    [InlineData("44k-cbr18", true)]
    [InlineData("44k-cbr32", true)]
    [InlineData("48k-cbr32", true)]
    [InlineData("44k-cbr64", false)]
    public void Mono_encodes_state_their_pseudo_stereo_and_stereo_encodes_do_not(string name, bool isMono)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3pro/external-musicmatch10-mp3pro-{name}.mp3");

        Node statistics = Assert.Single(Descendants(report.Root), n => n.Name == "SBR" && n.Children.Count > 0);
        Assert.Equal(isMono, statistics.Children.Any(c => c.Name == "Pseudo-Stereo"));
        Assert.Equal(!isMono, statistics.Children.Any(c => c.Name == "SBR Coupling"));
    }

    [Fact]
    public void The_dual_channel_encode_codes_every_frame_uncoupled_and_the_stereo_one_codes_both_ways()
    {
        Node dual = Assert.Single(Descendants(Fixtures.AnalyzeMpeg("mpeg-audio/mp3pro/external-musicmatch10-mp3pro-44k-cbr64-dual.mp3").Root), n => n.Name == "SBR" && n.Children.Count > 0);
        Node joint = Assert.Single(Descendants(Fixtures.AnalyzeMpeg("mpeg-audio/mp3pro/external-musicmatch10-mp3pro-44k-cbr64.mp3").Root), n => n.Name == "SBR" && n.Children.Count > 0);

        Assert.Equal(["Uncoupled"], Child(dual, "SBR Coupling").Children.Select(c => c.Name));
        Assert.Equal(["Coupled", "Uncoupled"], Child(joint, "SBR Coupling").Children.Select(c => c.Name));
    }

    [Fact]
    public void A_border_that_differs_is_re_bordered_across_frequency_and_lost_across_time_and_each_lies_in_the_element_list()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/mp3pro/derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches.mp3");

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3pro-border-mismatch");
        Assert.Equal("SBR Element", finding.Node!.Name);

        // The message counts both frames, so it says what happens to each kind, not to the first.
        Assert.Contains("coded across time the frame is lost", finding.Message, StringComparison.Ordinal);
        Assert.Contains("it is stretched to the previous border", finding.Message, StringComparison.Ordinal);
        Node statistics = Assert.Single(Descendants(report.Root), n => n.Name == "SBR" && n.Children.Count > 0);
        Node decisions = Child(statistics, "SBR Decisions");
        Assert.StartsWith("1 frame ", Child(decisions, "Re-bordered").Value?.ToString());
        Assert.StartsWith("1 frame ", Child(decisions, "Lost").Value?.ToString());
    }

    [Fact]
    public void A_header_whose_crossover_is_above_band_32_cannot_build_its_tables()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/mp3pro/derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32.mp3");

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3pro-header-invalid");
        Assert.Contains("above band 32", finding.Message, StringComparison.Ordinal);
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-continuity-mismatch");
    }

    [Fact]
    public void A_stream_cut_mid_way_is_judged_at_the_first_frame_whose_element_lies_inside_it_and_decodes_its_band_replication_from_there()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-cut-mid-stream.mp3");

        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3pro-decoded-as-core");
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.main-data-before-stream");
        Node statistics = Assert.Single(Descendants(report.Root), n => n.Name == "SBR" && n.Children.Count > 0);
        Node decisions = Child(statistics, "SBR Decisions");
        Assert.Equal("79 frames", Child(statistics, "SBR Frames").Value?.ToString());
        Assert.StartsWith("33 frames ", Child(decisions, "Off").Value?.ToString());
        Assert.StartsWith("47 frames ", Child(decisions, "Decoded").Value?.ToString());
    }

    [Fact]
    public void A_variable_bit_rate_header_frame_whose_element_is_short_does_not_gate_the_stream()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/sample-kit/external-nero-rom-mp3pro-vbr-low.mp3");

        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3pro-decoded-as-core");
        Assert.Contains(Descendants(report.Root), n => n.Name == "SBR Elements");
    }

    [Fact]
    public void A_stream_whose_first_element_has_no_header_gates_and_every_frame_reads_as_off_because_of_it()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-decoded-as-core.mp3");

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-decoded-as-core");
        Node statistics = Assert.Single(Descendants(report.Root), n => n.Name == "SBR" && n.Children.Count > 0);
        Node decisions = Child(statistics, "SBR Decisions");
        Assert.Equal(["Off"], decisions.Children.Select(c => c.Name));
    }

    private static IEnumerable<Node> Descendants(Node node)
    {
        foreach (Node child in node.Children)
        {
            yield return child;
            foreach (Node below in Descendants(child))
            {
                yield return below;
            }
        }
    }

    private static Node Child(Node node, string name) => node.Children.Single(c => c.Name == name);
}
