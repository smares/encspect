using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Decoding.Mp3Pro;

// The complex QMF banks of ISO/IEC 14496-3, 4.6.18.4, in double precision: 32 bands on the core's samples (analysis, 320 taps) and 64 bands to the output (synthesis, 640 taps),
// with the prototype window of Table 4.A.89. The transforms are direct matrix products over tables built once from DetMath.SinCos, summed in a fixed order.
internal static class Mp3ProQmf
{
    public const int Taps = 640;

    // c[n] = QmfQ31[n] / 2^31.
    public static readonly double[] Window = CreateWindow();

    // The analysis kernel e^(j pi (2k + 1)(4m - 1) / 256), k = 0 to 31, m = 0 to 63, scaled by 2.
    private static readonly double[] AnalysisCos = new double[32 * 64];
    private static readonly double[] AnalysisSin = new double[32 * 64];

    // The synthesis kernel over n = 0 to 127 at pi (2k + 1)(2n - 255) / 256, k = 0 to 63.
    private static readonly double[] SynthesisCos = new double[64 * 128];
    private static readonly double[] SynthesisSin = new double[64 * 128];

    // c[64 j + i] / 64.
    private static readonly double[] SynthesisWindow = new double[Taps];

    static Mp3ProQmf()
    {
        for (int k = 0; k < 32; k++)
        {
            for (int m = 0; m < 64; m++)
            {
                DetMath.SinCos((((2 * k) + 1) * ((4 * m) - 1) % 512 + 512) % 512, 512, out double sin, out double cos);
                AnalysisCos[(k * 64) + m] = 2 * cos;
                AnalysisSin[(k * 64) + m] = 2 * sin;
            }
        }

        for (int k = 0; k < 64; k++)
        {
            for (int n = 0; n < 128; n++)
            {
                DetMath.SinCos((((2 * k) + 1) * ((2 * n) - 255) % 512 + 512) % 512, 512, out double sin, out double cos);
                SynthesisCos[(k * 128) + n] = cos;
                SynthesisSin[(k * 128) + n] = sin;
            }
        }

        for (int i = 0; i < Taps; i++)
        {
            SynthesisWindow[i] = Window[i] / 64.0;
        }
    }

    private static double[] CreateWindow()
    {
        ReadOnlySpan<int> q31 = SbrFormatData.QmfQ31;
        var window = new double[q31.Length];
        for (int i = 0; i < window.Length; i++)
        {
            window[i] = q31[i] / 2147483648.0;
        }

        return window;
    }

    // One analysis slot. z holds the core samples (16-bit scale) with the newest at index position + 31: z[n] = samples[position + 31 - n], n = 0 to 319, so the history of
    // 288 samples precedes position. Writes 32 complex bands.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Analyze(ReadOnlySpan<double> samples, int position, Span<double> real, Span<double> imaginary)
    {
        Span<double> u = stackalloc double[64];
        for (int m = 0; m < 64; m++)
        {
            double sum = 0;
            for (int j = 0; j < 5; j++)
            {
                int n = m + (64 * j);
                sum += samples[position + 31 - n] * Window[2 * n];
            }

            u[m] = sum;
        }

        for (int k = 0; k < 32; k++)
        {
            double re = 0;
            double im = 0;
            int row = k * 64;
            for (int m = 0; m < 64; m++)
            {
                re += u[m] * AnalysisCos[row + m];
                im += u[m] * AnalysisSin[row + m];
            }

            real[k] = re;
            imaginary[k] = im;
        }
    }

    // The synthesis' state: the last ten slots' 128 values.
    internal sealed class SynthesisState
    {
        public readonly double[] V = new double[10 * 128];

        public int Newest;

        public void Clear()
        {
            Array.Clear(V);
            Newest = 0;
        }
    }

    // One synthesis slot from 64 complex bands: 64 output samples.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Synthesize(SynthesisState state, ReadOnlySpan<double> real, ReadOnlySpan<double> imaginary, Span<double> output)
    {
        state.Newest = (state.Newest + 9) % 10;
        Span<double> v = state.V.AsSpan(state.Newest * 128, 128);
        v.Clear();
        for (int k = 0; k < 64; k++)
        {
            double re = real[k];
            double im = imaginary[k];
            if (re == 0 && im == 0)
            {
                continue;
            }

            int row = k * 128;
            for (int n = 0; n < 128; n++)
            {
                v[n] += (re * SynthesisCos[row + n]) - (im * SynthesisSin[row + n]);
            }
        }

        for (int i = 0; i < 64; i++)
        {
            double sum = 0;
            for (int j = 0; j < 10; j++)
            {
                int slot = (state.Newest + j) % 10;
                sum += state.V[(slot * 128) + ((j & 1) * 64) + i] * SynthesisWindow[(64 * j) + i];
            }

            output[i] = sum;
        }
    }
}
