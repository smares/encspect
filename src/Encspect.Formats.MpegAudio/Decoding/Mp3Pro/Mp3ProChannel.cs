using System.Runtime.CompilerServices;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;

namespace Encspect.Formats.MpegAudio.Decoding.Mp3Pro;

// One channel of the band replication (docs/design/mp3pro.md, "Parser and decoder"): the QMF analysis of the core, the slot buffers, the HF generation, the envelope adjustment, the
// slot-coded block and the synthesis, in double precision at the 16-bit scale. The slot buffer holds the synthesis input of one frame's 18 slots and of the six slots beyond it.
internal sealed class Mp3ProChannel
{
    private const int Rows = 24;
    private const int CoreRows = 26;
    private const int History = 288;

    private static readonly double[] RisingWindow = CreateWindow();
    private static readonly double[] SmoothingFactors = [0.66666669, 0.36516383, 0.14699434, 0.0318305];
    private static readonly float[] BlockScales = CreateScales();
    private static readonly int[] ChirpKeys = [0, 5000, 6000, 6500, 7000, 7500, 8000, 9000, 10000];

    // The slot buffer (rows 0 to 23, bands 0 to 63) and the core's analysis (rows 0 to 25, bands 0 to 31): rows 8 to 25 of the core are the frame's 18 new slots.
    private readonly double[] _re = new double[Rows * 64];
    private readonly double[] _im = new double[Rows * 64];
    private readonly double[] _coreRe = new double[CoreRows * 32];
    private readonly double[] _coreIm = new double[CoreRows * 32];
    private readonly double[] _samples = new double[History + 576];
    private readonly double[] _generatedRe = new double[Rows * 64];
    private readonly double[] _generatedIm = new double[Rows * 64];
    private readonly double[] _keptRe = new double[6 * 64];
    private readonly double[] _keptIm = new double[6 * 64];
    private readonly double[] _a0Re = new double[32];
    private readonly double[] _a0Im = new double[32];
    private readonly double[] _a1Re = new double[32];
    private readonly double[] _a1Im = new double[32];
    private readonly double[] _previousA0Re = new double[32];
    private readonly double[] _previousA0Im = new double[32];
    private readonly double[] _previousA1Re = new double[32];
    private readonly double[] _previousA1Im = new double[32];
    private readonly double[] _previousChirp = new double[6];
    private readonly double[] _chirp = new double[6];
    private readonly double[] _previousGain = new double[64];
    private readonly double[] _previousNoise = new double[64];
    private readonly double[] _historyRe = new double[2 * 32];
    private readonly double[] _historyIm = new double[2 * 32];
    private readonly Mp3ProQmf.SynthesisState _synthesis = new();
    private readonly int _outputRate;
    private bool _hasHistory;
    private bool _hasPreviousGain;
    private int _noiseIndex;
    private int _previousOverlap;
    private bool _previousTransientLast;
    private bool _previousBlock;
    private double _smoothedChirp;

    // The ends the chirp factor of an undamaged decode lies between while it may differ (SbrFormatData.ChirpTolerance).
    private double _chirpLow;
    private double _chirpHigh;
    private bool _isChirpUnknown;
    private bool _isModeUnknown;

    // Whether the last frame's factor may differ from an undamaged decode's, and whether a failed frame (not a gap) is why.
    public bool IsChirpUnsettled { get; private set; }

    public bool IsChirpUnsettledByFailure { get; private set; }

    // Before a stream's first header the factors are those of a decoder that has generated nothing, known whatever was lost.
    public void KnowChirp() => (_isChirpUnknown, IsChirpUnsettled) = (false, false);

    // The frames before are lost or failed their checksum, so the factor an undamaged decode would smooth from is unknown.

    public void ForgetChirp(bool failed)
    {
        (_isChirpUnknown, _isModeUnknown, IsChirpUnsettledByFailure, _chirpLow, _chirpHigh) = (true, true, failed, 0, 1);
    }
    private int _previousMode;
    private int _kx;
    private bool _afterActive;
    private bool _isWide;

    // Mp3ProDecoder.ForComparison.
    public bool ForComparison { get; init; }
    private int _field;
    private Mp3ProBands? _inForce;

