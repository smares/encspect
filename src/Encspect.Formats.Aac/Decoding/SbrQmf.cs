using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The QMF analysis and synthesis banks of SBR (ISO/IEC 14496-3 4.6.18.4) in single precision: 32 complex subbands over the core's samples (24 at the ratio 8:3, 16 at 4:1: Bank, whose modulation is 2 exp(i pi (2k + 1)(4n - N/32) / (8N))), and 64 over the output's. The prototype filter
// is the standard's table (SbrTableData); the modulation is the sum of its definition (analysis 2 exp(i pi / 64 (k + 1/2)(2n - 1/2)), synthesis Re of exp(i pi / 128 (k + 1/2)(2n - 255))),
// folded by the symmetry of its 128 outputs, with the tables of DetMath, element by element in an order that depends on the bank alone. Following libxaac's ixheaacd_esbr_analysis_filt_block and ixheaacd_esbr_synthesis_filt_block (Apache License 2.0, Copyright (C) The Android Open Source Project; the notice
// is in THIRD-PARTY-NOTICES.md), whose fixed-point butterflies compute the same sums.
internal sealed class SbrQmf
{
    public const int Slots = 32;
    private const int AnalysisBands = 32;
    private const int SynthesisBands = 64;

    // The bound on the analysis input, about 300,000 times full scale at the scale of 16-bit samples, which only crafted spectra pass: the AAC core holds its spectrum to 1e30, and the stages
    // after the analysis square the subbands (parametric stereo's band powers overflow to infinity and its ratios to NaN). With it a subband stays near 1e12 and its square far inside a float.
    private const float MaxInput = 1e10f;

    // The analysis banks of the ratios 4:1 (16 bands), 8:3 (24) and 2:1 (32): for N bands, X[k] = sum over n < 2N of u[n] 2 exp(i pi (2k + 1)(4n - N/32) / (8N)), where u[n] sums the window
    // times the newest samples at n + 2N j for j < 5 (the window is (32/N) times the prototype's every (64/N)th value; for 24 bands the table Qmf24 has its own values).
    // The shapes were measured on libxaac's banks with a probe, as black boxes.
    private sealed class Bank
    {
        public readonly int Bands;
        public readonly float[] Cos;
        public readonly float[] Sin;
        public readonly float[] Window;

        public Bank(int bands)
        {
            Bands = bands;
            int size = 2 * bands;
            Cos = new float[bands * size];
            Sin = new float[bands * size];
            Window = new float[5 * size];
            for (int k = 0; k < bands; k++)
            {
                for (int n = 0; n < size; n++)
                {
                    long index = ((2L * k) + 1) * ((128L * n) - bands) % (512L * bands);
                    if (index < 0)
                    {
                        index += 512L * bands;
                    }

                    DetMath.SinCos((int)index, 512 * bands, out double sin, out double cos);
                    Cos[(k * size) + n] = (float)(2 * cos);
                    Sin[(k * size) + n] = (float)(2 * sin);
                }
            }

            for (int m = 0; m < Window.Length; m++)
            {
                Window[m] = bands switch
                {
                    32 => SbrTableData.Qmf[2 * m],
                    24 => (float)(4.0 / 3.0 * SbrTableData.Qmf24[m]),
                    _ => 2 * SbrTableData.Qmf[4 * m],
                };
            }
        }
    }

    private static readonly Bank[] Banks = [new(16), new(24), new(32)];
    private readonly Bank _bank;
    private static readonly float[] SynthesisCos = new float[SynthesisBands * 64];
    private static readonly float[] SynthesisSin = new float[SynthesisBands * 64];

    private readonly float[] _analysis;
    private readonly float[] _synthesis = new float[1280];
    private readonly float[] _u;
    private readonly float[] _a = new float[64];
    private readonly float[] _b = new float[64];
    private int _analysisAt;
    private int _synthesisAt;
    private readonly bool _lowDelay;

