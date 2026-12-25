using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Decoding;

// The tables and filters of the PlusV synthesis (docs/design/mp3v.md, "The signal path", "Sines" and "Noise"). Everything here is at full scale 1.0.
internal static class PlusVKernels
{
    // The taps of one side of the 1:2 upsampler's half-band filter at the odd offsets -63 to 63, a windowed sinc with cutoff at a quarter of the output rate.
    public const int HalfBandTaps = 64;

    // The upsampler's delay at the output rate, and the input samples its history holds.
    public const int Delay = 63;

    // The output samples that still depend on the input before them: twice the delay.
    public const int FilterTail = 2 * Delay;

    // The noise filters' reach on each side.
    public const int NoiseReach = 63;

    public const int NoiseBands = 7;

    private const double Beta = 9.95;
    private const double WindowHalf = 65;

    private static readonly double[] HalfBand = BuildHalfBand();
    private static readonly double[][] Bands = BuildBands();
    private static readonly double[] Quarter = BuildQuarter();
    private static readonly double[] SineAmplitudes = BuildAmplitudes(0.25);
    private static readonly double[] NoiseLevels = BuildAmplitudes(1);

    // The amplitude of a sine of the level value times its step in dB (PlusV Specification 1.1, 4.1.1): 2^((v*R - 188) / 12) / 4 of full scale.
    public static double SineAmplitude(int decibels) => SineAmplitudes[Math.Clamp(decibels, 0, 191)];

    // The factor of a noise level relative to the unit noise (of a sine of amplitude one quarter); 0 is mute (4.1.1).
    public static double NoiseFactor(int level, int decibels) => level == 0 ? 0 : NoiseLevels[Math.Clamp(decibels, 0, 191)];

    // The sine of a phase of 65,536 steps per turn.
    public static double Sine(int phase)
    {
        int p = phase & 0xFFFF;
        int half = p & 0x7FFF;
        double value = Quarter[half <= 0x4000 ? half : 0x8000 - half];
        return p < 0x8000 ? value : -value;
    }

    // The noise of sample n of the stream: a hash of its number, so that it has no state; evenly distributed in -1 to 1.
    public static double Noise(long n)
    {
        ulong x = ((ulong)n * 0x9E3779B97F4A7C15UL) + 0x9E3779B97F4A7C15UL;
        x ^= x >> 30;
        x *= 0xBF58476D1CE4E5B9UL;
        x ^= x >> 27;
        x *= 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return ((long)(x >> 40) - (1 << 23)) * (1.0 / (1 << 23));
    }

    // The seven bands' noise for count samples from first: white holds the noise from first - NoiseReach to first + count + NoiseReach - 1. into[b] gets band b. Two samples are
    // computed at a time, each with its sum in the order of the taps; count is even.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void FilterNoise(ReadOnlySpan<double> white, int count, double[][] into)
    {
        Span<Vector128<double>> folded = stackalloc Vector128<double>[NoiseReach + 1];
        ReadOnlySpan<double> source = white[..(count + (2 * NoiseReach))];
        for (int n = 0; n < count; n += 2)
        {
            int center = n + NoiseReach;
            folded[0] = Vector128.Create(source.Slice(center, 2));
            for (int j = 1; j <= NoiseReach; j++)
            {
                folded[j] = Vector128.Create(source.Slice(center - j, 2)) + Vector128.Create(source.Slice(center + j, 2));
            }

            for (int b = 0; b < NoiseBands; b++)
            {
                double[] q = Bands[b];
                Vector128<double> sum = Vector128<double>.Zero;
                for (int j = 0; j <= NoiseReach; j++)
                {
                    sum += Vector128.Create(q[j]) * folded[j];
                }

                sum.CopyTo(into[b].AsSpan(n, 2));
            }
        }
    }

    // Upsamples the core and the high band together: out[2i] and out[2i + 1] come from the inputs up to i. low and high hold Delay samples of history before the count new ones.
    // The core goes through the low-pass half-band filter and the high band through the same filter with every second tap's sign turned, the high-pass one. As above, two input
    // samples are filtered at a time; count is even.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Upsample(ReadOnlySpan<double> low, ReadOnlySpan<double> high, int count, Span<float> output)
    {
        double[] taps = HalfBand;
        for (int i = 0; i < count; i += 2)
        {
            int at = i + Delay;
            Vector128<double> filtered = Vector128<double>.Zero;
            for (int j = 0; j < HalfBandTaps; j++)
            {
                filtered += Vector128.Create(taps[j]) * (Vector128.Create(low.Slice(at - j, 2)) - Vector128.Create(high.Slice(at - j, 2)));
            }

            Vector128<double> direct = Vector128.Create(low.Slice(at - 31, 2)) + Vector128.Create(high.Slice(at - 31, 2));
            output[2 * i] = (float)filtered.GetElement(0);
            output[(2 * i) + 1] = (float)direct.GetElement(0);
            output[(2 * i) + 2] = (float)filtered.GetElement(1);
            output[(2 * i) + 3] = (float)direct.GetElement(1);
        }
    }