    public Mp3ProChannel(int outputRate)
    {
        _outputRate = outputRate;
    }

    private static double[] CreateWindow()
    {
        var window = new double[6];
        for (int i = 0; i < 6; i++)
        {
            DetMath.SinCos((2 * i) + 1, 48, out double sin, out _);
            window[i] = sin * sin;
        }

        return window;
    }

    private static float[] CreateScales()
    {
        var scales = new float[32];
        for (int i = 0; i < 29; i++)
        {
            scales[i] = (float)DetMath.Pow(2.0, (32 + i) / 3.0);
        }

        scales[29] = 1294700.5f;
        scales[30] = 1597930.25f;
        scales[31] = 1971322.875f;
        return scales;
    }

    // The channel's state as at the start of a stream: after a gap.
    public void Reset()
    {
        Array.Clear(_re);
        Array.Clear(_im);
        Array.Clear(_coreRe);
        Array.Clear(_coreIm);
        Array.Clear(_samples);
        Array.Clear(_a0Re);
        Array.Clear(_a0Im);
        Array.Clear(_a1Re);
        Array.Clear(_a1Im);
        Array.Clear(_previousA0Re);
        Array.Clear(_previousA0Im);
        Array.Clear(_previousA1Re);
        Array.Clear(_previousA1Im);
        Array.Clear(_previousChirp);
        Array.Clear(_previousGain);
        Array.Clear(_previousNoise);
        _synthesis.Clear();
        _inForce = null;
        (_hasHistory, _hasPreviousGain, _noiseIndex, _previousOverlap, _previousTransientLast, _previousBlock, _smoothedChirp, _previousMode, _kx, _afterActive, _field, _isWide) = (false, false, 0, 0, false, false, 0, 0, 0, false, 0, false);
        (_isChirpUnknown, IsChirpUnsettled) = (false, false);
    }

    // The frame's core samples (full scale 1.0, 576 of them) through the analysis bank: rows 8 to 25 of the core's buffer, after the rows 18 to 25 of the last frame moved to 0 to 7.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Analyze(ReadOnlySpan<float> core)
    {
        Array.Copy(_coreRe, 18 * 32, _coreRe, 0, 8 * 32);
        Array.Copy(_coreIm, 18 * 32, _coreIm, 0, 8 * 32);
        Array.Copy(_samples, 576, _samples, 0, History);
        for (int i = 0; i < 576; i++)
        {
            float value = core[i];
            _samples[History + i] = double.IsFinite(value) ? Math.Clamp(value, -1e6f, 1e6f) * 32768.0 : 0;
        }

        for (int t = 0; t < 18; t++)
        {
            Mp3ProQmf.Analyze(_samples, History + (32 * t), _coreRe.AsSpan((8 + t) * 32, 32), _coreIm.AsSpan((8 + t) * 32, 32));
        }

        if (_hasHistory)
        {
            for (int i = 0; i < 2 * 32; i++)
            {
                _coreRe[i] = _historyRe[i];
                _coreIm[i] = _historyIm[i];
            }
        }
    }

    // Marks the history that the next analysis puts in core rows 0 and 1 below band kx (a block changed it).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void KeepHistory(int bands)
    {
        for (int r = 0; r < 2; r++)
        {
            for (int k = 0; k < 32; k++)
            {
                bool keep = k < bands;
                _historyRe[(r * 32) + k] = keep ? _re[((16 + r) * 64) + k] : _coreRe[((18 + r) * 32) + k];
                _historyIm[(r * 32) + k] = keep ? _im[((16 + r) * 64) + k] : _coreIm[((18 + r) * 32) + k];
            }
        }

        _hasHistory = true;
    }

    // Shifts the slot buffer by the frame: the six slots beyond the last frame are the first six of this one.
    private void Shift()
    {
        Array.Copy(_re, 18 * 64, _re, 0, 6 * 64);
        Array.Copy(_im, 18 * 64, _im, 0, 6 * 64);
        Array.Clear(_re, 6 * 64, 18 * 64);
        Array.Clear(_im, 6 * 64, 18 * 64);
    }

