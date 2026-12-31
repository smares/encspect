using Encspect.Core;
using Encspect.Host;
using Encspect.Tests.Support;

namespace Encspect.Tests.Formats.Aac;

// Coupling channel elements where the decoder has to decide something the cross-checks cannot (docs/formats/aac.md, "Coupling channel elements").
public class CouplingDecodingTests
{
    private static (Report Report, VorbisStreams.RecordingSink Sink) Decode(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", name));
        var sink = new VorbisStreams.RecordingSink();
        using var stream = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze(name, stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => sink, Measure = new MeasureOptions() } });
        return (report, sink);
    }

    // The target codes no spectral data: what the element adds is all its output.
    [Fact]
    public void AnElementCoupledToTargetsThatCodeNothingIsStillHeard()
    {
        (Report report, VorbisStreams.RecordingSink sink) = Decode("coupling-silent-target-pce.aac");
        double[] energy = new double[3];
        foreach ((_, float[][] channels) in sink.Blocks)
        {
            for (int c = 0; c < 3; c++)
            {
                energy[c] += channels[c].Sum(x => (double)x * x);
            }
        }

        Assert.All(energy, e => Assert.True(e > 0));
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    // A gain beyond a float's range is held to a finite one: the samples stay finite and the measurer counts none.
    [Fact]
    public void AGainBeyondTheFloatRangeLeavesFiniteSamples()
    {
        (Report report, VorbisStreams.RecordingSink sink) = Decode("coupling-extreme-gain-pce.aac");
        Assert.NotEmpty(sink.Blocks);
        Assert.All(sink.Blocks, b => Assert.All(b.Channels, ch => Assert.All(ch, x => Assert.True(float.IsFinite(x)))));
        Assert.DoesNotContain(report.Findings, f => f.Code == "measure.non-finite-samples");
    }

    [Fact]
    public void AnElementWhoseWindowStateDiffersFromItsTargetsIsReported()
    {
        (Report report, _) = Decode("coupling-window-mismatch-pce.aac");
        Assert.Single(report.Findings, f => f.Code == "decode.coupling-window-mismatch");
        (Report matching, _) = Decode("coupling-targets-pce.aac");
        Assert.DoesNotContain(matching.Findings, f => f.Code == "decode.coupling-window-mismatch");
    }

    // The frames from the third on follow bytes that hold none, a loss. The element switched independently adds through its own filter bank, whose state the first block after the loss
    // rebuilds: that block is left out, and the one after it is whole.
    [Fact]
    public void AfterALossOnlyTheFirstBlockIsLeftOut()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "coupling-independent-pce.aac"));
        const int TwoFrames = 111 + 112;
        using var stream = new MemoryStream([.. data.AsSpan(0, TwoFrames), .. new byte[20], .. data.AsSpan(TwoFrames)]);

        Report report = Analyzer.CreateDefault().Analyze("coupling.aac", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Measure = new MeasureOptions() } });

        Assert.Equal(1024, report.Streams.Single().Measurements!.WithheldByReason.AfterGap);
    }
}
