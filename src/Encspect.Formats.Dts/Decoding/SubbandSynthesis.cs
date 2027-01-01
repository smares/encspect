using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Dts.Decoding;

// The synthesis filter bank of one channel (C.3.6), of 32 bands or of X96's 64 (6.2.3, D.9): the cosine modulation of the subband samples of each slot into a vector of as many
// values, a history of 16 such vectors and the filter of 16 taps a band, summed into one sample a band a slot, with the partial sums of the second half carried to the next slot.
// All in single precision, in the order of the pseudo-code.
internal sealed class SubbandSynthesis
{
    public const int Bands = 32;
    public const int WideBands = 2 * Bands;
    private const int TapsPerBand = 16;

    // C.3.6 PreCalCosMod for M bands, H = M / 2: H x H values of cos((2i + 1)(2k + 1) pi / 2M), H x H of cos(i(2k + 1) pi / M), then H and H scale factors.
    private static readonly float[] CosMod32 = CreateCosMod(Bands);
    private static readonly float[] CosMod64 = CreateCosMod(WideBands);
    private static readonly float[] Perfect = [.. FilterTables.PerfectReconstruction.ToArray().Select(v => (float)v)];
    private static readonly float[] NonPerfect = [.. FilterTables.NonPerfectReconstruction.ToArray().Select(v => (float)v)];
    private static readonly float[] Wide = [.. FilterTables.Synthesis64.ToArray().Select(v => (float)v)];

    private readonly int _bands;
    private readonly float[] _x;
    private readonly float[] _z;
    private readonly float[] _in;

    public SubbandSynthesis(int bands = Bands)
    {
        _bands = bands;
        _x = new float[TapsPerBand * bands];
        _z = new float[2 * bands];
        _in = new float[bands];
    }

    public void Reset()
    {
        Array.Clear(_x);
        Array.Clear(_z);
    }

    private static float[] CreateCosMod(int bands)
    {
        int half = bands / 2;
        var table = new float[(2 * half * half) + (2 * half)];
        int j = 0;
        for (int k = 0; k < half; k++)
        {
            for (int i = 0; i < half; i++)
            {
                table[j++] = (float)DetMath.Cos((((2 * i) + 1) * ((2 * k) + 1)) * Math.PI / (2 * bands));
            }
        }

        for (int k = 0; k < half; k++)
        {
            for (int i = 0; i < half; i++)
            {
                table[j++] = (float)DetMath.Cos(i * ((2 * k) + 1) * Math.PI / bands);
            }
        }

        for (int k = 0; k < half; k++)
        {
            table[j++] = (float)(0.25 / (2 * DetMath.Cos(((2 * k) + 1) * Math.PI / (4 * bands))));
        }

        for (int k = 0; k < half; k++)
        {
            table[j++] = (float)(-0.25 / (2 * DetMath.Sin(((2 * k) + 1) * Math.PI / (4 * bands))));
        }

        return table;
    }

    // slots slots of the subband samples subbands[band * stride + slot] (the bands from active up are zero), to as many samples a slot as there are bands in output.
    // isPerfect selects the 32-band filter that FILTS names; the 64-band bank has one.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Run(ReadOnlySpan<float> subbands, int stride, int slots, int active, bool isPerfect, Span<float> output)
    {
        int bands = _bands;
        int half = bands / 2;
        int taps = _x.Length;
        float[] cosMod = bands == Bands ? CosMod32 : CosMod64;
        float[] coefficients = bands == WideBands ? Wide : isPerfect ? Perfect : NonPerfect;
        float[] x = _x;
        float[] z = _z;
        float[] xin = _in;
        Span<float> sum = stackalloc float[WideBands / 2];
        Span<float> difference = stackalloc float[WideBands / 2];
        for (int slot = 0; slot < slots; slot++)
        {
            for (int band = 0; band < bands; band++)
            {
                xin[band] = band < active ? subbands[(band * stride) + slot] : 0f;
            }

            int j = 0;
            for (int k = 0; k < half; k++)
            {
                float a = 0f;
                for (int i = 0; i < half; i++)
                {
                    a += (xin[2 * i] + xin[(2 * i) + 1]) * cosMod[j++];
                }

                sum[k] = a;
            }

            for (int k = 0; k < half; k++)
            {
                float b = 0f;
                for (int i = 0; i < half; i++)
                {
                    b += (i > 0 ? xin[2 * i] + xin[(2 * i) - 1] : xin[0]) * cosMod[j++];
                }

                difference[k] = sum[k] - b;
                sum[k] += b;
            }

            // The newest vector goes to the front of the history.
            for (int i = taps - 1; i >= bands; i--)
            {
                x[i] = x[i - bands];
            }

            for (int k = 0; k < half; k++)
            {
                x[k] = cosMod[j + k] * sum[k];
            }

            for (int k = 0; k < half; k++)
            {
                x[bands - k - 1] = cosMod[j + half + k] * difference[k];
            }

            for (int i = 0, k = bands - 1; i < bands; i++, k--)
            {
                float acc = z[i];
                for (int m = 0; m < taps; m += 2 * bands)
                {
                    acc += coefficients[i + m] * (x[i + m] - x[m + k]);
                }

                z[i] = acc;
            }

            for (int i = 0, k = bands - 1; i < bands; i++, k--)
            {
                float acc = z[bands + i];
                for (int m = 0; m < taps; m += 2 * bands)
                {
                    acc += coefficients[bands + i + m] * (-x[i + m] - x[m + k]);
                }

                z[bands + i] = acc;
            }

            Span<float> destination = output.Slice(slot * bands, bands);
            for (int i = 0; i < bands; i++)
            {
                destination[i] = z[i];
            }

            for (int i = 0; i < bands; i++)
            {
                z[i] = z[i + bands];
                z[i + bands] = 0f;
            }
        }
    }
}
