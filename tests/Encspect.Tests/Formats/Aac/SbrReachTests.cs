using Encspect.Core;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;
using Encspect.Tests.Decoding;

namespace Encspect.Tests.Formats.Aac;

// SBR's delayed output after a lost unit (DelayedOutput, docs/design/damaged-units.md): every sample written after the gap equals the undamaged decode's, with the noise filling and SBR's noise floor
// and sinusoids left out of both decodes, so the reach covers what the delay carries over. 4:1 with the harmonic transposer, the longest reach; MPEG Surround 2-1-2 with stereoConfigIndex 1,
// whose SBR runs before the upmix.
public class SbrReachTests
{
    private sealed class Capture : IPcmSink
    {
        public Dictionary<long, float> Samples { get; } = [];

        public void Write(PcmBlock block)
        {
            for (int c = 0; c < block.Channels; c++)
            {
                for (int i = 0; i < block.Length; i++)
                {
                    Samples[((block.Position + i) * 2) + c] = block.Floats[(c * block.Stride) + i];
                }
            }
        }

        public void End(long samples)
        {
        }
    }

    private static Capture Run(string name, byte[] file)
    {
        var capture = new Capture();
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => d is UsacDecoder ? new UsacDecoder { ForComparison = true } : d)];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        analyzer.Analyze(name, new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => capture } });
        return capture;
    }

    [Theory]
    [InlineData("aac", "xaac-esbr-4-1.m4a", 5, 4096)]
    [InlineData("aac", "xaac-mps212.m4a", 10, 2048)]
    public void WhatIsWrittenAfterALostUnitIsTheUndamagedDecodes(string folder, string name, int lost, long unit)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, folder, name));
        Capture intact = Run(name, file);
        Capture damaged = Run(name, UsacGapTests.LoseSample(file, lost));

        long gap = intact.Samples.Keys.Where(k => !damaged.Samples.ContainsKey(k)).Min();
        List<KeyValuePair<long, float>> after = [.. damaged.Samples.Where(x => x.Key > gap)];
        Assert.NotEmpty(after);

        // A sample lost this way takes its positions with it, so the positions after it are one unit behind the intact stream's.
        double worst = new long[] { 0, unit }.Min(shift => after.Max(x => intact.Samples.TryGetValue(x.Key + (shift * 2), out float same) ? Math.Abs(x.Value - same) * 32768.0 : double.MaxValue));
        Assert.True(worst <= DamageRule.MaximumLsb, $"{name}: {worst:F1} LSB after the gap");
    }

    // fdk-aac's linear prediction stream: the ACELP gain threshold of the unit after the loss is unknown until an ACELP frame where both ends of it make the same gain, 76 units of TCX later in
    // the file's last but one (616 LSB there without this), so that unit and the one after it are left out of the measurements.
    [Fact]
    public void TheAcelpGainThresholdAfterALossIsLeftOutWhereItStillCounts()
    {
        const string name = "xhe-fdk-mono-rap1.m4a";
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };

        (byte[] entry, List<byte[]> units) = DecoderWorkTests.AacCases.Mp4Units(file);
        units[39] = [0];
        WithheldCounts withheld = Analyzer.CreateDefault().Analyze(name, new MemoryStream(LdMpsWithheldTests.MovieOf(entry, units, 4096)), options).Streams.Single().Measurements!.WithheldByReason;

        // The gap's own samples, more while the chirp factors may differ, and the file's last ACELP frame with the unit after it.
        Assert.Equal(32768, withheld.AfterGap);
    }

    // HE-AAC of the Windows encoder, one unit lost: the chirp factors' smoothing restarts, and the frames are left out until the recursion from both ends agrees (26.6 LSB of 16 bits without it).
    [Fact]
    public void TheChirpFactorsAfterALossAreLeftOutUntilTheyAgree()
    {
        const string name = "windows-he-m4a-cbr-six44.m4a";
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };

        (byte[] entry, List<byte[]> units) = DecoderWorkTests.AacCases.Mp4Units(file);
        units[22] = [0];
        WithheldCounts withheld = Analyzer.CreateDefault().Analyze(name, new MemoryStream(LdMpsWithheldTests.MovieOf(entry, units, 2048)), options).Streams.Single().Measurements!.WithheldByReason;

        Assert.Equal(12288, withheld.AfterGap);
    }

    // MPEG Surround 2-1-2 with smoothed phases, one unit lost: the span lasts until less than 1/32,768 of the lost phases is left (35,779 samples were left out before). That the
    // decorrelator's slots count from the unit where SBR has settled, in code both upmixes share, is LdMpsWithheldTests'.
    [Fact]
    public void TheSmoothedPhasesKeepTheSpanAfterALoss()
    {
        const string name = "xhe-fdk-lead-24k.m4a";
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };

        (byte[] entry, List<byte[]> units) = DecoderWorkTests.AacCases.Mp4Units(file);
        units[8] = [0];
        WithheldCounts withheld = Analyzer.CreateDefault().Analyze(name, new MemoryStream(LdMpsWithheldTests.MovieOf(entry, units, 2048)), options).Streams.Single().Measurements!.WithheldByReason;

        Assert.Equal(45056, withheld.AfterGap);
    }
}
