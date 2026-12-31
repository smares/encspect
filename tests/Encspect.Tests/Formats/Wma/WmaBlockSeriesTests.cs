using Encspect.Core;
using Encspect.Formats.Wma;

namespace Encspect.Tests.Formats.Wma;

// The series over the blocks of Windows Media Audio versions 1 and 2 (block sizes, noise substitution, coded bandwidth), over the subframes of
// Professional and the frames of Voice.
public class WmaBlockSeriesTests
{
    // 44.1 kHz mono at 24 kbit/s: noise substitution is on, and a frame holds one block of 2,048 samples.
    private static StdParameters Parameters() =>
        StdParameters.Create(new AudioFormat(0x0161, 1, 44100, 3000, 400, 16), WmaStandardStreams.CodecData(2, 0x0001));

    private static StreamInfo Run(WmaBitWriter frame)
    {
        byte[] data = new byte[400];
        Array.Fill(data, (byte)'N');
        frame.ToBytes((frame.Length + 7) / 8).CopyTo(data, 0);
        return Assert.Single(WmaStandardStreams.Run(2, 1, 44100, 3000, 400, WmaStandardStreams.CodecData(2, 0x0001), [data, data]).Streams);
    }

    private static CategorySeries Category(StreamInfo stream, string name) => Assert.Single(stream.CategorySeries, s => s.Name == name);

    private static Node Statistic(StreamInfo stream, string name) => Assert.Single(stream.Nodes[0].Children.Single(c => c.Name == "Statistics").Children, c => c.Name == name);

    // Ten coefficient codes end at position 9, so the block's coded bandwidth is 10 coefficients of 44,100 / 2 / 2,048 Hz each, rounded: 108 Hz.
    // The flagged band lies above them.
    [Fact]
    public void ABlockCodedBandwidthIsTheEdgeOfItsLastNonZeroCoefficient()
    {
        StdParameters p = Parameters();
        StreamInfo stream = Run(WmaStandardStreams.MonoFrame(p, 20, 10, flaggedBand: 0));

        Series bandwidth = Assert.Single(stream.Series, s => s.Name == "Coded Bandwidth");
        Assert.Equal("Hz", bandwidth.Unit);
        Assert.Equal(GraphConcept.CodedBandwidth, bandwidth.Concept);
        Assert.Equal([108d, 108d], bandwidth.Values.ToArray());
        Series bitrate = Assert.Single(stream.Series, s => s.Name == "Bitrate");
        Assert.Equal(bitrate.X.ToArray(), bandwidth.X.ToArray());
        Series perSecond = Assert.Single(stream.Series, s => s.Name == "Coded Bandwidth Over Time");
        Assert.Equal([108d], perSecond.Values.ToArray());
        Assert.Same(Statistic(stream, "Coded Bandwidth"), perSecond.Anchor);
        Node bandwidthNode = Statistic(stream, "Coded Bandwidth");
        Assert.Equal(108, Assert.Single(bandwidthNode.Children, c => c.Name == "Highest").Value!.AsInteger());
        Assert.Equal(108, Assert.Single(bandwidthNode.Children, c => c.Name == "Lowest").Value!.AsInteger());

        CategorySeries noise = Category(stream, "Noise-Substituted Blocks");
        Assert.Equal([2L, 0L], noise.Counts.ToArray());
        Assert.Equal(2, noise.Total);
        CategorySeries sizes = Category(stream, "Block Sizes");
        Assert.Equal([2L], sizes.Counts.ToArray());
        Assert.Equal("2,048 samples", sizes.Categories[0].Name);
        Assert.Equal(GraphConcept.BlockSwitching, sizes.Concept);
        Assert.Equal(1, sizes.ValueCount(0));
    }

