using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

public class LdMpsBankTests
{
    // Analysis and synthesis of the banks of low delay MPEG Surround (ISO/IEC 23003-2 7.14.2) rebuild a band-limited signal, delayed, with a gain of 1; no decoder is a reference here.
    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    public void Analysis_and_synthesis_rebuild_a_band_limited_signal(int bands)
    {
        var analysis = new SbrQmf(analysisBands: bands, isLdMps: true);
        var synthesis = new SbrQmf(isLdMps: true);
        float[] input = new float[bands * 200];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = (float)((0.5 * Math.Sin(2 * Math.PI * 0.0071 * i)) + (0.3 * Math.Sin((2 * Math.PI * 0.093 * i) + 1)) + (0.2 * Math.Sin((2 * Math.PI * 0.21 * i) + 2)));
        }

        float[] output = new float[input.Length];
        float[] re = new float[64];
        float[] im = new float[64];
        for (int t = 0; t < input.Length / bands; t++)
        {
            analysis.Analyze(input.AsSpan(t * bands, bands), re, im);
            synthesis.SynthesizeMps(re, im, output.AsSpan(t * bands, bands), bands);
        }

        (int delay, double snr, double gain) = Best(input, output, bands * 10);

        Assert.InRange(gain, 0.999, 1.001);
        Assert.True(snr > 60, $"delay {delay}, {snr:F1} dB");
        Assert.Equal(bands == 64 ? 256 : 128, delay);
    }

    private static (int Delay, double Snr, double Gain) Best(float[] input, float[] output, int skip)
    {
        (int Delay, double Snr, double Gain) best = (0, double.NegativeInfinity, 0);
        for (int delay = 0; delay < 1024; delay++)
        {
            double xy = 0, xx = 0;
            for (int i = skip; i + delay < output.Length; i++)
            {
                xy += input[i] * (double)output[i + delay] / 64;
                xx += input[i] * (double)input[i];
            }

            double gain = xy / xx;
            double error = 0;
            for (int i = skip; i + delay < output.Length; i++)
            {
                double d = (output[i + delay] / 64.0) - input[i];
                error += d * d;
            }

            double snr = 10 * Math.Log10(xx / (error + 1e-30));
            if (snr > best.Snr)
            {
                best = (delay, snr, gain);
            }
        }

        return best;
    }
}
