using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The linear prediction domain core of USAC, TCX frames (part a: frames of ACELP and the transitions to and from the frequency domain core are part b): the LPC filters from the vector quantizer's
// indexes, and the TCX frames, whose spectrum is shaped by the LPC's envelope and transformed by a DCT-IV that is unfolded with the overlap of the next and the previous frame.
// Follows libxaac's decoder (decoder/ixheaacd_lpc.c, ixheaacd_lpc_dec.c, ixheaacd_tcx_fwd_alcnx.c, ixheaacd_tcx_fwd_mdct.c; Apache License 2.0, Copyright (C) The Android Open Source Project;
// the notice is in THIRD-PARTY-NOTICES.md). One instance serves one channel of one analysis; the state stays in it.
internal sealed class UsacLpd
{
    public const int Order = 16;
    private const float GapHz = 50f;
    private const float MaxHz = 6400f;
    private const float Epsilon = 1.1920929e-7f;
    private static readonly float[] FactorTable = [60f, 65f, 64f, 63f];

    private readonly int _lines;
    private readonly int _quarter;
    private readonly int _fac;
    private readonly InverseMdct[] _transforms = new InverseMdct[3];
    private readonly float[] _window;
    private readonly float[] _angleCos;
    private readonly float[] _angleSin;
    private readonly float[] _lsfFlat = new float[5 * Order];
    private readonly float[] _lspOld = new float[Order];
    private readonly float[] _excitation;
    private readonly float[] _decoded;
    private readonly float[] _block;
    private readonly float[] _x;
    private readonly float[] _shaped;
    private readonly float[] _folded;
    private readonly float[] _aOld = new float[Order + 1];
    private readonly float[] _aNew = new float[Order + 1];
    private readonly float[] _gain1;
    private readonly float[] _gain2;
    private bool _isKnown;
    private int _carry;

    public UsacLpd(int lines)
    {
        _lines = lines;
        _quarter = lines / 4;
        _fac = _quarter / 2;
        _window = new float[2 * _fac];
        for (int i = 0; i < _window.Length; i++)
        {
            _window[i] = (float)DetMath.Sin(Math.PI * (i + 0.5) / (4 * _fac));
        }

        for (int mode = 0; mode < 3; mode++)
        {
            _transforms[mode] = new InverseMdct(2 * (_quarter << mode), 1f);
        }

        int period = 4 * (_quarter / 4);
        _angleCos = new float[period];
        _angleSin = new float[period];
        for (int i = 0; i < period; i++)
        {
            DetMath.SinCos(i, period, out double sin, out double cos);
            _angleSin[i] = (float)sin;
            _angleCos[i] = (float)cos;
        }

        _excitation = new float[(2 * _fac) + 1];
        _decoded = new float[2 * lines];
        _block = new float[lines + (2 * _fac)];
        _x = new float[lines];
        _shaped = new float[lines];
        _folded = new float[lines];
        _gain1 = new float[_quarter / 4];
        _gain2 = new float[_quarter / 4];
        Reset();
    }

    // The state of a decoder that starts, or starts again after a gap: as libxaac after a frequency domain frame with nothing before it.
    public void Reset()
    {
        Array.Clear(_excitation);
        Array.Clear(_decoded);
        Array.Clear(_lsfFlat);
        Array.Clear(_lspOld);
        _isKnown = false;
        _carry = 0;
    }

    // Whether the frame is a unit of TCX frames only (part a decodes no ACELP).
    public static bool IsTcxOnly(ReadOnlySpan<int> slot)
    {
        for (int i = 0; i < 4; i++)
        {
            if (slot[BlockRecord.LpdParts + i] == 0)
            {
                return false;
            }
        }

        return true;
    }

    // Whether the samples the last Decode delivered depend on a filter the decoder could not build: the unit's first frame has no lpc0 (it is not the first frame of the core after a frequency
    // domain frame, so the filter comes from the unit before, which a gap or the start of the stream lost), or the half frame and the overlap tail it carries come from such a frame.
    public bool IsTainted { get; private set; }

