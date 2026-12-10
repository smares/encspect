using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// A crafted huge low band through the generator and the adjusters: the generator's covariances overflow (infinity minus infinity gives NaN coefficients) and gain * gain * estimate reaches
// NaN (0 times infinity) where the energy of the generated bands overflows a float. Every output stays finite.
public class SbrAdjusterRangeTests
{
    private static SbrLayout Layout(bool esbr)
    {
        (SbrTables? tables, _) = Sbr.Tables(new SbrHeader { StartFrequency = 5, StopFrequency = 7, FrequencyScale = 2, AlterScale = 1, XoverBand = 0, NoiseBands = 2 }, 48000, esbr);
        return new SbrLayout(tables!, 48000);
    }

    private static void FillLowBand(SbrChannel channel, float amplitude)
    {
        var random = new Random(3);
        for (int i = 0; i < channel.LowRe.Length; i++)
        {
            channel.LowRe[i] = (float)(random.NextDouble() - 0.5) * amplitude;
            channel.LowIm[i] = (float)(random.NextDouble() - 0.5) * amplitude;
        }
    }

    private static void AssertFinite(SbrChannel channel)
    {
        for (int i = 0; i < channel.HighRe.Length; i++)
        {
            Assert.True(float.IsFinite(channel.HighRe[i]) && float.IsFinite(channel.HighIm[i]), $"column {i / 64}, band {i % 64}");
        }
    }

    [Theory]
    [InlineData(1e10f)]
    [InlineData(1e17f)]
    [InlineData(1e30f)]
    public void AHugeLowBandLeavesTheHighBandFinite(float amplitude)
    {
        SbrLayout layout = Layout(false);
        var channel = new SbrChannel();
        FillLowBand(channel, amplitude);

        int[] header = new int[SbrRecord.FirstChannel];
        int[] frame = new int[SbrRecord.Ps];
        frame[SbrRecord.EnvelopeCount] = 1;
        frame[SbrRecord.NoiseCount] = 1;
        frame[SbrRecord.Transient] = 1;
        frame[SbrRecord.Borders + 1] = 16;
        frame[SbrRecord.NoiseBorders + 1] = 16;
        frame.AsSpan(SbrRecord.InverseFilterMode, 5).Fill(3);
        header[SbrRecord.LimiterGains] = 2;
        header[SbrRecord.SmoothingMode] = 1;
        float[] energies = new float[64];
        Array.Fill(energies, 1000f);
        float[] floors = new float[64];
        Array.Fill(floors, 1f);

        channel.Generate(layout, frame, new float[8]);
        AssertFinite(channel);
        channel.Adjust(layout, frame, header, energies, floors, reset: true);
        AssertFinite(channel);
    }

    // The adjuster of predictive vector coding, with the predicted energies at their cap.
    [Theory]
    [InlineData(1e10f)]
    [InlineData(1e30f)]
    public void AHugeLowBandLeavesTheHighBandOfAPvcFrameFinite(float amplitude)
    {
        SbrLayout layout = Layout(true);
        var channel = new SbrChannel(32, false, 32, esbr: true);
        FillLowBand(channel, amplitude);

        int[] header = new int[SbrRecord.FirstChannel];
        int[] frame = new int[SbrRecord.Ps];
        header[SbrRecord.LimiterGains] = 2;
        header[SbrRecord.SmoothingMode] = 1;
        float[] floors = new float[64];
        Array.Fill(floors, 1f);
        frame[SbrRecord.PatchingMode] = 1;
        channel.BuildPvcGrid(frame);
        frame.AsSpan(SbrRecord.InverseFilterMode, 5).Fill(3);
        Array.Fill(channel.PvcOutput, 1e15f);

        channel.Generate(layout, frame, new float[8]);
        AssertFinite(channel);
        channel.AdjustPvc(layout, frame, header, floors, 0, 0, reset: true);
        AssertFinite(channel);
    }
}
