using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Measurement;

public class MeasurementAmountTests
{
    [Theory]
    [InlineData(34_048, 100_000, 44_100, "0.7 s, 34.0 %")]
    [InlineData(441_000, 882_000, 44_100, "10.0 s, 50.0 %")]
    [InlineData(1, 1_000_000_000, 44_100, "less than 0.1 s, less than 0.1 %")]
    [InlineData(999_999, 1_000_000, 44_100, "22.6 s, more than 99.9 %")]
    [InlineData(4_410, 4_410, 44_100, "0.1 s, 100.0 %")]
    [InlineData(34_048, 100_000, 0, "34.0 %")]
    [InlineData(44_100, 0, 44_100, "1.0 s")]
    [InlineData(44_100, 100, 44_100, "1.0 s")]
    public void ACountOfLostSamplesHasItsTimeAndShare(long samples, long whole, int rate, string expected) =>
        Assert.Equal(expected, MeasurementText.Amount(samples, whole, rate));

    [Fact]
    public void NothingLostHasNoTimeOrShare()
    {
        Assert.Null(MeasurementText.Amount(0, 100, 44_100));
        Assert.Null(MeasurementText.Amount(100, 0, 0));
        Assert.Equal(string.Empty, MeasurementText.AmountSuffix(0, 100, 44_100));
    }

    [Fact]
    public void TheMeasuredLineSharesThePositionsItCovers()
    {
        var measurements = new StreamMeasurements
        {
            Status = MeasurementStatus.Complete,
            SampleRate = 44_100,
            Samples = 65_952,
            Channels = 2,
            ChannelsMeasured = 2,
            WithheldSamples = 34_048,
            WithheldByReason = new WithheldCounts(15_616, 0, 0, 0, StartUpFilter: 18_432),
        };

        string line = MeasurementText.Lines(measurements, false)[0].Text;

        Assert.Contains("34,048 samples (0.7 s, 34.0 %) withheld (", line, StringComparison.Ordinal);
        Assert.Contains("15,616 ", line, StringComparison.Ordinal);
    }

    [Fact]
    public void AStatisticsValueShowsItsNoteAndKeepsItsNumber()
    {
        NodeValue value = NodeValue.Integer(1_152, "samples", "sample").WithNote("less than 0.1 s, 1.3 %");

        Assert.Equal("1152 samples (less than 0.1 s, 1.3 %)", value.ToString());
        Assert.Equal($"{value}", value.ToString());
        Assert.Equal(1_152, value.AsInteger());
    }
}
