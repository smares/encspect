using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The state the QMF-based harmonic transposer starts with.
public class UsacTransposerTests
{
    private static SbrHeader Header(int start, int stop, int xover) => new() { StartFrequency = start, StopFrequency = stop, FrequencyScale = 2, AlterScale = 1, XoverBand = xover, NoiseBands = 2 };

    private static SbrLayout? Layout(int start, int stop, int xover)
    {
        (SbrTables? tables, _) = Sbr.Tables(Header(start, stop, xover), 48000, esbr: true);
        return tables is null || tables.Kx > 32 ? null : new SbrLayout(tables, 48000);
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
