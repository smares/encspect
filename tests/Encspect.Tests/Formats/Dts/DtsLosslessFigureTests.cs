using System.Globalization;
using Encspect.Core;

namespace Encspect.Tests.Formats.Dts;

// The coding figures of the lossless frames (docs/design/dts-xll-decoding.md, "Figures, graphs and findings"), against what the encoder of the fixtures chose
// (scripts/fixtures/dts_xll_fixtures.py).
public class DtsLosslessFigureTests
{
    private static string Field(Report report, string path) => Fixtures.Plain(Fixtures.Resolve(report.Root, $"DTS/Statistics/{path}").FirstOrDefault()?.Value?.ToString() ?? "(missing)")!;

    private static Report Open(string name) => Fixtures.AnalyzeMpeg($"dts/xll-coded/{name}.dts");

    private static CategorySeries Categories(Report report, string name) => Assert.Single(report.Streams).CategorySeries.Single(s => s.Name == name);

    [Fact]
    public void PredictorTypesAndOrdersAreCountedPerChannel()
    {
        // Three units of three channels with fixed predictors of the orders 1, 2 and 3.
        Report report = Open("fixed-prediction");
        Assert.Equal("9 channels", Field(report, "Predictor Types"));
        Assert.Equal("9 channels (100.0%)", Field(report, "Predictor Types/Fixed Predictor"));
        Assert.Equal("3 channels (33.3%)", Field(report, "Fixed Predictor Orders/Order 2"));
        Assert.Equal("(missing)", Field(report, "Highest Predictor Order"));
        Assert.Equal([0L, 9, 0], Categories(report, "Predictor Types").Counts);
        Assert.Equal([3L, 3, 3], Categories(report, "Fixed Predictor Orders").Counts);

        // Adaptive orders 1, 2 and 15 in three units.
        report = Open("adaptive-prediction");
        Assert.Equal("6.0", Field(report, "Average Predictor Order"));
        Assert.Equal("15", Field(report, "Highest Predictor Order"));
        Assert.Equal("(missing)", Field(report, "Fixed Predictor Orders"));
        Assert.Equal([15.0, 15, 15], Assert.Single(report.Streams).Series.Single(s => s.Name == "Highest Predictor Order").Values.ToArray());
    }

    [Theory]
    [InlineData("linear", 0, 0, 24)]
    [InlineData("hybrid", 0, 12, 0)]
    [InlineData("segment-types", 24, 6, 18)]
    [InlineData("parameter-reuse", 18, 18, 12)]
    public void ResidualCodingIsCountedPerChannelSegment(string name, int rice, int hybrid, int linear)
    {
        Report report = Open(name);
        Assert.Equal($"{rice + hybrid + linear} channel segments", Field(report, "Residual Coding"));
        Assert.Equal([rice, hybrid, (long)linear], Categories(report, "Residual Coding").Counts);
    }

    [Fact]
    public void PairsAreThoseWithACoefficient()
    {
        // Two pairs with a coefficient in each of three units.
        Report report = Open("pairs");
        Assert.Equal("6 of 6 pairs (100.0%)", Field(report, "Pairwise Decorrelation"));
        Assert.Equal([100.0, 100, 100], Assert.Single(report.Streams).Series.Single(s => s.Name == "Pairwise Decorrelation").Values.ToArray());
        Assert.Equal("0 of 12 pairs (0.0%)", Field(Open("order-15-7-1"), "Pairwise Decorrelation"));
    }

    [Fact]
    public void LeastSignificantPartsAndAdjustmentsHaveTheirWidths()
    {
        Report report = Open("lsb-widths");
        Assert.Equal("6 channels (100.0%)", Field(report, "Least Significant Parts"));
        Assert.Equal("1 bit", Field(report, "Least Significant Parts/Lowest Width"));
        Assert.Equal("3 bits", Field(report, "Least Significant Parts/Highest Width"));
        Assert.Equal("(missing)", Field(report, "Bit Width Adjustment"));

        report = Open("lsb-fixed-width-adjusted");
        Assert.Equal("1 bit", Field(report, "Bit Width Adjustment/Lowest"));
        Assert.Equal("2 bits", Field(report, "Bit Width Adjustment/Highest"));
        Assert.Equal([3L, 0], Categories(report, "Bit Width Adjustment").Counts);

        // The second of three units has no least significant parts.
        Assert.Equal("4 channels (66.7%)", Field(Open("lsb-some-units"), "Least Significant Parts"));
    }

    [Fact]
    public void SegmentsPerFrameHaveAGraphOnlyWhereTheyVary()
    {
        Report report = Open("segment-types");
        Assert.Equal("8 segments", Field(report, "Segments per Frame"));
        Assert.DoesNotContain(Assert.Single(report.Streams).Series, s => s.Name == "Segments per Frame");
    }

    [Fact]
    public void TheCompressionRatioIsAgainstTheLosslessPcm()
    {
        Report report = Open("rice");
        StreamInfo stream = Assert.Single(report.Streams);
        double expected = stream.AverageBitrate!.Value * 1000 * 100 / (stream.SampleRate * stream.Channels * stream.BitsPerSample!.Value);
        Assert.Equal($"{expected:F1} %", Field(report, "Compression Ratio/Overall"));
        Assert.Equal(3, stream.Series.Single(s => s.Name == "Compression Ratio").Values.Length);
    }

    [Fact]
    public void TheCoreAndTheLosslessPartAddUpToTheBitrate()
    {
        Report report = Open("core-residual");
        StreamInfo stream = Assert.Single(report.Streams);
        double core = double.Parse(Field(report, "Core Bitrate").Split(' ')[0], CultureInfo.InvariantCulture);
        double lossless = double.Parse(Field(report, "Lossless Bitrate").Split(' ')[0], CultureInfo.InvariantCulture);
        Assert.Equal(stream.AverageBitrate!.Value, core + lossless, 0.11);
        Assert.Equal(6, stream.Series.Single(s => s.Name == "Core Bitrate").Values.Length);
        // A stream without a core has neither.
        Assert.Equal("(missing)", Field(Open("rice"), "Core Bitrate"));
    }

    [Fact]
    public void AStreamWithoutALosslessExtensionHasNoneOfThem()
    {
        Report report = Fixtures.AnalyzeMpeg("dts/core-16be.dts");
        Assert.All(new[] { "Predictor Types", "Residual Coding", "Segments per Frame", "Compression Ratio" }, name => Assert.Equal("(missing)", Field(report, name)));
    }
}
