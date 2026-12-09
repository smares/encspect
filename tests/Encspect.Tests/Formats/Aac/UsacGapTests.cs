using Encspect.Core;
using Encspect.Host;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// A sample the MP4 container lost before an independent unit is a gap for the decoder too: the unit after it is decoded from reset state, so its output
// and the output that depends on its state are withheld (docs/design/damaged-units.md), not written as if the lost unit's overlap had been there.
public class UsacGapTests
{
    [Fact]
    public void ALostSampleBeforeAnIndependentUnitWithholdsTheUnitsAfterIt()
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "mp4", "usac-gap-before-independent.m4a"));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Analyzer.CreateDefault().Analyze("usac-gap-before-independent.m4a", stream, options).Streams.Single();

        Assert.True(info.Measurements!.WithheldSamples > 0, "the unit after the lost sample was measured as if nothing was lost");
        Assert.Equal(info.Samples, info.Measurements.Samples + info.Measurements.LostSamples + info.Measurements.WithheldSamples);
    }
}
