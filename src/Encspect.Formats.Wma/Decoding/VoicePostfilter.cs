using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding;

// The postfilter of a frame (docs/design/wma-voice-decoding.md, "Postfilter" and "The denoise filter"), in the reading of FFmpeg 6.1.1: the inverse filter, the smoothing of the
// excitation, the resynthesis, the denoise filter, the gain control and the DC filter, for each half of 80 samples. The filters are single precision; the transforms of the denoise filter
// are the sums of their definitions (small: 128, 64 and 65 points) in double precision with tables from DetMath, rounded to single where the description rounds.
internal sealed class VoicePostfilter
{
    private const int Half = 80;
    private const int TailLength = 47;
    private const int Points = 128;
    private const double Pi = Math.PI;

    private readonly VoiceParameters _p;
    private readonly int _k;
    private readonly int _history;
    private readonly float[] _inverse;
    private readonly float[] _resynthesis;
    private readonly float[] _tail = new float[TailLength];
    private readonly float[] _coefficients = new float[16];
    private readonly float[] _next = new float[Half];
    private readonly float[] _filtered = new float[Half];
    private readonly double[] _omega = new double[16];
    private readonly double[] _lsp = new double[16];
    private readonly double[] _cosine = new double[Points];
    private readonly double[] _sine = new double[Points];

    // cos(pi m / 63) for m = 0 to 125, sin(pi m / 65) and cos(pi m / 65) for m = 0 to 129 (the angles of the DCT, the DST and the odd extension, all periodic in m).
    private readonly double[] _dctMatrix = new double[64 * 64];
    private readonly double[] _dstMatrix = new double[64 * 64];
    private readonly double[] _tapCosines = new double[TailLength * 64];
    private readonly double[] _tapSines = new double[TailLength * 64];
    private readonly double[] _cosine63 = new double[126];
    private readonly double[] _sine63 = new double[126];
    private readonly double[] _sine65 = new double[130];
    private readonly double[] _cosine65 = new double[130];
    private readonly float[] _phaseCosine = new float[256];
    private readonly float[] _phaseSine = new float[256];
    private readonly float[] _taps = new float[TailLength];
    private readonly double[] _logs = new double[65];
    private readonly double[] _theta = new double[65];
    private readonly double[] _gains = new double[65];
    private readonly double[] _dct = new double[64];
    private readonly double[] _phases = new double[65];
    private readonly double[] _realBins = new double[65];
    private readonly double[] _imaginaryBins = new double[65];
    private readonly float[] _fullTap = new float[TailLength];
    private readonly float[] _result = new float[Half];
    // ln 1.0331663, the step of the energy table (the description gives the ratio, not its logarithm).
    private static readonly double LogEnergyStep = DetMath.Ln(1.0331663);

    // The largest gain-control factor: the description gives no bound, so this is chosen (not determined) well above the factors of any decoded speech (about 1) and keeps a crafted stream's memory finite.
    private const float MaxControl = 1e6f;

    private float _gainControl;
    private float _dc0;
    private float _dc1;

    public VoicePostfilter(VoiceParameters parameters, int history)
    {
        _p = parameters;
        _k = parameters.LspCount;
        _history = history;
        _inverse = new float[history + 480];
        _resynthesis = new float[16];
        for (int i = 0; i < Points; i++)
        {
            DetMath.SinCos(i, Points, out _sine[i], out _cosine[i]);
        }

        for (int m = 0; m < 126; m++)
        {
            _cosine63[m] = DetMath.Cos(Pi * m / 63);
            _sine63[m] = DetMath.Sin(Pi * m / 63);
        }

        for (int m = 0; m < 130; m++)
        {
            _sine65[m] = DetMath.Sin(Pi * m / 65);
            _cosine65[m] = DetMath.Cos(Pi * m / 65);
        }

        // The matrices of the three sums: the DCT's cos(pi n k / 63), the DST's sin(pi (n + 1)(k + 1) / 65) and the inverse transform's cos and sin(2 pi k m / 128).
        for (int k = 0; k < 64; k++)
        {
            for (int n = 0; n < 64; n++)
            {
                _dctMatrix[(k * 64) + n] = _cosine63[(n * k) % 126];
                _dstMatrix[(k * 64) + n] = _sine65[((n + 1) * (k + 1)) % 130];
            }
        }

        for (int m = 0; m < TailLength; m++)
        {
            for (int k = 0; k < 64; k++)
            {
                _tapCosines[(m * 64) + k] = _cosine[(k * m) & (Points - 1)];
                _tapSines[(m * 64) + k] = _sine[(k * m) & (Points - 1)];
            }
        }

        for (int j = 0; j < 256; j++)
        {
            DetMath.SinCos((2 * j) + 1, 2048, out double sin, out double cos);
            _phaseSine[j] = (float)sin;
            _phaseCosine[j] = (float)cos;
        }
    }

