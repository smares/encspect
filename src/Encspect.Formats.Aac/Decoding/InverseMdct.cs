using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The inverse MDCT of the filter bank (ISO/IEC 14496-3 4.6.11.3.1) for a window of n samples and n/2 coefficients:
//   y[i] = scale * sum over k of X[k] cos(2 pi / n * (i + 1/2 + n/4) * (k + 1/2)),
// computed as a DCT-IV of the coefficients by a complex FFT of n/4 points with pre and post twiddles, then unfolded to the n samples. The FFT is radix 2 where n/4 is a power of two; where
// it is a power of two times an odd number (the 240 points of the low delay codec's windows of 960 samples), it is that many radix-2 FFTs of the interleaved subsequences, combined by
// direct sums in a fixed order. The tables come from DetMath and the
// butterflies are element-wise float operations in an order that depends on n alone, so the output is the same on every platform. libxaac's filter bank (Apache 2.0) computes the
// same sum in fixed point; this one is the sum in single precision.
internal sealed class InverseMdct
{
    private readonly int _n;
    private readonly int _m;
    private readonly int _h;
    private readonly float[] _preCos;
    private readonly float[] _preSin;
    private readonly float[] _postCos;
    private readonly float[] _postSin;
    private readonly float[] _twiddleCos;
    private readonly float[] _twiddleSin;
    private readonly int[] _reverse;
    private readonly int _odd;
    private readonly int _power;
    private readonly float[]? _combinedRe;
    private readonly float[]? _combinedIm;
    private readonly float[] _re;
    private readonly float[] _im;
    private readonly float[] _u;
    private readonly float[] _folded;

    public InverseMdct(int n, float scale)
    {
        _n = n;
        _m = n / 2;
        _h = n / 4;
        Scale = scale;
        _preCos = new float[_h];
        _preSin = new float[_h];
        _postCos = new float[_h];
        _postSin = new float[_h];
        for (int j = 0; j < _h; j++)
        {
            DetMath.SinCos(j, 2 * _m, out double sin, out double cos);
            _preCos[j] = (float)cos;
            _preSin[j] = (float)sin;
            DetMath.SinCos((4 * j) + 1, 8 * _m, out sin, out cos);
            _postCos[j] = (float)cos;
            _postSin[j] = (float)sin;
        }

        // h = odd * power, the power a power of two.
        _power = _h & -_h;
        _odd = _h / _power;
        int half = _odd == 1 ? Math.Max(1, _h / 2) : _h;
        _twiddleCos = new float[half];
        _twiddleSin = new float[half];
        for (int j = 0; j < half; j++)
        {
            DetMath.SinCos(j, _h, out double sin, out double cos);
            _twiddleCos[j] = (float)cos;
            _twiddleSin[j] = (float)sin;
        }

        _reverse = new int[_h];
        int bits = System.Numerics.BitOperations.Log2((uint)_power);
        for (int i = 0; i < _h; i++)
        {
            // Input j goes to the subsequence j mod odd, at the bit-reversed place of j / odd.
            int n1 = i / _odd;
            int r = 0;
            for (int b = 0; b < bits; b++)
            {
                if ((n1 & (1 << b)) != 0)
                {
                    r |= 1 << (bits - 1 - b);
                }
            }

            _reverse[i] = ((i % _odd) * _power) + r;
        }

        if (_odd > 1)
        {
            _combinedRe = new float[_h];
            _combinedIm = new float[_h];
        }

        _re = new float[_h];
        _im = new float[_h];
        _u = new float[_m];
        _folded = new float[_m];
    }

    public float Scale { get; }

    // Transforms the n/2 coefficients into the n samples of the window, unwindowed.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Transform(ReadOnlySpan<float> spectrum, Span<float> output)
    {
        int m = _m;
        Dct4(spectrum);
        float[] u = _u;
        float scale = Scale;
        int quarter = m / 2;
        for (int i = 0; i < quarter; i++)
        {
            output[i] = u[i + quarter] * scale;
        }

        for (int i = quarter; i < quarter + m; i++)
        {
            output[i] = -u[(3 * quarter) - 1 - i] * scale;
        }

        for (int i = quarter + m; i < _n; i++)
        {
            output[i] = -u[i - (3 * quarter)] * scale;
        }
    }