    // One frame of the core: the samples it delivers in out (the core frame's length), which lag the frame by half its length.
    public void Decode(ReadOnlySpan<int> slot, ref uint seed, Span<float> output)
    {
        Flush(_excitation);
        Flush(_decoded);
        bool isFirstLpd = slot[BlockRecord.LpdIsFirst] != 0;
        ReadOnlySpan<int> sets = slot.Slice(BlockRecord.LpcSets, 5 * BlockRecord.LpcSet);
        if (!isFirstLpd)
        {
            LspToLsf(_lspOld, _lsfFlat.AsSpan(0, Order));
        }

        Dequantize(sets, isFirstLpd, slot[BlockRecord.LpdParts], slot[BlockRecord.LpdParts + 2]);
        if (isFirstLpd)
        {
            LsfToLsp(_lsfFlat.AsSpan(0, Order), _lspOld);
        }

        // A frame whose filter before it, or whose own filter (set 1 in its mode 1, quantized from the average of lpc0 and lpc2), rests on an lpc0 that is not known is tainted; it spans the decoded samples from
        // _lines + start - fac up to its last sample and the overlap of the next frame (taintEnd).
        bool isSetZeroKnown = isFirstLpd || _isKnown;
        bool isOldKnown = isSetZeroKnown;
        bool isTainted = false;
        int taintEnd = 0;

        Span<float> lspCurrent = stackalloc float[Order];
        Span<float> lsfCurrent = stackalloc float[Order];
        int k = 0;
        while (k < 4)
        {
            int mode = slot[BlockRecord.LpdParts + k];
            int set = mode == 1 ? k + 1 : mode == 2 ? k + 2 : k + 4;
            bool isNewKnown = isSetZeroKnown || !(k == 0 && mode == 1 && slot[BlockRecord.LpdParts] < 2 && sets[(1 * BlockRecord.LpcSet) + 1] == 1);
            _lsfFlat.AsSpan(set * Order, Order).CopyTo(lsfCurrent);
            LsfToLsp(lsfCurrent, lspCurrent);
            LspToLp(_lspOld, _aOld);
            LspToLp(lspCurrent, _aNew);
            int lines = slot[BlockRecord.LpdLines + k];
            Tcx(slot.Slice(BlockRecord.Spectrum, 1024), SpectrumStart(slot, k), lines, k, slot[BlockRecord.LpdNoiseFactor + k], slot[BlockRecord.LpdGlobalGain + k], ref seed);
            if (!isOldKnown || !isNewKnown)
            {
                isTainted = true;
                taintEnd = Math.Max(taintEnd, _lines + (k * _quarter) + lines + _fac);
            }

            isOldKnown = isNewKnown;
            lspCurrent.CopyTo(_lspOld);
            k += 1 << (mode - 1);
        }

        // The frame's output lags by half its length: a tainted frame's samples that fall behind the output's end are emitted with the next unit.
        int half = _lines / 2;
        for (int j = 0; j < _lines; j++)
        {
            output[j] = _decoded[_lines + j - half];
        }

        IsTainted = isTainted || _carry > half;
        _carry = Math.Max(Math.Max(_carry - _lines, 0), taintEnd - _lines);
        _isKnown = isOldKnown;
        Array.Copy(_decoded, _lines, _decoded, 0, _lines);
        Array.Clear(_decoded, _lines, _lines);
    }

    // The overlap states below 1e-30 are zero from the start of each frame (docs/design/lossy-decoders.md, determinism).
    private static void Flush(float[] state)
    {
        for (int i = 0; i < state.Length; i++)
        {
            if (Math.Abs(state[i]) < 1e-30f)
            {
                state[i] = 0f;
            }
        }
    }

    private static int SpectrumStart(ReadOnlySpan<int> slot, int part)
    {
        int at = 0;
        for (int i = 0; i < part; i++)
        {
            at += slot[BlockRecord.LpdLines + i];
        }

        return at;
    }

