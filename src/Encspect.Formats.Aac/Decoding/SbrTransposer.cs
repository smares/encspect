using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The QMF-based harmonic transposer of eSBR (ISO/IEC 23003-3 7.5.3.3, sbrPatchingMode 0 at the ratios 2:1, 8:3 and 4:1) for one channel: the low band's QMF slots go through a real synthesis bank into
// a signal of one slot's worth of samples for every band of the synthesis bank's range, through a complex analysis bank of twice the bands (which resolves each band in two), and from there
// the phase vocoder builds the bands of the high band by the transposition factors 2, 3 and 4 (the cross products of a pitch in bins add the products of neighboring bands). Written from
// libxaac (ixheaacd_hbe_trans.c, ixheaacd_esbr_polyphase.c, ixheaacd_sbr_dec.c; Apache License 2.0, Copyright (C) The Android Open Source Project; the notice is in
// THIRD-PARTY-NOTICES.md) in single precision, with the same operations (the sums of the cross products are not in libxaac's order everywhere). The two filter banks' cosine and sine matrices are what libxaac's FFTs compute (they are written out
// here, with DetMath, instead of being run as transforms); the windows, the modulation of the synthesis bank and the cross products' rotations are libxaac's tables.
// The state runs through every frame that has SBR data, whatever its patching mode, as libxaac's does.
internal sealed class SbrTransposer
{
    private const int Bands = 64;
    private const int RowLength = 2 * Bands;
    private const int OperationWindow = 13;
    private const int ZeroBand = 6;
    private const int MaxStretch = 4;

    // The columns of one frame (slots: 32, or 64 at the ratio 4:1) and the columns of the analysis bank's output a frame makes (half of them, the bank has twice the bands).
    private readonly int Columns;
    private readonly int AnalysisColumns;
    private readonly int InputRows;
    private readonly int OutputRows;

    private static readonly int[] WindowOffsets = [0, 40, 120, 240, 400, 600, 840, 1160];
    private static readonly int[] WindowTaps = [4, 8, 12, 16, 20, 24, 32, 40];

    private readonly float[] _input;
    private readonly float[] _synthesisState = new float[20 * 20];
    private readonly float[] _analysisState = new float[10 * 40];
    private readonly float[] _in;
    private readonly float[] _out;
    private readonly float[] _norm;
    private readonly float[] _synthesisMatrix = new float[40 * 20];
    private readonly float[] _analysisCosine = new float[40 * 80];
    private readonly float[] _analysisSine = new float[40 * 80];
    private readonly float[] _windowed = new float[10 * 40];
    private readonly float[] _folded = new float[2 * 40];

    private int _startBand;
    private int _endBand;
    private int _synthesisSize;
    private int _synthesisStart;
    private int _maxStretch;
    private int _synthesisWindow;
    private int _analysisWindow;
    private bool _configured;
    private bool _fourToOne;

    // The band where each transposition factor's patch ends and the largest factor in use are the layout's.
    private int[] _crossover = new int[6];

    // slots: the columns of a frame (32; 64 at the ratio 4:1, whose pitch scale and cross product tables differ, ixheaacd_hbe_post_anal_process).
    public SbrTransposer(int slots = 32)
    {
        Columns = slots;
        AnalysisColumns = slots / 2;
        InputRows = slots;
        OutputRows = 2 * slots;
        _input = new float[(Columns + 1) * 20];
        _in = new float[(InputRows * RowLength) + 8];
        _out = new float[(OutputRows * RowLength) + 8];
        _norm = new float[(InputRows * RowLength) + 8];
    }

    public bool IsConfigured => _configured;

    // A new stream or a gap: the state of every bank starts again.
    public void Reset()
    {
        Array.Clear(_input);
        Array.Clear(_synthesisState);
        Array.Clear(_analysisState);
        Array.Clear(_in);
        Array.Clear(_out);
        _maxStretch = 0;
        _configured = false;
    }

    // The reconfiguration at a header whose frequency tables changed (ixheaacd_qmf_hbe_data_reinit): the range of the synthesis bank and its windows. The filter banks' memory starts again
    // (the synthesis and analysis delay lines), what the signal and the analysis output hold stays.
    public void Configure(SbrLayout layout)
    {
        int[] low = layout.Tables.Low;
        _startBand = low[0];
        _endBand = low[^1];
        _synthesisSize = 4 * (((_startBand + 4) / 8) + 1);
        _synthesisStart = SbrTransposerTableData.StartBandToSynthesisStart[_startBand];

        // The synthesis range stays inside the analysis bank's bands (ixheaacd_qmf_hbe_data_reinit).
        if (layout.AnalysisBands < 32 && _synthesisStart + _synthesisSize > layout.AnalysisBands)
        {
            _synthesisStart = layout.AnalysisBands - _synthesisSize;
        }

        Array.Clear(_synthesisState);
        Array.Clear(_analysisState);
        _synthesisWindow = WindowOffsetOf(_synthesisSize);
        _analysisWindow = WindowOffsetOf(2 * _synthesisSize);
        BuildMatrices();
        _crossover = layout.Crossover;
        _fourToOne = layout.FourToOne;
        // libxaac sets the largest factor only where a patch breaks the loop and keeps the one of the configuration before otherwise.
        if (layout.MaxStretch != 0)
        {
            _maxStretch = layout.MaxStretch;
        }

        _configured = true;
    }

