using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The linear prediction domain core of USAC: the LPC filters from the vector quantizer's indexes, ACELP frames (the adaptive and algebraic codebooks), TCX frames (the spectrum shaped by the LPC's
// envelope and transformed by a DCT-IV, unfolded with the overlap of the next and the previous frame), the forward aliasing cancellation between the frame types and from the frequency domain core,
// and the bass postfilter. The samples are in the units of 16-bit PCM, as libxaac's, so that its constants hold. Follows libxaac's decoder (decoder/ixheaacd_lpc.c, ixheaacd_lpc_dec.c, ixheaacd_acelp_decode.c,
// ixheaacd_acelp_tools.c, ixheaacd_tcx_fwd_alcnx.c, ixheaacd_tcx_fwd_mdct.c, ixheaacd_fwd_alias_cnx.c; Apache License 2.0, Copyright (C) The Android Open Source Project; the notice is in
// THIRD-PARTY-NOTICES.md). One instance serves one channel of one analysis; the state stays in it.
internal sealed class UsacLpd
{
    public const int Order = 16;
    // The longest bass postfilter lag libxaac keeps (and so the clamp on the lags it gets); the buffers hold History samples, the TMAX of 7.14.5.1 at the highest rate Table 72 names
    // (96 kHz: 27 + 6 * 255). The adaptive codebook reaches that far; after an FD frame only the samples the FD frame rebuilds (7.14.4) are known, so above about 29.5 kHz the first ACELP frame
    // there can read excitation kept from the last LPD frame.
    private const int MaxPitch = 411;
    private const int History = 1557;
    private const int FilterDelay = 12;
    private const int SubframeLength = 64;
    private const int InterpolationOrder = 16;
    private const int SuperframeLength = 1024;
    private const int MaxSynthDelay = 448;
    private const int MaxFac = 128;
    private const float GapHz = 50f;
    private const float MaxHz = 6400f;
    private const float Epsilon = 1.1920929e-7f;
    private const float Emphasis = 0.68f;
    private static readonly float[] FactorTable = [60f, 65f, 64f, 63f];
    private static readonly float[] Gamma = [1.0f, 0.92f, 0.8464f, 0.778688f, 0.716393f, 0.659082f, 0.606355f, 0.557847f, 0.513219f, 0.472161f, 0.434389f, 0.399637f, 0.367666f, 0.338253f, 0.311193f, 0.286298f, 0.263394f];

    private readonly int _lines;
    private readonly int _quarter;
    private readonly int _fac;
    private readonly int _shortFac;
    private readonly int _subframes;
    private readonly int _perSuperframe;
    private readonly int _byTwo;
    private readonly int _synthDelay;
    private readonly int _fscale;
    private readonly InverseMdct[] _transforms = new InverseMdct[3];
    private readonly InverseMdct _facTransform;
    private readonly InverseMdct _shortFacTransform;
    private readonly float[] _window;
    private readonly float[] _shortWindow;
    private readonly float[] _angleCos;
    private readonly float[] _angleSin;
    private readonly float[] _lsfFlat = new float[5 * Order];
    private readonly float[] _lspOld = new float[Order];
    private readonly float[] _lsfPrev = new float[Order];
    private readonly float[] _x;
    private readonly float[] _shaped;
    private readonly float[] _folded;
    private readonly float[] _block;
    private readonly float[] _gain1;
    private readonly float[] _gain2;
    private readonly float[] _deemphasisGains;

    // The state between the frames (libxaac's ia_usac_lpd_decoder_struct).
    private int _modePrev;
    private readonly int[] _pitchPrev = new int[8];
    private readonly float[] _gainPrev = new float[8];
    private bool _isBassPostfilterPrev;
    private readonly float[] _filterPrev = new float[2 * (Order + 1)];
    private readonly float[] _excitationTail = new float[1 + (2 * MaxFac)];
    private readonly float[] _excitationPrev = new float[History + InterpolationOrder + 1];
    private readonly float[] _synthPrev = new float[History + MaxSynthDelay];
    private readonly float[] _bassPrev = new float[FilterDelay + SubframeLength];
    private float _gainThreshold;

    // Where the threshold of the ACELP gain post-processing can be after a loss: it moves by a factor of 1.19 a subframe towards the code gain, from the value before, however far back that was
    // (TCX frames leave it). It is run from both ends, which keeps it between them; the loss is over for it where they make the same innovation gain (within 1/1024).
    private float _thresholdLow;
    private float _thresholdHigh;
    private bool _isThresholdLost;
    private float _facGain;
    private readonly float[] _lpcPrev = new float[Order + 1];
    private readonly float[] _acelpIn = new float[1 + (2 * MaxFac)];
    private readonly float[] _facFd = new float[MaxFac / 4];
    private readonly float[] _alfd = new float[SuperframeLength / 32];
    private readonly float[] _facWindow = new float[2 * MaxFac];
    private readonly float[] _pastWork = new float[Order + MaxFac];
    private readonly float[] _noiseWork = new float[FilterDelay + (2 * SubframeLength)];
    private readonly float[] _filterWork = new float[Order + (2 * MaxFac)];

    // Work areas.
    private readonly float[] _synthBuffer = new float[History + MaxSynthDelay + SuperframeLength + 32];
    private readonly float[] _excitationBuffer = new float[History + InterpolationOrder + 1 + SuperframeLength + 32];
    private readonly float[] _filters = new float[9 * (Order + 1)];
    private readonly int[] _pitch = new int[40];
    private readonly float[] _pitchGain = new float[40];
    private readonly float[] _overlap;
    private readonly float[] _fdSynth = new float[Order + (2 * SuperframeLength)];
    private readonly float[] _residual = new float[3 * SuperframeLength];
    private readonly float[] _facWork = new float[(2 * MaxFac) + 32];
    private readonly float[] _facIn = new float[MaxFac];
    private readonly float[] _facOut = new float[MaxFac];
    private readonly float[] _code = new float[SubframeLength];
    private readonly float[] _excitationWork = new float[SubframeLength];
    private readonly float[] _synthTemp = new float[128 + Order + 16];
    private readonly float[] _bpf = new float[SuperframeLength + SubframeLength];
    private readonly int[] _modes = new int[4];
    private bool _isKnown;
    private int _carry;

    public UsacLpd(int lines, int sampleRate)
    {
        _lines = lines;
        _quarter = lines / 4;
        _fac = _quarter / 2;
        _shortFac = lines / 16;
        _subframes = 4 * lines / SuperframeLength;
        _perSuperframe = 4 * _subframes;
        _byTwo = (_perSuperframe / 2) - 1;
        _synthDelay = _byTwo * SubframeLength;
        _fscale = lines == 768 ? sampleRate : (int)((long)sampleRate * lines / SuperframeLength);
        _window = SineRise(_fac);
        _shortWindow = SineRise(_shortFac);
        for (int mode = 0; mode < 3; mode++)
        {
            _transforms[mode] = new InverseMdct(2 * (_quarter << mode), 1f);
        }

        _facTransform = new InverseMdct(2 * _fac, 1f);
        _shortFacTransform = new InverseMdct(2 * _shortFac, 1f);
        int period = 4 * (_quarter / 4);
        _angleCos = new float[period];
        _angleSin = new float[period];
        for (int i = 0; i < period; i++)
        {
            DetMath.SinCos(i, period, out double sin, out double cos);
            _angleSin[i] = (float)sin;
            _angleCos[i] = (float)cos;
        }

        _overlap = new float[lines];
        _x = new float[lines];
        _shaped = new float[lines];
        _folded = new float[lines];
        _block = new float[lines + (2 * _fac) + 16];
        _gain1 = new float[_quarter / 4];
        _gain2 = new float[_quarter / 4];
        _deemphasisGains = new float[(lines / 32) + 1];
        Reset();
    }

    // A rising sine slope of 2 * fac samples (libxaac's ixheaacd_sine_window96 to 256).
    public static float[] SineRise(int fac)
    {
        var window = new float[2 * fac];
        for (int i = 0; i < window.Length; i++)
        {
            window[i] = (float)DetMath.Sin(Math.PI * (i + 0.5) / (4 * fac));
        }

        return window;
    }

    // The mean line spectral frequency vector for initialization (ISO/IEC 23003-3 Table 151), in Hz.
    private static readonly float[] MeanLsf =
    [
        394.21f, 754.45f, 1209.89f, 1580.47f, 1953.97f, 2325.80f, 2684.41f, 3038.39f,
        3392.56f, 3744.71f, 4118.14f, 4483.09f, 4862.21f, 5219.69f, 5594.41f, 5945.73f,
    ];