    // The banks of low delay MPEG Surround (ISO/IEC 23003-2 7.14.2), which a stream with it runs SBR in too (ISO/IEC 14496-3 4.6.20.4): another prototype and other modulations than
    // low delay SBR's. Analysis: exp(i pi (k + 1/2)(2n + 129) / 128) over 128 values for 64 bands, 2 exp(i pi (k + 1/2)(2n + 65) / 64) over 64 for 32; synthesis:
    // exp(i pi (k + 1/2)(2n - 255) / 128) and exp(i pi (k + 1/2)(2n - 127) / 64), with 1/64 in the output scale. The window of 32 bands is the mean of the pairs of the 64-band one.
    private readonly bool _isMps;
    private sealed class MpsBank
    {
        public readonly float[] AnalysisCos;
        public readonly float[] AnalysisSin;
        public readonly float[] SynthesisCos;
        public readonly float[] SynthesisSin;
        public readonly float[] Window;

        public MpsBank(int bands)
        {
            int size = 2 * bands;
            float scale = bands == 32 ? 2 : 1;
            AnalysisCos = new float[bands * size];
            AnalysisSin = new float[bands * size];
            SynthesisCos = new float[bands * size];
            SynthesisSin = new float[bands * size];
            Window = new float[10 * bands];
            for (int k = 0; k < bands; k++)
            {
                for (int n = 0; n < size; n++)
                {
                    DetMath.SinCos(Positive(((2 * k) + 1) * ((2 * n) + size + 1), 4 * size), 4 * size, out double sin, out double cos);
                    AnalysisCos[(k * size) + n] = (float)(scale * cos);
                    AnalysisSin[(k * size) + n] = (float)(scale * sin);
                    DetMath.SinCos(Positive(((2 * k) + 1) * ((2 * n) - ((2 * size) - 1)), 4 * size), 4 * size, out sin, out cos);
                    SynthesisCos[(k * size) + n] = (float)cos;
                    SynthesisSin[(k * size) + n] = (float)sin;
                }
            }

            float[] prototype = LdMpsTableData.Prototype;
            for (int i = 0; i < Window.Length; i++)
            {
                Window[i] = bands == 64 ? prototype[i] : 0.5f * (prototype[2 * i] + prototype[(2 * i) + 1]);
            }
        }

        private static int Positive(int value, int period) => ((value % period) + period) % period;
    }

    private static readonly Lazy<MpsBank[]> MpsBanks = new(() => [new(32), new(64)]);

    // The complex low delay filter banks of low delay SBR (4.6.19.4): the analysis modulation 2 exp(i pi (k + 1/2)(2n - 95) / 64) over 64 values, the synthesis modulation
    // exp(i pi (k + 1/2)(2n - 63) / 128) over 128 values (its 1/64 is in the output scale, as the standard bank's is), and the analysis window of 320 values interpolated from the table's.
    private static readonly float[] LdAnalysisCos = new float[AnalysisBands * 64];
    private static readonly float[] LdAnalysisSin = new float[AnalysisBands * 64];
    private static readonly float[] LdSynthesisCos = new float[SynthesisBands * 128];
    private static readonly float[] LdSynthesisSin = new float[SynthesisBands * 128];
    private static readonly float[] LdAnalysisWindow = new float[320];
    private readonly float[] _v = new float[128];
    private static readonly float[] LdDownCos = new float[32 * 64];
    private static readonly float[] LdDownSin = new float[32 * 64];
    private static readonly float[] StdDownCos = new float[32 * 64];
    private static readonly float[] StdDownSin = new float[32 * 64];
    private readonly float[] _downSynthesis = new float[640];
    private int _downAt;

    public SbrQmf(bool lowDelay = false, int analysisBands = 32, bool isLdMps = false)
    {
        _lowDelay = lowDelay;
        _isMps = isLdMps;
        _bank = Banks[analysisBands == 16 ? 0 : analysisBands == 24 ? 1 : 2];
        _analysis = new float[10 * (isLdMps ? analysisBands : _bank.Bands)];
        _u = new float[isLdMps ? 128 : 64];
    }