    // A frame without band replication: the core's bands pass, and the slots beyond band 31 are empty. Where the frame follows one with it, the first six slots keep the bands
    // from kx up that the frame's generator left.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Off(bool keepsState = false)
    {
        IsChirpUnsettled = false;
        (bool afterActive, bool isWide, int keptKx) = (_afterActive, _isWide, _kx);
        Shift();
        bool first = _afterActive;
        int kx = _kx;
        for (int l = 0; l < 18; l++)
        {
            int bands = first && l < 6 ? Math.Min(32, kx) : 32;
            int source = (l + 2) * 32;
            for (int k = 0; k < bands; k++)
            {
                _re[(l * 64) + k] = _coreRe[source + k];
                _im[(l * 64) + k] = _coreIm[source + k];
            }

            if (first && l < 6 && _previousOverlap > 0 && l >= 2 * _previousOverlap)
            {
                for (int k = kx; k < 32; k++)
                {
                    DetMath.SinCos((3 * ((2 * k) + 1)) % 256, 256, out double sin, out double cos);
                    _re[(l * 64) + k] = 0.5 * ((cos * _coreRe[source + k]) - (sin * _coreIm[source + k]));
                    _im[(l * 64) + k] = 0.5 * ((cos * _coreIm[source + k]) + (sin * _coreRe[source + k]));
                }
            }
        }

        for (int l = 0; l < Rows; l++)
        {
            Array.Clear(_re, (l * 64) + 32, 32);
            Array.Clear(_im, (l * 64) + 32, 32);
        }

        _afterActive = false;
        _hasHistory = false;
        _isWide = true;
        _kx = 32;
        if (keepsState)
        {
            // The lost frame's analysis has taken the history already, so it stays used up. A rebuild in the next frame reads rows 18 to 23 of the generation two frames old as the one ahead; that frame is withheld.
            (_afterActive, _isWide, _kx) = (afterActive, isWide, keptKx);
        }
    }

    public void SetWide() => _isWide = true;

    public void SetNarrow() => _isWide = false;

    public void AdvanceNoise(int by) => _noiseIndex = (_noiseIndex + by) & 511;

    // A frame with band replication.
    public void Active(SbrCapture capture, SbrChannelCapture data, Mp3ProBands tables, bool rebuilt, double[][] originalEnergies, double[][] originalNoise)
    {
        SbrHeader header = capture.Header;
        int kx = tables.Kx;
        int k2 = tables.K2;
        SbrGrid grid = data.Grid;
        int envelopes = grid.Envelopes;
        var borders = new int[envelopes + 1];
        Array.Copy(grid.Borders, borders, envelopes + 1);
        borders[0] = data.LeadingBorder;
        int s0 = 2 * borders[0];
        int last = 2 * borders[envelopes];
        Shift();

        // A header that builds tables other than the ones in force, or comes after band replication, starts the new generation (docs/development.md, "A header that rebuilds the tables"); one that
        // builds the tables in force after a run without it is no rebuild of the generation.
        bool isNewGeneration = rebuilt && (_afterActive || _inForce is null || !_inForce.Equivalent(tables));
        bool keepsGeneration = isNewGeneration && s0 == 0;
        if (keepsGeneration)
        {
            for (int i = 0; i < 6 * 64; i++)
            {
                bool keep = _afterActive && (i & 63) >= _kx;
                _keptRe[i] = keep ? _generatedRe[(18 * 64) + i] : 0;
                _keptIm[i] = keep ? _generatedIm[(18 * 64) + i] : 0;
            }
        }

        if (isNewGeneration)
        {
            // The two oldest slots of the low band are empty in the frame, for its prediction and the first slots of its generation.
            Array.Clear(_coreRe, 0, 2 * 32);
            Array.Clear(_coreIm, 0, 2 * 32);
        }

        if (rebuilt)
        {
            _isWide = false;
            _noiseIndex = 0;
            _hasPreviousGain = false;
            if (_kx != 0)
            {
                int low = Math.Min(_kx, kx);
                int high = Math.Max(_kx, kx);
                for (int l = 0; l < 6; l++)
                {
                    Array.Clear(_re, (l * 64) + low, high - low);
                    Array.Clear(_im, (l * 64) + low, high - low);
                }

                for (int row = 2; row < 8; row++)
                {
                    Array.Clear(_coreRe, (row * 32) + low, 32 - low);
                    Array.Clear(_coreIm, (row * 32) + low, 32 - low);
                }
            }
        }

        int overlapped = 2 * _previousOverlap;
        for (int l = 0; l < 18; l++)
        {
            int bands = l < overlapped ? Math.Min(32, kx) : 32;
            int source = (l + 2) * 32;
            for (int k = 0; k < bands; k++)
            {
                _re[(l * 64) + k] = _coreRe[source + k];
                _im[(l * 64) + k] = _coreIm[source + k];
            }
        }

        _field = data.PatchField;
        Prediction(tables, _previousOverlap > 0 ? 4 : 2, _previousOverlap > 0 ? 22 : 24);
        Chirp(tables, data.InverseFiltering);
        Generate(tables, borders, s0, last, isNewGeneration, keepsGeneration);
        Adjust(capture, tables, grid, borders, originalEnergies, originalNoise, header);
        Block(data.Block, k2);
        if (data.Block.Count > 0 && borders[envelopes] <= 9)
        {
            KeepHistory(kx);
        }
        else
        {
            _hasHistory = false;
        }

        _previousBlock = data.Block.Count > 0;
        _previousOverlap = Math.Max(0, borders[envelopes] - 9);
        Array.Copy(_a0Re, _previousA0Re, 32);
        Array.Copy(_a0Im, _previousA0Im, 32);
        Array.Copy(_a1Re, _previousA1Re, 32);
        Array.Copy(_a1Im, _previousA1Im, 32);
        Array.Copy(_chirp, _previousChirp, 6);
        _kx = kx;
        _inForce = tables;
        _afterActive = true;
    }

