using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Dts;

// "DRC Gain" from RANGE: -32 dB + 0.25 dB x (code + 1) (ETSI TS 102 114 5.5.1, Annex D.4), the lowest of a frame's subframes.
public class DtsDrcGainTests
{
    private static StreamInfo Read(string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts", name));
        return Assert.Single(Analyzer.CreateDefault().Analyze(name, stream).Streams);
    }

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
}
