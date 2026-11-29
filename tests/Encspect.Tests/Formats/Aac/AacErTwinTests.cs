using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// The hand-built error resilient files that come in pairs (aac_er_fixtures.py, "twins"): one with no resilience tool, one with all three, coding the same values, scalefactors and noise.
// The virtual codebooks, RVLC and the reordering of the spectral data only carry what a plain file carries another way, so a decoder that reads them back right decodes both to the same
// samples. No reference decoder shows this for ER AAC LTP, and FFmpeg's refuses the files with the tools.
public class AacErTwinTests
{
    public static TheoryData<string> Kinds => ["lc", "ltp", "ld"];

    private static PcmHashSink Decode(string name)
    {
        var sink = new PcmHashSink();
        var options = new AnalysisOptions
        {
            Decoding = new DecodeOptions
            {
                Output = stream =>
                {
                    sink.Format(stream.Format);
                    return sink;
                },
            },
        };
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "mp4", name));
        Analyzer.CreateDefault().Analyze(name, file, options);
        return sink;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void TheToolsDecodeToTheSamplesOfThePlainFile(string kind)
    {
        PcmHashSink plain = Decode($"er-{kind}-twin-plain.m4a");
        PcmHashSink tools = Decode($"er-{kind}-twin-tools.m4a");

        Assert.True(plain.Samples > 0);
        Assert.Equal(plain.Samples, tools.Samples);
        Assert.Equal(plain.Hash(), tools.Hash());
    }
}