    // Second-order linear prediction of the source bands (the covariance method of 14496-3, 4.6.18.6.2), over n slots from core row b0 - 2.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Prediction(Mp3ProBands tables, int b0, int n)
    {
        Array.Clear(_a0Re);
        Array.Clear(_a0Im);
        Array.Clear(_a1Re);
        Array.Clear(_a1Im);
        foreach ((int source, int count) in tables.Patches)
        {
            for (int p = source; p < source + count && p < 32; p++)
            {
                double p01Re = 0, p01Im = 0, p02Re = 0, p02Im = 0, p11 = 0, p12Re = 0, p12Im = 0, p22 = 0;
                for (int i = 0; i < n; i++)
                {
                    int i0 = ((b0 + i) * 32) + p;
                    int i1 = ((b0 - 1 + i) * 32) + p;
                    int i2 = ((b0 - 2 + i) * 32) + p;
                    double x0r = _coreRe[i0], x0i = _coreIm[i0], x1r = _coreRe[i1], x1i = _coreIm[i1], x2r = _coreRe[i2], x2i = _coreIm[i2];
                    p01Re += (x0r * x1r) + (x0i * x1i);
                    p01Im += (x0i * x1r) - (x0r * x1i);
                    p02Re += (x0r * x2r) + (x0i * x2i);
                    p02Im += (x0i * x2r) - (x0r * x2i);
                    p11 += (x1r * x1r) + (x1i * x1i);
                    p12Re += (x1r * x2r) + (x1i * x2i);
                    p12Im += (x1i * x2r) - (x1r * x2i);
                    p22 += (x2r * x2r) + (x2i * x2i);
                }

                double d = (p11 * p22) - (((p12Re * p12Re) + (p12Im * p12Im)) * 0.999999);
                double a1Re = 0, a1Im = 0, a0Re = 0, a0Im = 0;
                if (d >= 1e-38)
                {
                    a1Re = (((p01Re * p12Re) - (p01Im * p12Im)) - (p02Re * p11)) / d;
                    a1Im = (((p01Re * p12Im) + (p01Im * p12Re)) - (p02Im * p11)) / d;
                }

                if (p11 >= 1e-38)
                {
                    // alpha0 = -(p01 + alpha1 conj(p12)) / p11
                    double tRe = p01Re + ((a1Re * p12Re) + (a1Im * p12Im));
                    double tIm = p01Im + ((a1Im * p12Re) - (a1Re * p12Im));
                    a0Re = -tRe / p11;
                    a0Im = -tIm / p11;
                }

                if (((a0Re * a0Re) + (a0Im * a0Im) >= 16) || ((a1Re * a1Re) + (a1Im * a1Im) >= 16))
                {
                    a0Re = a0Im = a1Re = a1Im = 0;
                }

                _a0Re[p] = a0Re;
                _a0Im[p] = a0Im;
                _a1Re[p] = a1Re;
                _a1Im[p] = a1Im;
            }
        }
    }

