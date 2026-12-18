using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// A frame whose SBR payload cannot be used is a gap, like any unit the decoder cannot decode, and the output after it is withheld; frames before the first SBR header and frames under a header
// whose tables cannot be built are withheld, never measured as the core alone; a failed SBR CRC stays decoded and is withheld as "checksum failed" (docs/design/mp3pro.md, "Sharing with
// AAC's SBR"; docs/design/damaged-units.md). Each fixture has 2,048 samples of output a frame.
public class AacUnusableSbrTests
{
    private const int Frame = 2048;

    private static StreamInfo Measure(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", name));
        return Analyzer.CreateDefault().Analyze(name, new MemoryStream(file, writable: false), new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } }).Streams.Single();
    }

    // The payload's decision as the series of SBR Decisions counts it: applied, lost, withheld.
    private static long[] Decisions(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", name));
        StreamInfo stream = Analyzer.CreateDefault().Analyze(name, new MemoryStream(file, writable: false)).Streams.Single();
        CategorySeries series = Assert.Single(stream.CategorySeries, s => s.Name == "SBR Decisions");
        Assert.Equal(["Applied", "Lost", "Withheld"], series.Categories.Select(c => c.Name));
        return [.. series.Counts];
    }

    // Data that breaks a rule and data that runs past its fill element lose their frame; the three frames after it (the first frame that codes the envelopes across frequency and the two that
    // hold the filter banks' history) are withheld.
    [Theory]
    [InlineData("sbr-data-invalid.aac")]
    [InlineData("sbr-past-fill.aac")]
    public void ABrokenPayloadLosesItsFrameAndWithholdsTheFramesAfterIt(string name)
    {
        StreamMeasurements m = Measure(name).Measurements!;

        Assert.Equal(Frame, m.LostSamples);
        Assert.Equal(3 * Frame, m.WithheldSamples);
        Assert.Equal(3 * Frame, m.WithheldByReason.AfterGap);
        Assert.Equal(12 * Frame, m.Samples);
        Assert.Equal([15, 1, 0], Decisions(name));
    }

    // The header's frame is lost, the frames after it under the tables that cannot be built are withheld, and so are the frame of the next usable header and the one after it.
    [Fact]
    public void AHeaderWhoseTablesCannotBeBuiltLosesItsFrameAndWithholdsTheFramesAfterIt()
    {
        StreamMeasurements m = Measure("sbr-header-recovered.aac").Measurements!;

        Assert.Equal(Frame, m.LostSamples);
        Assert.Equal(5 * Frame, m.WithheldSamples);
        Assert.Equal(10 * Frame, m.Samples);
        Assert.Equal([12, 1, 3], Decisions("sbr-header-recovered.aac"));
    }

    // Without a later usable header nothing is measured: the frames are no core-only output.
    [Fact]
    public void AStreamWhoseOnlyHeaderCannotBeBuiltMeasuresNothing()
    {
        StreamMeasurements m = Measure("sbr-header-unbuildable.aac").Measurements!;

        Assert.Equal(0, m.Samples);
        Assert.Equal(Frame, m.LostSamples);
        Assert.Equal(5 * Frame, m.WithheldSamples);
        Assert.Equal([0, 1, 5], Decisions("sbr-header-unbuildable.aac"));
    }

    // Five payloads before the first header: the frames are decoded as the core alone and withheld, with the frame of the header and the one after it.
    [Fact]
    public void FramesBeforeTheFirstHeaderAreWithheldNotMeasuredAsTheCoreAlone()
    {
        StreamMeasurements m = Measure("sbr-cut-before-header.aac").Measurements!;

        Assert.Equal(0, m.LostSamples);
        Assert.Equal(7 * Frame, m.WithheldSamples);
        Assert.Equal(7 * Frame, m.WithheldByReason.AfterGap);
        Assert.Equal(5 * Frame, m.Samples);
        Assert.Equal([7, 0, 5], Decisions("sbr-cut-before-header.aac"));
    }

    // A failed SBR CRC leaves the frame decoded as read, and its output is withheld as "checksum failed" and not as a gap.
    [Fact]
    public void AFailedSbrChecksumStaysDecodedAndIsWithheldAsChecksumFailed()
    {
        StreamMeasurements m = Measure("sbr-crc-checked.aac").Measurements!;

        Assert.Equal(0, m.LostSamples);
        Assert.Equal(4 * Frame, m.WithheldSamples);
        Assert.Equal(4 * Frame, m.WithheldByReason.ChecksumFailed);
        Assert.Equal([6, 0, 0], Decisions("sbr-crc-checked.aac"));
    }

    // A stream whose payloads are all usable has the decision of every payload as applied, and nothing is lost or withheld.
    [Fact]
    public void AUsablePayloadIsApplied()
    {
        StreamInfo stream = Measure("sbr-too-many-patches.aac");

        Assert.Equal(0, stream.Measurements!.SkippedSamples);
        Assert.Equal([6, 0, 0], Decisions("sbr-too-many-patches.aac"));
    }
}