    // ixheaacd_alg_vec_dequant: the line spectral frequencies of the LPC sets, in the flat array at set * 16.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Dequantize(ReadOnlySpan<int> sets, bool isFirstLpd, int part0, int part2)
    {
        float[] lsf = _lsfFlat;
        Span<float> end = lsf.AsSpan(4 * Order, Order);
        Absolute(sets, 4, end);
        if (isFirstLpd)
        {
            SetFromMode(sets, 0, lsf, 0, 4, 3);
        }

        if (part0 < 3)
        {
            SetFromMode(sets, 2, lsf, 2, 4, 3);
        }

        if (part0 < 2)
        {
            int mode = sets[(1 * BlockRecord.LpcSet) + 1];
            Span<float> target = lsf.AsSpan(Order, Order);
            if (mode == 1)
            {
                for (int i = 0; i < Order; i++)
                {
                    target[i] = 0.5f * (lsf[i] + lsf[(2 * Order) + i]);
                }
            }
            else if (mode == 0)
            {
                Absolute(sets, 1, target);
            }
            else if (mode == 2)
            {
                lsf.AsSpan(2 * Order, Order).CopyTo(target);
                Relative(sets, 1, target, 2);
            }
        }

        if (part2 < 2)
        {
            int mode = sets[(3 * BlockRecord.LpcSet) + 1];
            Span<float> target = lsf.AsSpan(3 * Order, Order);
            if (mode == 0)
            {
                Absolute(sets, 3, target);
            }
            else if (mode == 1)
            {
                for (int i = 0; i < Order; i++)
                {
                    target[i] = 0.5f * (lsf[(2 * Order) + i] + lsf[(4 * Order) + i]);
                }

                Relative(sets, 3, target, 1);
            }
            else if (mode == 2)
            {
                lsf.AsSpan(2 * Order, Order).CopyTo(target);
                Relative(sets, 3, target, 2);
            }
            else
            {
                lsf.AsSpan(4 * Order, Order).CopyTo(target);
                Relative(sets, 3, target, 2);
            }
        }
    }

