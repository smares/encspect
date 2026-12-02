using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// usac-lpd-unit.m4a: a unit of the LPD core between two frequency domain units. The first unit decodes; the LPD unit is not decoded and its samples are withheld as a mode transition (no gap
// precedes it); the unit after it follows the state the LPD unit lost, so it is withheld as after a gap.
public class UsacLpdUnitTests
{
    [Fact]
    public void TheLpdUnitIsWithheldAsAModeTransitionAndTheUnitAfterItAsAfterAGap()
    {
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "mp4", "usac-lpd-unit.m4a"));
        Report report = Analyzer.CreateDefault().Analyze("usac-lpd-unit.m4a", file, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink(), Measure = new MeasureOptions() } });

        StreamInfo stream = report.Streams.Single();
        Assert.Equal(1024, stream.Measurements!.WithheldByReason.ModeTransition);
        Assert.Equal(1024, stream.Measurements.WithheldByReason.AfterGap);
        Assert.Equal(2048, stream.Measurements.WithheldSamples);
        Assert.Contains(report.Findings, f => f.Code == "decode.lpd-not-decoded");
    }
}
