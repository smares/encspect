using System.Diagnostics;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.Aac;

// The QMF-based harmonic transposer's cost, and the state it starts with.
public class UsacTransposerTests(ITestOutputHelper output)
{
    private static SbrHeader Header(int start, int stop, int xover) => new() { StartFrequency = start, StopFrequency = stop, FrequencyScale = 2, AlterScale = 1, XoverBand = xover, NoiseBands = 2 };

    private static SbrLayout? Layout(int start, int stop, int xover)
    {
        (SbrTables? tables, _) = Sbr.Tables(Header(start, stop, xover), 48000, esbr: true);
        return tables is null || tables.Kx > 32 ? null : new SbrLayout(tables, 48000);
    }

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
            for (int frame = 0; frame < 40; frame++)
            {
                transposer.Apply(lowRe, lowIm, 40, phaseRe, phaseIm, 8, pitch);
            }

            best = Math.Min(best, clock.Elapsed.TotalSeconds * 1e9 / 40 / 2048);
        }

        return best;
    }

    // The weight of the transposer (UsacFrameDecoder.HarmonicUnits a sample, three passes at a reset) against the costliest pass of any header the decoder accepts, at the FLAC reference's time per unit.
    [Fact]
    public void TheCostliestPassStaysWithinTheWeight()
    {
        double worst = 0;
        for (int start = 0; start < 16; start++)
        {
            for (int stop = 0; stop < 14; stop++)
            {
                SbrLayout? layout = Layout(start, stop, 0);
                if (layout is not null)
                {
                    worst = Math.Max(worst, Math.Max(PassNanoseconds(layout, 0), PassNanoseconds(layout, 100)));
                }
            }
        }

        double reference = Encspect.Tests.Decoding.DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
        double units = worst / reference;
        output.WriteLine($"The costliest pass takes {worst:F1} ns a sample, {units:F0} units at {reference:F3} ns a unit; the weight is {UsacFrameDecoder.HarmonicUnits}.");
        Assert.True(units <= UsacFrameDecoder.HarmonicUnits * 2.0, $"A pass costs {units:F0} units a sample against the weight of {UsacFrameDecoder.HarmonicUnits}.");
    }

    // libxaac zero-initializes the flag of every channel and eSBR never sets it to -1 at a reset; HE-AAC's SBR starts at -1.
    [Fact]
    public void TheShortEnvelopeFlagStartsAtZeroForEsbrAndAtMinusOneForSbr()
    {
        Assert.Equal(0, new SbrChannel(32, false, 32, esbr: true).ShortPrevious);
        Assert.Equal(-1, new SbrChannel().ShortPrevious);
        var channel = new SbrChannel(32, false, 32, esbr: true);
        channel.ResetState(esbr: true);
        Assert.Equal(0, channel.ShortPrevious);
        channel.Reset(esbr: true);
        Assert.Equal(0, channel.ShortPrevious);
    }

    // A reset primes the transposer with the pitch of the frame before, which the element takes from its first channel for both channels of a pair (libxaac passes the element's first frame
    // data to each channel's reset).
    [Fact]
    public void TheResetPrimesWithThePitchItIsGiven()
    {
        SbrLayout layout = Layout(5, 7, 0)!;
        float[][] phase = new float[3][];
        int[] priming = [0, 0, 40];
        for (int run = 0; run < 3; run++)
        {
            var channel = new SbrChannel(32, false, 32, esbr: true);
            var random = new Random(5);
            float[] core = new float[1024];
            for (int frame = 0; frame < 3; frame++)
            {
                for (int i = 0; i < core.Length; i++)
                {
                    core[i] = (float)(random.NextDouble() - 0.5) * 8000;
                }

                channel.Analyze(core);
                if (frame < 2)
                {
                    channel.Transpose(layout, frame == 0, 30, 0);
                    channel.Carry();
                }
                else
                {
                    channel.Transpose(layout, true, 30, priming[run]);
                }
            }

            phase[run] = (float[])channel.PhaseRe!.Clone();
        }

        Assert.Equal(phase[0], phase[1]);
        Assert.NotEqual(phase[0], phase[2]);
    }
}