    private static int WindowOffsetOf(int taps)
    {
        int at = Array.IndexOf(WindowTaps, taps);
        return WindowOffsets[at < 0 ? 0 : at];
    }

    // The synthesis matrix is the cosine modulation that libxaac's real FFT and its twiddle table compute, cos(pi (2k + 1) (l - size / 2) / (2 size)) / size; the analysis bank's rows are
    // the complex exponentials exp(i pi (2k + 1) (n - A) / (2 A)) of its A = 2 size bands.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void BuildMatrices()
    {
        int size = _synthesisSize;
        for (int l = 0; l < 2 * size; l++)
        {
            for (int k = 0; k < size; k++)
            {
                _synthesisMatrix[(l * size) + k] = (float)(DetMath.Cos(Math.PI * ((2 * k) + 1) * ((2 * l) - size) / (4.0 * size)) / size);
            }
        }

        int a = 2 * size;
        for (int k = 0; k < a; k++)
        {
            for (int n = 0; n < 2 * a; n++)
            {
                double angle = Math.PI * ((2 * k) + 1) * (n - a) / (2.0 * a);
                _analysisCosine[(k * 2 * a) + n] = (float)DetMath.Cos(angle);
                _analysisSine[(k * 2 * a) + n] = (float)DetMath.Sin(angle);
            }
        }
    }

    // One frame (ixheaacd_qmf_hbe_apply): the low band's 32 slots (rows of 64 bands from the row lowStart of the low band) into 32 slots of the high band's source, written to the rows
    // outStart and after of the phase vocoder's buffers in the bands of the synthesis range, with the frame's pitch in bins.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Apply(float[] lowRe, float[] lowIm, int lowStart, float[] outRe, float[] outIm, int outStart, int pitchInBins)
    {
        int size = _synthesisSize;
        Array.Copy(_input, Columns * size, _input, 0, size);
        if (size == 20)
        {
            // libxaac sets no FFT function for this size (ixheaacd_qmf_hbe_data_reinit), so ixheaacd_qmf_hbe_apply reinitializes the transposer in every frame, which clears both banks' delay lines.
            Array.Clear(_synthesisState);
            Array.Clear(_analysisState);
        }

        RealSynthesis(lowRe, lowIm, lowStart);
        for (int i = 0; i < OperationWindow - 1; i++)
        {
            Array.Copy(_in, (i + AnalysisColumns) * RowLength, _in, i * RowLength, RowLength);
        }

        ComplexAnalysis();
        for (int i = 0; i < OutputRows - Columns; i++)
        {
            Array.Copy(_out, (i + Columns) * RowLength, _out, i * RowLength, RowLength);
        }

        Array.Clear(_out, (OutputRows - Columns) * RowLength, Columns * RowLength);
        PostAnalysis(pitchInBins);
        for (int i = 0; i < Columns; i++)
        {
            for (int band = _startBand; band < _endBand; band++)
            {
                float re = _out[(i * RowLength) + (2 * band)];
                float im = _out[(i * RowLength) + (2 * band) + 1];
                float c = SbrTransposerTableData.PhaseCosine[band];
                float s = SbrTransposerTableData.PhaseSine[band];
                float r = (re * c) - (im * s);
                float m = (re * s) + (im * c);
                int at = ((outStart + i) * Bands) + band;
                outRe[at] = float.IsFinite(r) ? r : 0;
                outIm[at] = float.IsFinite(m) ? m : 0;
            }
        }

        if (_fourToOne)
        {
            ReplicateSpectrum(outRe, outIm, outStart);
        }
    }

    // ixheaacd_hbe_repl_spec (the ratio 4:1): the patches past the largest transposition factor copy the bands just under that factor's patch end, from the top down.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ReplicateSpectrum(float[] re, float[] im, int outStart)
    {
        int patches = 0;
        for (int i = 1; i < 6; i++)
        {
            patches += _crossover[i] != 0 ? 1 : 0;
        }

        int stretch = _maxStretch;
        for (int patch = stretch - 1; patch < patches; patch++)
        {
            int patchBands = _crossover[patch + 1] - _crossover[patch];
            int target = _crossover[patch];
            int sourceBands = _crossover[stretch - 1] - _crossover[stretch - 2];
            while (patchBands > 0)
            {
                int count = sourceBands;
                int startBand = _crossover[stretch - 1] - 1;
                if (target + count >= _crossover[patch + 1])
                {
                    count = _crossover[patch + 1] - target;
                }

                if ((((target + count - 1) & 1) + ((_crossover[stretch - 1] - 1) & 1) & 1) != 0)
                {
                    if (count == sourceBands)
                    {
                        count--;
                    }
                    else
                    {
                        startBand--;
                    }
                }

                if (count == 0)
                {
                    break;
                }

                for (int col = 0; col < Columns; col++)
                {
                    int band = target + count - 1;
                    if (band >= 64)
                    {
                        band = 63;
                    }

                    if (_crossover[patch + 1] <= band)
                    {
                        band = _crossover[patch + 1] - 1;
                    }

                    int row = (outStart + col) * Bands;
                    for (int i = 0; i < count; i++, band--)
                    {
                        re[row + band] = re[row + startBand - i];
                        im[row + band] = im[row + startBand - i];
                    }
                }

                target += count;
                patchBands -= count;
            }
        }
    }