    public void Reset()
    {
        Array.Clear(_inverse);
        Array.Clear(_resynthesis);
        Array.Clear(_tail);
        _gainControl = 0;
        _dc0 = 0;
        _dc1 = 0;
    }

    // The disturbances of a trial decoder (TwinSpan).
    public void Disturb(int twin)
    {
        for (int i = 0; i < _history; i++)
        {
            _inverse[i] = (float)(0.1 * TwinSpan.Disturbance(twin, i));
        }

        for (int i = 0; i < _resynthesis.Length; i++)
        {
            _resynthesis[i] = (float)(0.3 * TwinSpan.Disturbance(twin, i));
        }

        for (int i = 0; i < _tail.Length; i++)
        {
            _tail[i] = (float)(0.1 * TwinSpan.Disturbance(twin, i + 1));
        }

        _gainControl = (float)(1 + (0.5 * TwinSpan.Disturbance(twin, 1)));
        _dc0 = (float)(0.1 * TwinSpan.Disturbance(twin, 2));
        _dc1 = (float)(0.1 * TwinSpan.Disturbance(twin, 3));
    }

    public void Nudge(int twin, int round)
    {
        for (int i = 0; i < _history; i++)
        {
            _inverse[i] += TwinSpan.Step(twin, round, i, 1) / 32768f;
        }

        for (int i = 0; i < _resynthesis.Length; i++)
        {
            _resynthesis[i] += TwinSpan.Step(twin, round, i, 1) / 32768f;
        }
    }

    public void Flush()
    {
        Flush(_inverse.AsSpan(0, _history));
        Flush(_resynthesis);
        Flush(_tail);
        _gainControl = FlushValue(_gainControl);
        _dc0 = FlushValue(_dc0);
        _dc1 = FlushValue(_dc1);
    }

    private static float FlushValue(float value) => Math.Abs(value) < 1e-30f ? 0 : value;

