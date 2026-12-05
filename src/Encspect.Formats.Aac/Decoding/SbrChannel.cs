using System.Diagnostics;
using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The reconstruction of one channel's high band by SBR (ISO/IEC 14496-3 4.6.18): the QMF analysis of the core's samples, the high frequency generator (patching with the inverse
// filtering of the low band, 4.6.18.6), the adjuster (envelope and noise levels, the limiter, the added sinusoids and noise, 4.6.18.7), and the synthesis. In single precision, following
// libxaac's floating-point path (ixheaacd_sbrdec_lpfuncs.c ixheaacd_generate_hf, ixheaacd_esbr_envcal.c ixheaacd_sbr_env_calc and ixheaacd_apply_inter_tes, ixheaacd_sbr_dec.c ixheaacd_pre_processing and ixheaacd_polyfit; Apache License 2.0, Copyright (C)
// The Android Open Source Project; the notice is in THIRD-PARTY-NOTICES.md), which writes the standard's formulas for the original SBR tools out directly.
// The QMF buffers hold 40 columns of 64 bands: the first 8 are the last columns of the frame before (2 for the generator's history, 6 of delay), the next 32 are this frame's.
internal sealed class SbrChannel
{
    public const int Columns = 40;
    public const int Offset = 2;

    // The frame's time slots of the core's samples (32 for AAC of 1,024 samples, 16 or 15 for low delay SBR), the columns before them that the last frame leaves (8, of which 2 are the generator's history
    // and 6 the delay of the standard SBR; 2 for low delay SBR, whose generator has no delay, 4.6.19.2.3), and how many QMF slots one border unit is (RATE: 2, or 1 for low delay SBR).
    private readonly int _slots;
    private readonly int _delay;

    // The columns USAC's harmonic SBR adds to the low band's delay (ESBR_HBE_DELAY_OFFSET): the generator and the adjuster read the low band that much later than the analysis wrote it.
    private readonly int _extra;
    private readonly int _rate;
    private readonly bool _lowDelay;

    // numTimeSlots, the frame's length in the borders' units: 16 or 15 for low delay SBR (its slots), 16 for 32 slots of the standard SBR, 15 for 30 (a core frame of 960 samples).
    private readonly int _timeSlots;

    private const float Epsilon = 1e-12f;
    private const float RelaxationParameter = 0.999999f;

    private static readonly float[,] ChirpTable =
    {
        { 0.00f, 0.60f, 0.90f, 0.98f },
        { 0.60f, 0.75f, 0.90f, 0.98f },
        { 0.00f, 0.75f, 0.90f, 0.98f },
        { 0.00f, 0.75f, 0.90f, 0.98f },
    };

    private static readonly float[] LimiterGainTable = [0.70795f, 1.0f, 1.41254f, 1e10f];

    private static readonly float[][] SmoothingFilters =
    [
        [1.0f],
        [0.33333333333333f, 0.66666666666666f],
        [0.12500000000000f, 0.37500000000000f, 0.50000000000000f],
        [0.05857864376269f, 0.20000000000000f, 0.34142135623731f, 0.40000000000000f],
        [0.03183050093751f, 0.11516383427084f, 0.21816949906249f, 0.30150283239582f, 0.33333333333333f],
    ];

    private readonly SbrQmf _qmf;
    private readonly float[] _gainHistory = new float[5 * 64];
    private readonly float[] _noiseHistory = new float[5 * 64];
    private readonly float[] _chirpPrevious = new float[5];
    private readonly bool[] _harmonicPrevious = new bool[64];
    private readonly float[] _estimate = new float[64];
    private readonly float[] _reference = new float[64];
    private readonly float[] _gain = new float[64];
    private readonly float[] _tone = new float[64];
    private readonly float[] _noiseLevel = new float[64];
    private readonly float[] _alphaRe = new float[64 * 2];
    private readonly float[] _alphaIm = new float[64 * 2];
    private readonly bool[] _harmonic = new bool[64];

    public SbrChannel(int slots = SbrQmf.Slots, bool lowDelay = false, int extraDelay = 0, bool esbr = false)
    {
        _slots = slots;
        _extra = extraDelay;
        _shortPrevious = esbr ? 0 : -1;
        _lowDelay = lowDelay;
        _delay = lowDelay ? 2 : 8;
        _rate = lowDelay ? 1 : 2;
        _qmf = new SbrQmf(lowDelay);
        LowRe = new float[(_delay + _extra + slots) * 64];
        LowIm = new float[(_delay + _extra + slots) * 64];
        HighRe = new float[(_delay + slots) * 64];
        HighIm = new float[(_delay + slots) * 64];
        if (extraDelay > 0)
        {
            PhaseRe = new float[(_delay + slots) * 64];
            PhaseIm = new float[(_delay + slots) * 64];
            Transposer = new SbrTransposer();
            _olderRe = new float[32 * 64];
            _olderIm = new float[32 * 64];
            _newerRe = new float[32 * 64];
            _newerIm = new float[32 * 64];
        }
        _timeSlots = lowDelay ? slots : slots / 2;
        _previousEnd = _timeSlots;
    }

    public float[] LowRe { get; }

    public float[] LowIm { get; }

    public float[] HighRe { get; }

    public float[] HighIm { get; }

    // The transposer's output (libxaac's ph_vocod_qmf): the columns the generator reads as the low band for the frames of sbrPatchingMode 0, the rows of the frame before in front like the
    // high band's. Null for a stream without harmonic SBR.
    public float[]? PhaseRe { get; }

    public float[]? PhaseIm { get; }

    public SbrTransposer? Transposer { get; }

    // The low band's columns of the last two frames (before the frame that is analyzed now), which a reset runs the transposer over again; and the pitch of the frame before.
    private float[] _olderRe = [];
    private float[] _olderIm = [];
    private float[] _newerRe = [];
    private float[] _newerIm = [];
    private int _previousPitch;

    // The pitch in bins of the frame before.
    public int PreviousPitch => _previousPitch;

    // The index of the envelope that the previous frame's end makes noise-free (libxaac's env_short_flag_prev): 0 or -1.
    internal int ShortPrevious => _shortPrevious;

    // The previous frame's inverse filtering modes, envelope values (as indexes, on the high resolution bands) and noise values, for what is coded across time.
    public int[] PreviousInverseFilter { get; } = new int[5];

    public int[] PreviousEnvelope { get; } = new int[64];

    public int[] PreviousNoise { get; } = new int[5];

    public float[] PreviousNoiseLevel { get; } = new float[5];

    public bool StartUp { get; set; } = true;

    private int _phaseIndex;
    private int _harmonicIndex;
    private int _shortPrevious;
    private int _previousEnd;

    // The frame class and borders of the frame before, for the time borders of the envelope that starts this one.
    public int PreviousEnd => _previousEnd;

    public void Reset(bool esbr)
    {
        _qmf.Reset();
        Array.Clear(LowRe);
        Array.Clear(LowIm);
        Array.Clear(HighRe);
        Array.Clear(HighIm);
        if (PhaseRe is not null)
        {
            Array.Clear(PhaseRe);
            Array.Clear(PhaseIm!);
            Transposer!.Reset();
            Array.Clear(_olderRe);
            Array.Clear(_olderIm);
            Array.Clear(_newerRe);
            Array.Clear(_newerIm);
            _previousPitch = 0;
        }

        ResetState(false);
        _shortPrevious = esbr ? 0 : -1;
        Array.Clear(_chirpPrevious);
        Array.Clear(PreviousInverseFilter);
        _harmonicIndex = 0;
    }

    // At a header whose frequency tables differ (the standard's reset, 4.6.18.7.6): the smoothing histories of the gains and noise levels and the noise index start again, and so
    // do the values coded in time against the old tables. The chirp factors, the inverse filtering modes (4.6.18.6.2) and the sinusoid index (4.6.18.7.6) are zero only for the first frame
    // of a stream, so they go on across the reset (Reset, which a gap or a new stream calls, clears them).
    public void ResetState(bool esbr)
    {
        Array.Clear(_gainHistory);
        Array.Clear(_noiseHistory);
        Array.Clear(_harmonicPrevious);
        Array.Clear(PreviousEnvelope);
        Array.Clear(PreviousNoise);
        Array.Clear(PreviousNoiseLevel);
        StartUp = true;
        _phaseIndex = 0;
        if (!esbr)
        {
            _shortPrevious = -1;
        }
    }

    // The generator's history columns (t_HFGen: all of the columns the last frame leaves) hold the low band only below the previous frame's crossover and zero above it (ISO/IEC 14496-3
    // 4.6.18.5, the definition of X_Low); the bands from the old crossover up to a higher new one are zeroed there, since the generator reads them as low band now.
    public void ClearRaisedCrossover(int oldKx, int newKx)
    {
        for (int column = 0; column < _delay + _extra; column++)
        {
            Array.Clear(LowRe, (column * 64) + oldKx, newKx - oldKx);
            Array.Clear(LowIm, (column * 64) + oldKx, newKx - oldKx);
        }
    }

    // Moves the last 8 columns to the front, for the next frame.
    public void Carry()
    {
        int from = _slots * 64;
        Array.Copy(LowRe, from, LowRe, 0, (_delay + _extra) * 64);
        Array.Copy(LowIm, from, LowIm, 0, (_delay + _extra) * 64);
        Array.Copy(HighRe, from, HighRe, 0, _delay * 64);
        Array.Copy(HighIm, from, HighIm, 0, _delay * 64);
        if (PhaseRe is not null)
        {
            Array.Copy(PhaseRe, from, PhaseRe, 0, _delay * 64);
            Array.Copy(PhaseIm!, from, PhaseIm!, 0, _delay * 64);
        }
    }

    // The 32 analysis slots of a frame of the core's samples (1,024 of them, scaled to 16-bit values by the caller) into the columns 8 to 39 of the low band.
    public void Analyze(ReadOnlySpan<float> core)
    {
        if (Transposer is not null)
        {
            (_olderRe, _newerRe) = (_newerRe, _olderRe);
            (_olderIm, _newerIm) = (_newerIm, _olderIm);
            Array.Copy(LowRe, _delay * 64, _newerRe, 0, 32 * 64);
            Array.Copy(LowIm, _delay * 64, _newerIm, 0, 32 * 64);
        }

        for (int slot = 0; slot < _slots; slot++)
        {
            int column = (_delay + _extra + slot) * 64;
            _qmf.Analyze(core.Slice(slot * 32, 32), LowRe.AsSpan(column, 32), LowIm.AsSpan(column, 32));
            Array.Clear(LowRe, column + 32, 32);
            Array.Clear(LowIm, column + 32, 32);
        }
    }

    internal SbrQmf Qmf => _qmf;

    // The transposer runs over the frame's low band columns for every frame with SBR data whatever its patching mode (its filter banks carry state across frames), and the columns it makes
    // are what a frame of sbrPatchingMode 0 reads.
    public void Transpose(SbrLayout layout, bool reset, int pitchInBins, int primingPitch)
    {
        if (Transposer is null || layout.Kx > 32)
        {
            return;
        }

        if (reset || !Transposer.IsConfigured)
        {
            Transposer.Configure(layout);

            // libxaac's reset (ixheaacd_sbr_dec_reset) runs the transposer over the two frames before this one, with the new tables and the pitch of the frame before (the first channel's, for both channels of a pair: libxaac passes the element's first frame data to each channel's reset), so that the columns
            // the generator reads from the frame before are the new tables' (ph_vocod_qmf is carried by 8 rows before each run).
            if (reset)
            {
                for (int k = 0; k < 2; k++)
                {
                    CarryPhase();
                    Transposer.Apply(k == 0 ? _olderRe : _newerRe, k == 0 ? _olderIm : _newerIm, 0, PhaseRe!, PhaseIm!, _delay, primingPitch);
                }

                CarryPhase();
            }
        }

        Transposer.Apply(LowRe, LowIm, _delay + _extra, PhaseRe!, PhaseIm!, _delay, pitchInBins);
        _previousPitch = pitchInBins;
    }

    private void CarryPhase()
    {
        Array.Copy(PhaseRe!, _slots * 64, PhaseRe!, 0, _delay * 64);
        Array.Copy(PhaseIm!, _slots * 64, PhaseIm!, 0, _delay * 64);
    }

    // ixheaacd_generate_hf: the high band's QMF columns from the low band's, patch by patch, with the inverse filter of each noise floor band.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Generate(SbrLayout layout, ReadOnlySpan<int> frame, Span<float> chirp, bool preprocessing = false)
    {
        int kx = layout.Kx;
        int k2 = layout.K2;
        int envelopes = frame[SbrRecord.EnvelopeCount];
        int start = frame[SbrRecord.Borders] * _rate;
        int end = _slots + ((frame[SbrRecord.Borders + envelopes] - _timeSlots) * _rate);
        int length = _lowDelay ? _slots : _slots + 6;

        // The columns of the buffers end where the last envelope may (4.6.18.3.3: a border up to numTimeSlots + 3 for the standard SBR, numTimeSlots for low delay SBR); a record beyond them is no frame.
        if (end > _slots + _delay - Offset || start < 0 || start > end)
        {
            throw new UnreachableException("The SBR envelope borders lie outside the frame's time slots");
        }

        int[] noise = layout.Tables.Noise;
        int bandsLow = layout.Tables.Master[0];

        for (int i = 0; i < layout.Noise; i++)
        {
            float bw = ChirpTable[PreviousInverseFilter[i], frame[SbrRecord.InverseFilterMode + i]];
            float previous = _chirpPrevious[i];
            bw = bw < previous ? (0.75000f * bw) + (0.25000f * previous) : (0.90625f * bw) + (0.09375f * previous);
            if (bw < 0.015625f)
            {
                bw = 0;
            }

            chirp[i] = bw;
        }

        for (int i = start; i < end; i++)
        {
            int row = (i + Offset) * 64;
            // Every band of the SBR range that no patch fills is zero (4.6.18.6.3), not what the frame before generated there: the patches may stop short of k2 (the last one is dropped where it is
            // narrower than 3 bands).
            Array.Clear(HighRe, row + kx, 64 - kx);
            Array.Clear(HighIm, row + kx, 64 - kx);
        }

        Span<float> preGain = stackalloc float[64];
        if (preprocessing)
        {
            PreProcessing(bandsLow, start, end, preGain);
        }

        if (PhaseRe is not null && frame[SbrRecord.PatchingMode] == 0)
        {
            HarmonicPatches(layout, start, end, length, chirp);
        }
        else
        {
            // The prediction coefficients of the low band's QMF bands below the patches' start (the covariance method of order 2).
            for (int k = 1; k < bandsLow; k++)
            {
                Predict(LowRe, LowIm, k, length, out float a0Re, out float a0Im, out float a1Re, out float a1Im);
                _alphaRe[(k * 2) + 0] = a0Re;
                _alphaIm[(k * 2) + 0] = a0Im;
                _alphaRe[(k * 2) + 1] = a1Re;
                _alphaIm[(k * 2) + 1] = a1Im;
            }

            for (int patch = 0; patch < layout.PatchCount; patch++)
            {
                int sb = layout.PatchStart[patch];
                for (int k2i = sb; k2i < sb + layout.PatchBands[patch]; k2i++)
                {
                    int k = k2i - layout.PatchStride[patch];
                    int bwIndex = 0;
                    while (bwIndex < layout.Noise && k2i >= noise[bwIndex + 1])
                    {
                        bwIndex++;
                    }

                    bwIndex = Math.Min(bwIndex, layout.Noise - 1);
                    float bw = chirp[bwIndex];
                    float a0r = bw * _alphaRe[k * 2];
                    float a0i = bw * _alphaIm[k * 2];
                    bw *= bw;
                    float a1r = bw * _alphaRe[(k * 2) + 1];
                    float a1i = bw * _alphaIm[(k * 2) + 1];
                    float gain = preprocessing ? preGain[k] : 1.0f;
                    for (int i = start; i < end; i++)
                    {
                        int at = ((i + Offset) * 64) + k;
                        float re = LowRe[at] * gain;
                        float im = LowIm[at] * gain;
                        if (bw > 0.0f)
                        {
                            re += ((a0r * LowRe[at - 64]) - (a0i * LowIm[at - 64]) + (a1r * LowRe[at - 128]) - (a1i * LowIm[at - 128])) * gain;
                            im += ((a0i * LowRe[at - 64]) + (a0r * LowIm[at - 64]) + (a1i * LowRe[at - 128]) + (a1r * LowIm[at - 128])) * gain;
                        }

                        HighRe[((i + Offset) * 64) + k2i] = re;
                        HighIm[((i + Offset) * 64) + k2i] = im;
                    }
                }
            }
        }

        for (int i = 0; i < layout.Noise; i++)
        {
            _chirpPrevious[i] = chirp[i];
        }

        _ = kx;
    }

    // ixheaacd_generate_hf for sbrPatchingMode 0: each band of the high band is the transposer's output for it, with the inverse filter of the transposed signal's own prediction.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void HarmonicPatches(SbrLayout layout, int start, int end, int length, Span<float> chirp)
    {
        float[] phaseRe = PhaseRe!;
        float[] phaseIm = PhaseIm!;
        int[] noise = layout.Tables.Noise;
        int bwIndex = 0;
        for (int k2 = layout.Kx; k2 < layout.K2; k2++)
        {
            Predict(phaseRe, phaseIm, k2, length, out float a0Re, out float a0Im, out float a1Re, out float a1Im);
            while (bwIndex < layout.Noise && k2 >= noise[bwIndex + 1])
            {
                bwIndex++;
            }

            float bw = chirp[Math.Min(bwIndex, layout.Noise - 1)];
            float a0r = bw * a0Re;
            float a0i = bw * a0Im;
            bw *= bw;
            float a1r = bw * a1Re;
            float a1i = bw * a1Im;
            for (int i = start; i < end; i++)
            {
                int at = ((i + Offset) * 64) + k2;
                float re = phaseRe[at];
                float im = phaseIm[at];
                if (bw > 0.0f)
                {
                    re += (a0r * phaseRe[at - 64]) - (a0i * phaseIm[at - 64]) + ((a1r * phaseRe[at - 128]) - (a1i * phaseIm[at - 128]));
                    im += (a0i * phaseRe[at - 64]) + (a0r * phaseIm[at - 64]) + ((a1i * phaseRe[at - 128]) + (a1r * phaseIm[at - 128]));
                }

                HighRe[at] = re;
                HighIm[at] = im;
            }
        }
    }

    // bs_sbr_preprocessing (ISO/IEC 23003-3 7.5.5.2; ixheaacd_pre_processing): a gain per low band QMF band that levels the low band's spectral envelope, from a third degree polynomial fitted to its
    // level in decibels over the frame's time slots.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void PreProcessing(int bands, int start, int end, Span<float> gain)
    {
        Span<float> level = stackalloc float[64];
        Span<float> slope = stackalloc float[64];
        level.Clear();
        float mean = 0;
        if (bands != 0 && end != start)
        {
            for (int k = 0; k < bands; k++)
            {
                float energy = 0;
                for (int i = start; i < end; i++)
                {
                    int at = ((i + Offset) * 64) + k;
                    energy += (LowRe[at] * LowRe[at]) + (LowIm[at] * LowIm[at]);
                }

                energy /= end - start;
                level[k] = (float)(10 * DetMath.Log10(energy + 1));
                mean += level[k];
            }

            mean /= bands;
        }

        Span<float> poly = stackalloc float[4];
        PolynomialFit(bands, level, poly);
        for (int k = 0; k < bands; k++)
        {
            float x = k;
            float value = poly[3];
            value += poly[2] * x;
            x *= x;
            value += poly[1] * x;
            x *= k;
            value += poly[0] * x;
            slope[k] = value;
        }

        for (int k = 0; k < bands; k++)
        {
            gain[k] = (float)DetMath.Pow(10, (mean - slope[k]) / 20.0f);
        }
    }

    // ixheaacd_polyfit and ixheaacd_gausssolve: the normal equations of a least squares fit of degree 3 to y over 0 to n - 1, solved by Gaussian elimination with partial pivoting.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void PolynomialFit(int n, ReadOnlySpan<float> y, Span<float> p)
    {
        const int Degree = 3;
        Span<float> a = stackalloc float[(Degree + 1) * (Degree + 1)];
        Span<float> b = stackalloc float[Degree + 1];
        Span<float> v = stackalloc float[(2 * Degree) + 1];
        a.Clear();
        b.Clear();
        for (int k = 0; k < n; k++)
        {
            v[0] = 1.0f;
            for (int i = 1; i <= 2 * Degree; i++)
            {
                v[i] = k * v[i - 1];
            }

            for (int i = 0; i <= Degree; i++)
            {
                b[i] += v[Degree - i] * y[k];
                for (int j = 0; j <= Degree; j++)
                {
                    a[(i * (Degree + 1)) + j] += v[(2 * Degree) - i - j];
                }
            }
        }

        const int N = Degree + 1;
        for (int i = 0; i < N; i++)
        {
            int max = i;
            for (int k = i + 1; k < N; k++)
            {
                if (Math.Abs(a[(k * N) + i]) > Math.Abs(a[(max * N) + i]))
                {
                    max = k;
                }
            }

            if (max != i)
            {
                (b[max], b[i]) = (b[i], b[max]);
                for (int j = i; j < N; j++)
                {
                    (a[(max * N) + j], a[(i * N) + j]) = (a[(i * N) + j], a[(max * N) + j]);
                }
            }

            float pivot = a[(i * N) + i];
            b[i] /= pivot;
            for (int j = i; j < N; j++)
            {
                a[(i * N) + j] /= pivot;
            }

            for (int k = i + 1; k < N; k++)
            {
                float factor = a[(k * N) + i];
                b[k] -= factor * b[i];
                for (int j = i + 1; j < N; j++)
                {
                    a[(k * N) + j] -= factor * a[(i * N) + j];
                }
            }
        }

        for (int i = N - 1; i >= 0; i--)
        {
            p[i] = b[i];
            for (int j = i + 1; j < N; j++)
            {
                p[i] -= a[(i * N) + j] * p[j];
            }
        }
    }

    private static readonly float[] InterTesGamma = [0.0f, 1.0f, 2.0f, 4.0f];

    // Inter-TES (ISO/IEC 23003-3 7.5.6; ixheaacd_apply_inter_tes): the high band's gain over the envelope's time slots follows the low band's temporal envelope, with the strength gamma of
    // bs_inter_temp_shape_mode, and the high band's energy over the envelope stays what it was.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void InterTes(int first, int count, int kx, int bands, int mode)
    {
        float gamma = InterTesGamma[mode];
        if (gamma <= 0 || count <= 0)
        {
            return;
        }

        Span<float> low = stackalloc float[count];
        Span<float> high = stackalloc float[count];
        Span<float> gain = stackalloc float[count];
        float totalLow = 0;
        float totalHigh = 0;
        float totalAfter = 1.0e-6f;
        for (int i = 0; i < count; i++)
        {
            int row = (first + i + Offset) * 64;
            float power = 0;
            for (int j = 0; j < kx; j++)
            {
                power += LowRe[row + j] * LowRe[row + j];
                power += LowIm[row + j] * LowIm[row + j];
            }

            low[i] = power;
            power = 0;
            for (int j = kx; j < kx + bands; j++)
            {
                power += HighRe[row + j] * HighRe[row + j];
                power += HighIm[row + j] * HighIm[row + j];
            }

            high[i] = power;
            totalLow += low[i];
            totalHigh += power;
        }

        for (int i = 0; i < count; i++)
        {
            gain[i] = (float)Math.Sqrt(low[i] * count / (totalLow + 1.0e-6f));
            gain[i] = 1.0f + (gamma * (gain[i] - 1.0f));
            if (gain[i] < 0.2f)
            {
                gain[i] = 0.2f;
            }

            high[i] *= gain[i] * gain[i];
            totalAfter += high[i];
        }

        float adjust = (float)Math.Sqrt(totalHigh / totalAfter);
        for (int i = 0; i < count; i++)
        {
            gain[i] *= adjust;
            int row = (first + i + Offset) * 64;
            for (int j = kx; j < kx + bands; j++)
            {
                HighRe[row + j] *= gain[i];
                HighIm[row + j] *= gain[i];
            }
        }
    }

    // The prediction coefficients of a band (the covariance method of order 2, with the limit on their size that libxaac sets) over a buffer's columns.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Predict(float[] re, float[] im, int k, int length, out float a0Re, out float a0Im, out float a1Re, out float a1Im)
    {
        Covariance(re, im, k, length, out float phi01Re, out float phi01Im, out float phi02Re, out float phi02Im, out float phi11, out float phi12Re, out float phi12Im, out float phi22);
        float det = (phi11 * phi22) - (((phi12Re * phi12Re) + (phi12Im * phi12Im)) * RelaxationParameter);
        a1Re = 0;
        a1Im = 0;
        a0Re = 0;
        a0Im = 0;
        if (det != 0)
        {
            float factor = 1.0f / det;
            a1Re = ((phi01Re * phi12Re) - (phi01Im * phi12Im) - (phi02Re * phi11)) * factor;
            a1Im = ((phi01Im * phi12Re) + (phi01Re * phi12Im) - (phi02Im * phi11)) * factor;
        }

        if (phi11 != 0)
        {
            float factor = 1.0f / phi11;
            a0Re = -(phi01Re + (a1Re * phi12Re) + (a1Im * phi12Im)) * factor;
            a0Im = -(phi01Im + (a1Im * phi12Re) - (a1Re * phi12Im)) * factor;
        }

        if (((a0Re * a0Re) + (a0Im * a0Im) >= 16.0f) || ((a1Re * a1Re) + (a1Im * a1Im) >= 16.0f))
        {
            a0Re = a0Im = a1Re = a1Im = 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Covariance(float[] lowRe, float[] lowIm, int band, int length, out float phi01Re, out float phi01Im, out float phi02Re, out float phi02Im, out float phi11, out float phi12Re, out float phi12Im, out float phi22)
    {
        phi01Re = phi01Im = phi02Re = phi02Im = phi11 = phi12Re = phi12Im = phi22 = 0;
        for (int j = 0; j < length; j++)
        {
            int at = ((j + Offset) * 64) + band;
            float xr = lowRe[at];
            float xi = lowIm[at];
            float yr = lowRe[at - 64];
            float yi = lowIm[at - 64];
            float zr = lowRe[at - 128];
            float zi = lowIm[at - 128];
            phi01Re += (xr * yr) + (xi * yi);
            phi01Im += (xi * yr) - (xr * yi);
            phi02Re += (xr * zr) + (xi * zi);
            phi02Im += (xi * zr) - (xr * zi);
            phi11 += (yr * yr) + (yi * yi);
            phi12Re += (yr * zr) + (yi * zi);
            phi12Im += (yi * zr) - (yr * zi);
            phi22 += (zr * zr) + (zi * zi);
        }
    }

    // ixheaacd_sbr_env_calc, for the original SBR tools: the gains that bring the generated bands to the envelope's energy, the noise floor and the sinusoids, limited and smoothed.
    // reference holds the dequantized envelope energies in order (an envelope's bands after the one before's); noiseFloor the dequantized noise floors (each of the noise bands).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Adjust(SbrLayout layout, ReadOnlySpan<int> frame, ReadOnlySpan<int> header, ReadOnlySpan<float> energies, ReadOnlySpan<float> noiseFloor, bool reset)
    {
        int kx = layout.Kx;
        int bands = layout.K2 - kx;
        int envelopes = frame[SbrRecord.EnvelopeCount];
        int transient = frame[SbrRecord.Transient];
        int smoothing = header[SbrRecord.SmoothingMode] != 0 ? 0 : 4;
        bool interpolated = header[SbrRecord.InterpolatedFrequency] != 0;
        int limiterBand = header[SbrRecord.LimiterBands];
        int limiterGains = header[SbrRecord.LimiterGains];
        int[] high = layout.Tables.High;
        int[] low = layout.Tables.Low;
        int[] noiseTable = layout.Tables.Noise;
        int noiseBands = layout.Noise;
        if (reset)
        {
            _phaseIndex = 0;
            StartUp = true;
        }

        Array.Clear(_harmonic);
        if (frame[SbrRecord.HasHarmonics] != 0)
        {
            for (int i = 0; i < layout.High; i++)
            {
                int center = (high[i + 1] + high[i] - (kx << 1)) >> 1;
                if (center is >= 0 and < 64)
                {
                    _harmonic[center] = frame[SbrRecord.Harmonics + i] != 0;
                }
            }
        }

        int kk = 0;
        int next = -1;
        int m = 0;
        bool startUp = StartUp;
        for (int e = 0; e < envelopes; e++)
        {
            int envelopeStart = frame[SbrRecord.Borders + e];
            int envelopeEnd = frame[SbrRecord.Borders + e + 1];
            if (envelopeStart == frame[SbrRecord.NoiseBorders + kk])
            {
                kk++;
                next++;
            }

            bool absence = e == transient || e == _shortPrevious;
            int filterLength = absence ? 0 : smoothing;
            float[] filter = SmoothingFilters[filterLength];
            int[] table = frame[SbrRecord.FrequencyResolution + e] != 0 ? high : low;
            int bandCount = table.Length - 1;
            int c = 0;
            int o = 0;
            for (int j = 0; j < bandCount; j++)
            {
                int li = table[j];
                int ui = table[j + 1];
                int ui2 = noiseTable[o + 1];
                bool flag = false;
                float average = 0;
                int first = c;
                if (envelopeStart >= envelopeEnd)
                {
                    for (int k = li; k < ui; k++)
                    {
                        flag |= _harmonic[c] && (e >= transient || _harmonicPrevious[c + kx]);
                        _estimate[c++] = 0;
                    }
                }
                else
                {
                    int count = _rate * (envelopeEnd - envelopeStart);
                    for (int k = li; k < ui; k++)
                    {
                        float energy = 0;
                        for (int l = _rate * envelopeStart; l < _rate * envelopeEnd; l++)
                        {
                            int at = ((l + Offset) * 64) + k;
                            energy += (HighRe[at] * HighRe[at]) + (HighIm[at] * HighIm[at]);
                        }

                        flag |= _harmonic[c] && (e >= transient || _harmonicPrevious[c + kx]);
                        _estimate[c++] = energy / count;
                    }
                }

                if (!interpolated && ui != li)
                {
                    float sum = 0;
                    for (int k = first; k < c; k++)
                    {
                        sum += _estimate[k];
                    }

                    average = sum / (ui - li);
                }

                c = first;
                for (int k = 0; k < ui - li; k++)
                {
                    if (k + li >= ui2)
                    {
                        o++;
                    }

                    o = Math.Min(o, noiseBands - 1);
                    ui2 = noiseTable[o + 1];
                    float reference = energies[m];
                    _reference[c] = reference;
                    if (!interpolated)
                    {
                        _estimate[c] = average;
                    }

                    _tone[c] = 0;
                    float floor = noiseFloor[(next * noiseBands) + o];
                    double ratio = floor / (1 + floor + 1e-17);
                    if (flag)
                    {
                        _gain[c] = (float)Math.Sqrt(reference * ratio / (_estimate[c] + 1));
                        if (_harmonic[c] && (e >= transient || _harmonicPrevious[c + kx]))
                        {
                            _tone[c] = (float)Math.Sqrt(reference * ratio / Math.Abs(floor + 1e-17));
                        }
                    }
                    else if (absence)
                    {
                        _gain[c] = (float)Math.Sqrt(reference / (_estimate[c] + 1));
                    }
                    else
                    {
                        _gain[c] = (float)Math.Sqrt(reference * ratio / ((_estimate[c] + 1) * Math.Abs(floor + 1e-17)));
                    }

                    _noiseLevel[c] = (float)Math.Sqrt(reference * ratio);
                    c++;
                }

                m++;
            }

            // The limiter: each limiter band's gain is held to the band's average gain times the limit, and then the band is boosted back to the energy it should have.
            bool harmonicFrame = PhaseRe is not null && frame[SbrRecord.PatchingMode] == 0;
            int[] limiter = (harmonicFrame ? layout.HarmonicLimiter : layout.Limiter)[limiterBand];
            for (int band = 0; band < (harmonicFrame ? layout.HarmonicLimiterCount : layout.LimiterCount)[limiterBand]; band++)
            {
                float pReference = 0;
                float pEstimate = 0;
                for (int k = limiter[band]; k < limiter[band + 1]; k++)
                {
                    pReference += _reference[k];
                    pEstimate += _estimate[k];
                }

                float average = (float)Math.Sqrt((pReference + Epsilon) / (pEstimate + Epsilon));
                float maxGain = average * LimiterGainTable[limiterGains];
                if (maxGain > 1.0e5f)
                {
                    maxGain = 1.0e5f;
                }

                for (int k = limiter[band]; k < limiter[band + 1]; k++)
                {
                    if (maxGain <= _gain[k])
                    {
                        _noiseLevel[k] = (float)(_noiseLevel[k] * (maxGain / (_gain[k] + 1e-17)));
                        _gain[k] = maxGain;
                    }
                }

                float pAdjusted = 0;
                for (int k = limiter[band]; k < limiter[band + 1]; k++)
                {
                    pAdjusted += _gain[k] * _gain[k] * _estimate[k];
                    if (_tone[k] != 0)
                    {
                        pAdjusted += _tone[k] * _tone[k];
                    }
                    else if (!absence)
                    {
                        pAdjusted += _noiseLevel[k] * _noiseLevel[k];
                    }
                }

                float boost = (float)Math.Sqrt((pReference + Epsilon) / (pAdjusted + Epsilon));
                if (boost > 1.584893192f)
                {
                    boost = 1.584893192f;
                }

                for (int k = limiter[band]; k < limiter[band + 1]; k++)
                {
                    _gain[k] *= boost;
                    _noiseLevel[k] *= boost;
                    _tone[k] *= boost;
                }
            }

            if (startUp)
            {
                for (int n = 0; n < 4; n++)
                {
                    Array.Copy(_gain, 0, _gainHistory, n * 64, bands);
                    Array.Copy(_noiseLevel, 0, _noiseHistory, n * 64, bands);
                }

                startUp = false;
            }

            for (int l = _rate * envelopeStart; l < _rate * envelopeEnd; l++)
            {
                int row = (l + Offset) * 64;
                for (int k = 0; k < bands; k++)
                {
                    _gainHistory[(4 * 64) + k] = _gain[k];
                    _noiseHistory[(4 * 64) + k] = _noiseLevel[k];
                    float sbGain = 0;
                    float sbNoise = 0;
                    int tap = 0;
                    for (int n = 4 - filterLength; n <= 4; n++)
                    {
                        sbGain += _gainHistory[(n * 64) + k] * filter[tap];
                        sbNoise += _noiseHistory[(n * 64) + k] * filter[tap];
                        tap++;
                    }

                    _phaseIndex = (_phaseIndex + 1) & 511;
                    if (_tone[k] != 0 || absence)
                    {
                        sbNoise = 0;
                    }

                    int at = row + kx + k;
                    HighRe[at] = (HighRe[at] * sbGain) + (sbNoise * SbrTableData.Noise[_phaseIndex * 2]);
                    HighIm[at] = (HighIm[at] * sbGain) + (sbNoise * SbrTableData.Noise[(_phaseIndex * 2) + 1]);
                }

                for (int n = 0; n < 4; n++)
                {
                    Array.Copy(_gainHistory, (n + 1) * 64, _gainHistory, n * 64, 64);
                    Array.Copy(_noiseHistory, (n + 1) * 64, _noiseHistory, n * 64, 64);
                }
                // The oldest column is the one just consumed; it moves to the end and is overwritten at the next column.
            }

            if (header[SbrRecord.IsUsac] != 0 && frame[SbrRecord.InterTes + e] > 1)
            {
                InterTes(_rate * envelopeStart, _rate * (envelopeEnd - envelopeStart), kx, bands, frame[SbrRecord.InterTes + e] - 1);
            }

            for (int l = _rate * envelopeStart; l < _rate * envelopeEnd; l++)
            {
                int row = (l + Offset) * 64;
                int sign = (kx & 1) != 0 ? -1 : 1;
                for (int k = 0; k < bands; k++)
                {
                    HighRe[row + kx + k] += _tone[k] * SineReal[_harmonicIndex];
                    HighIm[row + kx + k] += _tone[k] * sign * SineImaginary[_harmonicIndex];
                    sign = -sign;
                }

                _harmonicIndex = (_harmonicIndex + 1) & 3;
            }
        }

        StartUp = startUp;
        for (int i = 0; i < 64; i++)
        {
            if (i + kx < 64)
            {
                _harmonicPrevious[i + kx] = _harmonic[i];
            }
        }

        _shortPrevious = transient == envelopes ? 0 : -1;
        _previousEnd = frame[SbrRecord.Borders + envelopes];
    }

    private static readonly float[] SineReal = [1.0f, 0.0f, -1.0f, 0.0f];
    private static readonly float[] SineImaginary = [0.0f, 1.0f, 0.0f, -1.0f];
}
