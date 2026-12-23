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
}