    // The chirp factors of the patches (docs/design/mp3pro.md): one smoothed value for the first patch, then that value plus the row's increment.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Chirp(Mp3ProBands tables, int mode)
    {
        int frequency = (int)Math.Floor((tables.Kx * (double)_outputRate / 128.0) + 0.5);
        int row = 0;
        for (int i = 0; i < ChirpKeys.Length; i++)
        {
            if (ChirpKeys[i] <= frequency)
            {
                row = i;
            }
        }

        int column = Math.Min(row, 5);
        double offAfterLow = row <= 4 ? 0.35 : 0.75;
        double low = new[] { 0.70, 0.55, 0.60, 0.70, 0.70, 0.70 }[column];
        double mid = new[] { 0.85, 0.75, 0.75, 0.80, 0.80, 0.85 }[column];
        double strong = new[] { 0.95, 0.85, 0.85, 0.90, 0.90, 0.95 }[column];
        double increment = new[] { 0.1, 0.2, 0.2, 0.2, 0.1, 0.1 }[column];
        double target = mode switch { 1 => low, 2 => mid, 3 => strong, _ => _previousMode == 1 ? offAfterLow : 0.0 };
        double smoothed = Smooth(target, _smoothedChirp);
        IsChirpUnsettled = false;
        if (_isChirpUnknown)
        {
            // In the first frame after the loss the mode before is unknown too, which sets the target of mode 0.
            bool anyBefore = _isModeUnknown && mode is not (1 or 2 or 3);
            _chirpLow = Smooth(anyBefore ? 0 : target, _chirpLow);
            _chirpHigh = Smooth(anyBefore ? offAfterLow : target, _chirpHigh);
            _isChirpUnknown = Math.Abs(smoothed - _chirpLow) > SbrFormatData.ChirpTolerance || Math.Abs(smoothed - _chirpHigh) > SbrFormatData.ChirpTolerance;
            IsChirpUnsettled = _isChirpUnknown;
            _isModeUnknown = false;
        }

        _smoothedChirp = smoothed;
        _previousMode = mode;
        Array.Clear(_chirp);
        for (int i = 0; i < tables.Patches.Length && i < 6; i++)
        {
            _chirp[i] = i == 0 ? smoothed : smoothed == 0 ? 0 : Math.Min(smoothed + increment, 0.99609375);
        }
    }

    private static double Smooth(double target, double previous)
    {
        double smoothed = target < previous ? (0.75 * target) + (0.25 * previous) : (0.90625 * target) + (0.09375 * previous);
        return smoothed < 0.015625 ? 0 : smoothed;
    }

