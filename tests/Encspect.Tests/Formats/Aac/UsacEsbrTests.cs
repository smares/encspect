using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// eSBR of the USAC decoder at the ratio 2:1 with copy-up patching. exhale-sbr.m4a and xaac-random-access.m4a use nothing else and decode whole; xaac-esbr-2-1.m4a goes on with the harmonic
// transposer after its first units, which the decoder does not decode yet: those units are withheld as a mode transition and the units after them depend on SBR state they lost.
public class UsacEsbrTests
{
    private static Report Analyze(string name)
    {
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        return Analyzer.CreateDefault().Analyze(name, file, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink(), Measure = new MeasureOptions() } });
    }

    [Theory]
    [InlineData("exhale-sbr.m4a")]
    [InlineData("xaac-random-access.m4a")]
    public void AStreamOfCopyUpPatchingDecodesWhole(string name)
    {
        Report report = Analyze(name);

        StreamInfo stream = report.Streams.Single();
        Assert.Equal(0, stream.Measurements!.WithheldByReason.ModeTransition);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.esbr-not-decoded" or "decode.not-possible");
    }

    [Fact]
    public void AFrameOfTheHarmonicTransposerIsWithheldAndCounted()
    {
        Report report = Analyze("xaac-esbr-2-1.m4a");

        StreamInfo stream = report.Streams.Single();
        Assert.True(stream.Measurements!.WithheldByReason.ModeTransition > 0);
        Finding finding = Assert.Single(report.Findings, f => f.Code == "decode.esbr-not-decoded");
        Assert.Contains("the harmonic transposer", finding.Message);
    }
}