    static SbrQmf()
    {
        for (int k = 0; k < AnalysisBands; k++)
        {
            for (int n = 0; n < 64; n++)
            {
                DetMath.SinCos((((2 * k) + 1) * ((2 * n) - 95)) & 255, 256, out double sin, out double cos);
                LdAnalysisCos[(k * 64) + n] = (float)(2 * cos);
                LdAnalysisSin[(k * 64) + n] = (float)(2 * sin);
            }
        }

        for (int k = 0; k < SynthesisBands; k++)
        {
            for (int n = 0; n < 128; n++)
            {
                DetMath.SinCos((((2 * k) + 1) * ((2 * n) - 63)) & 511, 512, out double sin, out double cos);
                LdSynthesisCos[(k * 128) + n] = (float)cos;
                LdSynthesisSin[(k * 128) + n] = (float)sin;
            }
        }

        for (int k = 0; k < 32; k++)
        {
            for (int n = 0; n < 64; n++)
            {
                DetMath.SinCos((((2 * k) + 1) * ((2 * n) - 31)) & 255, 256, out double sin, out double cos);
                LdDownCos[(k * 64) + n] = (float)cos;
                LdDownSin[(k * 64) + n] = (float)sin;
            }
        }

        for (int k = 0; k < 32; k++)
        {
            for (int n = 0; n < 64; n++)
            {
                DetMath.SinCos((int)((((2L * k) + 1) * ((4L * n) - 255) % 512 + 512) % 512), 512, out double sin, out double cos);
                StdDownCos[(k * 64) + n] = (float)cos;
                StdDownSin[(k * 64) + n] = (float)sin;
            }
        }

        for (int i = 0; i < 320; i++)
        {
            LdAnalysisWindow[i] = 0.5f * (EldTableData.Cldfb[(2 * i) + 1] + EldTableData.Cldfb[2 * i]);
        }

        for (int k = 0; k < SynthesisBands; k++)
        {
            for (int n = 0; n < 64; n++)
            {
                DetMath.SinCos((((2 * k) + 1) * ((2 * n) + 1)) % 512, 512, out double sin, out double cos);
                SynthesisCos[(k * 64) + n] = (float)cos;
                SynthesisSin[(k * 64) + n] = (float)sin;
            }
        }
    }

    public void Reset()
    {
        Array.Clear(_downSynthesis);
        _downAt = 0;
        Array.Clear(_analysis);
        Array.Clear(_synthesis);
        _analysisAt = 0;
        _synthesisAt = 0;
    }