    private static void Flush(Span<float> values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (Math.Abs(values[i]) < 1e-30f)
            {
                values[i] = 0;
            }
        }
    }

    // After a superframe: the inverse filter's history keeps the last samples.
    public void Commit() => Array.Copy(_inverse, 480, _inverse, 0, _history);

    // Filters the frame's 160 samples of the synthesis (offset 16 in the buffer) into the output.
    public void Frame(VoiceLsp lsp, double[] start, double[] end, float[] synthesis, float[] output, int frameStart, int type, byte[] descriptor, int firstPitch)
    {
        int fixedKind = descriptor[3];
        for (int half = 0; half < 2; half++)
        {
            for (int k = 0; k < _k; k++)
            {
                _omega[k] = half == 0 ? 0.5 * (start[k] + end[k]) : end[k];
            }

            lsp.Coefficients(_omega, _coefficients);
            int at = frameStart + (half * Half);
            Inverse(synthesis, at);
            bool smooth = fixedKind >= 2;
            float[] input = smooth ? Smooth(at, firstPitch) : null!;
            Resynthesize(smooth ? input : null, at);
            Denoise(type, fixedKind);
            Control(synthesis, output, at);
        }
    }

    // The inverse filter: epsilon(i) = s(i) + sum a'(k-1) s(i-k).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Inverse(float[] synthesis, int at)
    {
        for (int i = 0; i < Half; i++)
        {
            int n = 16 + at + i;
            float sum = 0;
            for (int j = 1; j <= _k; j++)
            {
                sum += _coefficients[j - 1] * synthesis[n - j];
            }

            _inverse[_history + at + i] = synthesis[n] + sum;
        }
    }

    // The smoothing: where a lag near the pitch correlates, the excitation is pulled toward its value one lag back; the result is the input of the resynthesis.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private float[] Smooth(int at, int firstPitch)
    {
        int low = Math.Max(_p.MinPitch, firstPitch - 3);
        int high = Math.Max(low, Math.Min(_p.MaxPitch, firstPitch + 3));
        float best = 0;
        int lag = -1;
        for (int l = low; l <= high; l++)
        {
            float c = 0;
            for (int i = 0; i < Half; i++)
            {
                c += _inverse[_history + at + i] * _inverse[_history + at + i - l];
            }

            if (c > best)
            {
                best = c;
                lag = l;
            }
        }

        float[] input = _next;
        if (lag < 0)
        {
            for (int i = 0; i < Half; i++)
            {
                input[i] = _inverse[_history + at + i];
            }

            return input;
        }

        float energy = 0;
        for (int i = 0; i < Half; i++)
        {
            float v = _inverse[_history + at + i - lag];
            energy += v * v;
        }

        if (energy == 0)
        {
            for (int i = 0; i < Half; i++)
            {
                input[i] = _inverse[_history + at + i];
            }

            return input;
        }

        float gamma = best <= energy ? energy / (energy + (0.6f * best)) : 0.625f;
        for (int i = 0; i < Half; i++)
        {
            float old = _inverse[_history + at + i - lag];
            input[i] = old + (gamma * (_inverse[_history + at + i] - old));
        }

        return input;
    }

    // The resynthesis: the input through 1/A'(z) with the postfilter's own history of K outputs.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Resynthesize(float[]? smoothed, int at)
    {
        float[] y = _filtered;
        for (int i = 0; i < Half; i++)
        {
            float x = smoothed is null ? _inverse[_history + at + i] : smoothed[i];
            float sum = 0;
            for (int j = 1; j <= _k; j++)
            {
                float past = i - j >= 0 ? y[i - j] : _resynthesis[_k + i - j];
                sum += _coefficients[j - 1] * past;
            }

            y[i] = x - sum;
        }

        for (int j = 0; j < _k; j++)
        {
            _resynthesis[j] = y[Half - _k + j];
        }
    }

    // The denoise filter on _filtered: y'' = y' filtered by the short filter of the half's spectrum, with the tail of the half before added.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Denoise(int type, int fixedKind)
    {
        float[] y = _filtered;
        if (type == 0)
        {
            for (int i = 0; i < TailLength && i < Half; i++)
            {
                y[i] += _tail[i];
            }

            Array.Clear(_tail);
            return;
        }

        int n = _k;
        const int R = TailLength;
        Span<double> t = stackalloc double[Points];
        t.Clear();
        t[0] = 1;
        for (int k = 0; k < n; k++)
        {
            t[k + 1] = _coefficients[k];
        }

        double tilt = 0.7 * TiltFactor(_coefficients, n);
        for (int k = n + 1; k >= 1; k--)
        {
            t[k] -= tilt * t[k - 1];
        }

        double max = -15;
        double min = 15;
        for (int k = 0; k <= 64; k++)
        {
            double re = 0;
            double im = 0;
            int bin = k == 64 ? 32 : k;
            for (int j = 0; j <= n + 1; j++)
            {
                int index = (j * bin) & (Points - 1);
                re += t[j] * _cosine[index];
                im -= t[j] * _sine[index];
            }

            double power = k == 0 || k == 64 ? re * re : (re * re) + (im * im);
            _logs[k] = DetMath.Log10(Math.Max(power, 1e-30));
            max = Math.Max(max, _logs[k]);
            min = Math.Min(min, _logs[k]);
        }

        double span = Math.Max(max - min, 1e-30);
        double kappa = fixedKind == 1 ? 5.0 / 13 : 5.0 / 14.7;
        int strength = _p.DenoiseStrength;
        for (int k = 0; k <= 64; k++)
        {
            int powerIndex = Math.Max(0, (int)Math.Round((max - _logs[k]) * 64 / span - 1, MidpointRounding.ToEven));
            powerIndex = Math.Min(powerIndex, 63);
            double w = VoiceDecodingTables.DenoisePower[(strength * 64) + powerIndex];
            _theta[k] = w * span * kappa * 8 * 2.302585092994046 / Pi;
            double value = Math.Truncate(Math.Clamp(((w * span * kappa) - 0.0295) * 70.570526123, 0, 1073741824.0));
            _gains[k] = value <= 127 ? VoiceDecodingTables.Energy[(int)value] : VoiceDecodingTables.Energy[127] * DetMath.Exp((value - 127) * LogEnergyStep);
        }

        Phases();
        BuildSpectrum();
        BuildTaps();

        // The convolution of y' with the filter, scaled by 128; the first 80 outputs plus the tail of the half before are the result, the rest the new tail.
        Span<float> tail = stackalloc float[TailLength];
        tail.Clear();
        float[] result = _result;
        for (int i = 0; i < Half + R - 1; i++)
        {
            int from = Math.Max(0, i - R + 1);
            int to = Math.Min(Half - 1, i);
            float s0 = 0;
            float s1 = 0;
            float s2 = 0;
            float s3 = 0;
            int j = from;
            for (; j + 4 <= to + 1; j += 4)
            {
                s0 += y[j] * _fullTap[i - j];
                s1 += y[j + 1] * _fullTap[i - j - 1];
                s2 += y[j + 2] * _fullTap[i - j - 2];
                s3 += y[j + 3] * _fullTap[i - j - 3];
            }

            for (; j <= to; j++)
            {
                s0 += y[j] * _fullTap[i - j];
            }

            float sum = ((s0 + s1) + (s2 + s3)) * 128f;
            if (i < Half)
            {
                result[i] = sum + (i < TailLength ? _tail[i] : 0);
            }
            else
            {
                tail[i - Half] = sum;
            }
        }

        result.AsSpan(0, Half).CopyTo(y);
        tail.CopyTo(_tail);
    }

    // The sum of a[from..] x b[start..], n products, in four partial sums combined as (0 + 1) + (2 + 3): an order that depends on the length alone.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static double Dot(double[] a, int from, double[] b, int start, int n)
    {
        double s0 = 0;
        double s1 = 0;
        double s2 = 0;
        double s3 = 0;
        int i = 0;
        for (; i + 4 <= n; i += 4)
        {
            s0 += a[from + i] * b[start + i];
            s1 += a[from + i + 1] * b[start + i + 1];
            s2 += a[from + i + 2] * b[start + i + 2];
            s3 += a[from + i + 3] * b[start + i + 3];
        }

        for (; i < n; i++)
        {
            s0 += a[from + i] * b[start + i];
        }

        return (s0 + s1) + (s2 + s3);
    }

    // tf(c, n) = (c_0 + sum_{k<n-1} c_k c_{k+1}) / (1 + sum_{k<n} c_k^2).
    private static double TiltFactor(ReadOnlySpan<float> c, int n)
    {
        double numerator = c[0];
        for (int k = 0; k < n - 1; k++)
        {
            numerator += (double)c[k] * c[k + 1];
        }

        double denominator = 1;
        for (int k = 0; k < n; k++)
        {
            denominator += (double)c[k] * c[k];
        }

        return numerator / denominator;
    }

    // phi = DST(DCT(theta)) in the 6.1.1 reading, with its three exceptions.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Phases()
    {
        double[] d = _dct;
        double[] theta = _theta;
        for (int k = 0; k < 64; k++)
        {
            double sum = 0.5 * (theta[0] + ((k & 1) == 0 ? theta[63] : -theta[63]));
            sum += Dot(_dctMatrix, (k * 64) + 1, theta, 1, 62);
            d[k] = sum / 32;
        }

        // D_32: the 63-point transform of the even extension, as the transform library computes it.
        double re31 = 0;
        double im31 = 0;
        double re32 = 0;
        double im32 = 0;
        for (int n = 0; n < 63; n++)
        {
            double a = Extension(theta, 2 * n);
            double b = Extension(theta, (2 * n) + 1);
            int i31 = (62 * n) % 126;
            int i32 = (64 * n) % 126;
            double c31 = _cosine63[i31];
            double s31 = _sine63[i31];
            double c32 = _cosine63[i32];
            double s32 = _sine63[i32];
            re31 += (a * c31) + (b * s31);
            im31 += (b * c31) - (a * s31);
            re32 += (a * c32) + (b * s32);
            im32 += (b * c32) - (a * s32);
        }

        double theta31 = 31 * Pi / 63;
        d[32] = 0.5 * ((re31 / 64 + re32) - ((im31 + im32) * Cosine(theta31)) + (((re31 / 64) - re32) * Sine(theta31)));

        for (int k = 0; k < 64; k++)
        {
            _phases[k] = Dot(_dstMatrix, k * 64, d, 0, 64) / 32;
        }

        // phi_64 from the odd extension of D.
        double last = 0;
        for (int n = 0; n <= 64; n++)
        {
            double odd = OddExtension(d, (2 * n) + 1);
            double even = OddExtension(d, 2 * n);
            last += (odd * _cosine65[(2 * n) % 130]) + (even * _sine65[(2 * n) % 130]);
        }

        _phases[64] = last;
    }

    private static double Extension(double[] theta, int n) => n <= 63 ? theta[n] : theta[126 - n];

    // w_0 = w_65 = 0, w_n = -D_(n-1) and w_(130-n) = D_(n-1) for n = 1 to 64.
    private static double OddExtension(double[] d, int n)
    {
        if (n == 0 || n == 65)
        {
            return 0;
        }

        return n <= 64 ? -d[n - 1] : d[129 - n];
    }

    // The library cosine and sine for the transforms' angles.
    private static double Cosine(double x) => DetMath.Cos(x);

    private static double Sine(double x) => DetMath.Sin(x);

    // The cosine and sine of a phase value's index: n = clip(trunc(z), -255, 255), the angle (|n| + 1/2) pi / 512 and the sine's sign.
    private void Phase(double z, out double cos, out double sin)
    {
        int n = (int)Math.Clamp(Math.Truncate(z), -255, 255);
        int j = Math.Abs(n);
        cos = _phaseCosine[j];
        sin = n >= 0 ? _phaseSine[j] : -_phaseSine[j];
    }

    // The coefficient spectrum H (65 bins) in the 6.1.1 reading.
    private void BuildSpectrum()
    {
        double[] phi = _phases;
        Phase(phi[64], out double c0, out _);
        _realBins[0] = _gains[0] * c0;
        _imaginaryBins[0] = 0;
        Phase(phi[64] - (2 * phi[63]), out double cn, out _);
        double omega = _gains[64] * cn;
        for (int k = 1; k <= 63; k++)
        {
            double z = (((k & 1) == 0) ? phi[64] : -phi[64]) - (2 * phi[k - 1]);
            Phase(z, out double cos, out double sin);
            _realBins[k] = _gains[k] * cos;
            _imaginaryBins[k] = _gains[k] * sin;
        }

        _realBins[32] = omega;
        _realBins[64] = 0;
        _imaginaryBins[64] = 0;
    }

    // The filter's taps: the inverse transform of H and the normalization. The codec data's tilt correction flag, under which FFmpeg's decoder
    // tilts the taps, is ignored, as Microsoft's decoder ignores it (docs/development.md, "Where our samples differ from Microsoft's", rule 3).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void BuildTaps()
    {
        const int R = TailLength;
        Span<double> c = stackalloc double[R];
        for (int m = 0; m < R; m++)
        {
            double sum = _realBins[0] + (_realBins[64] * ((m & 1) == 0 ? 1 : -1));
            sum += 2 * (Dot(_tapCosines, (m * 64) + 1, _realBins, 1, 63) - Dot(_tapSines, (m * 64) + 1, _imaginaryBins, 1, 63));
            c[m] = sum;
        }

        double energy = 0;
        for (int m = 0; m < R; m++)
        {
            energy += c[m] * c[m];
        }

        double scale = energy > 0 ? (1.0 / 64) / Math.Sqrt(energy) : 0;
        for (int m = 0; m < R; m++)
        {
            _fullTap[m] = (float)(c[m] * scale);
        }
    }

    // The gain control and the DC filter on the denoised half, into the output.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Control(float[] synthesis, float[] output, int at)
    {
        float[] y = _filtered;
        float speech = 0;
        float filtered = 0;
        for (int i = 0; i < Half; i++)
        {
            speech += Math.Abs(synthesis[16 + at + i]);
            filtered += Math.Abs(y[i]);
        }

        float g = filtered == 0 ? 0 : Math.Min(0.01f * speech / filtered, MaxControl);
        bool dc = _p.DcLevel > 8;
        for (int i = 0; i < Half; i++)
        {
            _gainControl = (0.99f * _gainControl) + g;
            float v = y[i] * _gainControl;
            if (dc)
            {
                float t = (0.93980580475f * v) - (-1.9330735188f * _dc0) - (0.93589198496f * _dc1);
                v = t + (-1.99997f * _dc0) + (1.0f * _dc1);
                _dc1 = _dc0;
                _dc0 = t;
            }

            output[at + i] = v;
        }
    }
}
