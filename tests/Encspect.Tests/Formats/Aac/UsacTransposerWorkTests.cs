using System.Diagnostics;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Encspect.Tests.Host;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.Aac;

// The weight of the QMF-based harmonic transposer (UsacFrameDecoder.HarmonicUnits an output sample, three passes at a reset) against the costliest pass of any header the decoder accepts, at
// every rate, with pitches of 0, 12, 50 and 100, at the FLAC reference's time per unit. Alone (the ComplexityTests collection) and in the nightly run only, like the other timing tests.
[Collection(nameof(ComplexityTests))]
[Trait("Category", "Nightly")]
public class UsacTransposerWorkTests(ITestOutputHelper output)
{
    private static readonly int[] Rates = [16000, 22050, 24000, 32000, 44100, 48000, 64000, 88200, 96000];
    private static readonly int[] Pitches = [0, 12, 50, 100];

    // Nanoseconds per output sample (2,048 a frame at the ratio 2:1) of one pass, the best of several runs.
    private static double PassNanoseconds(SbrLayout layout, int pitch)
    {
        var transposer = new SbrTransposer();
        transposer.Configure(layout);
        float[] lowRe = new float[(8 + 32 + 32) * 64];
        float[] lowIm = new float[lowRe.Length];
        float[] phaseRe = new float[(8 + 32) * 64];
        float[] phaseIm = new float[phaseRe.Length];
        var random = new Random(1);
        for (int i = 0; i < lowRe.Length; i++)
        {
            lowRe[i] = (float)(random.NextDouble() - 0.5) * 1000;
            lowIm[i] = (float)(random.NextDouble() - 0.5) * 1000;
        }

        double best = double.MaxValue;
        for (int round = 0; round < 5; round++)
        {
            var clock = Stopwatch.StartNew();
            for (int frame = 0; frame < 20; frame++)
            {
                transposer.Apply(lowRe, lowIm, 40, phaseRe, phaseIm, 8, pitch);
            }

            best = Math.Min(best, clock.Elapsed.TotalSeconds * 1e9 / 20 / 2048);
        }

        return best;
    }

    [Fact]
    public void TheCostliestPassStaysWithinTheWeight()
    {
        double worst = 0;
        string where = "";
        var seen = new HashSet<string>();
        foreach (int rate in Rates)
        {
            for (int scale = 1; scale <= 3; scale++)
            {
                for (int start = 0; start < 16; start++)
                {
                    for (int stop = 0; stop < 14; stop++)
                    {
                        (SbrTables? tables, _) = Sbr.Tables(new SbrHeader { StartFrequency = start, StopFrequency = stop, FrequencyScale = scale, AlterScale = 1, XoverBand = 0, NoiseBands = 2 }, rate, esbr: true);
                        if (tables is null || tables.Kx > 32)
                        {
                            continue;
                        }

                        var layout = new SbrLayout(tables, rate);
                        if (!seen.Add($"{tables.Low[0]} {tables.Low[^1]} {layout.MaxStretch} {string.Join(',', layout.Crossover)}"))
                        {
                            continue;
                        }

                        foreach (int pitch in Pitches)
                        {
                            double ns = PassNanoseconds(layout, pitch);
                            if (ns > worst)
                            {
                                worst = ns;
                                where = $"{rate} Hz, kx {tables.Kx}, end {tables.Low[^1]}, pitch {pitch}";
                            }
                        }
                    }
                }
            }
        }

        double reference = Encspect.Tests.Decoding.DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
        double units = worst / reference;
        output.WriteLine($"The costliest pass ({where}) takes {worst:F1} ns a sample, {units:F0} units at {reference:F3} ns a unit; the weight is {UsacFrameDecoder.HarmonicUnits}.");
        Assert.True(units <= UsacFrameDecoder.HarmonicUnits * 2.0, $"A pass costs {units:F0} units a sample against the weight of {UsacFrameDecoder.HarmonicUnits}.");
    }
}