    // The raw high band of all 24 slots (the core's source bands plus the prediction), the crossfade between this frame's prediction and the last one's at the leading border,
    // and the falling half beyond the trailing border (docs/design/mp3pro.md, "HF generation").
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Generate(Mp3ProBands tables, int[] borders, int s0, int last, bool isNewGeneration, bool keepsGeneration)
    {
        int kx = tables.Kx;
        int target = kx;
        for (int q = 0; q < tables.Patches.Length; q++)
        {
            (int source, int count) = tables.Patches[q];
            double bw = _chirp[q];
            double previousBw = _previousChirp[q];
            for (int x = 0; x < count && target < 64; x++, target++)
            {
                int p = source + x;
                for (int l = 0; l < Rows; l++)
                {
                    int b = l + 2;
                    int i0 = (b * 32) + p;
                    int i1 = ((b - 1) * 32) + p;
                    int i2 = ((b - 2) * 32) + p;
                    double x0r = p < 32 ? _coreRe[i0] : 0, x0i = p < 32 ? _coreIm[i0] : 0;
                    double x1r = p < 32 ? _coreRe[i1] : 0, x1i = p < 32 ? _coreIm[i1] : 0;
                    double x2r = p < 32 ? _coreRe[i2] : 0, x2i = p < 32 ? _coreIm[i2] : 0;
                    double pcRe = bw * ((_a0Re[p & 31] * x1r) - (_a0Im[p & 31] * x1i));
                    double pcIm = bw * ((_a0Re[p & 31] * x1i) + (_a0Im[p & 31] * x1r));
                    double bw2 = bw * bw;
                    pcRe += bw2 * ((_a1Re[p & 31] * x2r) - (_a1Im[p & 31] * x2i));
                    pcIm += bw2 * ((_a1Re[p & 31] * x2i) + (_a1Im[p & 31] * x2r));
                    double re = x0r + pcRe;
                    double im = x0i + pcIm;
                    if (l >= last)
                    {
                        // Beyond the trailing border: the falling half of the crossfade.
                        double falling = RisingWindow[5 - Math.Min(5, l - last)];
                        re = x0r + (falling * pcRe);
                        im = x0i + (falling * pcIm);
                    }
                    else if (isNewGeneration && l >= s0 && l < s0 + 6)
                    {
                        // Where the new tables start: the generation of the old ones that the last frame left ahead (none where the crossfade starts later) and only the rising half of the new prediction.
                        double rising = RisingWindow[l - s0];
                        re = (keepsGeneration ? _keptRe[(l * 64) + target] : x0r) + (rising * pcRe);
                        im = (keepsGeneration ? _keptIm[(l * 64) + target] : x0i) + (rising * pcIm);
                    }
                    else if (l >= s0 && l < s0 + 6)
                    {
                        double rising = RisingWindow[l - s0];
                        double falling = 1 - rising;
                        double ppRe = previousBw * ((_previousA0Re[p & 31] * x1r) - (_previousA0Im[p & 31] * x1i));
                        double ppIm = previousBw * ((_previousA0Re[p & 31] * x1i) + (_previousA0Im[p & 31] * x1r));
                        double previousBw2 = previousBw * previousBw;
                        ppRe += previousBw2 * ((_previousA1Re[p & 31] * x2r) - (_previousA1Im[p & 31] * x2i));
                        ppIm += previousBw2 * ((_previousA1Re[p & 31] * x2i) + (_previousA1Im[p & 31] * x2r));
                        re = x0r + (falling * ppRe) + (rising * pcRe);
                        im = x0i + (falling * ppIm) + (rising * pcIm);
                    }

                    _generatedRe[(l * 64) + target] = re;
                    _generatedIm[(l * 64) + target] = im;
                }
            }
        }

        for (int l = 0; l < Rows; l++)
        {
            for (int k = target; k < 64; k++)
            {
                _generatedRe[(l * 64) + k] = 0;
                _generatedIm[(l * 64) + k] = 0;
            }
        }

    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Adjust(SbrCapture capture, Mp3ProBands tables, SbrGrid grid, int[] borders, double[][] originalEnergies, double[][] originalNoise, SbrHeader header)
    {
        int kx = tables.Kx;
        int k2 = tables.K2;
        int envelopes = grid.Envelopes;
        int last = 2 * borders[envelopes];
        int middle = MiddleNoiseBorder(grid, borders);
        int transient = TransientEnvelope(grid);
        Span<double> energy = stackalloc double[64];
        Span<double> current = stackalloc double[64];
        Span<double> noise = stackalloc double[64];
        Span<double> gain = stackalloc double[64];
        Span<double> level = stackalloc double[64];
        Span<double> levelFull = stackalloc double[64];
        double limit = header.LimiterGains switch { 0 => 0.70795 * 0.70795, 1 => 1.0, 2 => 1.41254 * 1.41254, _ => 1e10 };
        bool smoothing = header.SmoothingMode == 0;
        for (int e = 0; e < envelopes; e++)
        {
            int l0 = 2 * borders[e];
            int l1 = 2 * borders[e + 1];
            int[] edges = grid.Resolutions[e] == 1 ? tables.High : tables.Low;
            int noiseEnvelope = grid.NoiseEnvelopes == 1 || borders[e] < borders[middle] ? 0 : 1;
            energy.Clear();
            noise.Clear();
            for (int m = 0; m + 1 < edges.Length; m++)
            {
                for (int k = edges[m]; k < edges[m + 1] && k < 64; k++)
                {
                    energy[k] = originalEnergies[e][m];
                }
            }

            double[] noiseValues = originalNoise[noiseEnvelope];
            int[] noiseBorders = tables.NoiseBorders;
            for (int m = 0; m + 1 < noiseBorders.Length; m++)
            {
                for (int k = noiseBorders[m]; k < noiseBorders[m + 1] && k < 64; k++)
                {
                    noise[k] = noiseValues[Math.Min(m, noiseValues.Length - 1)];
                }
            }

            int slots = l1 - l0;
            current.Clear();
            for (int k = kx; k < k2; k++)
            {
                double sum = 0;
                for (int l = l0; l < l1; l++)
                {
                    double re = _generatedRe[(l * 64) + k];
                    double im = _generatedIm[(l * 64) + k];
                    sum += (re * re) + (im * im);
                }

                current[k] = slots > 0 ? sum / slots : 0;
            }

            if (header.InterpolationFrequency == 0)
            {
                for (int m = 0; m + 1 < edges.Length; m++)
                {
                    int from = Math.Max(edges[m], kx);
                    int to = Math.Min(edges[m + 1], k2);
                    if (to <= from)
                    {
                        continue;
                    }

                    double sum = 0;
                    for (int k = from; k < to; k++)
                    {
                        sum += current[k];
                    }

                    double mean = sum / (to - from);
                    for (int k = from; k < to; k++)
                    {
                        current[k] = mean;
                    }
                }
            }

            bool isTransient = e == transient || (e == 0 && _previousTransientLast);
            double delta = isTransient ? 0.0 : 1.0;
            for (int k = kx; k < k2; k++)
            {
                gain[k] = Math.Sqrt(energy[k] / ((1 + current[k]) * (1 + (delta * noise[k]))));
                levelFull[k] = Math.Sqrt(energy[k] * noise[k] / (1 + noise[k]));
                level[k] = levelFull[k] * delta;
            }

            int[] limiter = tables.LimiterBorders;
            for (int i = 0; i + 1 < limiter.Length; i++)
            {
                int from = limiter[i];
                int to = Math.Min(limiter[i + 1], k2);
                if (to <= from)
                {
                    continue;
                }

                double sumEnergy = 0;
                double sumCurrent = 0;
                for (int k = from; k < to; k++)
                {
                    sumEnergy += energy[k];
                    sumCurrent += current[k];
                }

                double cap = Math.Min(Math.Sqrt((1e-12 + sumEnergy) / (1e-12 + sumCurrent) * limit), 1e5);
                for (int k = from; k < to; k++)
                {
                    gain[k] = Math.Min(gain[k], cap);
                }
            }

            for (int l = l0; l < l1; l++)
            {
                int j = l - l0;
                bool smooth = smoothing && j < 4 && !isTransient;
                double h = smooth ? SmoothingFactors[j] : 0;
                for (int k = kx; k < k2; k++)
                {
                    double g = gain[k];
                    double q = level[k];
                    if (smooth)
                    {
                        double previousGain = _hasPreviousGain ? _previousGain[k] : g;
                        double previousLevel = _hasPreviousGain ? _previousNoise[k] : levelFull[k];
                        g = ((1 - h) * g) + (h * previousGain);
                        q = ((1 - h) * q) + (h * previousLevel);
                    }

                    q = ForComparison ? 0 : q;
                    ReadOnlySpan<double> table = SbrFormatData.Noise;
                    int slot = (_noiseIndex + 1 + (k - kx)) & 511;
                    _re[(l * 64) + k] = (g * _generatedRe[(l * 64) + k]) + (q * table[2 * slot]);
                    _im[(l * 64) + k] = (g * _generatedIm[(l * 64) + k]) + (q * table[(2 * slot) + 1]);
                }

                _noiseIndex = (_noiseIndex + (k2 - kx)) & 511;
                for (int k = k2; k < 64; k++)
                {
                    _re[(l * 64) + k] = 0;
                    _im[(l * 64) + k] = 0;
                }
            }

            for (int k = kx; k < k2; k++)
            {
                _previousGain[k] = gain[k];
                _previousNoise[k] = levelFull[k];
            }

            _hasPreviousGain = true;
        }

        _previousTransientLast = transient == envelopes;
        for (int l = last; l < Rows && borders[envelopes] <= 9; l++)
        {
            for (int k = kx; k < Math.Min(k2, 32); k++)
            {
                _re[(l * 64) + k] = _generatedRe[(l * 64) + k];
                _im[(l * 64) + k] = _generatedIm[(l * 64) + k];
            }
        }

    }

    private static int MiddleNoiseBorder(SbrGrid grid, int[] borders)
    {
        int count = grid.Envelopes;
        int pointer = grid.Pointer;
        return grid.Class switch
        {
            SbrFrameClass.FixFix => count / 2,
            SbrFrameClass.VarFix => pointer == 0 ? 1 : pointer == 1 ? count - 1 : pointer - 1,
            _ => pointer > 1 ? count + 1 - pointer : count - 1,
        };
    }

    // The envelope that holds a transient, or -1; an envelope index equal to the count means the transient is in the next frame's first.
    private static int TransientEnvelope(SbrGrid grid) => grid.Class switch
    {
        SbrFrameClass.FixFix => -1,
        SbrFrameClass.VarFix => grid.Pointer <= 1 ? -1 : grid.Pointer - 1,
        _ => grid.Pointer == 0 ? -1 : grid.Envelopes + 1 - grid.Pointer,
    };

    // The slot-coded block of the frame: per band, a crossfade from the value there to the block's values (docs/design/mp3pro.md, "The element"). Its bands from k2 up reach the
    // output only while the widened ranges of an off run are in force (until the next table rebuild); otherwise the synthesis takes bands up to k2.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Block(List<SbrBlockComponent> components, int k2)
    {
        foreach (SbrBlockComponent component in components)
        {
            int first = component.RangeCode == 1 ? 9 : 0;
            int slots = component.RangeCode == 3 ? 18 : 9;
            for (int s = 0; s < component.Bands; s++)
            {
                int k = component.FirstBand + s;
                if (k >= 64)
                {
                    break;
                }

                DetMath.SinCos((((2 * k) + 1) * 63) % 512, 512, out double sin, out double cos);
                float g = _previousBlock ? 1f : 0f;
                double scale = BlockScales[component.Scales[s]];
                double divisor = 1 << (component.Widths[s] - 1);
                for (int j = 0; j < slots; j++)
                {
                    bool fall = component.Fades && j >= slots - 9;
                    g = Math.Clamp(g + (fall ? -0.1f : 0.1f), 0f, 1f);
                    double amplitude = component.Values[s][j] * scale / divisor * g * 1.4142135623730951;
                    int at = ((first + j) * 64) + k;
                    _re[at] = ((1 - g) * _re[at]) + (amplitude * cos);
                    _im[at] = ((1 - g) * _im[at]) + (amplitude * sin);
                }
            }
        }

        if (!_isWide)
        {
            for (int l = 0; l < 18; l++)
            {
                Array.Clear(_re, (l * 64) + k2, 64 - k2);
                Array.Clear(_im, (l * 64) + k2, 64 - k2);
            }
        }
    }

    // Synthesizes the frame's 18 slots into 1,152 samples.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Synthesize(Span<double> output)
    {
        for (int l = 0; l < 18; l++)
        {
            Mp3ProQmf.Synthesize(_synthesis, _re.AsSpan(l * 64, 64), _im.AsSpan(l * 64, 64), output.Slice(l * 64, 64));
        }
    }
}
