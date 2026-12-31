using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Formats.Dts;

public class DtsMeasurementTests
{
    // The streams of one region share their first node. The third, an extension substream stream that nothing decodes, has no measurements of its own.
    [Fact]
    public void AStreamThatNothingDecodedGetsNoOtherStreamsMeasurements()
    {
        const string name = "zero-bytes-before-extension-substream.dts";
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts", name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        Report report = Analyzer.CreateDefault().Analyze(name, file, options);

        Assert.Equal(4, report.Streams.Count);
        Assert.NotNull(report.Streams[0].Measurements);
        Assert.Null(report.Streams[2].Measurements);
    }
}