    // Whether an ACELP subframe of the last frame decoded used a gain that depends on what was lost.
    public bool IsGainUnknown { get; private set; }

    // What came before is unknown from here on.
    public void Distrust()
    {
        _thresholdLow = 0f;
        _thresholdHigh = float.MaxValue / 2;
        _isThresholdLost = true;
    }

    // Whether a loss or a failed check has left the state unknown since the trial decoders last asked (UsacLpdTrial).
    private bool _isNewlyDistrusted;

    public bool TakeDistrusted()
    {
        bool taken = _isNewlyDistrusted;
        _isNewlyDistrusted = false;
        return taken;
    }

    // The trial decoders agree with this one: nothing that was unknown reaches the output any more.
    public void Trust()
    {
        _isKnown = true;
        _isMemoryTainted = false;
        _isTailTainted = false;
        _carry = 0;
        IsFromFailure = false;
    }

    // The memories of another decoder of the same stream.
    public void CopyFrom(UsacLpd other)
    {
        other._lsfFlat.CopyTo(_lsfFlat, 0);
        other._lspOld.CopyTo(_lspOld, 0);
        other._lsfPrev.CopyTo(_lsfPrev, 0);
        other._pitchPrev.CopyTo(_pitchPrev, 0);
        other._gainPrev.CopyTo(_gainPrev, 0);
        other._filterPrev.CopyTo(_filterPrev, 0);
        other._excitationTail.CopyTo(_excitationTail, 0);
        other._excitationPrev.CopyTo(_excitationPrev, 0);
        other._synthPrev.CopyTo(_synthPrev, 0);
        other._bassPrev.CopyTo(_bassPrev, 0);
        other._lpcPrev.CopyTo(_lpcPrev, 0);
        _modePrev = other._modePrev;
        _isBassPostfilterPrev = other._isBassPostfilterPrev;
        _gainThreshold = other._gainThreshold;
        _thresholdLow = other._thresholdLow;
        _thresholdHigh = other._thresholdHigh;
        _isThresholdLost = other._isThresholdLost;
        _facGain = other._facGain;
        _isTailLost = other._isTailLost;
        _isTailOfFailure = other._isTailOfFailure;
        _isKnown = other._isKnown;
        _carry = other._carry;
    }

    // A loud disturbance in every memory that carries over (TwinSpan): samples in the units of 16-bit PCM, line spectral frequencies in Hz that stay in order.
    public void Disturb(int twin)
    {
        for (int i = 0; i < Order; i++)
        {
            _lsfPrev[i] = MeanLsf[i] + (float)(120 * TwinSpan.Disturbance(twin, i));
        }

        LsfToLsp(_lsfPrev, _lspOld);
        Disturb(_excitationTail, twin, 3000);
        Disturb(_excitationPrev, twin, 3000);
        Disturb(_synthPrev, twin, 8000);
        Disturb(_bassPrev, twin, 3000);
        for (int i = 0; i < _pitchPrev.Length; i++)
        {
            _pitchPrev[i] = 80 + (int)(40 * TwinSpan.Disturbance(twin, i));
            _gainPrev[i] = 0.5f + (float)(0.4 * TwinSpan.Disturbance(twin, i + 1));
        }

        _gainThreshold = twin == 0 ? 0 : 1000;
        _thresholdLow = twin == 0 ? 0 : 1000;
        _thresholdHigh = twin == 0 ? 0 : 1000;
        _isThresholdLost = false;
        _facGain = twin == 0 ? 0 : 1;
    }

    private static void Disturb(float[] memory, int twin, int most)
    {
        for (int i = 0; i < memory.Length; i++)
        {
            memory[i] = (float)(most * TwinSpan.Disturbance(twin, i));
        }
    }

    // A disturbance at the size of a rounding (TwinSpan.Rounds).
    public void Nudge(int twin, int round)
    {
        for (int i = 0; i < _excitationPrev.Length; i++)
        {
            _excitationPrev[i] += TwinSpan.Step(twin, round, i, 1);
        }

        for (int i = 0; i < _synthPrev.Length; i++)
        {
            _synthPrev[i] += TwinSpan.Step(twin, round, i, 1);
        }
    }

    // The filter and the excitation and synthesis memory are unknown from here on, as after a gap.
    public void DistrustMemory()
    {
        _isNewlyDistrusted = true;
        _isKnown = false;
        _isMemoryTainted = true;
        _isTailTainted = true;
        _cleanSamples = 0;
    }

    // The state of a decoder that starts, or starts again after a gap: as libxaac's at the start of a stream (ixheaacd_init_acelp_data).
    public void Reset()
    {
        _isNewlyDistrusted = false;
        _thresholdLow = 0f;
        _thresholdHigh = 0f;
        _isThresholdLost = false;
        IsGainUnknown = false;
        Array.Clear(_lsfFlat);
        Array.Clear(_lspOld);
        _isMemoryTainted = false;
        _isTailTainted = false;
        _isTailOfFailure = false;
        _isTailLost = false;
        IsFromFailure = false;
        Array.Clear(_lsfPrev);
        Array.Clear(_filterPrev);
        Array.Clear(_excitationTail);
        Array.Clear(_excitationPrev);
        Array.Clear(_synthPrev);
        Array.Clear(_bassPrev);
        Array.Clear(_facFd);
        Array.Fill(_pitchPrev, 64);
        Array.Clear(_gainPrev);
        _modePrev = -1;
        _isBassPostfilterPrev = false;
        _gainThreshold = 0f;
        _facGain = 0f;
        _isKnown = false;
        _carry = 0;
        IsFromStartUp = false;
    }

    // A frame of the frequency domain core went by after the last frame of this core. Returns whether the tainted samples that lag out of the last frame (the carry beyond half a frame) are the start of that frame's output: it takes its first samples
    // from this core's tail (7.13.3, 7.16). The taint ends after that frame; the next unit with its own lpc0 starts from its own filter.
    public bool Skip(int lines)
    {
        _isTailOfFailure = false;
        bool reaches = _carry > _lines / 2;
        _carry = Math.Max(_carry - lines, 0);
        return reaches;
    }

    // Whether the frame is a unit of TCX frames only.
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

    // Whether the last frame ended with an ACELP frame, which the next frame of the frequency domain core takes its aliasing cancellation from.
    public bool EndsWithAcelp => _modePrev == 0;

    // The tail of the frame before the next one of this core was lost, so what the memory is built from there is unknown (6.2 LSB were left in Cct_1_c1_FltCnf_0x16 without this).
    public void LoseTail() => _isTailLost = true;

    // Whether the samples the last Decode delivered depend on a filter the decoder could not build (see IsTainted in the decoder's notes).
    public bool IsTainted { get; private set; }

    // Whether the excitation and synthesis memory may hold what was built with an unknown filter, and whether the part just before does. An ACELP frame that follows a tainted part is tainted
    // itself, and the adaptive codebook can carry that through any number of them (no bound on its gain ends it). The span ends where a frame of the frequency domain core clears the memory,
    // or where MemoryReach samples after the last tainted one have been built without it.
    private bool _isMemoryTainted;
    private bool _isTailTainted;
    private int _cleanSamples;

    // Whether what is tainted follows a unit that failed its checksum, not one that was lost: the decoder leaves such output out of the measurements instead of withholding it. And whether the frequency
    // domain frame before the next of this core failed too, so that the memory built from its tail is tainted.
    public bool IsFromFailure { get; private set; }
    private bool _isTailOfFailure;
    private bool _isTailLost;

    // The memory was built from a unit that failed its checksum: it is unknown, as after a gap, until a frame states its own filter and the span of the adaptive codebook has passed.
    public void Taint()
    {
        IsFromFailure |= _isKnown && !_isMemoryTainted && _carry == 0;
        DistrustMemory();
        _isTailOfFailure = true;
    }

    // Whether a subframe of the ACELP frame whose pitch lags start at pitchAt reads further back than the samples since the last tainted one: its lag, and two subframes for the interpolation
    // and the postfilter's window. The postfilter also reads lag / 2 + 96 samples back from the two subframes before the frame, which take its first lag (the reach of a lag below 192).
    private bool ReachesBack(int pitchAt)
    {
        for (int sub = 0; sub < _subframes; sub++)
        {
            int lag = _pitch[pitchAt + sub];
            if (Math.Max(lag, (lag / 2) + 96) + (2 * SubframeLength) > _cleanSamples + (sub * SubframeLength))
            {
                return true;
            }
        }

        return false;
    }

    // The samples back from a frame's start that a later frame can read: the longest pitch lag, and the bass postfilter's window and interpolation around it.
    private int MemoryReach => Math.Max(231 + (6 * ((((_fscale * 34) + 6400) / 12800) - 34)), MaxPitch) + (2 * SubframeLength);