    // ixheaacd_real_synth_filt: per slot, the low band's bands from the start of the range, rotated by the modulation table and summed to a real vector, run through the cosine matrix into the
    // delay line, and windowed over its ten taps into one slot of samples.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void RealSynthesis(float[] lowRe, float[] lowIm, int lowStart)
    {
        int size = _synthesisSize;
        Span<float> r = stackalloc float[20];
        Span<float> g = stackalloc float[10 * 20];
        float[] window = SbrTransposerTableData.Window;
        int rotation = _synthesisStart * 32;
        for (int idx = 0; idx < Columns; idx++)
        {
            int row = (lowStart + idx) * Bands;
            for (int k = 0; k < size; k++)
            {
                int band = _synthesisStart + k;
                r[k] = (SbrTransposerTableData.CosineTransQmf[rotation + (k << 1)] * lowRe[row + band]) + (SbrTransposerTableData.CosineTransQmf[rotation + (k << 1) + 1] * lowIm[row + band]);
            }

            for (int l = (20 * size) - 1; l >= 2 * size; l--)
            {
                _synthesisState[l] = _synthesisState[l - (2 * size)];
            }

            for (int l = 0; l < 2 * size; l++)
            {
                float acc = 0;
                int at = l * size;
                for (int k = 0; k < size; k++)
                {
                    acc += r[k] * _synthesisMatrix[at + k];
                }

                _synthesisState[l] = acc;
            }

            for (int i = 0; i < 5; i++)
            {
                for (int n = 0; n < size; n++)
                {
                    g[(((2 * i) + 0) * size) + n] = _synthesisState[(((4 * i) + 0) * size) + n];
                    g[(((2 * i) + 1) * size) + n] = _synthesisState[(((4 * i) + 3) * size) + n];
                }
            }

            int output = (idx + 1) * size;
            for (int n = 0; n < size; n++)
            {
                float acc = 0;
                for (int j = 0; j < 10; j++)
                {
                    int k = (size * j) + n;
                    acc += g[k] * window[_synthesisWindow + k];
                }

                _input[output + n] = acc;
            }
        }
    }