    // Gain value 20 is a total gain of 21; the flagged band's first level is 5 less 19.
    [Fact]
    public void TheTotalGainAndTheNoiseLevelOfABlockAreSeriesInDecibels()
    {
        StdParameters p = Parameters();
        StreamInfo stream = Run(WmaStandardStreams.MonoFrame(p, 20, 10, flaggedBand: 0));

        Series gain = Assert.Single(stream.Series, s => s.Name == "Total Gain");
        Assert.Equal("dB", gain.Unit);
        Assert.Equal([21d, 21d], gain.Values.ToArray());
        Series gainOverTime = Assert.Single(stream.Series, s => s.Name == "Total Gain Over Time");
        Assert.Equal([21d], gainOverTime.Values.ToArray());
        Assert.Same(Statistic(stream, "Largest Total Gain"), gainOverTime.Anchor);
        Series level = Assert.Single(stream.Series, s => s.Name == "Noise Level");
        Assert.Equal("dB", level.Unit);
        Assert.Equal([-14d, -14d], level.Values.ToArray());
        Assert.Same(Statistic(stream, "Noise Level"), level.Anchor);
        Assert.Equal(-14, Assert.Single(Statistic(stream, "Noise Level").Children, c => c.Name == "Lowest").Value!.AsInteger());
        Assert.Equal(-14, Assert.Single(Statistic(stream, "Noise Level").Children, c => c.Name == "Highest").Value!.AsInteger());
    }

    [Fact]
    public void ABlockWithoutAFlaggedBandHasNoNoiseLevel()
    {
        StreamInfo stream = Run(WmaStandardStreams.MonoFrame(Parameters(), 20, 10));

        Assert.DoesNotContain(stream.Series, s => s.Name == "Noise Level");
        Assert.DoesNotContain(stream.Nodes[0].Children.Single(c => c.Name == "Statistics").Children, c => c.Name == "Noise Level");
    }

    [Fact]
    public void TheShareOfEscapeCodedCoefficientsIsAPercentPerBlock()
    {
        StdParameters p = Parameters();

        Series none = Assert.Single(Run(WmaStandardStreams.MonoFrame(p, 20, 10)).Series, s => s.Name == "Escape-Coded Coefficients");
        Assert.Equal("%", none.Unit);
        Assert.Equal([0d, 0d], none.Values.ToArray());

        StreamInfo escaped = Run(WmaStandardStreams.MonoFrame(p, 20, 0, flaggedBand: 0, escapeRun: 1798));
        Assert.Equal([100d, 100d], Assert.Single(escaped.Series, s => s.Name == "Escape-Coded Coefficients").Values.ToArray());
    }

    [Fact]
    public void ABlockThatSendsItsExponentsIsWithoutReusedExponents()
    {
        StreamInfo stream = Run(WmaStandardStreams.MonoFrame(Parameters(), 20, 10));

        CategorySeries reuse = Category(stream, "Blocks Reusing Exponents");
        Assert.Equal([0L, 2L], reuse.Counts.ToArray());
        Assert.Same(Statistic(stream, "Blocks Reusing Exponents"), reuse.Anchor);
    }

    [Fact]
    public void ABlockWithoutAFlaggedBandIsWithoutNoiseSubstitution()
    {
        StdParameters p = Parameters();
        StreamInfo stream = Run(WmaStandardStreams.MonoFrame(p, 20, 10));

        Assert.Equal([0L, 2L], Category(stream, "Noise-Substituted Blocks").Counts.ToArray());
    }

    // Position 1,798 is the last that fits with the first high band (65 lines) flagged. A flagged band takes no positions, so the coefficient's
    // line is 1,798 + 65 = 1,863, the last one coded, and its edge is 20,069 Hz.
    [Fact]
    public void AnEscapeCodedCoefficientSetsTheBandwidth()
    {
        StdParameters p = Parameters();
        StreamInfo stream = Run(WmaStandardStreams.MonoFrame(p, 20, 0, flaggedBand: 0, escapeRun: 1798));

        Assert.Equal([20069d, 20069d], Assert.Single(stream.Series, s => s.Name == "Coded Bandwidth").Values.ToArray());
    }

