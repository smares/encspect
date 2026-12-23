using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Dts;

// "DRC Gain" from RANGE and the extension substream's codes: -32 dB + 0.25 dB x (code + 1) (ETSI TS 102 114 5.5.1, 7.5.3.3, 7.5.3.4, Annex D.4), the lowest a frame states.
public class DtsDrcGainTests
{
    private static Report Analyze(string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts", name));
        return Analyzer.CreateDefault().Analyze(name, stream);
    }

    private static StreamInfo Read(string name) => Assert.Single(Analyze(name).Streams);

    [Fact]
    public void A_range_code_is_a_gain_in_dB_with_code_127_at_zero()
    {
        Series drc = Assert.Single(Read("core-5-1-range.dts").Series, s => s.Name == "DRC Gain");

        Assert.Equal("dB", drc.Unit);
        Assert.Equal(6, drc.Values.Length);
        Assert.All(drc.Values.ToArray(), v => Assert.Equal(-5.75, v));
        Assert.Equal(-31.75, drc.DeclaredRange!.Minimum);
        Assert.Equal(32, drc.DeclaredRange.Maximum);
    }

    [Fact]
    public void A_stream_without_dynamic_range_coefficients_has_no_series()
    {
        Assert.DoesNotContain(Read("core-mono-11k.dts").Series, s => s.Name == "DRC Gain");
    }

    private static double[] Gains(string name) => Assert.Single(Read(name).Series, s => s.Name == "DRC Gain").Values.ToArray();

    private static string? DynamicRangeFrames(string name) =>
        WmaStandardStreams.Find(Analyze(name).Root, "Frames With Dynamic Range Coefficients").Value?.ToString();

    [Fact]
    public void A_stream_without_a_core_takes_the_series_from_its_assets_codes()
    {
        Assert.Equal([0, -5, -10, 5, 0], Gains("exss-only-drc.dts"));
        Assert.Equal("5 frames", DynamicRangeFrames("exss-only-drc.dts"));
    }

    [Fact]
    public void A_frame_takes_the_lowest_of_the_core_and_its_active_assets()
    {
        // The last unit's presentation does not activate the second asset, whose -30 dB therefore does not count.
        Assert.Equal([-5.75, -11, -15, -5.75, -5.75], Gains("exss-drc-two-assets.dts"));
        Assert.Equal("5 frames", DynamicRangeFrames("exss-drc-two-assets.dts"));
    }

    [Fact]
    public void Revision_2_codes_replace_the_asset_code_and_other_versions_give_no_value()
    {
        // Units 3 (a version other than 1) and 5 (no coefficients) have no point.
        Assert.Equal([-10, 0, -10], Gains("exss-drc-revision-2.dts"));
        Assert.Equal("4 frames", DynamicRangeFrames("exss-drc-revision-2.dts"));
    }

    [Fact]
    public void The_rev2_auxiliary_codes_replace_the_core_range()
    {
        // Frame 3 states a version other than 1 and has no point; frame 6 fails its CRC-16 and keeps RANGE.
        Assert.Equal([-5, -15, -5.75, -5.75, -5.75, 0], Gains("core-rev2-aux.dts"));
        Assert.Equal("7 frames", DynamicRangeFrames("core-rev2-aux.dts"));
    }

    [Fact]
    public void The_rev2_auxiliary_chunk_is_shown_with_its_fields()
    {
        Report report = Analyze("core-rev2-aux.dts");
        Node chunk = WmaStandardStreams.Find(report.Root, "Rev2 Auxiliary Data Chunk");

        Assert.Equal("-5.00 dB", WmaStandardStreams.Find(chunk, "Dynamic Range Code 1").Value?.ToString());
        Assert.Equal("verified", WmaStandardStreams.Find(chunk, "Check").Value?.ToString());
        Assert.Single(report.Findings, f => f.Code == "dts.crc-mismatch");
    }

    [Fact]
    public void Codes_stated_before_the_sampling_frequency_is_known_keep_their_points()
    {
        Assert.Equal([-5, -10, 0, -15], Gains("exss-drc-late-static.dts"));
        Assert.Equal("4 frames", DynamicRangeFrames("exss-drc-late-static.dts"));
    }

    [Fact]
    public void The_assets_of_every_presentation_of_a_higher_substream_count()
    {
        // The third asset (-30 dB) is in no presentation.
        Assert.Equal([-10, -10, -10], Gains("exss-drc-presentations.dts"));
    }

    [Theory]
    [InlineData("exss-core-component-mono.dts", 2)]
    [InlineData("core-joint-xch.dts", 6)]
    public void The_audio_header_of_a_component_or_an_extension_does_not_replace_the_core_one(string name, int channels)
    {
        StreamInfo stream = Read(name);
        CategorySeries modes = Assert.Single(stream.CategorySeries, s => s.Name == "Stereo Coding");

        Assert.Equal(channels, stream.Channels);
        // Left/right is the first category, intensity the third.
        Assert.Equal(0, modes.Counts[0]);
        Assert.True(modes.Counts[2] > 0);
    }
}