    // A set coded as the first stage vector with a refinement (mode 0), or as the refinement of the set the stream names (mode 1) with the weights of weightMode.
    private static void SetFromMode(ReadOnlySpan<int> sets, int set, float[] lsf, int at, int from, int weightMode)
    {
        int mode = sets[(set * BlockRecord.LpcSet) + 1];
        Span<float> target = lsf.AsSpan(at * Order, Order);
        if (mode == 0)
        {
            Absolute(sets, set, target);
        }
        else if (mode == 1)
        {
            lsf.AsSpan(from * Order, Order).CopyTo(target);
            Relative(sets, set, target, weightMode);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Absolute(ReadOnlySpan<int> sets, int set, Span<float> lsf)
    {
        ReadOnlySpan<int> record = sets.Slice(set * BlockRecord.LpcSet, BlockRecord.LpcSet);
        int index = Math.Clamp(record[2], 0, 255);
        float min = GapHz;
        for (int i = 0; i < Order; i++)
        {
            float value = UsacLpdTableData.LsfCodebook[(index * Order) + i] + (UsacLpdTableData.LsfWeights[(index * Order) + i] * record[4 + i]);
            if (value < min)
            {
                value = min;
            }

            lsf[i] = value;
            min = value + GapHz;
        }

        float max = MaxHz - GapHz;
        for (int i = Order - 1; i >= 0; i--)
        {
            if (lsf[i] > max)
            {
                lsf[i] = max;
            }

            max = lsf[i] - GapHz;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Relative(ReadOnlySpan<int> sets, int set, Span<float> lsf, int weightMode)
    {
        ReadOnlySpan<int> record = sets.Slice(set * BlockRecord.LpcSet, BlockRecord.LpcSet);
        Span<float> d = stackalloc float[Order + 1];
        d[0] = lsf[0];
        d[Order] = MaxHz - lsf[Order - 1];
        for (int i = 1; i < Order; i++)
        {
            d[i] = lsf[i] - lsf[i - 1];
        }

        Span<float> w = stackalloc float[Order];
        for (int i = 0; i < Order; i++)
        {
            w[i] = FactorTable[weightMode] * (float)Math.Sqrt(Math.Max(0f, d[i] * d[i + 1])) / 400f;
        }

        float min = GapHz;
        for (int i = 0; i < Order; i++)
        {
            float value = lsf[i] + (w[i] * record[4 + i]);
            if (value < min)
            {
                value = min;
            }

            lsf[i] = value;
            min = value + GapHz;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void LsfToLsp(ReadOnlySpan<float> lsf, Span<float> lsp)
    {
        for (int i = 0; i < Order; i++)
        {
            lsp[i] = (float)DetMath.Cos((double)lsf[i] * (Math.PI / 6400.0));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void LspToLsf(ReadOnlySpan<float> lsp, Span<float> lsf)
    {
        for (int i = 0; i < Order; i++)
        {
            double c = Math.Clamp((double)lsp[i], -1.0, 1.0);
            lsf[i] = (float)(DetMath.Atan2(Math.Sqrt(Math.Max(0.0, 1.0 - (c * c))), c) * (6400.0 / Math.PI));
        }
    }

    // ixheaacd_lsp_to_lp_conversion: the LPC filter, a[0] = 1, from the cosines of the line spectral frequencies.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void LspToLp(ReadOnlySpan<float> lsp, Span<float> a)
    {
        Span<float> poly1 = stackalloc float[(Order / 2) + 2];
        Span<float> poly2 = stackalloc float[(Order / 2) + 2];
        poly1.Clear();
        poly2.Clear();
        poly1[1] = 1f;
        poly2[1] = 1f;
        for (int i = 1; i <= Order / 2; i++)
        {
            float b1 = -2f * lsp[2 * (i - 1)];
            float b2 = -2f * lsp[(2 * (i - 1)) + 1];
            poly1[i + 1] = (b1 * poly1[i]) + (2f * poly1[i - 1]);
            poly2[i + 1] = (b2 * poly2[i]) + (2f * poly2[i - 1]);
            for (int j = i - 1; j > 0; j--)
            {
                poly1[j + 1] += (b1 * poly1[j]) + poly1[j - 1];
                poly2[j + 1] += (b2 * poly2[j]) + poly2[j - 1];
            }
        }

        for (int i = 0; i < Order / 2; i++)
        {
            int at = (Order / 2) + 1 - i;
            poly1[at] += poly1[at - 1];
            poly2[at] -= poly2[at - 1];
        }

        a[0] = 1f;
        for (int i = 0; i < Order / 2; i++)
        {
            a[1 + i] = 0.5f * (poly1[2 + i] + poly2[2 + i]);
            a[Order - i] = 0.5f * (poly1[2 + i] - poly2[2 + i]);
        }
    }

    // The envelope of the weighted filter A(z / 0.92): 1 / |A| at the frequencies (2 k + 1) pi / (2 count), count of them; the cosines and sines of (i (2 k + 1)) mod 4 count come from the table.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Envelope(ReadOnlySpan<float> a, Span<float> gains)
    {
        Span<float> weighted = stackalloc float[Order + 1];
        float f = 1f;
        for (int i = 0; i <= Order; i++)
        {
            weighted[i] = a[i] * f;
            f *= 0.92f;
        }

        int count = gains.Length;
        int period = _angleCos.Length;
        for (int k = 0; k < count; k++)
        {
            float re = 0f;
            float im = 0f;
            for (int i = 0; i <= Order; i++)
            {
                int at = (i * ((2 * k) + 1)) % period;
                re += weighted[i] * _angleCos[at];
                im -= weighted[i] * _angleSin[at];
            }

            gains[k] = 1f / ((float)Math.Sqrt((re * re) + (im * im)) + Epsilon);
        }
    }

    // ixheaacd_tcx_mdct for a frame of lines lines: frame-relative sample p of the part that starts at sample start of the frame is decoded to index _lines + start + p.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Tcx(ReadOnlySpan<int> spectrum, int spectrumAt, int lines, int part, int noiseFactor, int globalGain, ref uint seed)
    {
        float[] x = _x;
        float noiseLevel = 0.0625f * (8f - noiseFactor);
        for (int i = 0; i < lines; i++)
        {
            x[i] = spectrum[spectrumAt + i];
        }

        for (int i = lines / 6; i < lines; i += 8)
        {
            int end = Math.Min(lines, i + 8);
            long sum = 0;
            for (int k = i; k < end; k++)
            {
                sum += (long)spectrum[spectrumAt + k] * spectrum[spectrumAt + k];
            }

            if (sum == 0)
            {
                for (int k = i; k < end; k++)
                {
                    seed = unchecked((seed * 69069) + 5);
                    x[k] = noiseLevel * ((seed & 0x10000) != 0 ? -1f : 1f);
                }
            }
        }

        LowFrequencyDeemphasis(x, lines);
        Envelope(_aOld, _gain1);
        Envelope(_aNew, _gain2);
        float energy = 0.01f;
        for (int i = 0; i < lines; i++)
        {
            energy += x[i] * x[i];
        }

        float rms = (float)Math.Sqrt(energy) / lines;
        float gain = (float)DetMath.Pow(10.0, globalGain / 28.0) / (rms * 2f);
        NoiseShaping(x, lines);
        int mode = lines / _quarter == 4 ? 3 : lines / _quarter;
        _transforms[mode - 1].DctIv(x.AsSpan(0, lines), _folded);
        float scale = 2f / lines * gain;

        int l = 2 * _fac;
        int m = lines - l;
        float[] b = _block;
        float[] o = _folded;
        for (int i = 0; i < m / 2; i++)
        {
            b[l + (m / 2) - 1 - i] = -o[(m / 2) + (l / 2) + i];
        }

        for (int i = 0; i < l / 2; i++)
        {
            b[i] = o[m + (l / 2) + i];
            b[l - 1 - i] = -o[m + (l / 2) + i];
        }

        for (int i = 0; i < m / 2; i++)
        {
            b[l + (m / 2) + i] = -o[(m / 2) + (l / 2) - 1 - i];
        }

        for (int i = 0; i < l / 2; i++)
        {
            b[l + m + i] = -o[(l / 2) - 1 - i];
            b[(2 * l) + m - 1 - i] = -o[(l / 2) - 1 - i];
        }

        for (int i = 0; i < lines + l; i++)
        {
            b[i] *= scale;
        }

        // The previous part's tail, windowed, adds to this part's head; the part's own tail is kept for the next.
        int fac = _fac;
        for (int i = 0; i < 2 * fac; i++)
        {
            b[i] *= _window[i];
        }

        for (int i = 0; i < 2 * fac; i++)
        {
            _excitation[1 + i] *= _window[(2 * fac) - 1 - i];
            b[i] += _excitation[1 + i];
        }

        for (int i = 0; i < (2 * fac) + 1; i++)
        {
            _excitation[i] = b[lines - 1 + i];
        }

        for (int i = 0; i < 2 * fac; i++)
        {
            b[lines + i] *= _window[(2 * fac) - 1 - i];
        }

        int start = _lines + (part * _quarter);
        Array.Copy(b, 0, _decoded, start - fac, fac);
        Array.Copy(b, fac, _decoded, start, lines);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void LowFrequencyDeemphasis(float[] x, int lines)
    {
        int count = lines / 4;
        float max = 0.01f;
        for (int i = 0; i < count; i += 8)
        {
            float rm = 0.01f;
            for (int j = i; j < i + 8; j++)
            {
                rm += x[j] * x[j];
            }

            if (rm > max)
            {
                max = rm;
            }
        }

        float factor = 0.1f;
        for (int i = 0; i < count; i += 8)
        {
            float rm = 0.01f;
            for (int j = i; j < i + 8; j++)
            {
                rm += x[j] * x[j];
            }

            rm = (float)Math.Sqrt(rm / max);
            if (rm > factor)
            {
                factor = rm;
            }

            for (int j = i; j < i + 8; j++)
            {
                x[j] *= factor;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void NoiseShaping(float[] r, int lines)
    {
        int m = _quarter / 4;
        int k = lines / m;
        float[] rr = _shaped;
        Array.Copy(r, rr, lines);
        float previous = 0f;
        float a = 0f;
        float b = 0f;
        for (int i = 0; i < lines; i++)
        {
            if (i % k == 0)
            {
                float g1 = _gain1[i / k];
                float g2 = _gain2[i / k];
                a = 2f * g1 * g2 / (g1 + g2);
                b = (g2 - g1) / (g1 + g2);
            }

            rr[i] = (a * rr[i]) + (b * previous);
            previous = rr[i];
        }

        Array.Copy(rr, r, lines);
    }
}
