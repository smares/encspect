using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// A frame whose SBR payload cannot be used is a gap, like any unit the decoder cannot decode, and the output after it is withheld; frames under a header whose tables cannot be built are withheld,
// and frames before the first SBR header are written as the core upsampled and left out of the measurements ("no SBR header"), never measured as the core alone; a failed SBR CRC stays decoded and is withheld as "checksum failed" (docs/design/mp3pro.md, "Sharing with
// AAC's SBR"; docs/design/damaged-units.md). Each fixture has 2,048 samples of output a frame.
public class AacUnusableSbrTests
{
    private const int Frame = 2048;

    // SBR's delayed output of the last left-out frame, at the start of the frame after it.
    private const int Delayed = 962;

    private static StreamInfo Measure(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", name));
        return Analyzer.CreateDefault().Analyze(name, new MemoryStream(file, writable: false), new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } }).Streams.Single();
    }

    // Where the decoder wrote samples, as runs of frames (first, end): a lost or withheld span is a jump between two runs.
    private static (long First, long End)[] Written(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", name));
        var sink = new RunSink();
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } };
        Analyzer.CreateDefault().Analyze(name, new MemoryStream(file, writable: false), options);
        return [.. sink.Runs.Select(r => (r.First / Frame, r.End / Frame))];
    }

    private sealed class RunSink : IPcmSink
    {
        public List<(long First, long End)> Runs { get; } = [];

        public void Write(PcmBlock block)
        {
            if (block.Length == 0)
            {
                return;
            }

            if (Runs.Count > 0 && Runs[^1].End == block.Position)
            {
                Runs[^1] = (Runs[^1].First, block.Position + block.Length);
            }
            else
            {
                Runs.Add((block.Position, block.Position + block.Length));
            }
        }

        public void End(long samples)
        {
        }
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

    // A block whose payload cannot be used and that breaks later in an element is lost whole once: the report's lost samples and the measurements' agree.
    [Fact]
    public void ABlockLostForItsPayloadAndForALaterElementCountsOnce()
    {
        const string name = "sbr-lost-then-broken-element.aac";
        StreamInfo stream = Measure(name);

        Assert.Equal(Frame, stream.LostSamples);
        Assert.Equal(Frame, stream.Measurements!.LostSamples);
        Assert.Equal([(0, 5), (9, 12)], Written(name));
    }

    // 4.5.2.8.2.2 puts an SBR payload after every single channel and channel pair element: a block with none, in a stream decoded with SBR, is lost like one whose payload cannot be used.
    [Fact]
    public void ABlockWithNoSbrPayloadInAStreamWithSbrIsLost()
    {
        const string name = "sbr-payload-missing.aac";
        StreamInfo stream = Measure(name);

        Assert.Equal(Frame, stream.LostSamples);
        Assert.Equal(Frame, stream.Measurements!.LostSamples);
        Assert.Equal((3 * Frame) + Delayed, stream.Measurements!.WithheldByReason.AfterGap);
        Assert.Equal([(0, 6), (10, 12)], Written(name));
        Assert.Equal([11, 0, 0], Decisions(name));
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
        Assert.Equal((3 * Frame) + Delayed, m.WithheldSamples);
        Assert.Equal((3 * Frame) + Delayed, m.WithheldByReason.AfterGap);
        Assert.Equal((12 * Frame) - Delayed, m.Samples);
        Assert.Equal([15, 1, 0], Decisions(name));
        Assert.Equal(Frame, Measure(name).LostSamples);
        Assert.Equal([(0, 5), (9, 16)], Written(name));
    }

    // The header's frame is lost, the frames after it under the tables that cannot be built are withheld, and so are the frame of the next usable header and the one after it.
    [Fact]
    public void AHeaderWhoseTablesCannotBeBuiltLosesItsFrameAndWithholdsTheFramesAfterIt()
    {
        StreamMeasurements m = Measure("sbr-header-recovered.aac").Measurements!;

        Assert.Equal(Frame, m.LostSamples);
        Assert.Equal((5 * Frame) + Delayed, m.WithheldSamples);
        Assert.Equal((10 * Frame) - Delayed, m.Samples);
        Assert.Equal([12, 1, 3], Decisions("sbr-header-recovered.aac"));
        Assert.Equal((5 * Frame) + Delayed, m.WithheldByReason.AfterGap);
        Assert.Equal(Frame, Measure("sbr-header-recovered.aac").LostSamples);
        Assert.Equal([(0, 2), (8, 16)], Written("sbr-header-recovered.aac"));
    }

    // Without a later usable header nothing is measured: the frames are no core-only output.
    [Fact]
    public void AStreamWhoseOnlyHeaderCannotBeBuiltMeasuresNothing()
    {
        StreamMeasurements m = Measure("sbr-header-unbuildable.aac").Measurements!;

        Assert.Equal(0, m.Samples);
        Assert.Equal(Frame, m.LostSamples);
        Assert.Equal(5 * Frame, m.WithheldSamples);
        Assert.Equal(5 * Frame, m.WithheldByReason.AfterGap);
        Assert.Equal([0, 1, 5], Decisions("sbr-header-unbuildable.aac"));
        Assert.Empty(Written("sbr-header-unbuildable.aac"));
    }

    // Five payloads before the first header: the frames are the core upsampled (4.5.2.8.2), written and left out of the measurements ("no SBR header"); the frame of the header and the one after it,
    // whose filter-bank history comes from that stretch, are written and left out the same way. There is no hole and no gap.
    [Fact]
    public void FramesBeforeTheFirstHeaderAreWrittenButNotMeasuredAsTheCoreAlone()
    {
        StreamMeasurements m = Measure("sbr-cut-before-header.aac").Measurements!;

        Assert.Equal(0, m.LostSamples);
        Assert.Equal((7 * Frame) + Delayed, m.WithheldSamples);
        Assert.Equal(0, m.WithheldByReason.AfterGap);
        Assert.Equal((7 * Frame) + Delayed, m.WithheldByReason.NoSbrHeader);
        Assert.Equal((5 * Frame) - Delayed, m.Samples);
        Assert.Equal([7, 0, 5], Decisions("sbr-cut-before-header.aac"));
        Assert.Equal([(0, 12)], Written("sbr-cut-before-header.aac"));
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

    // The first block decides the stream is AAC LC: no stage uses the payload, so the broken one costs nothing, in the stream's figures and in the decoder's.
    [Fact]
    public void ABrokenPayloadInAStreamDecidedAsLcLosesNothing()
    {
        const string name = "sbr-lc-decided-broken-grid.aac";
        StreamInfo stream = Measure(name);

        Assert.Equal("AAC LC", stream.Codec);
        Assert.Equal(0, stream.LostSamples);
        Assert.Equal(0, stream.Measurements!.LostSamples);
        Assert.Equal(0, stream.Measurements.WithheldSamples);
        Assert.Equal([(0, 5)], Written(name));  // ten blocks of 1,024 samples, written whole
    }

    // The first frame carries the header with data that cannot be read, and the last frame's payload cannot be read: both are lost, and the frames between decode under the header of the first.
    [Fact]
    public void TheFirstAndTheLastFrameCanBeLost()
    {
        const string name = "sbr-first-and-last-invalid.aac";
        StreamInfo stream = Measure(name);

        Assert.Equal(2 * Frame, stream.LostSamples);
        Assert.Equal(2 * Frame, stream.Measurements!.LostSamples);
        Assert.Equal([(4, 9)], Written(name));
    }

    // A bad header in each of four frames: each frame is lost, and the frames up to the next usable header are withheld.
    [Fact]
    public void ABadHeaderRepeatedInLaterFramesLosesEachOfThem()
    {
        const string name = "sbr-header-repeated-unbuildable.aac";
        StreamInfo stream = Measure(name);

        Assert.Equal(4 * Frame, stream.LostSamples);
        Assert.Equal([(0, 2), (10, 14)], Written(name));
    }

    // A parametric stereo stream cut before its first header: its frames before the header and the frames until the first ps_data that codes across frequency are written, with no hole; the broken
    // payload loses its frame.
    [Fact]
    public void AParametricStereoStreamCutBeforeItsHeaderWaitsForItsParameters()
    {
        const string name = "sbr-ps-cut-before-header.aac";
        StreamInfo stream = Measure(name);

        Assert.Equal(Frame, stream.LostSamples);
        Assert.Equal([(0, 14), (18, 22)], Written(name));
    }

    // A block of a single channel element and a channel pair element is the core upsampled whole where one payload comes before its header, and lost whole where one cannot be read.
    [Fact]
    public void ABlockWithTwoElementsIsLostOrWithheldWhole()
    {
        const string name = "sbr-two-elements.aac";
        StreamInfo stream = Measure(name);

        Assert.Equal(Frame, stream.LostSamples);
        Assert.Equal([(0, 9), (13, 14)], Written(name));
    }

    // Low-delay SBR: a block that ends inside its SBR data is lost as well.
    [Fact]
    public void ABlockOfLowDelaySbrThatEndsInsideItsDataIsLost()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "eld-sbr-truncated.m4a"));
        StreamInfo stream = Analyzer.CreateDefault().Analyze("eld-sbr-truncated.m4a", new MemoryStream(file, writable: false)).Streams.Single();

        Assert.Equal(1024, stream.LostSamples);
    }
}