    [Fact]
    public void ABlockWithNoNonZeroCoefficientHasNoCodedBandwidth()
    {
        StdParameters p = Parameters();
        StreamInfo stream = Run(WmaStandardStreams.MonoFrame(p, 20, 0));

        Assert.DoesNotContain(stream.Series, s => s.Name.StartsWith("Coded Bandwidth", StringComparison.Ordinal));
        Assert.DoesNotContain(stream.Nodes[0].Children.Single(c => c.Name == "Statistics").Children, c => c.Name == "Coded Bandwidth");
        Assert.Equal([2L], Category(stream, "Block Sizes").Counts.ToArray());
    }

    // The frames of a Microsoft-encoded stream have blocks of five sizes, which the series keep as the tally counts them, and the blocks of a
    // frame share the frame's offset.
    [Fact]
    public void BlockSizesAndBandwidthsOfAStreamWithVariableBlocks()
    {
        StreamInfo stream = Fixtures.AnalyzeMpeg("asf/external-windows-wma92-cbr-stereo-44k-128.wma").Streams[0];

        CategorySeries sizes = Category(stream, "Block Sizes");
        Assert.Equal([34L, 33L, 27L, 30L, 80L], sizes.Counts.ToArray());
        Assert.True(sizes.IsOrdered);
        Series bitrate = Assert.Single(stream.Series, s => s.Name == "Bitrate");
        Assert.Same(bitrate, sizes.XSeries);
        Assert.Equal(bitrate.X.Length, sizes.Count);
        Assert.True(sizes.Total > sizes.Count, "A frame holds several blocks.");

        Series bandwidth = Assert.Single(stream.Series, s => s.Name == "Coded Bandwidth");
        HashSet<double> offsets = [.. bitrate.X.ToArray()];
        Assert.All(bandwidth.X.ToArray(), x => Assert.Contains(x, offsets));
        Assert.Contains(bandwidth.X.ToArray().GroupBy(x => x), g => g.Count() > 1);
        Assert.All(bandwidth.Values.ToArray(), v => Assert.InRange(v, 1, 22050));
        Node highest = Assert.Single(Statistic(stream, "Coded Bandwidth").Children, c => c.Name == "Highest");
        Assert.Equal((long)bandwidth.Values.ToArray().Max(), highest.Value!.AsInteger());
        Assert.Equal(bandwidth.Values.ToArray().Max(), Assert.Single(stream.Series, s => s.Name == "Coded Bandwidth Over Time").Values.ToArray().Max());
    }

    [Fact]
    public void ProfessionalSubframeSizesAreOneValuePerSubframe()
    {
        StreamInfo stream = Fixtures.AnalyzeMpeg("asf/external-windows-wma10pro-cbr-stereo-44k-128.wma").Streams[0];

        CategorySeries sizes = Category(stream, "Subframe Sizes");
        Series bitrate = Assert.Single(stream.Series, s => s.Name == "Bitrate");
        Assert.Same(bitrate, sizes.XSeries);
        Assert.Equal(GraphConcept.BlockSwitching, sizes.Concept);
        Assert.Equal(Statistic(stream, "Subframes").Value!.AsInteger(), sizes.Total);
        Assert.Equal("Subframe Sizes", sizes.Anchor!.Name);
    }

    [Fact]
    public void VoiceFrameTypesAreThreeValuesPerSuperframe()
    {
        StreamInfo stream = Fixtures.AnalyzeMpeg("asf/external-windows-wmavoice-cbr-mono-8k-5.wma").Streams[0];

        CategorySeries types = Category(stream, "Frame Types");
        Series bitrate = Assert.Single(stream.Series, s => s.Name == "Bitrate");
        Assert.Same(bitrate, types.XSeries);
        Assert.Equal(3, types.ValuesPerUnit);
        Assert.Equal(17, types.Categories.Count);
        Assert.Equal(Statistic(stream, "Frames").Value!.AsInteger(), types.Total);
        Assert.Equal(GraphConcept.None, types.Concept);
    }