    // The forward transform of the window's n samples (windowed by the caller) into the n/2 coefficients,
    //   X[k] = sum over i of z[i] cos(2 pi / n * (i + 1/2 + n/4) * (k + 1/2)),
    // as the long-term prediction needs it (ISO/IEC 14496-3 4.6.7.3, as the encoder's filter bank): the n samples fold into n/2 and the DCT-IV, its own inverse, finishes it.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Forward(ReadOnlySpan<float> window, Span<float> spectrum, float scale)
    {
        int m = _m;
        int half = m / 2;
        float[] folded = _folded;
        for (int j = 0; j < half; j++)
        {
            folded[j] = -window[(3 * half) - 1 - j] - window[j + (3 * half)];
        }

        for (int j = half; j < m; j++)
        {
            folded[j] = window[j - half] - window[(3 * half) - 1 - j];
        }

        Dct4(folded);
        float[] u = _u;
        for (int k = 0; k < m; k++)
        {
            spectrum[k] = u[k] * scale;
        }
    }

    // The DCT-IV of the n/2 values, unscaled (the linear prediction domain core's TCX frames take it as it is).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void DctIv(ReadOnlySpan<float> input, Span<float> output)
    {
        Dct4(input);
        _u.AsSpan(0, _m).CopyTo(output);
    }

    // The DCT-IV of the n/2 values into _u: u[j] = sum over k of x[k] cos(pi / m * (j + 1/2) * (k + 1/2)), by a complex FFT of n/4 points with pre and post twiddles.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Dct4(ReadOnlySpan<float> spectrum)
    {
        int m = _m;
        int h = _h;
        float[] re = _re;
        float[] im = _im;
        for (int j = 0; j < h; j++)
        {
            float a = spectrum[2 * j];
            float b = spectrum[m - 1 - (2 * j)];
            float pc = _preCos[j];
            float ps = _preSin[j];
            int r = _reverse[j];
            re[r] = (a * pc) + (b * ps);
            im[r] = (b * pc) - (a * ps);
        }

        for (int length = 2; length <= _power; length <<= 1)
        {
            int half = length >> 1;
            int stride = h / length;
            for (int start = 0; start < h; start += length)
            {
                for (int j = 0; j < half; j++)
                {
                    float wc = _twiddleCos[j * stride];
                    float ws = _twiddleSin[j * stride];
                    int p = start + j;
                    int q = p + half;
                    float xr = (re[q] * wc) + (im[q] * ws);
                    float xi = (im[q] * wc) - (re[q] * ws);
                    re[q] = re[p] - xr;
                    im[q] = im[p] - xi;
                    re[p] += xr;
                    im[p] += xi;
                }
            }
        }

        if (_odd > 1)
        {
            // X[k] = sum over r of W_h^(r k) Y_r[k mod power], r the subsequences in order, with the sign of the butterflies above.
            float[] cr = _combinedRe!;
            float[] ci = _combinedIm!;
            for (int k = 0; k < h; k++)
            {
                int k1 = k % _power;
                float sr = re[k1];
                float si = im[k1];
                for (int r = 1; r < _odd; r++)
                {
                    int t = (r * k) % h;
                    float wc = _twiddleCos[t];
                    float ws = _twiddleSin[t];
                    float yr = re[(r * _power) + k1];
                    float yi = im[(r * _power) + k1];
                    sr += (yr * wc) + (yi * ws);
                    si += (yi * wc) - (yr * ws);
                }

                cr[k] = sr;
                ci[k] = si;
            }

            re = cr;
            im = ci;
        }

        float[] u = _u;
        for (int k = 0; k < h; k++)
        {
            float qc = _postCos[k];
            float qs = _postSin[k];
            float wr = (re[k] * qc) + (im[k] * qs);
            float wi = (im[k] * qc) - (re[k] * qs);
            u[2 * k] = wr;
            u[m - 1 - (2 * k)] = -wi;
        }
    }
}
