using Encspect.Core;
using Encspect.Host;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// What the decoder writes after a gap is what the undamaged stream decodes to, within the noise generator's restart (the spans of docs/design/lossy-decoders.md): every block written after the
// withheld span is within MaximumDb of the same block of the undamaged decode.
public class AacSbrGapAccuracyTests
{
    private const double MaximumDb = -25;

    private sealed class Capture : IPcmSink
    {
        public SortedDictionary<long, float[][]> Blocks { get; } = [];

        public void Write(PcmBlock block)
        {
            var copy = new float[block.Channels][];
            for (int c = 0; c < block.Channels; c++)
            {
                copy[c] = block.Floats.Slice(c * block.Stride, block.Length).ToArray();
            }

            Blocks[block.Position] = copy;
        }

        public void End(long samples)
        {
        }
    }

    private static (Capture Pcm, StreamMeasurements Measurements) Run(string name, byte[] file)
    {
        var capture = new Capture();
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions(), Output = _ => capture } };
        StreamInfo info = Analyzer.CreateDefault().Analyze(name, new MemoryStream(file), options).Streams.Single();
        return (capture, info.Measurements!);
    }

    // The error to signal ratio, in dB, of each block written by the damaged decode against the intact block at the position it came from (the cut ADTS frame moves the positions after it).
    private static void AssertAccurate(string label, Capture intact, Capture damaged)
    {
        Assert.NotEmpty(damaged.Blocks);

        // The first three blocks written after the first gap in the written positions (the withheld span); what comes later is the baseline of the noise generator's restart.
        List<KeyValuePair<long, float[][]>> written = [.. damaged.Blocks];
        int first = 1;
        while (first < written.Count && written[first].Key == written[first - 1].Key + written[first - 1].Value[0].Length)
        {
            first++;
        }

        Assert.True(first + 3 <= written.Count, $"{label}: no block is written after the gap");
        for (int index = first; index < first + 3; index++)
        {
            (long position, float[][] block) = (written[index].Key, written[index].Value);
            double best = double.MaxValue;
            foreach (long shift in new long[] { 0, 2048, -2048 })
            {
                // The first block after the withheld span starts after SBR's delayed output, so it is the end of the block it is compared with.
                long start = position + shift;
                float[][]? reference = intact.Blocks.Where(x => x.Key <= start && x.Key + x.Value[0].Length == start + block[0].Length).Select(x => x.Value).FirstOrDefault();
                if (reference is null)
                {
                    continue;
                }

                int at = reference[0].Length - block[0].Length;

                double error = 0;
                double signal = 0;
                for (int c = 0; c < block.Length; c++)
                {
                    for (int i = 0; i < block[c].Length; i++)
                    {
                        double d = block[c][i] - reference[c][at + i];
                        error += d * d;
                        signal += (double)reference[c][at + i] * reference[c][at + i];
                    }
                }

                best = Math.Min(best, 10 * Math.Log10(Math.Max(error, 1e-30) / Math.Max(signal, 1e-30)));
            }

            Assert.True(best < MaximumDb, $"{label}: block {index - first + 1} after the gap, at {position}, differs from the undamaged decode by {best:F1} dB");
        }
    }

    [Theory]
    [InlineData("sample-kit/external-winamp-aacplus-he-cbr64-adts.aac", 20)]
    [InlineData("sample-kit/external-winamp-aacplus-he-cbr64-adts.aac", 77)]
    [InlineData("sample-kit/external-winamp-aacplus-he-cbr64-adts.aac", 41)]
    [InlineData("sample-kit/external-winamp-aacplus-he-cbr64-adts.aac", 60)]
    [InlineData("sample-kit/external-winamp-aacplus-he-cbr64-adts.aac", 150)]
    public void AnAdtsStreamAfterACutFrameDecodesAsTheUndamagedOneDoes(string name, int frame)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        (Capture intact, _) = Run(name, file);
        (Capture damaged, _) = Run(name, AacSbrGapTests.CutAdtsFrame(file, frame));

        AssertAccurate($"{name} frame {frame}", intact, damaged);
    }

    [Theory]
    [InlineData("xaac-esbr-copy-up-mono.m4a", 10)]
    [InlineData("xaac-esbr-8-3.m4a", 10)]
    [InlineData("xaac-esbr-2-1.m4a", 10)]
    [InlineData("xaac-esbr-pvc-mono.m4a", 10)]
    [InlineData("xaac-mps212.m4a", 10)]
    public void AnMp4StreamAfterALostSampleDecodesAsTheUndamagedOneDoes(string name, int lost)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        (Capture intact, _) = Run(name, file);
        (Capture damaged, _) = Run(name, UsacGapTests.LoseSample(file, lost));

        AssertAccurate($"{name} sample {lost}", intact, damaged);
    }
}
