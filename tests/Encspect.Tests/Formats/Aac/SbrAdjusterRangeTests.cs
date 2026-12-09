using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The adjuster's gains and estimates on a crafted low band whose energy overflows a float: gain * gain * estimate would reach NaN (0 * infinity) without the bounds.
public class SbrAdjusterRangeTests
{
    [Theory]
    [InlineData(1e30f)]
    [InlineData(1e19f)]
    public void AHugeLowBandLeavesTheHighBandFinite(float amplitude)
    {
        (SbrTables? tables, _) = Sbr.Tables(new SbrHeader { StartFrequency = 5, StopFrequency = 7, FrequencyScale = 2, AlterScale = 1, XoverBand = 0, NoiseBands = 2 }, 48000, esbr: false);
        var layout = new SbrLayout(tables!, 48000);
        var channel = new SbrChannel();
        Array.Fill(channel.HighRe, amplitude);
        Array.Fill(channel.HighIm, amplitude);

        int[] header = new int[SbrRecord.FirstChannel];
        int[] frame = new int[SbrRecord.Ps];
        frame[SbrRecord.EnvelopeCount] = 1;
        frame[SbrRecord.NoiseCount] = 1;
        frame[SbrRecord.Transient] = 1;
        frame[SbrRecord.Borders + 1] = 16;
        frame[SbrRecord.NoiseBorders + 1] = 16;
        header[SbrRecord.LimiterGains] = 2;
        header[SbrRecord.SmoothingMode] = 1;
        float[] energies = new float[64];
        Array.Fill(energies, 1000f);
        float[] floors = new float[64];
        Array.Fill(floors, 1f);

        channel.Adjust(layout, frame, header, energies, floors, reset: true);

        for (int i = 0; i < channel.HighRe.Length; i++)
        {
            Assert.True(float.IsFinite(channel.HighRe[i]) && float.IsFinite(channel.HighIm[i]), $"column {i / 64}, band {i % 64}");
        }
    }
}