    // Whether the filter that was not known is the stand-in of 7.13.12, at the start of decoding, rather than one that a gap lost: the samples are then written and only left out of the measurements.
    public bool IsFromStartUp { get; private set; }

    // The line spectral frequencies of the last frame's LPC sets (set 0 to 4, 16 each), for the tests of 7.13.12.
    internal ReadOnlySpan<float> LineSpectralFrequencies => _lsfFlat;

    // The linear prediction filter the last transform frame started from (that of the filter before it), which its envelope gains were computed from.
    internal ReadOnlySpan<float> FilterBefore => _filters.AsSpan(Order + 1, Order + 1);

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
            w[i] = (float)(FactorTable[weightMode] * Math.Sqrt(Math.Max(0f, d[i] * d[i + 1])) / 400f);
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

    // ixheaacd_lsp_to_lp_conversion: the LPC filter, a[0] = 1, from the cosines of the line spectral frequencies (ISO/IEC 23003-3 7.13.11).
    // In double precision: a filter with sharp low-frequency resonances amplifies the rounding of single precision (FAAC 3.2's decoder is matched this way), and the standard sets none.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void LspToLp(ReadOnlySpan<float> lsp, Span<float> a)
    {
        Span<double> poly1 = stackalloc double[(Order / 2) + 2];
        Span<double> poly2 = stackalloc double[(Order / 2) + 2];
        poly1.Clear();
        poly2.Clear();
        poly1[1] = 1.0;
        poly2[1] = 1.0;
        for (int i = 1; i <= Order / 2; i++)
        {
            double b1 = -2.0 * lsp[2 * (i - 1)];
            double b2 = -2.0 * lsp[(2 * (i - 1)) + 1];
            poly1[i + 1] = (b1 * poly1[i]) + (2.0 * poly1[i - 1]);
            poly2[i + 1] = (b2 * poly2[i]) + (2.0 * poly2[i - 1]);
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
            a[1 + i] = (float)(0.5 * (poly1[2 + i] + poly2[2 + i]));
            a[Order - i] = (float)(0.5 * (poly1[2 + i] - poly2[2 + i]));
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

    // The state after a frame of the frequency domain core, or at the start of a stream (ixheaacd_tw_buff_update: ixheaacd_reset_acelp_data_fix and ixheaacd_fix2flt_data): tail is the frame's
    // second half before any window, in the units of 16-bit PCM, and wasShort whether that frame had eight short windows. The tail is windowed with the falling slope of the transition, which
    // the first frame of this core takes as its past.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void StartAfterFrequencyDomain(ReadOnlySpan<float> tail, bool wasShort)
    {
        _modePrev = wasShort ? -2 : -1;
        _isMemoryTainted = _isTailOfFailure || _isTailLost;
        _isTailTainted = _isTailOfFailure || _isTailLost;
        _cleanSamples = 0;
        Array.Fill(_pitchPrev, 64);
        Array.Clear(_gainPrev);
        _isBassPostfilterPrev = false;
        int fac = wasShort ? _shortFac : _fac;
        float[] window = wasShort ? _shortWindow : _window;
        tail.Slice(0, _lines).CopyTo(_overlap);
        int half = _lines / 2;
        for (int i = 0; i < 2 * fac; i++)
        {
            _overlap[half - fac + i] *= window[(2 * fac) - 1 - i];
        }

        for (int i = 0; i < half - fac; i++)
        {
            _overlap[half + fac + i] = 0f;
        }

        Array.Clear(_filterPrev);
        Array.Clear(_excitationPrev);
        Array.Clear(_synthPrev);
        Array.Clear(_bassPrev);
        _gainThreshold = 0f;

        // As the stream's own threshold here, unless the frame before is one that was lost: then it may have been of this core.
        if (!_isThresholdLost)
        {
            _thresholdLow = 0f;
            _thresholdHigh = 0f;
        }

        Array.Clear(_excitationTail);
        for (int i = 0; i < (2 * fac) + 1; i++)
        {
            _excitationTail[(_quarter / 2) - fac + i] = _overlap[i + half - fac - 1];
        }
    }

    // One frame of the core: the samples it delivers in output (the core frame's length, which lag the frame by half its length). afterLpd is whether the frame before was of this core; if not, tail is
    // the second half of the frame of the frequency domain core before it (before its window) and wasShort whether that had eight short windows.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Decode(ReadOnlySpan<int> slot, ref uint seed, bool afterLpd, ReadOnlySpan<float> tail, bool wasShort, Span<float> output, bool isAtStart = false)
    {
        FlushState();
        IsGainUnknown = false;
        if (afterLpd)
        {
            Array.Clear(_overlap);
        }
        else
        {
            StartAfterFrequencyDomain(tail, wasShort);
        }

        _isTailOfFailure = false;
        _isTailLost = false;
        IsFromFailure &= !(_isKnown && !_isMemoryTainted && _carry == 0);

        _isThresholdLost = false;

        bool isFirstLpd = slot[BlockRecord.LpdIsFirst] != 0;
        bool hasBassPostfilter = slot[BlockRecord.LpdBassPostfilter] != 0;
        int acelpMode = slot[BlockRecord.LpdAcelpMode];
        Span<int> mod = _modes;
        for (int i = 0; i < 4; i++)
        {
            mod[i] = slot[BlockRecord.LpdParts + i];
        }

        ReadOnlySpan<int> sets = slot.Slice(BlockRecord.LpcSets, 5 * BlockRecord.LpcSet);
        float[] sb = _synthBuffer;
        float[] eb = _excitationBuffer;
        int synth = History + _synthDelay;
        int xc = History + InterpolationOrder + 1;
        Array.Copy(_synthPrev, 0, sb, 0, History + _synthDelay);
        Array.Clear(sb, synth, MaxSynthDelay + SuperframeLength - _synthDelay);
        Array.Copy(_excitationPrev, 0, eb, 0, xc);
        Array.Clear(eb, xc, SuperframeLength + 1);
        for (int i = 0; i < _byTwo; i++)
        {
            _pitch[i] = _pitchPrev[i];
            _pitchGain[i] = _gainPrev[i];
        }

        for (int i = 0; i < _perSuperframe; i++)
        {
            _pitch[i + _byTwo] = 64;
            _pitchGain[i + _byTwo] = 0f;
        }

        // 7.13.12: where the first decoded frame is of this core and the stream states no lpc0, the mean vector stands in for it in the inverse quantization and, after that,
        // the average of the mean vector and the first filter of the frame (Table 150) is lpc0.
        bool isStandIn = isAtStart && !isFirstLpd;
        if (isStandIn)
        {
            MeanLsf.CopyTo(_lsfFlat, 0);
        }
        else if (!isFirstLpd)
        {
            LspToLsf(_lspOld, _lsfFlat.AsSpan(0, Order));
        }

        Dequantize(sets, isFirstLpd, mod[0], mod[2]);
        if (isStandIn)
        {
            int nearest = Order * (mod[0] < 2 ? 1 : mod[0] == 2 ? 2 : 4);
            for (int i = 0; i < Order; i++)
            {
                _lsfFlat[i] = 0.5f * (MeanLsf[i] + _lsfFlat[nearest + i]);
            }

            IsFromStartUp = true;
        }

        if (isFirstLpd || isStandIn)
        {
            _lsfFlat.AsSpan(0, Order).CopyTo(_lsfPrev);
            LsfToLsp(_lsfPrev, _lspOld);
        }

        // A frame whose filter before it, or whose own filter (set 1 in its mode 1, quantized from the average of lpc0 and lpc2), rests on an lpc0 that is not known is tainted; it spans the decoded
        // samples from the frame's start up to its last sample and the overlap of the next frame (taintEnd).
        bool isSetZeroKnown = isFirstLpd || _isKnown;
        bool isOldKnown = isSetZeroKnown;
        bool isTainted = false;
        int taintEnd = 0;

        if ((isFirstLpd && mod[0] == 0) || (isFirstLpd && mod[1] == 0) || (isFirstLpd && mod[2] == 0 && _quarter != 256))
        {
            FirstAcelp(slot, mod[0]);
        }

        Span<float> lspCurrent = stackalloc float[Order];
        Span<float> lsfCurrent = stackalloc float[Order];
        int k = 0;
        while (k < 4)
        {
            int mode = mod[k];
            if (_modePrev == 0 && mode > 0 && (k != 0 || _isBassPostfilterPrev))
            {
                int at = (k * _subframes) + _byTwo;
                _pitch[at] = _pitch[at - 1];
                _pitch[at + 1] = _pitch[at];
                _pitchGain[at] = _pitchGain[at - 1];
                _pitchGain[at + 1] = _pitchGain[at];
            }

            int set = mode <= 1 ? k + 1 : mode == 2 ? k + 2 : k + 4;
            bool isNewKnown = isSetZeroKnown || !(k == 0 && mode <= 1 && mod[0] < 2 && sets[(1 * BlockRecord.LpcSet) + 1] == 1);
            _lsfFlat.AsSpan(set * Order, Order).CopyTo(lsfCurrent);
            LsfToLsp(lsfCurrent, lspCurrent);
            float distance = 0f;
            for (int i = 0; i < Order; i++)
            {
                distance += (lsfCurrent[i] - _lsfPrev[i]) * (lsfCurrent[i] - _lsfPrev[i]);
            }

            float stability = Math.Clamp(1.25f - (distance / 400000f), 0f, 1f);
            int start;
            int length;
            if (mode == 0)
            {
                Interpolate(_lspOld, lspCurrent, _filters, _subframes);
                AcelpFrame(slot, k, acelpMode, stability);
                if (_modePrev != 0 && hasBassPostfilter)
                {
                    int at = (k * _subframes) + _byTwo;
                    _pitch[at - 1] = _pitch[at];
                    _pitchGain[at - 1] = _pitchGain[at];
                    if (_modePrev != -2)
                    {
                        _pitch[at - 2] = _pitch[at];
                        _pitchGain[at - 2] = _pitchGain[at];
                    }
                }

                start = k * _quarter;
                length = _quarter;
                // The frame reads the synthesis just before it (synthesis memory) and, a pitch lag back, the excitation and the synthesis (adaptive codebook, bass postfilter).
                if (!isOldKnown || !isNewKnown || (_isMemoryTainted && (_isTailTainted || ReachesBack((k * _subframes) + _byTwo))))
                {
                    isTainted = true;
                    taintEnd = Math.Max(taintEnd, _lines + start + length);
                    _isMemoryTainted = true;
                    _isTailTainted = true;
                    _cleanSamples = 0;
                }
                else if (_isMemoryTainted)
                {
                    _cleanSamples += length;
                    _isMemoryTainted = _cleanSamples < MemoryReach;
                }

                k++;
            }
            else
            {
                int subframeLength = _quarter << (mode - 1);
                CoefficientsOf(_lspOld, lspCurrent, _filters);
                Tcx(slot, k, subframeLength, ref seed);
                start = k * _quarter;
                if (!isOldKnown || !isNewKnown)
                {
                    isTainted = true;
                    taintEnd = Math.Max(taintEnd, _lines + start + subframeLength + _fac);
                    _isMemoryTainted = true;
                    _isTailTainted = true;
                    _cleanSamples = 0;
                }
                else if (_isMemoryTainted)
                {
                    // A transform frame takes nothing from the memory but the overlap with the frame just before it (fac samples of its start); what follows is built from its spectrum and filters.
                    int overlap = _isTailTainted ? _fac : 0;
                    if (overlap > 0)
                    {
                        isTainted = true;
                        taintEnd = Math.Max(taintEnd, _lines + start + overlap);
                        _isTailTainted = false;
                    }

                    _cleanSamples += subframeLength - overlap;
                    _isMemoryTainted = _cleanSamples < MemoryReach;
                }

                k += 1 << (mode - 1);
            }

            isOldKnown = isNewKnown;
            _modePrev = mode;
            lspCurrent.CopyTo(_lspOld);
            lsfCurrent.CopyTo(_lsfPrev);
        }

        Array.Copy(eb, _lines, _excitationPrev, 0, History + InterpolationOrder + 1);
        Array.Copy(sb, _lines, _synthPrev, 0, History + _synthDelay);
        if (!hasBassPostfilter)
        {
            if (mod[0] != 0 && _isBassPostfilterPrev)
            {
                for (int i = 2; i < _perSuperframe; i++)
                {
                    _pitchGain[_byTwo + i] = 0f;
                }
            }
            else
            {
                for (int i = 0; i < _perSuperframe; i++)
                {
                    _pitchGain[_byTwo + i] = 0f;
                }
            }
        }

        _isBassPostfilterPrev = hasBassPostfilter;
        for (int i = 0; i < _byTwo; i++)
        {
            _pitchPrev[i] = _pitch[_perSuperframe + i];
            _gainPrev[i] = _pitchGain[_perSuperframe + i];
        }

        // The gain of each subframe's pitch contribution, measured on the synthesis.
        for (int i = 0; i < _perSuperframe; i++)
        {
            if (_pitchGain[i] > 0f)
            {
                int at = History + (i * SubframeLength);
                int lag = Math.Clamp(_pitch[i], 1, MaxPitch + (i * SubframeLength));
                float correlation = 0f;
                float energy = 1e-6f;
                for (int n = 0; n < SubframeLength; n++)
                {
                    correlation += sb[at + n] * sb[at - lag + n];
                    energy += sb[at - lag + n] * sb[at - lag + n];
                }

                _pitchGain[i] = correlation / energy;
            }
        }

        BassPostfilter(History, _lines, mod[3] == 0 ? _synthDelay : _synthDelay - (_quarter / 2), _bpf);
        int overlapStart = afterLpd ? 0 : (mod[0] == 0 ? (_lines / 2) - (wasShort ? _shortFac : _fac) - SubframeLength : (_lines / 2) - (wasShort ? _shortFac : _fac));
        // td_frm_dec: the part of the output before the first frame of the core comes from the frequency domain frame before; from the overlapStart on the core's samples alone.
        for (int i = 0; i < _lines; i++)
        {
            output[i] = i < overlapStart ? _overlap[i] : _bpf[i];
        }

        // The bookkeeping of the frames that depend on filters a gap lost.
        int half = _lines / 2;
        IsTainted = isTainted || _carry > half;
        _carry = Math.Max(Math.Max(_carry - _lines, 0), taintEnd - _lines);
        _isKnown = isOldKnown;
    }

    // The overlap states below 1e-30 are zero from the start of each frame (docs/design/lossy-decoders.md, determinism).
    private void FlushState()
    {
        Flush(_excitationPrev);
        Flush(_synthPrev);
        Flush(_excitationTail);
        Flush(_bassPrev);
        Flush(_filterPrev);
    }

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

            _alfd[i / 8] = factor;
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

    private const int ExcitationBase = History + InterpolationOrder + 1;
    private const float Tilt = 0.3f;
    private const float Sharpening = 0.85f;
    private static readonly int[] CodeBits = [20, 28, 36, 44, 52, 64, 12, 16];

    // The first frames of the core after the frequency domain core with an ACELP frame in them (ixheaacd_lpd_dec): the closing forward aliasing cancellation, which corrects the overlap the frame before
    // left, and the frame before as the past of the synthesis and the excitation.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void FirstAcelp(ReadOnlySpan<int> slot, int part0)
    {
        float[] sb = _synthBuffer;
        float[] eb = _excitationBuffer;
        int synth = History + _synthDelay;
        int half = _lines / 2;
        Interpolate(_lspOld, _lspOld, _filters, 8);
        Array.Copy(_filters, 0, _filterPrev, 0, Order + 1);
        Array.Copy(_filters, 0, _filterPrev, Order + 1, Order + 1);
        if (part0 == 0)
        {
            bool isShort = slot[BlockRecord.FacShort] != 0;
            int facLength = isShort ? _shortFac : _fac;
            if (slot[BlockRecord.FacPresent] != 0)
            {
                float gain = (float)DetMath.Pow(10.0, Math.Clamp(slot[BlockRecord.FacGain], 0, 127) / 28.0);
                float[] y = _facIn;
                float[] z = _facOut;
                for (int i = 0; i < facLength; i++)
                {
                    y[i] = slot[BlockRecord.FacValues + i];
                }

                (isShort ? _shortFacTransform : _facTransform).DctIv(y.AsSpan(0, facLength), z.AsSpan(0, facLength));
                float[] w = _filterWork;
                Array.Clear(w, 0, Order + facLength);
                for (int i = 0; i < facLength; i++)
                {
                    float s = z[i];
                    for (int j = 1; j <= Order; j++)
                    {
                        s -= (_filters[j] * Gamma[j]) * w[Order + i - j];
                    }

                    w[Order + i] = s;
                }

                for (int i = 0; i < facLength; i++)
                {
                    _overlap[half - facLength + i] += w[Order + i] * gain;
                }
            }

            for (int i = 0; i < facLength; i++)
            {
                _overlap[half + i] = 0f;
            }
        }

        float[] fd = _fdSynth;
        Array.Copy(_overlap, 0, fd, Order, half);
        Array.Copy(_overlap, 0, sb, synth - half, half);
        Preemphasis(fd, Order, Emphasis, half, 0f);
        Array.Clear(_residual);
        Array.Clear(fd, 0, Order);
        const int residualBase = 256;
        Residual(_filters, 0, fd, Order, _residual, residualBase, SubframeLength, half / SubframeLength, false);
        int count = _modes[0] != 0 && (_quarter == 256 || _modes[1] != 0) ? Math.Min(_quarter, ExcitationBase) : Math.Min(2 * _quarter, ExcitationBase);
        Array.Copy(_residual, residualBase + (2 * _quarter) - count, eb, ExcitationBase - count, count);
    }

    // ixheaacd_interpolation_lsp_params: count filters from the interpolation of two sets of line spectral pairs, the last filter that of the new set.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Interpolate(ReadOnlySpan<float> lspOld, ReadOnlySpan<float> lspNew, float[] filters, int count)
    {
        Span<float> lsp = stackalloc float[Order];
        float factor = 1f / count;
        float plus = 0.5f * factor;
        for (int k = 0; k < count; k++)
        {
            float minus = 1f - plus;
            for (int i = 0; i < Order; i++)
            {
                lsp[i] = (lspOld[i] * minus) + (lspNew[i] * plus);
            }

            plus += factor;
            LspToLp(lsp, filters.AsSpan(k * (Order + 1), Order + 1));
        }

        LspToLp(lspNew, filters.AsSpan(count * (Order + 1), Order + 1));
    }

    // The filters of the old and the new set (ixheaacd_lpc_coef_gen's second and third; the first is not used).
    private static void CoefficientsOf(ReadOnlySpan<float> lspOld, ReadOnlySpan<float> lspNew, float[] filters)
    {
        LspToLp(lspOld, filters.AsSpan(Order + 1, Order + 1));
        LspToLp(lspNew, filters.AsSpan(2 * (Order + 1), Order + 1));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Preemphasis(float[] s, int at, float mu, int length, float memory)
    {
        for (int i = length - 1; i > 0; i--)
        {
            s[at + i] = s[at + i] - (mu * s[at + i - 1]);
        }

        s[at] -= mu * memory;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Deemphasis(float[] s, int at, int length, float memory)
    {
        s[at] = s[at] + (Emphasis * memory);
        for (int i = 1; i < length; i++)
        {
            s[at + i] = s[at + i] + (Emphasis * s[at + i - 1]);
        }
    }

    // The filter index is capped at 1: libxaac's ixheaacd_residual_tool_float advances the filter by 17 per run, and in the transition from TCX to ACELP at 768 lines its second run of 32 samples reads
    // past lp_flt_coeff_a_prev into the memory after it (undefined there); this decoder uses the last filter again.
    // ixheaacd_residual_tool_float and float1: the prediction error of count runs of length samples; the filter moves on by a run in the first.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Residual(float[] a, int aAt, float[] x, int xAt, float[] y, int yAt, int length, int count, bool moves)
    {
        for (int run = 0; run < count; run++)
        {
            int at = moves ? Math.Min((aAt / (Order + 1)) + run, 1) * (Order + 1) : aAt;
            for (int i = 0; i < length; i++)
            {
                float s = x[xAt + i];
                for (int j = 1; j <= Order; j++)
                {
                    s += a[at + j] * x[xAt + i - j];
                }

                y[yAt + i] = s;
            }

            xAt += length;
            yAt += length;
        }
    }

    // ixheaacd_synthesis_tool_float: the filter run from the 16 samples of memory, the samples in y.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Synthesis(float[] a, int aAt, ReadOnlySpan<float> x, float[] y, int yAt, int length, ReadOnlySpan<float> memory)
    {
        float[] w = _filterWork;
        memory.Slice(0, Order).CopyTo(w);
        for (int i = 0; i < length; i++)
        {
            float s = x[i];
            for (int j = 1; j <= Order; j++)
            {
                s -= a[aAt + j] * w[Order + i - j];
            }

            w[Order + i] = s;
            y[yAt + i] = s;
        }
    }

    // ixheaacd_pitch lag decoding, the adaptive codebook (ixheaacd_cb_exc_calc): the excitation of one subframe interpolated from the past by the lag and its quarter samples.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AdaptiveCodebook(float[] eb, int at, int lag, int fraction)
    {
        int x0 = at - lag;
        fraction = -fraction;
        if (fraction < 0)
        {
            fraction += 4;
            x0--;
        }

        float[] table = UsacLpdTableData.PitchInterpolation;
        for (int j = 0; j < SubframeLength + 1; j++)
        {
            int x1 = x0++;
            int x2 = x1 + 1;
            int c1 = fraction;
            int c2 = 4 - fraction;
            float s = 0f;
            for (int i = 0; i < InterpolationOrder; i++, c1 += 4, c2 += 4)
            {
                s += (eb[x1--] * table[c1]) + (eb[x2++] * table[c2]);
            }

            eb[at + j] = s;
        }
    }

    private static void Add(Span<float> code, int at, float value)
    {
        if ((uint)at < (uint)code.Length)
        {
            code[at] += value;
        }
    }

    private static void OnePulse(int index, int m, int offset, int track, Span<float> code)
    {
        int position = (index & ((1 << m) - 1)) + offset;
        Add(code, (position << 2) + track, ((index >> m) & 1) == 1 ? -1f : 1f);
    }

    private static void TwoPulses(int index, int m, int offset, int track, Span<float> code)
    {
        int mask = (1 << m) - 1;
        int p0 = ((index >> m) & mask) + offset;
        int p1 = (index & mask) + offset;
        float sign = ((index >> (2 * m)) & 1) == 1 ? -1f : 1f;
        Add(code, (p0 << 2) + track, sign);
        Add(code, (p1 << 2) + track, p1 - p0 < 0 ? -sign : sign);
    }

    private static void ThreePulses(int index, int m, int offset, int track, Span<float> code)
    {
        int j = offset;
        if (((index >> ((2 * m) - 1)) & 1) == 1)
        {
            j += 1 << (m - 1);
        }

        TwoPulses(index & ((1 << ((2 * m) - 1)) - 1), m - 1, j, track, code);
        OnePulse((index >> (2 * m)) & ((1 << (m + 1)) - 1), m, offset, track, code);
    }

    private static void FourPulses(int index, int track, Span<float> code)
    {
        switch ((index >> 14) & 3)
        {
            case 0:
                {
                    int j = ((index >> 13) & 1) == 0 ? 0 : 8;
                    int idx = index & 31;
                    int k = j;
                    if (((index >> 5) & 1) == 1)
                    {
                        k += 4;
                    }

                    TwoPulses(idx, 2, k, track, code);
                    TwoPulses((index >> 6) & 127, 3, j, track, code);
                    break;
                }

            case 1:
                OnePulse(index >> 10, 3, 0, track, code);
                ThreePulses(index, 3, 8, track, code);
                break;
            case 2:
                TwoPulses(index >> 7, 3, 0, track, code);
                TwoPulses(index, 3, 8, track, code);
                break;
            default:
                ThreePulses(index >> 4, 3, 0, track, code);
                OnePulse(index, 3, 8, track, code);
                break;
        }
    }

    private static void SinglePulse(int index, int offset, int track, Span<float> code)
    {
        int position = (index & 15) + offset + (((index >> 4) & 1) == 1 ? 16 : 0);
        Add(code, ((position & 15) << 2) + track, (position & 16) == 0 ? 1f : -1f);
    }

    // ixheaacd_acelp_decode_pulses_per_track: the algebraic codebook vector of a subframe from its indexes, by the bits the mode gives them.
    private static void Pulses(ReadOnlySpan<int> index, int bits, Span<float> code)
    {
        code.Clear();
        switch (bits)
        {
            case 12:
                for (int track = 0; track < 4; track += 2)
                {
                    SinglePulse(index[(2 * (track / 2)) + 1], 0, (2 * index[2 * (track / 2)]) + (track / 2), code);
                }

                break;
            case 16:
                {
                    int skipped = index[0] == 0 ? 1 : 3;
                    int at = 1;
                    for (int track = 0; track < 4; track++)
                    {
                        if (track != skipped)
                        {
                            SinglePulse(index[at++], 0, track, code);
                        }
                    }

                    break;
                }

            case 20:
                for (int track = 0; track < 4; track++)
                {
                    OnePulse(index[track], 4, 0, track, code);
                }

                break;
            case 28:
                for (int track = 0; track < 4; track++)
                {
                    if (track < 2)
                    {
                        TwoPulses(index[track], 4, 0, track, code);
                    }
                    else
                    {
                        OnePulse(index[track], 4, 0, track, code);
                    }
                }

                break;
            case 36:
                for (int track = 0; track < 4; track++)
                {
                    TwoPulses(index[track], 4, 0, track, code);
                }

                break;
            case 44:
                for (int track = 0; track < 4; track++)
                {
                    if (track < 2)
                    {
                        ThreePulses(index[track], 4, 0, track, code);
                    }
                    else
                    {
                        TwoPulses(index[track], 4, 0, track, code);
                    }
                }

                break;
            case 52:
                for (int track = 0; track < 4; track++)
                {
                    ThreePulses(index[track], 4, 0, track, code);
                }

                break;
            default:
                for (int track = 0; track < 4; track++)
                {
                    FourPulses((index[track] << 14) + index[track + 4], track, code);
                }

                break;
        }
    }

    // The gain after one step of the post-processing from the threshold (ixheaacd_acelp_alias_cnx): 1.19 times nearer to the code gain, never past it.
    private static float TowardsGain(float codeGain, float threshold) =>
        codeGain < threshold ? MathF.Min((float)(codeGain * 1.19), threshold) : MathF.Max((float)(codeGain / 1.19), threshold);

    // ixheaacd_acelp_alias_cnx: the ACELP frame k (adaptive and algebraic codebooks, gains, postprocessing of the excitation, the synthesis filter per subframe, the de-emphasis), and the forward aliasing
    // cancellation that corrects the end of a TCX frame before it.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void AcelpFrame(ReadOnlySpan<int> slot, int k, int acelpMode, float stability)
    {
        float[] sb = _synthBuffer;
        float[] eb = _excitationBuffer;
        int sAt = History + _synthDelay + (_quarter * k);
        int xAt = ExcitationBase + (_quarter * k);
        int fac = _fac;
        ReadOnlySpan<int> frame = slot.Slice(BlockRecord.LpdAcelp + (k * BlockRecord.AcelpFrameInts), BlockRecord.AcelpFrameInts);
        int pitchAt = (k * _subframes) + _byTwo;

        if (_modePrev > 0)
        {
            float[] y = _facIn;
            float[] z = _facOut;
            for (int n = 0; n < fac; n++)
            {
                y[n] = _facGain * slot[BlockRecord.LpdFac + (k * BlockRecord.FacStride) + n];
            }

            for (int n = 0; n < fac / 4; n++)
            {
                y[n] *= _facFd[n];
            }

            _facTransform.DctIv(y.AsSpan(0, fac), z.AsSpan(0, fac));
            float[] xn = _facWork;
            Array.Clear(xn);
            float scale = 2f / fac;
            for (int n = 0; n < fac; n++)
            {
                xn[fac + n] = z[n] * scale;
            }

            for (int i = 0; i < fac; i++)
            {
                float s = xn[fac + i];
                for (int j = 1; j <= Order; j++)
                {
                    s -= (_filterPrev[j] * Gamma[j]) * xn[fac + i - j];
                }

                xn[fac + i] = s;
            }

            for (int i = 0; i < 2 * fac; i++)
            {
                xn[i] += sb[sAt + i - (2 * fac)];
            }

            Array.Copy(xn, fac, sb, sAt - fac, fac);
            Preemphasis(xn, 0, Emphasis, 2 * fac, 0f);
            int aAt = 0;
            int rest = fac % SubframeLength;
            if (rest != 0)
            {
                Residual(_filterPrev, aAt, xn, fac, eb, xAt - fac, rest, 1, true);
                aAt += Order + 1;
            }

            Residual(_filterPrev, aAt, xn, fac + rest, eb, xAt + rest - fac, SubframeLength, (fac + rest) / SubframeLength, true);
        }

        Span<float> synthTemp = _synthTemp;
        synthTemp.Clear();
        for (int i = 0; i < Order; i++)
        {
            synthTemp[i] = sb[sAt + i - Order] - (Emphasis * sb[sAt + i - Order - 1]);
        }

        int offset = (((_fscale * 34) + 6400) / 12800) - 34;
        int pitchMin = 34 + offset;
        int pitchFr2 = 128 - offset;
        int pitchFr1 = 160;
        int pitchMax = 231 + (6 * offset);
        int lagMin = 0;
        int lag = 0;
        int fraction = 0;
        Span<float> code = _code;
        Span<float> excitation = _excitationWork;
        Span<int> indexes = stackalloc int[8];
        int filterAt = 0;
        float meanEnergy = (frame[0] * 12f) + 18f;
        int codeBits = CodeBits[acelpMode & 7];
        for (int sub = 0; sub < _subframes; sub++)
        {
            int at = sub * SubframeLength;
            ReadOnlySpan<int> data = frame.Slice(1 + (sub * BlockRecord.AcelpSubframeInts), BlockRecord.AcelpSubframeInts);
            bool isAbsolute = at == 0 || (_quarter == 256 && at == 2 * SubframeLength);
            int index = data[0];
            if (isAbsolute)
            {
                if (index < (pitchFr2 - pitchMin) * 4)
                {
                    lag = pitchMin + (index / 4);
                    fraction = index - ((lag - pitchMin) * 4);
                }
                else if (index < ((pitchFr2 - pitchMin) * 4) + ((pitchFr1 - pitchFr2) * 2))
                {
                    index -= (pitchFr2 - pitchMin) * 4;
                    lag = pitchFr2 + (index / 2);
                    fraction = (index - ((lag - pitchFr2) * 2)) * 2;
                }
                else
                {
                    lag = index + pitchFr1 - ((pitchFr2 - pitchMin) * 4) - ((pitchFr1 - pitchFr2) * 2);
                    fraction = 0;
                }

                lagMin = Math.Max(lag - 8, pitchMin);
                int lagMax = lagMin + 15;
                if (lagMax > pitchMax)
                {
                    lagMax = pitchMax;
                    lagMin = lagMax - 15;
                }
            }
            else
            {
                lag = lagMin + (index / 4);
                fraction = index - ((lag - lagMin) * 4);
            }

            lag = Math.Clamp(lag, 1, History);
            AdaptiveCodebook(eb, xAt + at, lag, fraction);
            if (data[1] == 0)
            {
                for (int i = 0; i < SubframeLength; i++)
                {
                    code[i] = (float)((0.18 * eb[xAt + at + i - 1]) + (0.64 * eb[xAt + at + i]) + (0.18 * eb[xAt + at + i + 1]));
                }

                for (int i = 0; i < SubframeLength; i++)
                {
                    eb[xAt + at + i] = code[i];
                }
            }

            for (int i = 0; i < 8; i++)
            {
                indexes[i] = data[3 + i];
            }

            Pulses(indexes, codeBits, code);
            for (int i = SubframeLength - 1; i > 0; i--)
            {
                code[i] = code[i] - (Tilt * code[i - 1]);
            }

            int sharpLag = lag + (fraction > 2 ? 1 : 0);
            for (int i = sharpLag; i < SubframeLength; i++)
            {
                code[i] += code[i - sharpLag] * Sharpening;
            }

            int gainIndex = data[2] & 127;
            float innovation = 0.01f;
            for (int i = 0; i < SubframeLength; i++)
            {
                innovation += code[i] * code[i];
            }

            float averageInnovation = (float)(10.0 * DetMath.Log10(innovation / SubframeLength));
            float estimated = (float)DetMath.Pow(10.0, 0.05 * (meanEnergy - averageInnovation));
            float pitchGain = UsacLpdTableData.AcelpGains[gainIndex * 2];
            float codeGain = UsacLpdTableData.AcelpGains[(gainIndex * 2) + 1] * estimated;

            float pitchEnergy = 0f;
            for (int i = 0; i < SubframeLength; i++)
            {
                pitchEnergy += eb[xAt + at + i] * eb[xAt + at + i];
            }

            pitchEnergy *= pitchGain * pitchGain;
            innovation *= codeGain * codeGain;
            float rv = (pitchEnergy - innovation) / (pitchEnergy + innovation);
            for (int i = 0; i < SubframeLength; i++)
            {
                excitation[i] = pitchGain * eb[xAt + at + i];
            }

            for (int i = 0; i < SubframeLength; i++)
            {
                eb[xAt + at + i] = (pitchGain * eb[xAt + at + i]) + (codeGain * code[i]);
            }

            int stored = Math.Min(lag + (fraction > 2 ? 1 : 0), pitchMax);
            _pitch[pitchAt + sub] = stored;
            _pitchGain[pitchAt + sub] = pitchGain;

            float voicing = (float)(0.5 * (1.0 - rv));
            float smoothFactor = stability * voicing;
            float gain0 = TowardsGain(codeGain, _gainThreshold);
            _gainThreshold = gain0;
            _thresholdLow = TowardsGain(codeGain, _thresholdLow);
            _thresholdHigh = TowardsGain(codeGain, _thresholdHigh);
            IsGainUnknown |= smoothFactor * (_thresholdHigh - _thresholdLow) > codeGain / 1024f;
            float smooth = (float)((smoothFactor * gain0) + ((1.0 - smoothFactor) * codeGain));
            for (int i = 0; i < SubframeLength; i++)
            {
                code[i] *= smooth;
            }

            float cpe = (float)(0.125 * (1.0 + rv));
            excitation[0] += code[0] - (cpe * code[1]);
            for (int i = 1; i < SubframeLength - 1; i++)
            {
                excitation[i] += code[i] - (cpe * (code[i - 1] + code[i + 1]));
            }

            excitation[SubframeLength - 1] += code[SubframeLength - 1] - (cpe * code[SubframeLength - 2]);
            Synthesis(_filters, filterAt, excitation, sb, sAt + at, SubframeLength, synthTemp);
            for (int i = 0; i < Order; i++)
            {
                synthTemp[i] = sb[sAt + at + SubframeLength - Order + i];
            }

            filterAt += Order + 1;
        }

        Deemphasis(sb, sAt, _quarter, sb[sAt - 1]);
        synthTemp.Slice(Order, 128).Clear();
        for (int i = 0; i < 128; i++)
        {
            float s = synthTemp[Order + i];
            for (int j = 1; j <= Order; j++)
            {
                s -= _filters[filterAt + j] * synthTemp[Order + i - j];
            }

            synthTemp[Order + i] = s;
        }

        Array.Copy(_filters, filterAt - (2 * (Order + 1)), _filterPrev, 0, 2 * (Order + 1));
        Array.Copy(sb, sAt + _quarter - (1 + fac), _excitationTail, 0, 1 + fac);
        synthTemp.Slice(Order, fac).CopyTo(_excitationTail.AsSpan(1 + fac, fac));
        Deemphasis(_excitationTail, 1 + fac, fac, sb[sAt + _quarter - 1]);
    }

    // ixheaacd_tcx_mdct: the TCX frame of lines lines that starts in part: the spectrum shaped by the filters' envelope, unfolded by the DCT-IV, overlapped with the frame before (or corrected by the forward aliasing
    // cancellation after an ACELP frame), and its excitation.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Tcx(ReadOnlySpan<int> slot, int part, int lines, ref uint seed)
    {
        int fac = _fac;
        int facPrev = _modePrev == -2 ? _shortFac : fac;
        float[] windowPrev = _modePrev == -2 ? _shortWindow : _window;
        float[] tail = _excitationTail;
        if (_modePrev != 0)
        {
            if (_modePrev > 0)
            {
                for (int i = 0; i < 2 * facPrev; i++)
                {
                    tail[i + fac - facPrev + 1] *= windowPrev[(2 * facPrev) - 1 - i];
                }
            }

            for (int i = 0; i < fac - facPrev; i++)
            {
                tail[i + fac + facPrev + 1] = 0f;
            }
        }

        ReadOnlySpan<int> spectrum = slot.Slice(BlockRecord.Spectrum, 1024);
        int spectrumAt = SpectrumStart(slot, part);
        float[] x = _x;
        float noiseLevel = 0.0625f * (8f - slot[BlockRecord.LpdNoiseFactor + part]);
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
        Envelope(_filters.AsSpan(Order + 1, Order + 1), _gain1);
        Envelope(_filters.AsSpan(2 * (Order + 1), Order + 1), _gain2);
        float energy = 0.01f;
        for (int i = 0; i < lines; i++)
        {
            energy += x[i] * x[i];
        }

        float rms = (float)Math.Sqrt(energy) / lines;
        float gain = (float)(DetMath.Pow(10.0, (float)slot[BlockRecord.LpdGlobalGain + part] / 28f) / (rms * 2f));
        NoiseShaping(x, lines);
        int mode = lines / _quarter == 4 ? 3 : lines / _quarter;
        _transforms[mode - 1].DctIv(x.AsSpan(0, lines), _folded);
        float scale = 2f / lines;

        int l = 2 * fac;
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

        _facGain = gain * 0.5f * (float)Math.Sqrt(fac / (float)lines);
        for (int i = 0; i < fac / 4; i++)
        {
            _facFd[i] = _alfd[i * lines / (8 * fac)];
        }

        float[] xn1 = _facWork;
        if (_modePrev == 0)
        {
            float[] facWindow = _facWindow;
            for (int i = 0; i < facPrev; i++)
            {
                facWindow[i] = windowPrev[i] * windowPrev[(2 * facPrev) - 1 - i];
                facWindow[facPrev + i] = 1f - (windowPrev[facPrev + i] * windowPrev[facPrev + i]);
            }

            float[] y = _facIn;
            float[] z = _facOut;
            for (int n = 0; n < fac; n++)
            {
                y[n] = _facGain * slot[BlockRecord.LpdFac + (part * BlockRecord.FacStride) + n];
            }

            for (int n = 0; n < fac / 4; n++)
            {
                y[n] *= _facFd[n];
            }

            _facTransform.DctIv(y.AsSpan(0, fac), z.AsSpan(0, fac));
            Array.Clear(xn1);
            float facScale = 2f / fac;
            for (int n = 0; n < fac; n++)
            {
                xn1[n] = z[n] * facScale;
            }

            for (int i = 0; i < 2 * fac; i++)
            {
                float s = xn1[i];
                for (int j = 1; j <= Order; j++)
                {
                    if (i - j >= 0)
                    {
                        s -= (_filters[Order + 1 + j] * Gamma[j]) * xn1[i - j];
                    }
                }

                xn1[i] = s;
            }

            for (int i = 0; i < fac; i++)
            {
                float t = (tail[1 + fac + i] * facWindow[fac + i]) + (tail[fac - i] * facWindow[fac - 1 - i]);
                xn1[i] += t;
            }
        }

        for (int i = 0; i < lines + l; i++)
        {
            b[i] *= gain;
        }

        for (int i = 0; i < 2 * facPrev; i++)
        {
            b[i + fac - facPrev] *= windowPrev[i];
        }

        for (int i = 0; i < fac - facPrev; i++)
        {
            b[i] = 0f;
        }

        if (_modePrev != 0)
        {
            for (int i = fac - facPrev; i < fac + facPrev; i++)
            {
                b[i] += tail[1 + i];
            }
        }
        else
        {
            for (int i = fac - facPrev; i < fac + facPrev; i++)
            {
                b[i + fac] += xn1[i];
            }
        }

        Array.Copy(b, lines - 1, tail, 0, 1 + (2 * fac));
        for (int i = 0; i < 2 * fac; i++)
        {
            b[i + lines] *= _window[(2 * fac) - 1 - i];
        }

        float[] sb = _synthBuffer;
        float[] eb = _excitationBuffer;
        int sAt = History + _synthDelay + (_quarter * part);
        int eAt = ExcitationBase + (_quarter * part);
        if (_modePrev != 0)
        {
            Array.Copy(b, fac - facPrev, sb, sAt - facPrev, facPrev);
            float[] past = _pastWork;
            for (int i = 0; i < Order + fac; i++)
            {
                past[i] = sb[sAt + i - Order - fac] - (Emphasis * sb[sAt + i - Order - fac - 1]);
            }

            int rest = fac % SubframeLength;
            if (rest != 0)
            {
                Residual(_filterPrev, 0, past, Order, eb, eAt - fac, rest, 1, true);
            }

            Residual(_filterPrev, 0, past, Order + rest, eb, eAt + rest - fac, SubframeLength, (fac - rest) / SubframeLength, true);
        }

        Array.Copy(b, fac, sb, sAt, lines);
        Array.Copy(sb, sAt - Order - 1, b, fac - Order - 1, Order + 1);
        float memory = b[fac - Order - 1];
        Preemphasis(b, fac - Order, Emphasis, Order + lines, memory);
        Residual(_filters, 2 * (Order + 1), b, fac, eb, eAt, lines, 1, false);
        Array.Copy(_filters, 2 * (Order + 1), _filterPrev, 0, Order + 1);
        Array.Copy(_filters, 2 * (Order + 1), _filterPrev, Order + 1, Order + 1);
    }

    // ixheaacd_bass_post_filter: the long-term postfilter on the synthesis from History on; len2 is the samples after the frame the filter may look at.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void BassPostfilter(int synthAt, int length, int len2, float[] output)
    {
        float[] sb = _synthBuffer;
        Array.Copy(sb, synthAt - SubframeLength, output, 0, length);
        float[] noise = _noiseWork;
        int n1 = FilterDelay;
        int n2 = FilterDelay + SubframeLength;
        float[] taps = UsacLpdTableData.BassPostfilterTaps;
        int sf = 0;
        for (int num = 0; num < length; num += SubframeLength, sf++)
        {
            int lag = _pitch[sf];
            float gain = _pitchGain[sf];
            if ((lag >> 1) + 96 - num > MaxPitch)
            {
                lag = (MaxPitch + num - 96) << 1;
            }

            gain = Math.Clamp(gain, 0f, 1f);
            int s = synthAt + num;
            bool isActive = gain > 0f;
            if (isActive)
            {
                int x = synthAt + num - 96;
                int y = synthAt + num - (lag / 2) - 96;
                float xEnergy = 0.01f;
                float xyCorrelation = 0.01f;
                float yEnergy = 0.01f;
                for (int i = 0; i < SubframeLength + 96; i++)
                {
                    xEnergy += sb[x + i] * sb[x + i];
                    xyCorrelation += sb[x + i] * sb[y + i];
                    yEnergy += sb[y + i] * sb[y + i];
                }

                float normalized = xyCorrelation / (float)Math.Sqrt(xEnergy * yEnergy);
                if (normalized > 0.95f)
                {
                    lag >>= 1;
                }

                int lg = Math.Clamp(length + len2 - lag - num, 0, SubframeLength);
                lag = Math.Min(lag, MaxPitch);
                if (lg > 0)
                {
                    float own = 0.01f;
                    for (int i = 0; i < lg; i++)
                    {
                        own += sb[s + i] * sb[s + i];
                    }

                    float ahead = 0.01f;
                    for (int i = 0; i < lg; i++)
                    {
                        ahead += sb[s + i + lag] * sb[s + i + lag];
                    }

                    float limit = (float)Math.Sqrt(own / ahead);
                    if (limit < gain)
                    {
                        gain = limit;
                    }
                }

                float alpha = 0.5f * gain;
                for (int i = 0; i < lg; i++)
                {
                    noise[n2 + i] = alpha * (sb[s + i] - (0.5f * sb[s + i - lag]) - (0.5f * sb[s + i + lag]));
                }

                for (int i = lg; i < SubframeLength; i++)
                {
                    noise[n2 + i] = alpha * (sb[s + i] - sb[s + i - lag]);
                }
            }
            else
            {
                Array.Clear(noise, n2, SubframeLength);
            }

            Array.Copy(_bassPrev, 0, noise, 0, FilterDelay + SubframeLength);
            Array.Copy(noise, SubframeLength, _bassPrev, 0, FilterDelay + SubframeLength);
            bool isSilent = !isActive;
            for (int k = 0; isSilent && k < n2; k++)
            {
                isSilent = noise[k] == 0f;
            }

            if (isSilent)
            {
                continue;
            }

            for (int i = 0; i < SubframeLength; i++)
            {
                float t = taps[0] * noise[n1 + i];
                for (int j = 1; j <= FilterDelay; j++)
                {
                    t += taps[j] * (noise[n1 + i - j] + noise[n1 + i + j]);
                }

                output[num + i] -= t;
            }
        }
    }

    // ixheaacd_lpd_dec_update: the samples of the frame after this one that the core has decoded but not delivered (the frame lags by half its length), and the aliased tail of its last TCX frame or the
    // end of its last ACELP frame, as the overlap that the frequency domain core's next frame is windowed with. In the units of 16-bit PCM, lines samples.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void FillOverlap(Span<float> overlap)
    {
        int head = SubframeLength + _synthDelay;
        for (int i = 0; i < head; i++)
        {
            overlap[i] = _synthPrev[History - SubframeLength + i];
        }

        int fac = _fac;
        for (int k = 0; k < 2 * fac; k++)
        {
            overlap[head - fac + k] = _excitationTail[k + 1];
        }

        for (int i = head + fac; i < _lines; i++)
        {
            overlap[i] = 0f;
        }

        if (_modePrev == 0)
        {
            // The last subframe's filter, as libxaac. ISO/IEC 23003-3 7.16.3 steps 5 and 6 name the filter of the frame's end (the zero input response here follows it, but the FAC synthesis does not).
            // ISO's reference output follows this choice in every Cct stream but the one-unit LPD runs that start with ACELP (Cct_*_CAc), which follow the frame's end; both choices meet ISO/IEC 23003-7:2022, 4.4.4.1.
            Array.Copy(_filterPrev, Order + 1, _lpcPrev, 0, Order + 1);
            Array.Copy(_excitationTail, _acelpIn, _acelpIn.Length);
        }
    }

    // ixheaacd_cal_fac_data: the forward aliasing cancellation that the frequency domain frame after an ACELP frame adds to the 2 * lfac samples after its flat part, in the units of 16-bit PCM: the
    // decoded values' DCT-IV through the weighted synthesis filter of the ACELP frame's last subframe, and the filter's zero input response from the ACELP frame (its excitation tail) windowed in.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void FacForFrequencyDomain(ReadOnlySpan<int> slot, int lfac, Span<float> fac)
    {
        float gain = (float)DetMath.Pow(10.0, Math.Clamp(slot[BlockRecord.FacGain], 0, 127) / 28.0);
        float[] y = _facIn;
        float[] z = _facOut;
        for (int n = 0; n < lfac; n++)
        {
            y[n] = slot[BlockRecord.FacValues + n];
        }

        bool isShort = lfac != _fac;
        (isShort ? _shortFacTransform : _facTransform).DctIv(y.AsSpan(0, lfac), z.AsSpan(0, lfac));
        float[] w = _filterWork;
        Array.Clear(w, 0, Order + (2 * lfac));
        for (int i = 0; i < 2 * lfac; i++)
        {
            float s = i < lfac ? z[i] : 0f;
            for (int j = 1; j <= Order; j++)
            {
                s -= (_lpcPrev[j] * Gamma[j]) * w[Order + i - j];
            }

            w[Order + i] = s;
        }

        float[] window = isShort ? _shortWindow : _window;
        for (int i = 0; i < lfac; i++)
        {
            float second = 1f - (window[lfac + i] * window[lfac + i]);
            fac[i] = (gain * w[Order + i]) + (_acelpIn[1 + _fac + i] * second) + (_acelpIn[_fac - i] * (window[lfac - 1 - i] * window[lfac + i]));
            fac[lfac + i] = gain * w[Order + lfac + i];
        }
    }

    // ixheaacd_lpd_bpf_fix: the bass postfilter over the first samples of the frequency domain frame after a frame of this core, in the units of 16-bit PCM.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void PostfilterFrequencyDomain(Span<float> output, bool isShort)
    {
        float[] buf = _synthBuffer;
        Array.Clear(buf, 0, History + _synthDelay + _lines);
        Array.Copy(_synthPrev, 0, buf, 0, History + _synthDelay);
        int count = Math.Min(output.Length, _synthDelay + _lines + SubframeLength);
        output.Slice(0, count).CopyTo(buf.AsSpan(History - SubframeLength, count));
        for (int i = 0; i < _byTwo; i++)
        {
            _pitch[i] = _pitchPrev[i];
            _pitchGain[i] = _gainPrev[i];
        }

        int sets = _byTwo + 1;
        for (int i = _byTwo; i < sets + 3; i++)
        {
            _pitch[i] = 64;
            _pitchGain[i] = 0f;
        }

        if (_modePrev == 0)
        {
            _pitch[_byTwo] = _pitch[_byTwo - 1];
            _pitchGain[_byTwo] = _pitchGain[_byTwo - 1];
            if (!isShort)
            {
                _pitch[_byTwo + 1] = _pitch[_byTwo];
                _pitchGain[_byTwo + 1] = _pitchGain[_byTwo];
            }
        }

        for (int i = 0; i < _byTwo + 2; i++)
        {
            if (_pitchGain[i] > 0f)
            {
                int at = History + (i * SubframeLength);
                int lag = Math.Clamp(_pitch[i], 1, MaxPitch + (i * SubframeLength));
                float correlation = 0f;
                float energy = 1e-6f;
                for (int n = 0; n < SubframeLength; n++)
                {
                    correlation += buf[at + n] * buf[at - lag + n];
                    energy += buf[at - lag + n] * buf[at - lag + n];
                }

                _pitchGain[i] = correlation / energy;
            }
        }

        int length = ((sets + 2) * SubframeLength) + SubframeLength;
        BassPostfilter(History, length, _lines - ((sets + 4) * SubframeLength), _bpf);
        _bpf.AsSpan(0, length).CopyTo(output);
    }
}
