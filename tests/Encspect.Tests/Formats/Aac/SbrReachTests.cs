using Encspect.Core;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// SBR's delayed output after a lost unit (DelayedOutput, docs/design/damaged-units.md): every sample written after the gap equals the undamaged decode's, with the noise filling and SBR's noise floor
// and sinusoids left out of both decodes, so the reach covers what the delay carries over. 4:1 with the harmonic transposer, the longest reach; MPEG Surround 2-1-2 with stereoConfigIndex 1,
// whose SBR runs before the upmix, and with 3, whose SBR runs behind it.
public class SbrReachTests
{
    private const double MaximumLsb = 4;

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
    [InlineData("mp4", "xhe-aac-mps212-sbr-after-upmix.m4a", 10, 2048)]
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
        Assert.True(worst <= MaximumLsb, $"{name}: {worst:F1} LSB after the gap");
    }
}