    // One slot of the analysis: N new samples (oldest first, at the scale of 16-bit samples) to the N subbands' real and imaginary values.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Analyze(ReadOnlySpan<float> samples, Span<float> re, Span<float> im)
    {
        int bands = _isMps ? _analysis.Length / 10 : _bank.Bands;
        int ring = 10 * bands;
        _analysisAt = (_analysisAt + ring - bands) % ring;
        for (int n = 0; n < bands; n++)
        {
            _analysis[(_analysisAt + n) % ring] = Math.Clamp(samples[bands - 1 - n], -MaxInput, MaxInput);
        }

        if (_isMps)
        {
            AnalyzeMps(bands, re, im);
            return;
        }

        if (_lowDelay)
        {
            for (int m = 0; m < 64; m++)
            {
                float sum = 0;
                for (int j = 0; j < 5; j++)
                {
                    int n = m + (64 * j);
                    sum += _analysis[(_analysisAt + n) % 320] * LdAnalysisWindow[n];
                }

                _u[m] = sum;
            }

            for (int k = 0; k < AnalysisBands; k++)
            {
                float sumRe = 0;
                float sumIm = 0;
                int row = k * 64;
                for (int n = 0; n < 64; n++)
                {
                    sumRe += _u[n] * LdAnalysisCos[row + n];
                    sumIm += _u[n] * LdAnalysisSin[row + n];
                }

                re[k] = sumRe;
                im[k] = sumIm;
            }

            return;
        }

        int size = 2 * bands;
        float[] window = _bank.Window;
        for (int m = 0; m < size; m++)
        {
            float sum = 0;
            for (int j = 0; j < 5; j++)
            {
                int n = m + (size * j);
                sum += _analysis[(_analysisAt + n) % ring] * window[n];
            }

            _u[m] = sum;
        }

        for (int k = 0; k < bands; k++)
        {
            float sumRe = 0;
            float sumIm = 0;
            int row = k * size;
            for (int n = 0; n < size; n++)
            {
                sumRe += _u[n] * _bank.Cos[row + n];
                sumIm += _u[n] * _bank.Sin[row + n];
            }

            re[k] = sumRe;
            im[k] = sumIm;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void AnalyzeMps(int bands, Span<float> re, Span<float> im)
    {
        MpsBank bank = MpsBanks.Value[bands == 64 ? 1 : 0];
        int size = 2 * bands;
        int ring = 10 * bands;
        for (int m = 0; m < size; m++)
        {
            float sum = 0;
            for (int j = 0; j < 5; j++)
            {
                int n = m + (size * j);
                sum += _analysis[(_analysisAt + n) % ring] * bank.Window[n];
            }

            _u[m] = sum;
        }

        for (int k = 0; k < bands; k++)
        {
            float sumRe = 0;
            float sumIm = 0;
            int row = k * size;
            for (int n = 0; n < size; n++)
            {
                sumRe += _u[n] * bank.AnalysisCos[row + n];
                sumIm += _u[n] * bank.AnalysisSin[row + n];
            }

            re[k] = sumRe;
            im[k] = sumIm;
        }
    }

    // One slot of low delay MPEG Surround's synthesis: 32 or 64 subbands to as many samples (times the bank's gain of 64).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void SynthesizeMps(ReadOnlySpan<float> re, ReadOnlySpan<float> im, Span<float> output, int bands)
    {
        MpsBank bank = MpsBanks.Value[bands == 64 ? 1 : 0];
        int size = 2 * bands;
        int ring = 20 * bands;
        _synthesisAt = (_synthesisAt + ring - size) % ring;
        for (int n = 0; n < size; n++)
        {
            float sum = 0;
            for (int k = 0; k < bands; k++)
            {
                sum += (re[k] * bank.SynthesisCos[(k * size) + n]) - (im[k] * bank.SynthesisSin[(k * size) + n]);
            }

            _synthesis[(_synthesisAt + n) % ring] = sum;
        }

        for (int k = 0; k < bands; k++)
        {
            float total = 0;
            for (int j = 0; j < 10; j++)
            {
                int block = ((_synthesisAt / size) + j) % 10;
                total += _synthesis[(block * size) + ((j & 1) * bands) + k] * bank.Window[(bands * j) + k];
            }

            output[k] = total;
        }
    }

    // The downsampled synthesis of low delay SBR (4.6.19.4.3): 32 subbands to 32 samples at the core's rate, with the window interpolated to 320 values (the 1/64 is in the output scale).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void SynthesizeDownsampled(ReadOnlySpan<float> re, ReadOnlySpan<float> im, Span<float> output)
    {
        _downAt = (_downAt + 640 - 64) % 640;
        for (int n = 0; n < 64; n++)
        {
            float sum = 0;
            for (int k = 0; k < 32; k++)
            {
                sum += (re[k] * LdDownCos[(k * 64) + n]) - (im[k] * LdDownSin[(k * 64) + n]);
            }

            _downSynthesis[(_downAt + n) % 640] = sum;
        }

        for (int k = 0; k < 32; k++)
        {
            float total = 0;
            for (int j = 0; j < 10; j++)
            {
                int block = ((_downAt / 64) + j) % 10;
                total += _downSynthesis[(block * 64) + ((j & 1) * 32) + k] * LdAnalysisWindow[(32 * j) + k];
            }

            output[k] = total;
        }
    }

    // The downsampled synthesis of the other object types (4.6.18.4.3, Figure 4.44): the real part of 32 subbands' modulation exp(i pi / 64 (k + 1/2)(2n - 127.5)) into 64 values of a
    // ring of ten blocks, the window's every other coefficient over the 320 values it picks (the 1/64 is in the output scale).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void SynthesizeDownsampledStandard(ReadOnlySpan<float> re, ReadOnlySpan<float> im, Span<float> output)
    {
        _downAt = (_downAt + 640 - 64) % 640;
        for (int n = 0; n < 64; n++)
        {
            float sum = 0;
            for (int k = 0; k < 32; k++)
            {
                sum += (re[k] * StdDownCos[(k * 64) + n]) - (im[k] * StdDownSin[(k * 64) + n]);
            }

            _downSynthesis[(_downAt + n) % 640] = sum;
        }

        float[] window = SbrTableData.Qmf;
        for (int k = 0; k < 32; k++)
        {
            float total = 0;
            for (int n = 0; n < 10; n++)
            {
                int index = (128 * (n / 2)) + ((n & 1) * 96) + k;
                total += _downSynthesis[(_downAt + index) % 640] * window[(64 * n) + (2 * k)];
            }

            output[k] = total;
        }
    }

    // One slot of the synthesis: the 64 subbands' values to 64 samples (at the scale of 16-bit samples, times the bank's gain).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Synthesize(ReadOnlySpan<float> re, ReadOnlySpan<float> im, Span<float> output, int bands)
    {
        _synthesisAt = (_synthesisAt + 1280 - 128) % 1280;
        if (_lowDelay)
        {
            for (int n = 0; n < 128; n++)
            {
                _v[n] = 0;
            }

            for (int k = 0; k < bands; k++)
            {
                float r = re[k];
                float i = im[k];
                int row = k * 128;
                for (int n = 0; n < 128; n++)
                {
                    _v[n] += (r * LdSynthesisCos[row + n]) - (i * LdSynthesisSin[row + n]);
                }
            }

            for (int n = 0; n < 128; n++)
            {
                _synthesis[(_synthesisAt + n) % 1280] = _v[n];
            }

            float[] cldfb = EldTableData.Cldfb;
            for (int k = 0; k < 64; k++)
            {
                float sum = 0;
                for (int j = 0; j < 10; j++)
                {
                    int block = ((_synthesisAt / 128) + j) % 10;
                    sum += _synthesis[(block * 128) + ((j & 1) * 64) + k] * cldfb[(64 * j) + k];
                }

                output[k] = sum;
            }

            return;
        }

        for (int n = 0; n < 64; n++)
        {
            _a[n] = 0;
            _b[n] = 0;
        }

        for (int k = 0; k < bands; k++)
        {
            float r = re[k];
            float i = im[k];
            int row = k * 64;
            for (int n = 0; n < 64; n++)
            {
                _a[n] += r * SynthesisCos[row + n];
                _b[n] += i * SynthesisSin[row + n];
            }
        }

        for (int n = 0; n < 64; n++)
        {
            _synthesis[(_synthesisAt + n) % 1280] = _b[n] - _a[n];
            _synthesis[(_synthesisAt + 127 - n) % 1280] = _a[n] + _b[n];
        }

        float[] window = SbrTableData.Qmf;
        for (int k = 0; k < 64; k++)
        {
            float sum = 0;
            for (int j = 0; j < 10; j++)
            {
                int block = ((_synthesisAt / 128) + j) % 10;
                sum += _synthesis[(block * 128) + ((j & 1) * 64) + k] * window[(64 * j) + k];
            }

            output[k] = sum;
        }
    }
}