    // ixheaacd_complex_anal_filt: the signal into 16 slots of a complex bank of twice as many bands, written from the band 2 * start of the synthesis range into the rows 12 and after.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ComplexAnalysis()
    {
        int a = 2 * _synthesisSize;
        int n = 10 * a;
        float[] window = SbrTransposerTableData.Window;
        for (int idx = 0; idx < AnalysisColumns; idx++)
        {
            int row = (idx + OperationWindow - 1) * RowLength;
            Array.Clear(_in, row, RowLength);
            int signal = (idx * 2 * _synthesisSize) + 1;
            for (int i = n - 1; i >= a; i--)
            {
                _analysisState[i] = _analysisState[i - a];
            }

            for (int i = a - 1; i >= 0; i--)
            {
                _analysisState[i] = _input[signal + a - 1 - i];
            }

            for (int i = 0; i < n; i++)
            {
                _windowed[i] = _analysisState[i] * window[_analysisWindow + i];
            }

            for (int i = 0; i < 2 * a; i++)
            {
                float acc = 0;
                for (int j = 0; j < 5; j++)
                {
                    acc += _windowed[i + (j * 2 * a)];
                }

                _folded[i] = acc;
            }

            int target = row + (4 * _synthesisStart);
            for (int k = 0; k < a; k++)
            {
                float re = 0;
                float im = 0;
                int at = k * 2 * a;
                for (int m = 0; m < 2 * a; m++)
                {
                    re += _folded[m] * _analysisCosine[at + m];
                    im += _folded[m] * _analysisSine[at + m];
                }

                _in[target + (2 * k)] = re;
                _in[target + (2 * k) + 1] = im;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void PostAnalysis(int pitchInBins)
    {
        float p = (float)(pitchInBins * (_fourToOne ? 0.04166666666666 : 0.08333333333333));
        int table = pitchInBins + (_fourToOne ? 128 : 0);
        if (p < 1.0f)
        {
            if (2 <= _maxStretch)
            {
                Product2(_crossover[0], false, 0, null);
            }

            if (3 <= _maxStretch)
            {
                Product3(_crossover[1], false, 0, 0);
            }

            if (4 <= _maxStretch && _crossover[2] > 1)
            {
                Product4(_crossover[2], false, 0, 0);
            }
        }
        else
        {
            if (2 <= _maxStretch)
            {
                Span<float> rotation = [SbrTransposerTableData.CrossProduct2[table << 1], SbrTransposerTableData.CrossProduct2[(table << 1) + 1]];
                Product2(_crossover[0], true, p, rotation);
            }

            if (3 <= _maxStretch)
            {
                Product3(_crossover[1], true, p, table);
            }

            if (4 <= _maxStretch && _crossover[2] > 1)
            {
                Product4(_crossover[2], true, p, table);
            }
        }

    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static float Cbrt(float magnitude)
    {
        // ixheaac_cbrt_calc(a) is cbrt(1.0f / a) of the single-precision quotient.
        double q = 1.0f / magnitude;
        return q <= 0 ? 0 : (float)DetMath.Exp(DetMath.Ln(q) / 3.0);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static float Normalization(float re, float im)
    {
        double b = 1e-17;
        b += re * re;
        b += im * im;
        return Cbrt((float)b);
    }

    // libxaac's norm_qmf_in_buf_2: x times the fourth root of 1 / |x|^2 (that is |x|^(-1/2)) over the bands from first to the end of the factor 2's patch, all 32 rows.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Normalize2(int first, int last)
    {
        for (int band = first; band <= last; band++)
        {
            for (int i = 0; i < InputRows; i++)
            {
                int at = (i * RowLength) + (2 * band);
                float xr = _in[at];
                float xi = _in[at + 1];
                double b = 1e-17;
                float t = xr * xr;
                b += t;
                b += xi * xi;
                float f = (float)(1.0f / b);
                f = (float)Math.Sqrt(Math.Sqrt(f));
                _norm[at] = xr * f;
                _norm[at + 1] = xi * f;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Normalize4(int first, int last)
    {
        for (int band = first; band <= last; band++)
        {
            for (int i = 0; i < InputRows; i++)
            {
                int at = (i * RowLength) + (2 * band);
                float xr = _in[at];
                float xi = _in[at + 1];
                double b = 1e-17;
                float t = xr * xr;
                b += t;
                t = xi * xi;
                b += t;
                float f = (float)Math.Sqrt(Math.Sqrt(b));
                f *= (float)Math.Sqrt(f);
                f = 1 / f;
                _norm[at] = xr * f;
                _norm[at + 1] = xi * f;
            }
        }
    }

    // ixheaacd_hbe_post_anal_prod2 (and xprod2 with the cross product of the pitch).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Product2(int first, bool cross, float p, ReadOnlySpan<float> rotation)
    {
        Normalize2(first, _crossover[1]);
        for (int band = first; band < _crossover[1]; band++)
        {
            int n1 = 0;
            int n2 = 0;
            if (cross)
            {
                double fac = ((2.0 * band) + 1 - p) * 0.5;
                n1 = ((int)fac) << 1;
                n2 = ((int)(fac + p)) << 1;
            }

            for (int i = 0; i < AnalysisColumns; i++)
            {
                int zero = ((ZeroBand + i) * RowLength) + (2 * band);
                float zr = _norm[zero];
                float zi = _norm[zero + 1];
                for (int k = 1; k < 11; k++)
                {
                    int src = ((i + k) * RowLength) + (2 * band);
                    float tr = _norm[src];
                    float ti = _norm[src + 1];
                    int dst = (((2 * i) + k) * RowLength) + (2 * band);
                    _out[dst] += ((tr * zr) - (ti * zi)) * 0.3333333f;
                    _out[dst + 1] += ((tr * zi) + (ti * zr)) * 0.3333333f;
                }

                if (cross)
                {
                    CrossProduct2(band, i, n1, n2, rotation);
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void CrossProduct2(int band, int i, int n1, int n2, ReadOnlySpan<float> rotation)
    {
        int rowAt = (i + ZeroBand) * RowLength;
        float magZero = (_in[rowAt + (2 * band)] * _in[rowAt + (2 * band)]) + (_in[rowAt + (2 * band) + 1] * _in[rowAt + (2 * band) + 1]);
        float mag1 = (_in[rowAt + n1] * _in[rowAt + n1]) + (_in[rowAt + n1 + 1] * _in[rowAt + n1 + 1]);
        float mag2 = (_in[rowAt + n2] * _in[rowAt + n2]) + (_in[rowAt + n2 + 1] * _in[rowAt + n2 + 1]);
        float least = Math.Min(mag1, mag2);
        float maxMag = 0;
        int maxFactor = 0;
        int maxN1 = 0;
        int maxN2 = 0;
        if (least > 0)
        {
            maxMag = least;
            maxFactor = 1;
            maxN1 = n1;
            maxN2 = n2;
        }

        if (!(maxMag > magZero && maxN1 >= 0 && maxN2 < RowLength))
        {
            return;
        }

        int middle = 2 - maxFactor;
        float zr = _in[rowAt + maxN1];
        float zi = _in[rowAt + maxN1 + 1];
        double b = 1e-17;
        b += zr * zr;
        b += zi * zi;
        float f = (float)(1.0f / b);
        f = (float)Math.Sqrt(Math.Sqrt(f));
        zr *= f;
        zi *= f;
        float tr0 = zr;
        float ti0 = zi;
        for (int idx = 0; idx < middle - 1; idx++)
        {
            float tmp = zr;
            zr = (zr * tr0) - (zi * ti0);
            zi = (tmp * ti0) + (zi * tr0);
        }

        Span<float> yr = stackalloc float[2];
        Span<float> yi = stackalloc float[2];
        for (int k = 0; k < 2; k++)
        {
            int at = ((i + ZeroBand - 1 + k) * RowLength) + maxN2;
            float tr = _in[at];
            float ti = _in[at + 1];
            b = 1e-17;
            b += tr * tr;
            b += ti * ti;
            f = (float)(1.0f / b);
            f = (float)Math.Sqrt(Math.Sqrt(f));
            yr[k] = tr * f;
            yi[k] = ti * f;
        }

        float vr = (yr[0] * zr) - (yi[0] * zi);
        float vi = (yr[0] * zi) + (yi[0] * zr);
        float rr = (rotation[0] * vr) - (rotation[1] * vi);
        float ri = (rotation[0] * vi) + (rotation[1] * vr);
        const float gain = 1.666666667f;
        int o0 = (((i * 2) + ZeroBand - 1) * RowLength) + (2 * band);
        _out[o0] += gain * rr;
        _out[o0 + 1] += gain * ri;
        vr = (yr[1] * zr) - (yi[1] * zi);
        vi = (yr[1] * zi) + (yi[1] * zr);
        int o1 = (((i * 2) + ZeroBand) * RowLength) + (2 * band);
        _out[o1] += gain * vr;
        _out[o1 + 1] += gain * vi;
    }

    // ixheaacd_hbe_post_anal_prod3 (and xprod3): the factor 3's vectors of 8 slots, taken at every 1.5 slots of the input (the slots between are interpolated by the sign table).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Product3(int first, bool cross, float p, int pitchIndex)
    {
        Span<float> vx = stackalloc float[2 * OperationWindow];
        Span<float> vc = stackalloc float[2 * OperationWindow];
        float[] sel = SbrTransposerTableData.SelectCase;
        for (int band = first; band < _crossover[2]; band++)
        {
            int inp = (2 * band) / 3;
            int selA = ((inp + 1) & 3) * 8;
            int selB = (((inp + 1) & 3) + 1) * 8;
            int rem = (2 * band) - (3 * inp);
            for (int i = 0; i < AnalysisColumns; i++)
            {
                if (rem is 0 or 1)
                {
                    for (int kk = 0; kk < 4; kk++)
                    {
                        int r0 = (i + (3 * kk)) * RowLength;
                        float tr = _in[r0 + (2 * inp)];
                        float ti = _in[r0 + (2 * inp) + 1];
                        float f = Normalization(tr, ti);
                        vx[4 * kk] = tr * f;
                        vx[(4 * kk) + 1] = ti * f;
                        (float cr, float ci) = Interpolate(sel, selA, inp, i + (3 * kk));
                        f = Normalization(cr, ci);
                        vx[(4 * kk) + 2] = cr * f;
                        vx[(4 * kk) + 3] = ci * f;
                    }

                    float zr = vx[2 * (ZeroBand - 2)];
                    float zi = vx[(2 * (ZeroBand - 2)) + 1];
                    float sr = (zr * zr) - (zi * zi);
                    float si = (zr * zi) + (zi * zr);
                    for (int k = 0; k < 8; k++)
                    {
                        float tr = (vx[2 * k] * sr) - (vx[(2 * k) + 1] * si);
                        float ti = (vx[2 * k] * si) + (vx[(2 * k) + 1] * sr);
                        int dst = (((2 * i) + 2 + k) * RowLength) + (2 * band);
                        _out[dst] += tr * 0.4714045f;
                        _out[dst + 1] += ti * 0.4714045f;
                    }
                }
                else
                {
                    for (int kk = 0; kk < 4; kk++)
                    {
                        int r0 = (i + (3 * kk)) * RowLength;
                        float cr0 = _in[r0 + (2 * inp)];
                        float ci0 = _in[r0 + (2 * inp) + 1];
                        float vr0 = _in[r0 + (2 * (inp + 1))];
                        float vi0 = _in[r0 + (2 * (inp + 1)) + 1];
                        float f = Normalization(vr0, vi0);
                        vx[4 * kk] = vr0 * f;
                        vx[(4 * kk) + 1] = vi0 * f;
                        f = Normalization(cr0, ci0);
                        vc[4 * kk] = cr0 * f;
                        vc[(4 * kk) + 1] = ci0 * f;
                        (float cr, float ci) = Interpolate(sel, selA, inp, i + (3 * kk));
                        (float vr, float vi) = Interpolate(sel, selB, inp + 1, i + (3 * kk));
                        f = Normalization(vr, vi);
                        vx[(4 * kk) + 2] = vr * f;
                        vx[(4 * kk) + 3] = vi * f;
                        f = Normalization(cr, ci);
                        vc[(4 * kk) + 2] = cr * f;
                        vc[(4 * kk) + 3] = ci * f;
                    }

                    float cr1 = vc[2 * (ZeroBand - 2)];
                    float ci1 = vc[(2 * (ZeroBand - 2)) + 1];
                    float vr1 = vx[2 * (ZeroBand - 2)];
                    float vi1 = vx[(2 * (ZeroBand - 2)) + 1];
                    float zr = (cr1 * cr1) - (ci1 * ci1);
                    float zi = (cr1 * ci1) + (ci1 * cr1);
                    float yr = (vr1 * vr1) - (vi1 * vi1);
                    float yi = (vr1 * vi1) + (vi1 * vr1);
                    for (int k = 0; k < 8; k++)
                    {
                        float tr = (vx[2 * k] * zr) - (vx[(2 * k) + 1] * zi);
                        float ti = (vx[2 * k] * zi) + (vx[(2 * k) + 1] * zr);
                        tr += (vc[2 * k] * yr) - (vc[(2 * k) + 1] * yi);
                        ti += (vc[2 * k] * yi) + (vc[(2 * k) + 1] * yr);
                        int dst = (((2 * i) + 2 + k) * RowLength) + (2 * band);
                        _out[dst] += tr * 0.23570225f;
                        _out[dst + 1] += ti * 0.23570225f;
                    }
                }

                if (cross)
                {
                    CrossProduct3(band, i, p, pitchIndex);
                }
            }
        }
    }

    // The interpolated slot between the slots row + 1 and row + 2 of a band: the two slots rotated by the sign pattern of the band and summed, scaled by 0.3984033437.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private (float Re, float Im) Interpolate(float[] sel, int at, int band, int row)
    {
        int up = ((row + 2) * RowLength) + (2 * band);
        int down = ((row + 1) * RowLength) + (2 * band);
        float tr = _in[up];
        float ti = _in[up + 1];
        float r = (sel[at] * tr) + (sel[at + 1] * ti);
        float i = (sel[at + 2] * tr) + (sel[at + 3] * ti);
        tr = _in[down];
        ti = _in[down + 1];
        r += (sel[at + 4] * tr) + (sel[at + 5] * ti);
        i += (sel[at + 6] * tr) + (sel[at + 7] * ti);
        return (r * 0.3984033437f, i * 0.3984033437f);
    }

    // ixheaacd_hbe_xprod_proc_3.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void CrossProduct3(int band, int col, float p, int pitchIndex)
    {
        int inp = 2 * band / 3;
        int rowAt = (col + ZeroBand) * RowLength;
        float magZero = (_in[rowAt + (2 * inp)] * _in[rowAt + (2 * inp)]) + (_in[rowAt + (2 * inp) + 1] * _in[rowAt + (2 * inp) + 1]);
        float maxMag = 0;
        int maxN1 = 0;
        int maxN2 = 0;
        int maxFactor = 0;
        for (int tr = 1; tr < 3; tr++)
        {
            double fac = ((2.0f * band) + 1 - (tr * p)) * 0.3333334;
            int n1 = (int)fac;
            int n2 = (int)(fac + p);
            // libxaac reads the rows before the first and rejects the candidate only after it has chosen the largest; these guards skip a candidate whose neighbor is outside the buffer, which a
            // band of 8 or less reaches and no table at the ratio 2:1 has (whether the tables at 4:1, with their halved pitch scale, reach it was not checked).
            if (n1 < 0 || (2 * n2) + 1 >= RowLength + 8 || (2 * n1) + 1 >= RowLength + 8)
            {
                continue;
            }

            float m1 = (_in[rowAt + (2 * n1)] * _in[rowAt + (2 * n1)]) + (_in[rowAt + (2 * n1) + 1] * _in[rowAt + (2 * n1) + 1]);
            float m2 = (_in[rowAt + (2 * n2)] * _in[rowAt + (2 * n2)]) + (_in[rowAt + (2 * n2) + 1] * _in[rowAt + (2 * n2) + 1]);
            float least = Math.Min(m1, m2);
            if (least > maxMag)
            {
                maxMag = least;
                maxFactor = tr;
                maxN1 = n1;
                maxN2 = n2;
            }
        }

        if (!(maxMag > magZero && maxN1 >= 0 && maxN2 < Bands))
        {
            return;
        }

        Span<float> yr = stackalloc float[2];
        Span<float> yi = stackalloc float[2];
        int middle = 3 - maxFactor;
        float d1;
        float d2;
        float zr;
        float zi;
        int source;
        int other;
        if (maxFactor == 1)
        {
            d1 = 0;
            d2 = 1.5f;
            zr = _in[rowAt + (2 * maxN1)];
            zi = _in[rowAt + (2 * maxN1) + 1];
            source = maxN2;
            other = maxN2;
        }
        else
        {
            d1 = 1.5f;
            d2 = 0;
            middle = maxFactor;
            maxFactor = 3 - maxFactor;
            zr = _in[rowAt + (2 * maxN2)];
            zi = _in[rowAt + (2 * maxN2) + 1];
            source = maxN1;
            other = maxN1;
        }

        int idx3 = (source & 3);
        idx3 = (idx3 + 1) & 3;
        float cr0 = idx3 is 0 or 1 ? 0.3984033437f : -0.3984033437f;
        float ci0 = idx3 is 0 or 3 ? 0.3984033437f : -0.3984033437f;
        float cr1 = cr0;
        float ci1 = -ci0;
        yr[1] = _in[rowAt + (2 * source)];
        yi[1] = _in[rowAt + (2 * source) + 1];
        int a = ((col - 2 + ZeroBand) * RowLength) + (2 * source);
        int b2 = ((col - 1 + ZeroBand) * RowLength) + (2 * source);
        float tr2 = _in[a];
        float ti2 = _in[a + 1];
        yr[0] = (cr1 * tr2) - (ci1 * ti2);
        yi[0] = (ci1 * tr2) + (cr1 * ti2);
        tr2 = _in[b2];
        ti2 = _in[b2 + 1];
        yr[0] += (cr0 * tr2) - (ci0 * ti2);
        yi[0] += (ci0 * tr2) + (cr0 * ti2);

        float f = Normalization(zr, zi);
        zr *= f;
        zi *= f;
        for (int k = 0; k < 2; k++)
        {
            f = Normalization(yr[k], yi[k]);
            yr[k] *= f;
            yi[k] *= f;
        }

        float tr0 = zr;
        float ti0 = zi;
        for (int idx = 0; idx < middle - 1; idx++)
        {
            float tmp = zr;
            zr = (zr * tr0) - (zi * ti0);
            zi = (tmp * ti0) + (zi * tr0);
        }

        for (int k = 0; k < 2; k++)
        {
            float pr = yr[k];
            float pi = yi[k];
            for (int idx = 0; idx < maxFactor - 1; idx++)
            {
                float tmp = yr[k];
                yr[k] = (yr[k] * pr) - (yi[k] * pi);
                yi[k] = (tmp * pi) + (yi[k] * pr);
            }
        }

        Span<float> outR = stackalloc float[2];
        Span<float> oi = stackalloc float[2];
        for (int k = 0; k < 2; k++)
        {
            outR[k] = (yr[k] * zr) - (yi[k] * zi);
            oi[k] = (yr[k] * zi) + (yi[k] * zr);
        }

        float cos = SbrTransposerTableData.CrossProduct3[pitchIndex << 1];
        float sin = SbrTransposerTableData.CrossProduct3[(pitchIndex << 1) + 1];
        if (d2 < d1)
        {
            sin = -sin;
        }

        float tr3 = outR[0];
        float ti3 = oi[0];
        outR[0] = (cos * tr3) - (sin * ti3);
        oi[0] = (cos * ti3) + (sin * tr3);
        for (int k = 0; k < 2; k++)
        {
            int dst = (((col * 2) + k + ZeroBand - 1) * RowLength) + (2 * band);
            _out[dst] += 1.8856f * outR[k];
            _out[dst + 1] += 1.8856f * oi[k];
        }
    }

    // ixheaacd_hbe_post_anal_prod4 (and xprod4).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Product4(int first, bool cross, float p, int pitchIndex)
    {
        Normalize4((first >> 1) - 1, _crossover[3]);
        for (int band = first; band < _crossover[3]; band++)
        {
            int inp = band >> 1;
            int ip = (band & 1) != 0 ? inp + 1 : inp - 1;
            for (int i = 0; i < AnalysisColumns; i++)
            {
                int zero = ((ZeroBand + i) * RowLength) + (2 * inp);
                float tr0 = _norm[zero];
                float ti0 = _norm[zero + 1];
                float temp = (tr0 * tr0) - (ti0 * ti0);
                float zi = (tr0 * ti0) + (ti0 * tr0);
                float zr = (tr0 * temp) - (ti0 * zi);
                zi = (tr0 * zi) + (ti0 * temp);
                for (int k = 0; k < 6; k++)
                {
                    int src = ((i + (2 * k)) * RowLength) + (2 * ip);
                    float t = _norm[src];
                    float ti = _norm[src + 1];
                    float tr = (t * zr) - (ti * zi);
                    ti = (t * zi) + (ti * zr);
                    int dst = (((2 * i) + 3 + k) * RowLength) + (2 * band);
                    _out[dst] += tr * 0.6666667f;
                    _out[dst + 1] += ti * 0.6666667f;
                }

                if (cross)
                {
                    CrossProduct4(band, i, p, pitchIndex);
                }
            }
        }
    }

    // ixheaacd_hbe_xprod_proc_4.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void CrossProduct4(int band, int col, float p, int pitchIndex)
    {
        int inp = band >> 1;
        int rowAt = (col + ZeroBand) * RowLength;
        float magZero = (_in[rowAt + (2 * inp)] * _in[rowAt + (2 * inp)]) + (_in[rowAt + (2 * inp) + 1] * _in[rowAt + (2 * inp) + 1]);
        float maxMag = 0;
        int maxN1 = 0;
        int maxN2 = 0;
        int maxFactor = 0;
        for (int tr = 1; tr < 4; tr++)
        {
            double fac = ((2.0 * band) + 1 - (tr * p)) * 0.25;
            int n1 = ((int)fac) << 1;
            int n2 = ((int)(fac + p)) << 1;
            // As in the factor 3: libxaac chooses first and rejects after; unreachable at the ratio 2:1 (not checked at 4:1).
            if (n1 < 0 || n2 + 1 >= RowLength + 8 || n1 + 1 >= RowLength + 8)
            {
                continue;
            }

            float m1 = (_in[rowAt + n1] * _in[rowAt + n1]) + (_in[rowAt + n1 + 1] * _in[rowAt + n1 + 1]);
            float m2 = (_in[rowAt + n2] * _in[rowAt + n2]) + (_in[rowAt + n2 + 1] * _in[rowAt + n2 + 1]);
            float least = Math.Min(m1, m2);
            if (least > maxMag)
            {
                maxMag = least;
                maxFactor = tr;
                maxN1 = n1;
                maxN2 = n2;
            }
        }

        if (!(maxMag > magZero && maxN1 >= 0 && maxN2 < RowLength))
        {
            return;
        }

        Span<float> yr = stackalloc float[2];
        Span<float> yi = stackalloc float[2];
        int middle = 4 - maxFactor;
        float d1;
        float d2;
        float zr;
        float zi;
        int source;
        int step;
        if (maxFactor == 1)
        {
            d1 = 0;
            d2 = 2;
            zr = _in[rowAt + maxN1];
            zi = _in[rowAt + maxN1 + 1];
            source = maxN2;
            step = 2;
        }
        else if (maxFactor == 2)
        {
            d1 = 0;
            d2 = 1;
            zr = _in[rowAt + maxN1];
            zi = _in[rowAt + maxN1 + 1];
            source = maxN2;
            step = 1;
        }
        else
        {
            d1 = 2;
            d2 = 0;
            middle = maxFactor;
            maxFactor = 4 - maxFactor;
            zr = _in[rowAt + maxN2];
            zi = _in[rowAt + maxN2 + 1];
            source = maxN1;
            step = 2;
        }

        for (int k = 0; k < 2; k++)
        {
            int at = ((col + ZeroBand + (step * (k - 1))) * RowLength) + source;
            yr[k] = _in[at];
            yi[k] = _in[at + 1];
        }

        float f = Normalization4(zr, zi);
        zr *= f;
        zi *= f;
        for (int k = 0; k < 2; k++)
        {
            f = Normalization4(yr[k], yi[k]);
            yr[k] *= f;
            yi[k] *= f;
        }

        float tr0 = zr;
        float ti0 = zi;
        for (int idx = 0; idx < middle - 1; idx++)
        {
            float tmp = zr;
            zr = (zr * tr0) - (zi * ti0);
            zi = (tmp * ti0) + (zi * tr0);
        }

        for (int k = 0; k < 2; k++)
        {
            float pr = yr[k];
            float pi = yi[k];
            for (int idx = 0; idx < maxFactor - 1; idx++)
            {
                float tmp = yr[k];
                yr[k] = (yr[k] * pr) - (yi[k] * pi);
                yi[k] = (tmp * pi) + (yi[k] * pr);
            }
        }

        Span<float> outR = stackalloc float[2];
        Span<float> oi = stackalloc float[2];
        for (int k = 0; k < 2; k++)
        {
            outR[k] = (yr[k] * zr) - (yi[k] * zi);
            oi[k] = (yr[k] * zi) + (yi[k] * zr);
        }

        float cos;
        float sin;
        if (d2 == 1)
        {
            cos = SbrTransposerTableData.CrossProduct41[pitchIndex << 1];
            sin = SbrTransposerTableData.CrossProduct41[(pitchIndex << 1) + 1];
        }
        else
        {
            cos = SbrTransposerTableData.CrossProduct4[pitchIndex << 1];
            sin = SbrTransposerTableData.CrossProduct4[(pitchIndex << 1) + 1];
            if (d2 < d1)
            {
                sin = -sin;
            }
        }

        float tr3 = outR[0];
        float ti3 = oi[0];
        outR[0] = (cos * tr3) - (sin * ti3);
        oi[0] = (cos * ti3) + (sin * tr3);
        for (int k = 0; k < 2; k++)
        {
            int dst = (((col * 2) + k + ZeroBand - 1) * RowLength) + (2 * band);
            _out[dst] += 2.0f * outR[k];
            _out[dst + 1] += 2.0f * oi[k];
        }
    }

    // The fourth-root form of the normalization of the factor 4: 1 / (sqrt(sqrt(b)) * sqrt(sqrt(sqrt(b)))) of the energy plus 1e-17.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static float Normalization4(float re, float im)
    {
        double b = 1e-17;
        b += re * re;
        b += im * im;
        float f = (float)Math.Sqrt(Math.Sqrt(b));
        f *= (float)Math.Sqrt(f);
        return 1 / f;
    }
}
