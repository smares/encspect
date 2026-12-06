using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// usac-lpd-unit.m4a: a unit of the LPD core between two frequency domain units. All three units decode, so the transitions in both directions leave no sample withheld.
public class UsacLpdUnitTests
{
    [Fact]
    public void NoSampleIsWithheldAtTheTransitionsBetweenTheCores()
    {
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "mp4", "usac-lpd-unit.m4a"));
        Report report = Analyzer.CreateDefault().Analyze("usac-lpd-unit.m4a", file, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink(), Measure = new MeasureOptions() } });

        StreamInfo stream = report.Streams.Single();
        Assert.Equal(0, stream.Measurements!.WithheldSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }
}