    // The fixtures hold one escape-coded coefficient at position 829 of channel 1 (scripts/fixtures/make_wma_noise_fixtures.py). With the first
    // high band of 65 lines flagged the line is 894 and without a flag 829; the cross-check decodes both with ffmpeg and finds the tone at those
    // lines. A line's upper edge is (line + 1) × 44,100 / 2 / 2,048 Hz.
    [Theory]
    [InlineData("asf/derived-ffmpeg-wmav2-noise-flagged-band.asf", 9636, 20)]
    [InlineData("asf/derived-ffmpeg-wmav2-noise-control.asf", 8936, 0)]
    public void ANoiseFlagMovesTheLineOfTheCoefficientPastTheFlaggedBand(string name, int hertz, int flaggedBlocks)
    {
        StreamInfo stream = Fixtures.AnalyzeMpeg(name).Streams[0];

        Series bandwidth = Assert.Single(stream.Series, s => s.Name == "Coded Bandwidth");
        Assert.Equal(20, bandwidth.Values.ToArray().Count(v => v == hertz));
        Assert.Equal(flaggedBlocks, Category(stream, "Noise-Substituted Blocks").Counts[0]);
    }

    // The version 1 stream codes from line 3: it codes 1,858 positions (Microsoft's limit, s fewer than the count), so its last line is 1,860 and the edge (1,860 + 1) × 22,050 / 2,048 Hz.
    [Fact]
    public void AVersion1StreamCodesFromLine3()
    {
        StreamInfo stream = Fixtures.AnalyzeMpeg("asf/external-ffmpeg-wmav1-stereo-44k-128k.wma").Streams[0];

        Node highest = Assert.Single(Statistic(stream, "Coded Bandwidth").Children, c => c.Name == "Highest");
        Assert.Equal(20_037, highest.Value!.AsInteger());
    }

    // Microsoft's limit holds only where the exponents are scale factor codes (encode options bit 0): the version 1 stereo file with line spectral pairs (options 0) of Microsoft's encoder
    // codes lines up to 1,863, which the limit would end at line 1,860 (the file with scale factor codes, above, ends there). Both are 44.1 kHz stereo, 2,048 lines.
    [Theory]
    [InlineData("asf/external-msaudio-wma1-stereo-44k-128.wma", 1)]
    [InlineData("asf/external-msaudio-wma1-stereo-44k-48.wma", 0)]
    public void TheVersion1LimitHoldsOnlyForScaleFactorCodes(string name, int options)
    {
        Report report = Fixtures.AnalyzeMpeg(name);
        StreamInfo stream = report.Streams[0];

        Assert.Equal(options, WmaStandardStreams.FindAll(report.Root, "Encode Options").First().Value!.AsInteger() & 1);
        long highest = Assert.Single(Statistic(stream, "Coded Bandwidth").Children, c => c.Name == "Highest").Value!.AsInteger()!.Value;
        if (options == 1)
        {
            Assert.True(highest <= 20_037);
        }
        else
        {
            Assert.Equal(20_069, highest);
        }
    }

    // A file with short blocks has blocks that send no exponents: the tally counts those whose "Exponents Sent" flag is clear, one for each.
    [Fact]
    public void BlocksThatSendNoExponentsAreTheTallysReusingSide()
    {
        StreamInfo stream = Fixtures.AnalyzeMpeg("asf/external-windows-wma92-cbr-stereo-22k-32.wma").Streams[0];

        long reusing = WmaStandardStreams.FindAll(stream.Nodes[0], "Exponents Sent").Count(n => n.Value!.AsBoolean() == false);
        Assert.True(reusing > 0);
        CategorySeries reuse = Category(stream, "Blocks Reusing Exponents");
        Assert.Equal(reusing, reuse.Counts[0]);
        Assert.Equal("With reused exponents", reuse.Categories[0].Name);
        Assert.True(reuse.Counts[1] > 0);
    }
}