    // The full-rate path: the core, at the output rate, only delayed, and the high band upsampled and added. core holds Delay samples of history before 2 * count new ones.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddHigh(ReadOnlySpan<double> core, ReadOnlySpan<double> high, int count, Span<float> output)
    {
        double[] taps = HalfBand;
        for (int i = 0; i < count; i += 2)
        {
            int at = i + Delay;
            Vector128<double> filtered = Vector128<double>.Zero;
            for (int j = 0; j < HalfBandTaps; j++)
            {
                filtered += Vector128.Create(taps[j]) * Vector128.Create(high.Slice(at - j, 2));
            }

            output[2 * i] = (float)(core[2 * i] - filtered.GetElement(0));
            output[(2 * i) + 1] = (float)(core[(2 * i) + 1] + high[at - 31]);
            output[(2 * i) + 2] = (float)(core[(2 * i) + 2] - filtered.GetElement(1));
            output[(2 * i) + 3] = (float)(core[(2 * i) + 3] + high[at - 30]);
        }
    }

    private static double Sinc(double x) => x == 0 ? 1 : DetMath.Sin(Math.PI * x) / (Math.PI * x);

    // The modified Bessel function of order 0, from its power series.
    private static double Bessel(double x)
    {
        double sum = 1;
        double term = 1;
        for (int k = 1; k <= 40; k++)
        {
            double factor = x / (2 * k);
            term *= factor * factor;
            sum += term;
        }

        return sum;
    }

    private static double Window(int offset)
    {
        double r = offset / WindowHalf;
        return Bessel(Beta * Math.Sqrt(1 - (r * r))) / Bessel(Beta);
    }

    private static double[] BuildHalfBand()
    {
        var taps = new double[HalfBandTaps];
        for (int j = 0; j < HalfBandTaps; j++)
        {
            int m = (2 * j) - 63;
            taps[j] = Sinc(m / 2.0) * Window(Math.Abs(m));
        }

        return taps;
    }

    // Band b of the output's spectrum is mirrored to (7 - b) / 16 to (8 - b) / 16 cycles per sample at half the output rate; each filter is scaled so that its noise, after the
    // upsampler, has the power of a sine of amplitude one quarter (PlusV Specification 1.1, 6.3; the noise's variance is one third). Band 0 lies at the upsampler's cutoff, where
    // part of it is lost, which the scale makes up.
    private static double[][] BuildBands()
    {
        var bands = new double[NoiseBands][];
        for (int b = 0; b < NoiseBands; b++)
        {
            double low = (7 - b) / 16.0;
            double high = (8 - b) / 16.0;
            var q = new double[NoiseReach + 1];
            for (int j = 0; j <= NoiseReach; j++)
            {
                q[j] = ((2 * high * Sinc(2 * high * j)) - (2 * low * Sinc(2 * low * j))) * Window(j);
            }

            double scale = Math.Sqrt(3 * 0.25 * 0.25 / 2 / UpsampledPower(q));
            for (int j = 0; j <= NoiseReach; j++)
            {
                q[j] *= scale;
            }

            bands[b] = q;
        }

        return bands;
    }

    // The mean power of the upsampler's output for white noise of variance 1 through the symmetric filter of half q: its two phases are the filter's output itself and that
    // output through the half-band taps.
    private static double UpsampledPower(double[] q)
    {
        double direct = 0;
        for (int i = -NoiseReach; i <= NoiseReach; i++)
        {
            direct += q[Math.Abs(i)] * q[Math.Abs(i)];
        }

        double filtered = 0;
        for (int n = 0; n < (2 * NoiseReach) + HalfBandTaps; n++)
        {
            double sum = 0;
            for (int j = 0; j < HalfBandTaps; j++)
            {
                int i = n - j - NoiseReach;
                if (i >= -NoiseReach && i <= NoiseReach)
                {
                    sum += HalfBand[j] * q[Math.Abs(i)];
                }
            }

            filtered += sum * sum;
        }

        return (direct + filtered) / 2;
    }

    private static double[] BuildQuarter()
    {
        var table = new double[0x4001];
        for (int i = 0; i <= 0x4000; i++)
        {
            table[i] = DetMath.Sin(Math.PI * i / 0x8000);
        }

        return table;
    }

    private static double[] BuildAmplitudes(double scale)
    {
        var table = new double[192];
        for (int i = 0; i < table.Length; i++)
        {
            table[i] = scale * DetMath.Pow(2, (i - 188) / 12.0);
        }

        return table;
    }
}
