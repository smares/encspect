using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The decoding of one Extended HE-AAC stream's frequency domain core (UsacDecoder). Each access unit's record holds the channel streams the walk read, in the order of the elements; the
// units of an audio pre-roll element come first (BlockRecord.UsacUnit) and prime the state where a decoder starts, whose output is dropped. Per element the tools follow libxaac's
// ixheaacd_core_coder_data: inverse quantization with noise filling, temporal noise shaping before the stereo tools unless the stream puts it on left and right, mid/side or complex
// prediction, then the filter bank of each channel (windows of 2 * the core frame, eight short windows, the transitions of the window sequences).
internal sealed class UsacFrameDecoder : IFrameDecoder
{
    private const int StopStart = 4;
    // TNS holds its output to this, far above any real spectrum. A linear prediction unit takes this core's output and sums products of it, which overflow to infinity (and give NaN) on a
    // spectrum held at 1e30; a product of two values at 1e18 is 1e36, inside a float.
    private const float SpectrumLimit = 1e18f;
    private const int DequantizeUnits = 2;
    private const int OverlapUnits = 2;
    private const int NoiseUnits = 3;
    private const int ComplexPredictionUnits = 16;
    private const int StereoUnits = 1;
    private const int LongTransformUnits = 22;
    private const int ShortTransformUnits = 16;
    private const int OddFactorUnits = 3;
    private const int SbrUnits = 400;
    internal const int HarmonicUnits = 600;
    private const int PrimingPasses = 2;

    // The samples the crossfade of a change of configuration runs over (applyCrossfade, ISO/IEC 23003-3 7.18.3.3), at the output rate whatever the frame length and the SBR ratio.
    internal const int CrossfadeLength = 128;
    private const int InterTesUnits = 20;
    internal const int PvcUnits = 20;

    // The noise level of noise_level 1 to 7, 2^((n - 14) / 3) (ISO/IEC 23003-3 7.2; libxaac's ixheaacd_pow_14_3 holds it scaled).
    private static readonly float[] NoiseLevels = BuildNoiseLevels();

    // The filter of the MDST estimate of complex prediction (libxaac, ixheaacd_mdst_fcoeff_*), in sixteenths of 2^11 as libxaac holds them: current frame by the shapes of the
    // previous and this frame, and the previous frame's by the previous shape.
    private static readonly short[][][] CurrentLongShort =
    [
        [[0, 0, -16384, 0, 16384, 0, 0], [-1499, -1876, -17718, 0, 17718, 1876, 1499]],
        [[-1499, 1876, -17718, 0, 17718, -1876, 1499], [-2998, 0, -19052, 0, 19052, 0, 2998]],
    ];

    private static readonly short[][][] CurrentStart =
    [
        [[-3364, -3401, -18584, 0, 18584, 3401, 3364], [-3433, -3447, -18608, 0, 18608, 3447, 3433]],
        [[-4863, -1525, -19918, 0, 19918, 1525, 4863], [-4932, -1572, -19942, 0, 19942, 1572, 4932]],
    ];

    private static readonly short[][][] CurrentStop =
    [
        [[-3364, 3401, -18584, 0, 18584, -3401, 3364], [-4863, 1525, -19918, 0, 19918, -1525, 4863]],
        [[-3433, 3447, -18608, 0, 18608, -3447, 3433], [-4932, 1572, -19942, 0, 19942, -1572, 4932]],
    ];

    private static readonly short[][][] CurrentStopStart =
    [
        [[-6728, 0, -20785, 0, 20785, 0, 6728], [-6797, -46, -20808, 0, 20808, 46, 6797]],
        [[-6797, 46, -20808, 0, 20808, 46, 6797], [-6866, 0, -20831, 0, 20831, 0, 6866]],
    ];

    private static readonly short[][] PreviousStart = [[0, 3477, 8192, 10430, 8192, 3477, 0], [1950, 4054, 6114, 6982, 6114, 4054, 1950]];

    private static readonly short[][] PreviousStop = [[1262, 1285, 1299, 1304, 1299, 1285, 1262], [857, 866, 871, 873, 871, 866, 857]];

    private readonly DecodeContext _context;
    private readonly DecodeConfig _config;
    private readonly UsacSetup _setup;
    private readonly int _lines;
    private readonly int _shortLines;
    private readonly int _shortStart;
    private readonly ushort[] _longOffsets;
    private readonly ushort[] _shortOffsets;
    private readonly int _longBands;
    private readonly int _shortBands;
    private readonly int _tnsMaxLong;
    private readonly int _tnsMaxShort;
    private readonly int _channels;
    private readonly float[][] _longRise;
    private readonly float[][] _shortRise;
    private readonly InverseMdct _longTransform;
    private readonly InverseMdct _shortTransform;
    private readonly float[][] _spectrum;
    private readonly float[][] _overlap;
    private readonly float[][] _saved;
    private readonly int[] _lastSequence;
    private readonly int[] _previousShape;
    private readonly uint[] _seed;
    private readonly int[] _kinds;
    private readonly int[] _sequence;
    private readonly float[] _planar;
    private readonly float[] _raw;
    private readonly float[] _window;
    private readonly float[] _partial;
    private readonly float[] _dmxRe;
    private readonly float[] _dmxIm;
    private readonly float[] _dmxPrevious;
    private readonly float[] _lpc = new float[BlockRecord.TnsMaxCoefficients + 1];
    private readonly float[] _parcor = new float[BlockRecord.TnsMaxCoefficients + 1];
    private readonly float[] _history = new float[BlockRecord.TnsMaxCoefficients + 1];
    private readonly int _outputLines;
    private readonly bool _isSbr;

    // Harmonic SBR delays the low band by 32 slots more, so the first two units after a gap are withheld (one without it); the history the delay carries puts a little of the bad first frame into the unit after, as HE-AAC's DependencyTrust leaves it.
    private readonly bool _isHarmonic;

    // The first unit, and the first after a gap, start the SBR state again, which primes the transposer like a header with other tables does.
    private bool _primeNext = true;

    // The frequency tables each element's last charged header gave (start, stop, crossover, scale, alter scale, noise bands), which a reset follows a change of.
    private readonly int[]?[] _chargedTables;
    private readonly SbrElement?[] _sbrElements;

    // Elements whose chirp factors before a gap are not known and have not run since.
    private readonly bool[] _isChirpAwaited;
    private readonly int[] _elementFirst;
    private readonly int[] _elementWidth;
    private readonly float[] _sbrPlanar;
    private DelayedOutput _delayed;
    private readonly int _outChannels;
    private readonly int[] _outFirst;
    private readonly UsacMpsDecoder?[] _mps;
    private readonly float[] _mpsResidualRe;
    private readonly float[] _mpsResidualIm;
    private readonly float[][] _upmixRe;
    private readonly float[][] _upmixIm;
    private const int MpsUnits = 500;
    // More while the phases are followed after a loss (MpsPhaseTrials), for its most states in every band of nine parameter sets.
    private const int MpsPhaseUnits = 100;

    // Frames withheld after a gap where MPEG Surround 2-1-2 runs: the upmix matrices ramp up from zero and the smoothing and decorrelator states converge (decided by the lead on 2026-12-08
    // from the curve of docs/design/usac.md, "As built: MPEG Surround 2-1-2": the difference from an undisturbed decode is at most 1 percent of the peak from the fifth frame on).
    internal const int MpsUntrusted = 4;
    private readonly bool _hasMps;

    // UsacDecoder.ForComparison.
    public bool ForComparison { get; init; }

    // UsacDecoder.FillsWithoutSigns.
    public bool FillsWithoutSigns { get; init; }
    private IPcmSink? _sink;
    private int _esbrUnits;
    private long _firstEsbrOffset;
    private string _esbrTool = "";
    // The linear prediction domain core's work per sample of every channel, by frame type: a TCX frame (the envelope of two filters, the noise shaping, the transform and the residual that feeds the excitation memory)
    // and an ACELP frame (the codebook search is the encoder's; the decoder builds the excitation and filters it); measured by DecoderWorkTests (usac-lpd-tcx, usac-lpd-acelp, usac-lpd-switched).
    private const int LpdAcelpUnits = 12;
    private const int LpdTcxUnits = 64;
    // Building one trial decoder of the core, per line of a frame: its tables and transforms take about 0.3 to 0.5 ms for the pair.
    private const int LpdTrialSetupUnits = 512;
    private readonly UsacLpd?[] _lpd;
    private readonly UsacLpdTrial?[] _lpdTrials;
    private readonly bool[] _isLpd;
    private readonly bool[] _prevLpd;
    private readonly float[][] _tail;
    private readonly float[] _lpdOverlap;
    // The written core's output of a frame, for the comparison with the trial decoders (TwinSpan compares arrays).
    private readonly float[] _lpdWritten;
    private readonly float[] _lpdFac = new float[256];
    private readonly float[] _lpdSlope;
    private readonly float[] _lpdShortSlope;
    private readonly bool[] _isTailLost;
    private bool _isLpdTainted;
    // The same after a unit that failed its checksum: written, and left out of the measurements (UsacLpd.Taint).
    private bool _isLpdFailTainted;
    private bool _isUnitFailTainted;
    private int _sbrFailLeak;
    // The same for a unit whose samples may depend on the stand-in filter of 7.13.12: written, and left out of the measurements.
    private bool _isStartUpTainted;

    // eSBR delays the core's samples and its transposer reads back over them, so the units after one that depends on an unknown filter depend on it too (LeakUnits of them).
    private bool _isUnitGapTainted;
    private bool _isUnitStartTainted;
    private int _sbrGapLeak;
    private int _sbrStartLeak;
    // Per channel: whether it has decoded no frame since the start of the stream.
    private readonly bool[] _isAtStart;

    // Per channel: whether the audio pre-roll units left memories built with an unknown filter (the adaptive codebook, the synthesis and the bass postfilter), kept while the pre-roll's last frame is of
    // the linear prediction core and ended by a frame of the other core. UsacLpd follows those memories itself; this is a cautious rule beside it, which marks the first unit after the pre-roll
    // (a cut of a stream at a unit with its pre-roll differs from the continuous decode by up to 28 LSB of 16 bits in the first 256 samples of the first unit, and 2 LSB after about 1,500
    // samples: docs/design/usac.md). Where decoding starts the unit is written and left out of the measurements (7.13.12), after a gap it is withheld, and decode.preroll-state-unknown says so.
    private readonly bool[] _preTaint;
    private int _preTaintUnits;
    private long _firstPreTaintOffset;
    private long _unitOffset;
    private bool _isPreTainted;
    private bool _isStartPreTainted;
    private int _startPreTaintUnits;
    private long _firstStartPreTaintOffset;
    private bool _isFirst = true;
    private bool _lostBefore;

    // For the crossfade: the access unit that stands for the clause's "unit of all zero samples" (the channel streams of the last unit decoded, silent, with its SBR and MPEG Surround
    // slots, whose coded values the decoder reads again: those coded across time are added a second time, which in the 128 samples differs from cleared slots by 0.4 LSB of 16 bits at most
    // (36 switch points), and the first samples the old decoder gives for it. A stream without an audio pre-roll element has no change of configuration.
    private readonly bool _hasPreRoll;
    private int[] _silent = [];
    private readonly float[] _flush;
    private bool _hasDamage;
    private int _untrusted;

    // Whether the last unit was withheld after a gap, and the current one changes the core after it: the transition reads back over that unit's output, which lacked what the lost unit left
    // (up to 737 LSB of 16 bits for 633 samples on ISO's Cct_1_c1_CAc), so it is withheld too.
    private bool _wasWithheld;
    private bool _changesAfterWithheld;

    // Per channel pair (by its first channel): whether the spectra and the coefficients kept for complex prediction are not the undamaged decode's, after a gap and after a failed checksum. A unit that
    // predicts from them (use_prev_frame) or codes its coefficients as differences from them (delta_code_time) has a wrong spectrum too, and passes it on; the units it reaches through the overlap are left
    // out with it (up to 3,832 LSB of 16 bits on ISO's Fd_2_c0_SfbCp).
    private readonly bool[] _isSavedLost;
    private readonly bool[] _isSavedFailed;
    private readonly bool[] _isAlphaLost;
    private readonly bool[] _isAlphaFailed;
    private bool _usesPrevious;

    // Whether the unit's estimate of the imaginary part filters with the window shape of a unit that was lost or failed (PreviousStart, CurrentLongShort).
    private bool _isComplex;
    private bool _isShapeLost;
    private bool _isShapeFailed;
    private int _predictionGapSpan;
    private int _predictionFailSpan;
    // Per element and channel: the SBR envelope or noise floor values are still wrong after a gap, until a frame codes the channel's first envelope and first noise floor across frequency.
    private readonly bool[][] _sbrPending;

    // Per element and channel: the envelope values may differ from an undamaged decode's though no frame is waited for: a PVC frame, which codes none, ended the wait, or a frame of a PVC
    // stream failed its checksum. A frame that codes its first envelope across frequency ends that; one that codes it along time starts the wait again.
    private readonly bool[][] _isEnvelopeUnknown;

    // Per element, after a unit that failed its checksum: the SBR header in force, and apart from it the two fields that sbrInfo() states again without a header.
    private readonly HeaderTrust[] _sbrHeader;
    private readonly HeaderTrust[] _sbrInfo;

    // What MPEG Surround of each element still lacks after a gap and after a failed checksum (MpsTrust), and whether the current unit is still affected.
    private readonly MpsTrust[] _mpsGap;
    private readonly MpsTrust[] _mpsFail;
    private readonly bool[] _isMpsAfterGap;
    private readonly bool[] _isMpsAfterFail;

    // The channels whose ACELP gain threshold is unknown since a gap (UsacLpd), and the units whose measurements still leave out what such a gain reaches: the frame lags by half its length.
    private readonly bool[] _isThresholdLost;
    private int _gainSpan;
    private readonly int _gainUnits;

    // The units after the one that clears the flags whose output still carries the wrong unit's QMF analysis history and the generator's history of it (the design's "plus the core's 1,024").
    internal const int SbrSettleUnits = 2;

    // A stream that changes its crossover band between units keeps a difference longer: up to 78 LSB for 5,336 samples past the span above, lost, and 14 LSB, failed (ISO's eSbr_1_c2_TttXo). No bound is
    // derived from the syntax, so the span is the largest measured, five units more, with one unit of margin.
    private const int VaryingCrossoverSettleUnits = 4;
    private readonly int[] _xover;
    private bool _isXoverVarying;

    private int SettleUnits => SbrSettleUnits + (_isXoverVarying ? VaryingCrossoverSettleUnits : 0);
    private int _sbrSettle;
    private int _chirpSettle;
    private int _headerSettle;
    private FailSpan _fail;

    public UsacFrameDecoder(DecodeContext context, DecodeConfig config, UsacSetup setup)
    {
        _context = context;
        _config = config;
        _setup = setup;
        _lines = setup.CoreFrameLength;
        _shortLines = _lines / 8;
        _shortStart = (_lines - _shortLines) / 2;
        _longOffsets = setup.LongOffsets;
        _shortOffsets = setup.ShortOffsets;
        _longBands = setup.LongBands;
        _shortBands = setup.ShortBands;
        int rate = Math.Min(setup.RateIndex, Tables.TnsMaxBandsUsac.Length - 1);
        _tnsMaxLong = Tables.TnsMaxBandsUsac[rate][0];
        _tnsMaxShort = Tables.TnsMaxBandsUsac[rate][1];
        _channels = setup.ChannelStreams;
        _longRise = _lines == 768 ? Tables.LongRise768 : Tables.LongRise;
        _shortRise = _lines == 768 ? Tables.ShortRise96 : Tables.ShortRise;
        _longTransform = new InverseMdct(2 * _lines, 1f / (_lines * 32768f));
        _shortTransform = new InverseMdct(2 * _shortLines, 1f / (_shortLines * 32768f));
        _spectrum = new float[_channels][];
        _overlap = new float[_channels][];
        _saved = new float[_channels][];
        _isSavedLost = new bool[_channels];
        _isSavedFailed = new bool[_channels];
        _isAlphaLost = new bool[_channels];
        _isAlphaFailed = new bool[_channels];
        for (int ch = 0; ch < _channels; ch++)
        {
            _spectrum[ch] = new float[_lines];
            _overlap[ch] = new float[_lines];
            _saved[ch] = new float[_lines];
        }

        _lastSequence = new int[_channels];
        _previousShape = new int[_channels];
        _seed = new uint[_channels];
        _lpd = new UsacLpd?[_channels];
        _lpdTrials = new UsacLpdTrial?[_channels];
        _isLpd = new bool[_channels];
        _prevLpd = new bool[_channels];
        _preTaint = new bool[_channels];
        _isTailLost = new bool[_channels];
        _isAtStart = new bool[_channels];
        _tail = new float[_channels][];
        for (int ch = 0; ch < _channels; ch++)
        {
            _tail[ch] = new float[_lines];
        }

        _lpdOverlap = new float[_lines];
        _lpdWritten = new float[_lines];
        _lpdSlope = UsacLpd.SineRise(_lines / 8);
        _lpdShortSlope = UsacLpd.SineRise(_lines / 16);
        _kinds = new int[_channels];
        _sequence = new int[_channels];
        _planar = new float[_channels * _lines];
        _raw = new float[2 * _lines];
        _window = new float[2 * _lines];
        _partial = new float[2 * _shortLines];
        _dmxRe = new float[_lines];
        _dmxIm = new float[_lines];
        _dmxPrevious = new float[_lines];
        _outputLines = setup.OutputFrameLength;
        _isSbr = setup.SbrRatioIndex > 0;
        foreach (UsacElementLayout element in setup.Elements)
        {
            _isHarmonic |= element.HarmonicSbr;
        }

        int elements = setup.Elements.Count;
        _sbrElements = new SbrElement?[elements];
        _isChirpAwaited = new bool[elements];
        _sbrPending = new bool[elements][];
        _isEnvelopeUnknown = new bool[elements][];
        _xover = new int[elements];
        Array.Fill(_xover, -1);
        _sbrHeader = [.. Enumerable.Range(0, elements).Select(static _ => new HeaderTrust())];
        _sbrInfo = [.. Enumerable.Range(0, elements).Select(static _ => new HeaderTrust())];
        _isThresholdLost = new bool[_channels];
        _mpsGap = new MpsTrust[elements];
        _mpsFail = new MpsTrust[elements];
        _isMpsAfterGap = new bool[elements];
        _isMpsAfterFail = new bool[elements];
        for (int e = 0; e < elements; e++)
        {
            _sbrPending[e] = new bool[2];
            _isEnvelopeUnknown[e] = new bool[2];
        }
        _chargedTables = new int[]?[elements];
        _elementFirst = new int[elements];
        _elementWidth = new int[elements];
        _outFirst = new int[elements];
        _mps = new UsacMpsDecoder?[elements];
        _mpsResidualRe = new float[_outputLines];
        _mpsResidualIm = new float[_mpsResidualRe.Length];
        _upmixRe = [new float[_outputLines], new float[_outputLines]];
        _upmixIm = [new float[_outputLines], new float[_outputLines]];
        int outChannel = ChannelLayout(setup.Elements.Select(x => (x.Kind, (int)x.StereoConfigIndex)).ToList(), _elementFirst, _elementWidth, _outFirst);
        for (int e = 0; e < elements; e++)
        {
            UsacElementLayout element = setup.Elements[e];
            if (element is { Kind: "CPE", StereoConfigIndex: 1 or 2 or 3, Mps: { } mps })
            {
                _mps[e] = new UsacMpsDecoder(mps, element.StereoConfigIndex >= 2, _outputLines / 64);
            }
        }

        _outChannels = outChannel;

        if (_outChannels < 1)
        {
            throw new InvalidDataException("The Extended HE-AAC configuration has no audio channel to decode");
        }
        _hasMps = _mps.Any(m => m is not null);

        _sbrPlanar = _isSbr ? new float[_outChannels * _outputLines] : _planar;
        _hasPreRoll = setup.Elements[0] is { Kind: "EXT", ExtensionType: 3 };
        _flush = _hasPreRoll ? new float[_outChannels * CrossfadeLength] : [];
        // Only stereoConfigIndex 3 runs SBR behind the upmix, whose hybrid filter then delays the output with it.
        bool isBehindMps = _mps.Any(m => m is not null) && setup.Elements.Any(x => x.StereoConfigIndex == 3);
        _delayed = new DelayedOutput(SbrReach(setup.SbrRatioIndex, _isHarmonic, isBehindMps));
        bool isMpsBehindSbr = _isSbr && _hasMps && setup.Elements.Any(x => x.StereoConfigIndex is 1 or 2);
        _gainUnits = GainUnits(setup.SbrRatioIndex, _isHarmonic, isBehindMps, isMpsBehindSbr, _outputLines);
    }

    private static int HarmonicDelay(int ratioIndex) => ratioIndex == 1 ? 4096 : 2048;

    // The delay of eSBR's banks and buffers at the output rate, rounded up (SbrDelayTests): 6 slots of 64 samples behind the analysis at the ratios 2:1 and 8:3, 12 at 4:1; harmonic SBR adds the
    // 32 columns of ESBR_HBE_DELAY_OFFSET (64 at 4:1), and SBR behind MPEG Surround 2-1-2 (stereoConfigIndex 3) the 6 slots of its hybrid filter.
    internal static int SbrReach(int ratioIndex, bool isHarmonic, bool isBehindMps) =>
        ratioIndex == 0 ? 0
        : (ratioIndex switch { 1 => 1348, 2 => 963, _ => 962 }) + (isHarmonic ? HarmonicDelay(ratioIndex) : 0) + (isBehindMps ? 384 : 0);

    // The units, from the one whose ACELP gain threshold is unknown, that its output reaches: the core lags by half a frame, SBR adds its reach to that, and the harmonic transposer's
    // windows ring on behind its delay for as long again (43.8 LSB of 16 bits 340 samples into the third unit after the frame's own at 4:1, without that; the reach is where an impulse comes out).
    // MPEG Surround behind SBR (stereoConfigIndex 1 and 2) takes one unit more, for its decorrelator's ringing (73 LSB without it, 0.5 with it).
    internal static int GainUnits(int ratioIndex, bool isHarmonic, bool isBehindMps, bool isMpsBehindSbr, int outputLines)
    {
        int end = (outputLines / 2) + SbrReach(ratioIndex, isHarmonic, isBehindMps) + (isHarmonic ? HarmonicDelay(ratioIndex) : 0);
        return 1 + ((end + outputLines - 1) / outputLines) + (isMpsBehindSbr ? 1 : 0);
    }

    // The core channels of each element (a pair of stereoConfigIndex 1 codes one) and its output channels (a pair always makes two); returns the number of output channels.
    internal static int ChannelLayout(IReadOnlyList<(string Kind, int StereoConfigIndex)> elements, int[] coreFirst, int[] coreWidth, int[] outFirst)
    {
        int channel = 0;
        int output = 0;
        for (int e = 0; e < elements.Count; e++)
        {
            (string kind, int stereo) = elements[e];
            coreFirst[e] = channel;
            coreWidth[e] = kind switch { "CPE" => stereo == 1 ? 1 : 2, "SCE" or "LFE" => 1, _ => 0 };
            channel += coreWidth[e];
            outFirst[e] = output;
            output += kind switch { "CPE" => 2, "SCE" or "LFE" => 1, _ => 0 };
        }

        return output;
    }

    // The units whose output the measurements leave out after a failed checksum: the dependent ones up to the next independent unit and, where MPEG Surround's matrices, smoothing and
    // decorrelators cross that unit, the after-gap span from it (MpsUntrusted frames in all).
    private int AfterGapSpan => _hasMps ? MpsUntrusted : _isHarmonic ? 2 : 1;

    // After a failed checksum the same, and with SBR the units a gap withholds for the QMF histories (SbrSettleUnits after the first), which hold what was built from the failed unit: without
    // them up to 455 LSB of 16 bits were left in the first measured unit of the fdk-aac files.
    private int AfterFailSpan => Math.Max(AfterGapSpan, _isSbr ? SettleUnits + 1 : 1);

    // The units after one that depends on an unknown filter that depend on it too: eSBR's delay, and with MPEG Surround the upmix's decorrelators and envelopes, which carry it as far as after a gap.
    private int LeakUnits => Math.Max(SbrSettleUnits, _hasMps ? MpsUntrusted - 1 : 0);

    internal struct FailSpan
    {
        private bool _isUntrusted;
        private int _tail;

        public readonly bool IsUntrusted => _isUntrusted;

        public bool Next(bool fails, bool isIndependent, int afterGap)
        {
            bool withheld = _isUntrusted || _tail > 0 || fails;
            if (_tail > 0 && !_isUntrusted)
            {
                _tail--;
            }

            if (fails)
            {
                _isUntrusted = true;
                _tail = 0;
            }
            else if (_isUntrusted && isIndependent)
            {
                _isUntrusted = false;
                _tail = afterGap - 1;
            }

            return withheld;
        }
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
    {
        if (_esbrUnits > 0)
        {
            long offset = _firstEsbrOffset;
            _context.AddFinding(Severity.Info, "decode.esbr-not-decoded", _esbrUnits == 1
                ? $"The access unit at 0x{offset:X} uses {_esbrTool} of eSBR, which is not decoded: its samples are withheld (mode transition) and the unit after it decodes as after a gap."
                : $"{Counts.Number(_esbrUnits)} access units use tools of eSBR that are not decoded, first {_esbrTool} in the one at 0x{offset:X}: their samples are withheld (mode transition) and the units after them decode as after a gap.", null, _esbrUnits);
        }

        AddPrerollFinding();

        return [];
    }

    // The units that follow pre-roll units whose filter before them is not in the stream: those where decoding starts (7.13.12) and those after a gap.
    private void AddPrerollFinding()
    {
        int count = _preTaintUnits + _startPreTaintUnits;
        if (count == 0)
        {
            return;
        }

        const string Cause = "audio pre-roll units whose linear prediction frames start from a filter that is not in the stream";
        const string StartUp = "the stand-in filter of ISO/IEC 23003-3 7.13.12 is used; the samples are written, and those that may depend on it are left out of the measurements (start-up filter)";
        string message;
        if (_startPreTaintUnits == 0)
        {
            message = count == 1
                ? $"The access unit at 0x{_firstPreTaintOffset:X} follows {Cause} (its Previous Core is linear prediction), so the unit depends on state the pre-roll does not rebuild: its samples are withheld (after a gap)."
                : $"{Counts.Number(count)} access units follow {Cause}, first the one at 0x{_firstPreTaintOffset:X}: their samples are withheld (after a gap).";
        }
        else if (count == 1)
        {
            message = $"The access unit at 0x{_firstStartPreTaintOffset:X}, where decoding starts, follows {Cause} (its Previous Core is linear prediction): {StartUp}.";
        }
        else if (_preTaintUnits == 0)
        {
            message = $"{Counts.Number(count)} access units where decoding starts follow {Cause}, first the one at 0x{_firstStartPreTaintOffset:X}: {StartUp}.";
        }
        else
        {
            message = $"{Counts.Number(count)} access units follow {Cause}. At the {Counts.Number(_startPreTaintUnits)} where decoding starts, first the one at 0x{_firstStartPreTaintOffset:X}, {StartUp}; the samples of those after a gap are withheld (after a gap).";
        }

        _context.AddFinding(Severity.Info, "decode.preroll-state-unknown", message, null, count);
    }

    public int Decode(in CodedFrame frame)
    {
        SampleBuffers lent = _context.LentBuffers;
        if (!frame.IsWalked || lent.IsEmpty)
        {
            _context.AddFinding(Severity.Info, "decode.frame-too-large", frame.IsWalked
                ? $"The access unit at 0x{frame.Bytes.FileStart:X} holds more channel streams or SBR payloads than the host lends buffers for, so it is not decoded."
                : $"The access unit at 0x{frame.Bytes.FileStart:X} was not read to its end (it holds more channel streams or SBR payloads than the walk stores or breaks its syntax), so it is not decoded.");
            _lostBefore = true;
            return 0;
        }

        ReadOnlySpan<int> record = lent.Narrow;
        int slots = record[BlockRecord.Slots];
        bool follows = frame.FollowsGap || _lostBefore;
        bool rebuild = slots > 0 && (record[BlockRecord.UsacRebuild] & BlockRecord.UsacRebuilds) != 0;
        bool isConfigUnknown = slots > 0 && (record[BlockRecord.UsacRebuild] & BlockRecord.UsacConfigUnknown) != 0;
        bool isConfigDoubted = slots > 0 && (record[BlockRecord.BlockFlags] & BlockRecord.BlockSettingsDoubted) != 0;
        // Once a unit was lost or failed its checksum, a new configuration may be the damage's, or the change back from it, which starts no stream: it counts as a gap.
        _hasDamage |= follows || frame.FailsChecksum;
        follows |= rebuild && !_isFirst && _hasDamage;
        bool primes = _isFirst || follows || rebuild;
        if (_isSbr && Unsupported(record, slots, primes) is { } tool)
        {
            _lostBefore = true;
            if (_esbrUnits == 0)
            {
                _firstEsbrOffset = frame.Bytes.FileStart;
                _esbrTool = tool;
            }

            _esbrUnits++;
            _context.Withhold(frame.FirstSample, _outputLines, WithholdReason.ModeTransition);
            return 0;
        }

        // Decoding starts at the first unit, and again where a change of configuration re-initializes the decoder (ISO/IEC 23003-3 4.4.1.2 and 7.18.3.3); 7.13.12's stand-in applies at both.
        bool isStart = (_isFirst || rebuild) && !follows;
        // A pre-roll unit that is not read leaves the state the unit starts from unknown, as a gap does.
        bool isUnprimed = follows || (primes && slots > 0 && (record[BlockRecord.UsacRebuild] & BlockRecord.UsacPreRollLost) != 0);
        _lostBefore = false;
        _unitOffset = frame.Bytes.FileStart;
        Array.Clear(_preTaint);
        Array.Clear(_isMpsAfterGap);
        Array.Clear(_isMpsAfterFail);

        // Only a decoder that has lost nothing crossfades: after a loss or a failed checksum a change of configuration counts as a gap, so no sample is blended with a state that is not the stream's.
        bool fades = rebuild && !_isFirst && !follows && _silent.Length > 0 && (record[BlockRecord.UsacRebuild] & BlockRecord.UsacCrossfades) != 0;
        bool isFlushStartUp = fades && Flush();
        if (primes)
        {
            Reset(record);
            _isStartUpTainted = isFlushStartUp;
            Array.Fill(_isAtStart, isStart);
            Array.Fill(_isTailLost, follows);
            _sbrGapLeak = 0;
            _sbrFailLeak = 0;
            _sbrStartLeak = 0;
        }

        if (isUnprimed)
        {
            Array.Fill(_isThresholdLost, true);
            for (int e = 0; e < _sbrElements.Length; e++)
            {
                _sbrElements[e]?.ForgetChirp(false);
                _isChirpAwaited[e] = _sbrElements[e] is not { IsActive: true };
            }

            _untrusted = AfterGapSpan;
            Array.Fill(_isSavedLost, true);
            Array.Fill(_isAlphaLost, true);
            _isShapeLost = true;
            if (_isSbr)
            {
                for (int e = 0; e < _sbrPending.Length; e++)
                {
                    Array.Clear(_sbrPending[e]);
                    Array.Fill(_sbrPending[e], true, 0, SbrChannels(e));
                }
            }

            for (int e = 0; e < _mps.Length; e++)
            {
                if (_mps[e] is { } mps)
                {
                    _mpsGap[e].Lose(mps);
                }
            }
        }

        _isFirst = false;
        _context.CancellationToken.ThrowIfCancellationRequested();
        Charge(record, slots, primes);
        WaitForEnvelopes(record);

        // The envelope and noise floor values that are coded across time start from the unit before: right again, per channel, from the first frame that codes them across frequency.
        bool sbrPending = _sbrPending.Any(static x => x[0] || x[1]);
        if (isUnprimed)
        {
            _sbrSettle = _isSbr ? SettleUnits + 1 : 0;
        }

        int at = 0;
        bool isIndependent = true;
        while (at < slots)
        {
            int unit = record[(at * BlockRecord.Stride) + BlockRecord.UsacUnit];
            int end = at;
            while (end < slots && record[(end * BlockRecord.Stride) + BlockRecord.UsacUnit] == unit)
            {
                end++;
            }

            if (end - at != _channels)
            {
                if (unit == 0)
                {
                    _lostBefore = true;
                    throw new InvalidDataException("The access unit's channel streams differ from the configuration's");
                }
            }
            else if (unit == 0 || primes)
            {
                isIndependent = record[(at * BlockRecord.Stride) + BlockRecord.Tag] != 0;
                // An audio pre-roll rebuilds the state only as well as its encoder coded it, and xaacenc's units are not the stream's: after a gap the ACELP gain threshold, which no syntax states,
                // and the linear prediction core's filter and memory stay unknown (docs/design/usac.md, "The span after a gap at a unit with its pre-roll").
                if (unit == 0 && isUnprimed)
                {
                    Array.Fill(_isThresholdLost, true);
                    foreach (UsacLpd? lpd in _lpd)
                    {
                        lpd?.DistrustMemory();
                    }
                }

                DecodeUnit(record, at, unit, frame.FailsChecksum);
            }

            at = end;
        }

        if (_hasPreRoll)
        {
            KeepSilentUnit(record);
        }

        if (fades)
        {
            for (int c = 0; c < _outChannels; c++)
            {
                Crossfade(_flush.AsSpan(c * CrossfadeLength, CrossfadeLength), _sbrPlanar.AsSpan(c * _outputLines, CrossfadeLength));
            }
        }

        if (_isPreTainted)
        {
            if (_preTaintUnits++ == 0)
            {
                _firstPreTaintOffset = _unitOffset;
            }

            _isPreTainted = false;
        }

        if (_isStartPreTainted)
        {
            if (_startPreTaintUnits++ == 0)
            {
                _firstStartPreTaintOffset = _unitOffset;
            }

            _isStartPreTainted = false;
        }

        bool isWithheld = _untrusted > 0 || _isLpdTainted || sbrPending || _sbrSettle > 0 || _changesAfterWithheld || _predictionGapSpan > 0;
        _predictionGapSpan = Math.Max(0, _predictionGapSpan - 1);
        _isShapeLost = false;
        _isShapeFailed = false;
        _wasWithheld = _untrusted > 0;
        _changesAfterWithheld = false;
        _sbrSettle = Math.Max(0, _sbrSettle - 1);
        bool isChirpSettling = _chirpSettle > 0;
        _chirpSettle = Math.Max(0, _chirpSettle - 1);
        bool isStartUp = _isStartUpTainted;
        _isStartUpTainted = false;
        _isLpdTainted = false;
        bool isLpdFailed = _isLpdFailTainted;
        _isLpdFailTainted = false;
        bool isFailWithheld = _fail.Next(frame.FailsChecksum, isIndependent, AfterFailSpan) || isLpdFailed || _predictionFailSpan > 0;
        _predictionFailSpan = Math.Max(0, _predictionFailSpan - 1);
        _untrusted = Math.Max(0, _untrusted - 1);
        isWithheld |= _isMpsAfterGap.Contains(true);
        isFailWithheld |= _isMpsAfterFail.Contains(true) || _headerSettle > 0 || isConfigUnknown;
        _headerSettle = Math.Max(0, _headerSettle - 1);

        if (frame.FailsChecksum || _fail.IsUntrusted)
        {
            Array.Fill(_isSavedFailed, true);
            Array.Fill(_isAlphaFailed, true);
            _isShapeFailed = true;
        }

        // The linear prediction core's memory holds what the failed unit and those that depend on it built.
        if (frame.FailsChecksum || _fail.IsUntrusted)
        {
            foreach (UsacLpd? lpd in _lpd)
            {
                lpd?.Taint();
            }
        }

        // The upmix settles from the last unit that is wrong: the failed one, and those that depend on it.
        if (frame.FailsChecksum || _fail.IsUntrusted || isLpdFailed)
        {
            for (int e = 0; e < _mps.Length; e++)
            {
                if (_mps[e] is { } mps)
                {
                    _mpsFail[e].Lose(mps);
                }
            }

            foreach (UsacLpd? lpd in _lpd)
            {
                lpd?.Distrust();
            }
        }

        int skip = _delayed.Next(_context, frame.FirstSample, _outputLines, isWithheld, isFailWithheld || isConfigDoubted, false);
        if (isWithheld)
        {
            _context.Withhold(frame.FirstSample, _outputLines, WithholdReason.AfterGap);
            return 0;
        }

        int kept = _outputLines - skip;
        if (isFailWithheld)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skip, kept);
        }
        else if (isConfigDoubted)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skip, kept, WithholdReason.AfterGap);
        }

        if (isChirpSettling)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skip, kept, WithholdReason.AfterGap);
        }

        if (_gainSpan > 0)
        {
            _gainSpan--;
            _context.WithholdFromMeasurements(frame.FirstSample + skip, kept, WithholdReason.AfterGap);
        }

        if (isStartUp)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skip, kept, WithholdReason.StartUpFilter);
        }

        _sink ??= _context.DeclareOutput(new PcmFormat(_isSbr ? _setup.SbrSampleRate : _config.SampleRate, _outChannels, 32, SampleFormat.Float32) { ChannelLayout = _config.Layout });
        if (skip > 0)
        {
            DelayedOutput.DropStart(_sbrPlanar, _outChannels, _outputLines, _outputLines, skip);
        }

        if (kept > 0)
        {
            _sink.Write(new PcmBlock(frame.FirstSample + skip, kept, _outChannels, _outputLines, _sbrPlanar));
        }

        return kept;
    }

    // What the decoder gives for a silent unit before it is rebuilt (FlushDecoder() of ISO/IEC 23003-3 7.18.3.3); the result says whether those samples depend on a filter that was not
    // known at the start of decoding.
    private bool Flush()
    {
        Charge(_silent, _channels, false);
        DecodeUnit(_silent, 0, 0, false);
        _changesAfterWithheld = false;
        for (int c = 0; c < _outChannels; c++)
        {
            _sbrPlanar.AsSpan(c * _outputLines, CrossfadeLength).CopyTo(_flush.AsSpan(c * CrossfadeLength));
        }

        return _isStartUpTainted;
    }

    private void KeepSilentUnit(ReadOnlySpan<int> record)
    {
        int slots = record[BlockRecord.Slots];
        int sbrSlots = record[BlockRecord.SbrSlots];
        int mpsSlots = record[BlockRecord.MpsSlots];
        int own = 0;
        while (own < slots && record[(own * BlockRecord.Stride) + BlockRecord.UsacUnit] != 0)
        {
            own++;
        }

        if (own + _channels > slots)
        {
            _silent = [];
            return;
        }

        int keptSbr = CountOwn(record, slots, sbrSlots, SbrRecord.Unit);
        int keptMps = CountOwn(record, slots + sbrSlots, mpsSlots, MpsRecord.Unit);
        int length = (_channels + keptSbr + keptMps) * BlockRecord.Stride;
        _context.AddWork(length / 4);
        if (_silent.Length != length)
        {
            _silent = new int[length];
        }

        for (int ch = 0; ch < _channels; ch++)
        {
            // Nothing coded: a frequency domain frame of one long window with no band.
            _silent[(ch * BlockRecord.Stride) + BlockRecord.Kind] = record[((own + ch) * BlockRecord.Stride) + BlockRecord.Kind];
        }

        _silent[BlockRecord.Slots] = _channels;
        _silent[BlockRecord.SbrSlots] = keptSbr;
        _silent[BlockRecord.MpsSlots] = keptMps;
        int at = _channels;
        at = CopyOwn(record, slots, sbrSlots, SbrRecord.Unit, at);
        CopyOwn(record, slots + sbrSlots, mpsSlots, MpsRecord.Unit, at);
    }

    // The slots of the access unit itself, not of its pre-roll, among count slots from first on.
    private static int CountOwn(ReadOnlySpan<int> record, int first, int count, int unitField)
    {
        int own = 0;
        for (int s = first; s < first + count; s++)
        {
            own += record[(s * BlockRecord.Stride) + unitField] == 0 ? 1 : 0;
        }

        return own;
    }

    private int CopyOwn(ReadOnlySpan<int> record, int first, int count, int unitField, int at)
    {
        for (int s = first; s < first + count; s++)
        {
            if (record[(s * BlockRecord.Stride) + unitField] == 0)
            {
                record.Slice(s * BlockRecord.Stride, BlockRecord.Stride).CopyTo(_silent.AsSpan(at++ * BlockRecord.Stride));
            }
        }

        return at;
    }

    // The clause's linear fade over the first CrossfadeLength samples: output = old * (1 - i / 127) + new * (i / 127).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void Crossfade(ReadOnlySpan<float> old, Span<float> output)
    {
        for (int i = 0; i < CrossfadeLength; i++)
        {
            float weight = i / (float)(CrossfadeLength - 1);
            output[i] = (old[i] * (1f - weight)) + (output[i] * weight);
        }
    }

    // The first tool of the access unit's SBR data that the decoder does not take, or null: bs_pvc_mode 3, which libxaac does not decode either. The units of an audio pre-roll
    // element are only decoded where the unit primes the state (as RunSbr and the work charge do), so only then are their payloads looked at.
    internal static string? Unsupported(ReadOnlySpan<int> record, int slots, bool primes)
    {
        int sbrSlots = record[BlockRecord.SbrSlots];
        for (int s = 0; s < sbrSlots; s++)
        {
            ReadOnlySpan<int> slot = record.Slice((slots + s) * BlockRecord.Stride, BlockRecord.Stride);
            if (slot[SbrRecord.Valid] != 1 || slot[SbrRecord.IsUsac] != 1 || (slot[SbrRecord.Unit] != 0 && !primes))
            {
                continue;
            }

            int channels = slot[SbrRecord.Pair] == 1 ? 2 : 1;
            for (int c = 0; c < channels; c++)
            {
                ReadOnlySpan<int> frame = slot.Slice(SbrRecord.FirstChannel + (c * SbrRecord.ChannelStride), SbrRecord.ChannelStride);
                if (frame[SbrRecord.IsPvc] != 0 && slot[SbrRecord.PvcMode] > 2)
                {
                    return "bs_pvc_mode 3";
                }
            }
        }

        return null;
    }

    private void Reset(ReadOnlySpan<int> record)
    {
        for (int ch = 0; ch < _channels; ch++)
        {
            Array.Clear(_overlap[ch]);
            Array.Clear(_saved[ch]);
            _lastSequence[ch] = 0;
            _previousShape[ch] = 0;
            _prevLpd[ch] = false;
            _preTaint[ch] = false;
            Array.Clear(_tail[ch]);
            _lpd[ch]?.Reset();
            _lpdTrials[ch]?.Reset();
        }

        Array.Clear(_isSavedLost);
        Array.Clear(_isSavedFailed);
        Array.Clear(_isAlphaLost);
        Array.Clear(_isAlphaFailed);
        _isShapeLost = false;
        _isShapeFailed = false;

        foreach (SbrElement? element in _sbrElements)
        {
            element?.Reset();
        }

        _primeNext = true;
        foreach (UsacMpsDecoder? mps in _mps)
        {
            mps?.Reset();
        }

        Array.Clear(_isThresholdLost);
        _gainSpan = 0;

        // A unit whose decoding threw left its taint unread.
        _isLpdTainted = _isLpdFailTainted = _isStartUpTainted = false;
        _isUnitGapTainted = _isUnitFailTainted = _isUnitStartTainted = false;
        Array.Clear(_mpsGap);
        Array.Clear(_mpsFail);

        int slots = record[BlockRecord.Slots];
        for (int ch = 0; ch < _channels; ch++)
        {
            int kind = ch < slots ? record[(ch * BlockRecord.Stride) + BlockRecord.Kind] : BlockRecord.KindSingle;
            _kinds[ch] = kind;
            _seed[ch] = kind == BlockRecord.KindPairSecond ? 0x10932u : 0x3039u;
        }
    }

    private long LpdWork(ReadOnlySpan<int> slot)
    {
        long units = 0;
        for (int quarter = 0; quarter < 4;)
        {
            int mode = slot[BlockRecord.LpdParts + quarter];
            int quarters = mode == 3 ? 4 : mode == 2 ? 2 : 1;
            units += (long)(mode == 0 ? LpdAcelpUnits : LpdTcxUnits) * quarters * (_lines / 4);
            quarter += quarters;
        }

        return units;
    }

    private void Charge(ReadOnlySpan<int> record, int slots, bool primes)
    {
        long units = DecodeWork.ForSample(4) * _lines * _channels;
        for (int s = 0; s < slots; s++)
        {
            ReadOnlySpan<int> slot = record.Slice(s * BlockRecord.Stride, BlockRecord.Stride);
            if (slot[BlockRecord.UsacUnit] != 0 && !primes)
            {
                continue;
            }

            if (slot[BlockRecord.UsacCoreMode] != 0)
            {
                units += LpdWork(slot);
                continue;
            }

            bool isShort = slot[BlockRecord.WindowSequence] == 2;
            ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
            int coded = offsets[Math.Min(slot[BlockRecord.MaxSfb], isShort ? _shortBands : _longBands)] * (isShort ? 8 : 1);
            units += (long)OverlapUnits * _lines;
            units += (long)DequantizeUnits * coded;
            units += (long)(isShort ? ShortTransformUnits : LongTransformUnits) * _lines;
            units += (long)OddFactorUnits * OddFactor(isShort ? _shortLines : _lines) * _lines;
            if (slot[BlockRecord.Kind] is BlockRecord.KindPairFirst or BlockRecord.KindPairSecond)
            {
                units += (long)StereoUnits * coded;
                if (slot[BlockRecord.Kind] == BlockRecord.KindPairFirst && slot[BlockRecord.MsMask] == 3)
                {
                    units += (long)ComplexPredictionUnits * _lines;
                }
            }

            if ((slot[BlockRecord.UsacNoise] & (1 << 16)) != 0)
            {
                units += (long)NoiseUnits * _lines;
            }

            if ((slot[BlockRecord.Flags] & BlockRecord.FlagTns) != 0)
            {
                int filters = Math.Min(slot[BlockRecord.TnsFilters], BlockRecord.TnsMaxFilters);
                for (int f = 0; f < filters; f++)
                {
                    units += (long)Math.Min(slot[BlockRecord.Tns + (f * BlockRecord.TnsFilterInts) + 2], BlockRecord.TnsMaxCoefficients) * (isShort ? _shortLines : _lines);
                }
            }
        }

        if (_isSbr)
        {
            units += SbrWork(record, slots, primes);
        }

        _context.AddWork(units);
    }

    // eSBR: 400 per output sample of every channel of an element that has SBR, 600 more where its configuration has harmonic SBR (the transposer runs in every frame, whatever the patching mode, because its filter banks carry state; UsacTransposerTests measures the costliest pass of any header), and twice that again at a header, the first unit and the first after a gap, where the reset runs it over the two frames before, and 20 per output sample more for each channel that uses inter-TES (docs/design/usac.md, "Cost and memory").
    private long SbrWork(ReadOnlySpan<int> record, int slots, bool primes)
    {
        long units = 0;
        int sbrSlots = record[BlockRecord.SbrSlots];
        for (int e = 0; e < _elementWidth.Length; e++)
        {
            if (_elementWidth[e] != 0)
            {
                long samples = (long)_outputLines * _elementWidth[e] * (primes ? Math.Max(1, CountUnits(record, slots)) : 1);
                units += SbrUnits * samples;
                if (_mps[e] is not null)
                {
                    units += (long)(MpsUnits + (_mps[e]!.IsFollowingPhases ? MpsPhaseUnits : 0)) * 2 * _outputLines * (primes ? Math.Max(1, CountUnits(record, slots)) : 1);
                }
                if (_setup.Elements[e].HarmonicSbr)
                {
                    units += HarmonicUnits * samples;
                }
            }
        }

        for (int s = 0; s < sbrSlots; s++)
        {
            ReadOnlySpan<int> slot = record.Slice((slots + s) * BlockRecord.Stride, BlockRecord.Stride);
            if ((slot[SbrRecord.Unit] != 0 && !primes) || slot[SbrRecord.IsUsac] != 1)
            {
                continue;
            }

            int channels = slot[SbrRecord.Pair] == 1 ? 2 : 1;
            int element = slot[SbrRecord.Element];
            if (element < _setup.Elements.Count && _setup.Elements[element].HarmonicSbr && TablesChange(element, slot))
            {
                // A change of the tables (or the first unit, or the first after a gap) is a reset, which runs the transposer twice more over the frames before (libxaac's ixheaacd_sbr_dec_reset).
                units += (long)PrimingPasses * HarmonicUnits * _outputLines * channels;
            }

            for (int c = 0; c < channels; c++)
            {
                ReadOnlySpan<int> frame = slot.Slice(SbrRecord.FirstChannel + (c * SbrRecord.ChannelStride), SbrRecord.ChannelStride);
                if (frame[SbrRecord.IsPvc] != 0)
                {
                    units += (long)PvcUnits * _outputLines;
                    continue;
                }

                for (int k = 0; k < frame[SbrRecord.EnvelopeCount] && k < SbrRecord.MaxUsacEnvelopes; k++)
                {
                    if (frame[SbrRecord.InterTes + k] > 1)
                    {
                        units += (long)InterTesUnits * _outputLines;
                        break;
                    }
                }
            }
        }

        if (sbrSlots > 0)
        {
            _primeNext = false;
        }

        return units;
    }

    // Whether the slot's header gives other frequency tables than the element's last (SbrElement.UpdateHeader resets only then), or the state starts again.
    private bool TablesChange(int element, ReadOnlySpan<int> slot)
    {
        int[] key = _chargedTables[element] ??= new int[6];
        bool changed = _primeNext;
        ReadOnlySpan<int> now = slot.Slice(SbrRecord.StartFrequency, 6);
        if (!changed && !now.SequenceEqual(key))
        {
            changed = true;
        }

        now.CopyTo(key);
        return changed;
    }

    // How many units the access unit holds (the audio pre-roll's and its own).
    private int CountUnits(ReadOnlySpan<int> record, int slots)
    {
        int units = 0;
        int last = -1;
        for (int s = 0; s < slots; s++)
        {
            int unit = record[(s * BlockRecord.Stride) + BlockRecord.UsacUnit];
            if (unit != last)
            {
                units++;
                last = unit;
            }
        }

        return units;
    }

    // The odd factor of the FFT length of a transform of lines coefficients (3 for 768 and 96, 0 for 1,024 and 128), which InverseMdct combines by direct sums.
    private static int OddFactor(int lines)
    {
        int half = lines / 2;
        int odd = half / (half & -half);
        return odd > 1 ? odd : 0;
    }

    // One access unit's channel streams, from slot first on, in the order of the elements.
    private void DecodeUnit(ReadOnlySpan<int> record, int first, int unit, bool failsChecksum)
    {
        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice((first + ch) * BlockRecord.Stride, BlockRecord.Stride);
            _isLpd[ch] = slot[BlockRecord.UsacCoreMode] != 0;
            _changesAfterWithheld |= unit == 0 && _isLpd[ch] != _prevLpd[ch] && _wasWithheld;
            if (_isLpd[ch])
            {
                continue;
            }

            int coded = slot[BlockRecord.WindowSequence];
            _sequence[ch] = ch > 0 && slot[BlockRecord.Kind] == BlockRecord.KindPairSecond && (slot[BlockRecord.Flags] & BlockRecord.FlagCommonWindow) != 0 && !_isLpd[ch - 1] ? _sequence[ch - 1] : SelectSequence(coded, _lastSequence[ch]);
            Dequantize(ch, slot);
        }

        for (int ch = 0; ch < _channels; ch++)
        {
            if (_isLpd[ch])
            {
                continue;
            }

            ReadOnlySpan<int> slot = record.Slice((first + ch) * BlockRecord.Stride, BlockRecord.Stride);
            int kind = slot[BlockRecord.Kind];
            if (kind == BlockRecord.KindPairFirst && ch + 1 < _channels && !_isLpd[ch + 1])
            {
                ReadOnlySpan<int> second = record.Slice((first + ch + 1) * BlockRecord.Stride, BlockRecord.Stride);
                Pair(ch, slot, second);
                ch++;
            }
            else if (kind != BlockRecord.KindLfe && (slot[BlockRecord.Flags] & BlockRecord.FlagTns) != 0)
            {
                TemporalNoiseShaping(_spectrum[ch], slot);
            }
        }

        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice((first + ch) * BlockRecord.Stride, BlockRecord.Stride);
            bool wasLpd = _prevLpd[ch];
            bool isTainted;
            if (_isLpd[ch])
            {
                isTainted = DecodeLpdChannel(ch, slot);
                _lastSequence[ch] = 2;
                _previousShape[ch] = 0;
                _prevLpd[ch] = true;
            }
            else
            {
                _isThresholdLost[ch] = false;
                Synthesize(ch, slot);

                // The frame takes its first samples from the tail of the linear prediction core before it: those that lag out of a tainted frame are tainted.
                isTainted = _lpd[ch]?.Skip(_lines) == true && wasLpd;
                _lastSequence[ch] = _sequence[ch];
                _previousShape[ch] = slot[BlockRecord.WindowShape] & 1;
                _prevLpd[ch] = false;
            }

            _isTailLost[ch] = false;
            _isAtStart[ch] = false;
            bool isFromStartUp = _lpd[ch]?.IsFromStartUp == true;
            _isUnitStartTainted |= isTainted && isFromStartUp;
            bool isFromFailure = _lpd[ch]?.IsFromFailure == true;
            _isUnitGapTainted |= isTainted && !isFromStartUp && !isFromFailure;
            _isUnitFailTainted |= isTainted && !isFromStartUp && isFromFailure;
            if (unit != 0)
            {
                _preTaint[ch] = NextPreTaint(_isLpd[ch], _preTaint[ch], isTainted);
                continue;
            }

            if (_preTaint[ch])
            {
                _preTaint[ch] = false;
                _isPreTainted |= !isFromStartUp;
                _isStartPreTainted |= isFromStartUp;
                isTainted = true;
            }

            _isStartUpTainted |= isTainted && isFromStartUp;
            _isLpdTainted |= isTainted && !isFromStartUp && !isFromFailure;
            _isLpdFailTainted |= isTainted && !isFromStartUp && isFromFailure;
        }

        if (_isSbr)
        {
            RunSbr(record, unit, failsChecksum);
            if (unit == 0)
            {
                _isStartUpTainted |= _sbrStartLeak > 0;
                _isLpdTainted |= _sbrGapLeak > 0;
                _isLpdFailTainted |= _sbrFailLeak > 0;
            }

            _sbrStartLeak = _isUnitStartTainted ? LeakUnits : Math.Max(0, _sbrStartLeak - 1);
            _sbrGapLeak = _isUnitGapTainted ? LeakUnits : Math.Max(0, _sbrGapLeak - 1);
            _sbrFailLeak = _isUnitFailTainted ? LeakUnits : Math.Max(0, _sbrFailLeak - 1);
        }

        _isUnitStartTainted = false;
        _isUnitGapTainted = false;
        _isUnitFailTainted = false;
    }

    // The SBR stage of every element of the unit: the high band from the core's samples and the element's SBR data of this unit, and the 64-band synthesis to twice the core's rate.
    private void RunSbr(ReadOnlySpan<int> record, int unit, bool failsChecksum)
    {
        int channelSlots = record[BlockRecord.Slots];
        int sbrSlots = record[BlockRecord.SbrSlots];
        for (int e = 0; e < _sbrElements.Length; e++)
        {
            int width = _elementWidth[e];
            UsacElementLayout layout = _setup.Elements[e];
            if (width == 0)
            {
                continue;
            }

            // libxaac's harmonic flag is stream-wide (ixheaacd_create.c ORs it over the elements, ixheaacd_sbrdecoder.c copies it to every SBR channel), so an LFE element, which has no SbrConfig of its own, is delayed like the others.
            bool isMps = _mps[e] is not null;
            bool isUpmixFirst = isMps && layout.StereoConfigIndex == 3;
            SbrElement element = _sbrElements[e] ??= new SbrElement(_setup.SbrSampleRate, _lines, false, false, true, layout.Kind == "LFE" ? _isHarmonic : layout.HarmonicSbr, _setup.SbrRatioIndex switch { 1 => 16, 2 => 24, _ => 32 }) { ForComparison = ForComparison };
            element.Configure(isMps && !isUpmixFirst ? 1 : width);
            element.Regroup = isMps && !isUpmixFirst;
            ReadOnlySpan<int> slot = default;
            for (int s = 0; s < sbrSlots; s++)
            {
                ReadOnlySpan<int> candidate = record.Slice((channelSlots + s) * BlockRecord.Stride, BlockRecord.Stride);
                if (candidate[SbrRecord.Unit] == unit && candidate[SbrRecord.Element] == e)
                {
                    slot = candidate;
                    break;
                }
            }

            if (isMps && width == 2 && layout.Mps is { HasPseudoLr: true })
            {
                RotatePseudoLr(_elementFirst[e]);
            }

            int sbrChannels = SbrChannels(e);
            if (sbrChannels > 0 && !failsChecksum && !slot.IsEmpty && slot[SbrRecord.Valid] == 1)
            {
                _isXoverVarying |= _xover[e] >= 0 && _xover[e] != slot[SbrRecord.XoverBand];
                _xover[e] = slot[SbrRecord.XoverBand];
            }

            if (sbrChannels > 0 && IsSbrHeaderDoubtful(e, slot, failsChecksum) && !failsChecksum)
            {
                // As after the failed unit itself, for as long as its header is in force.
                _headerSettle = SettleUnits + 1;
                Array.Fill(_sbrPending[e], true, 0, sbrChannels);
            }

            if (isUpmixFirst)
            {
                RunUpmixFirst(record, unit, e, element, slot, failsChecksum);
                SettleEnvelope(e, element, slot, sbrChannels, failsChecksum);
                continue;
            }

            ProcessSbr(e, element, slot);
            SettleChirp(element, failsChecksum);
            SettleEnvelope(e, element, slot, sbrChannels, failsChecksum);
            if (isMps)
            {
                RunMps(record, unit, e, element, width == 2);
                continue;
            }

            for (int c = 0; c < width; c++)
            {
                element.Synthesize(c, element.Real(c), element.Imaginary(c), _sbrPlanar.AsSpan((_outFirst[e] + c) * _outputLines, _outputLines));
            }
        }
    }

    // The channels of the element whose SBR data the unit codes: none for an LFE element and an element without channels, one for a single channel element and for MPEG Surround 2-1-2
    // with stereoConfigIndex 1 and 2 (the SBR stage runs before the upmix), two for a pair and for stereoConfigIndex 3.
    private int SbrChannels(int e)
    {
        int width = _elementWidth[e];
        UsacElementLayout layout = _setup.Elements[e];
        return width == 0 || layout.Kind == "LFE" ? 0 : _mps[e] is not null && layout.StereoConfigIndex != 3 ? 1 : Math.Min(width, 2);
    }

    // An element that had no SBR data before a gap, which need not exist then, is one whose chirp factors before are not known until it has run with data.
    private void ProcessSbr(int e, SbrElement element, ReadOnlySpan<int> slot, UsacMpsDecoder? mps = null)
    {
        if (_isChirpAwaited[e])
        {
            element.ForgetChirp(false);
        }

        element.Process(_planar, _elementFirst[e], _lines, slot, mps);
        _isChirpAwaited[e] &= !element.IsActive;
    }

    // This unit and the one after it, which the filter banks' histories reach, are left out while the chirp factors may differ.
    private void SettleChirp(SbrElement element, bool failsChecksum)
    {
        if (failsChecksum)
        {
            element.ForgetChirp(true);
        }
        else if (element.IsChirpUnsettled && element.IsChirpUnsettledByFailure)
        {
            _headerSettle = Math.Max(_headerSettle, 2);
        }
        else if (element.IsChirpUnsettled)
        {
            _chirpSettle = 2;
        }

        // High band samples of before the damage, which the crossover has uncovered again (PVC).
        if (!failsChecksum && element.IsTailDoubtful)
        {
            if (element.IsTailDoubtfulByFailure)
            {
                _headerSettle = Math.Max(_headerSettle, 2);
            }
            else
            {
                _chirpSettle = 2;
            }
        }
    }

    private bool IsSbrHeaderDoubtful(int e, ReadOnlySpan<int> slot, bool failsChecksum)
    {
        scoped ReadOnlySpan<int> header = default;
        scoped ReadOnlySpan<int> info = default;
        Span<int> pair = stackalloc int[2];
        Span<int> rest = stackalloc int[SbrRecord.SmoothingMode - SbrRecord.AmpRes + 1];
        int stated = slot.IsEmpty ? 0 : slot[SbrRecord.HasHeader];
        if (!slot.IsEmpty && slot[SbrRecord.Valid] == 1)
        {
            slot[SbrRecord.AmpRes..(SbrRecord.SmoothingMode + 1)].CopyTo(rest);
            (pair[0], pair[1]) = (slot[SbrRecord.AmpRes], slot[SbrRecord.XoverBand]);
            (rest[0], rest[SbrRecord.XoverBand - SbrRecord.AmpRes]) = (0, 0);
            header = rest;
            info = pair;
        }

        bool headerDoubt = _sbrHeader[e].Read(header, stated == SbrRecord.FullHeader, failsChecksum);
        return _sbrInfo[e].Read(info, stated != 0, failsChecksum) || headerDoubt;
    }

    // Before the frame's samples are taken or left out: a frame that adds to envelope values in doubt is waited out, as after a gap.
    private void WaitForEnvelopes(ReadOnlySpan<int> record)
    {
        for (int s = 0; s < record[BlockRecord.SbrSlots]; s++)
        {
            ReadOnlySpan<int> slot = record.Slice((record[BlockRecord.Slots] + s) * BlockRecord.Stride, BlockRecord.Stride);
            int e = slot[SbrRecord.Element];
            if (e >= _isEnvelopeUnknown.Length)
            {
                // A damaged pre-roll can state a configuration with more elements than the one the decoder was set up for.
                continue;
            }

            for (int c = 0; slot[SbrRecord.Unit] == 0 && c < (slot[SbrRecord.Pair] == 1 ? 2 : 1); c++)
            {
                if (_isEnvelopeUnknown[e][c] && SbrElement.CodesEnvelopeAlongTime(slot, c) is { } isAlongTime)
                {
                    _isEnvelopeUnknown[e][c] = false;
                    _sbrPending[e][c] |= isAlongTime;
                }
            }
        }
    }

    private void SettleEnvelope(int e, SbrElement element, ReadOnlySpan<int> slot, int channels, bool failsChecksum)
    {
        for (int c = 0; c < channels && c < 2; c++)
        {
            bool isPvc = !slot.IsEmpty && slot[SbrRecord.Valid] == 1 && slot[SbrRecord.FirstChannel + (c * SbrRecord.ChannelStride) + SbrRecord.IsPvc] != 0;
            if (_sbrPending[e][c] && SbrElement.CodesAcrossFrequency(element.IsActive, slot, c, true))
            {
                _sbrPending[e][c] = false;
                _isEnvelopeUnknown[e][c] = isPvc;
                // The banks' and the generator's histories still hold the wrong units, from the unit that states the values again, not from the gap.
                _sbrSettle = SettleUnits + 1;
            }

            _isEnvelopeUnknown[e][c] |= failsChecksum && _setup.Elements[e].Pvc;
        }
    }

    // bsPseudoLr: the core's two channels are the sum and the difference of downmix and residual over the square root of two (libxaac's ixheaacd_ms_processing).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void RotatePseudoLr(int first)
    {
        Span<float> a = _planar.AsSpan(first * _lines, _lines);
        Span<float> b = _planar.AsSpan((first + 1) * _lines, _lines);
        for (int i = 0; i < a.Length; i++)
        {
            float sum = (a[i] + b[i]) * 0.7071067812f;
            float difference = (a[i] - b[i]) * 0.7071067812f;
            a[i] = sum;
            b[i] = difference;
        }
    }

    private ReadOnlySpan<int> FindMps(ReadOnlySpan<int> record, int unit, int e)
    {
        int channelSlots = record[BlockRecord.Slots];
        int mpsSlots = record[BlockRecord.MpsSlots];
        int first = channelSlots + record[BlockRecord.SbrSlots];
        ReadOnlySpan<int> slot = default;
        for (int s = 0; s < mpsSlots; s++)
        {
            ReadOnlySpan<int> candidate = record.Slice((first + s) * BlockRecord.Stride, BlockRecord.Stride);
            if (candidate[MpsRecord.Unit] == unit && candidate[MpsRecord.Element] == e)
            {
                slot = candidate;
                break;
            }
        }

        if (slot.IsEmpty || slot[MpsRecord.Valid] != 1)
        {
            _lostBefore = true;
            throw new InvalidDataException("The access unit's MPEG Surround data is missing or damaged");
        }

        _mpsGap[e].Read(slot, _mps[e]!);
        _mpsFail[e].Read(slot, _mps[e]!);
        return slot;
    }

    // isBehindSbr: the upmix's input is SBR's output, not the core's (stereoConfigIndex 3).
    private void StepMps(int e, bool isBehindSbr)
    {
        bool isGapSettling = isBehindSbr && (_sbrSettle > 0 || _chirpSettle > 0 || Array.IndexOf(_sbrPending[e], true) >= 0);
        _isMpsAfterGap[e] = _mpsGap[e].Step(_outputLines / 64, _mps[e]!, isGapSettling);
        _isMpsAfterFail[e] = _mpsFail[e].Step(_outputLines / 64, _mps[e]!, isBehindSbr && _headerSettle > 0);
    }

    // stereoConfigIndex 3: both core channels (downmix and residual, or the pseudo left/right pair) go through the analysis alone, the upmix makes the two channels' QMF domains, and the
    // high band of each is made from its upmixed low band with the pair's SBR data (ixheaacd_sbr_dec_from_mps).
    private void RunUpmixFirst(ReadOnlySpan<int> record, int unit, int e, SbrElement element, ReadOnlySpan<int> sbrSlot, bool failsChecksum)
    {
        ReadOnlySpan<int> slot = FindMps(record, unit, e);
        element.AnalyzeForUpmix(_planar, _elementFirst[e], _lines, _upmixRe, _upmixIm);
        int bands = element.Bands;
        UsacMpsDecoder mps = _mps[e]!;
        try
        {
            mps.Process(slot, _upmixRe[0], _upmixIm[0], bands, _upmixRe[1], _upmixIm[1], _setup.Elements[e].Mps is { ResidualBands: > 0 } ? bands : 0);
        }
        catch (InvalidDataException)
        {
            _lostBefore = true;
            throw;
        }

        StepMps(e, false);
        ProcessSbr(e, element, sbrSlot, mps);
        SettleChirp(element, failsChecksum);
        for (int c = 0; c < 2; c++)
        {
            mps.SynthesizeSamples(c, element.Real(c), element.Imaginary(c), _sbrPlanar.AsSpan((_outFirst[e] + c) * _outputLines, _outputLines));
        }
    }

    // MPEG Surround 2-1-2 of a channel pair element: the QMF domain of the downmix (and of the residual) becomes the two channels'.
    private void RunMps(ReadOnlySpan<int> record, int unit, int e, SbrElement element, bool hasResidual)
    {
        ReadOnlySpan<int> slot = FindMps(record, unit, e);
        int bands1 = 0;
        if (hasResidual && _setup.Elements[e].Mps is { ResidualBands: > 0 })
        {
            element.AnalyzeResidual(_planar, _elementFirst[e] + 1, _lines, _mpsResidualRe, _mpsResidualIm);
            bands1 = 32;
        }

        UsacMpsDecoder mps = _mps[e]!;
        try
        {
            mps.Process(slot, element.Real(0), element.Imaginary(0), element.K2, _mpsResidualRe, _mpsResidualIm, bands1);
        }
        catch (InvalidDataException)
        {
            _lostBefore = true;
            throw;
        }

        StepMps(e, _isSbr);
        for (int c = 0; c < 2; c++)
        {
            mps.SynthesizeSamples(c, _sbrPlanar.AsSpan((_outFirst[e] + c) * _outputLines, _outputLines));
        }
    }

    // The taint a pre-roll frame hands to the first unit: a frame of the frequency domain core ends it, however tainted the lagged samples it took were, since they are in its own discarded output.
    internal static bool NextPreTaint(bool isLpd, bool kept, bool isTainted) => isLpd && (kept | isTainted);

    // One channel stream of the linear prediction domain core: its samples (the frame lags by half its length), in full scale.
    // Whether the samples it delivers depend on a filter that was not known.
    private bool DecodeLpdChannel(int ch, ReadOnlySpan<int> slot)
    {
        UsacLpd lpd = _lpd[ch] ??= new UsacLpd(_lines, _config.SampleRate);
        Span<float> output = _planar.AsSpan(ch * _lines, _lines);
        if (_isThresholdLost[ch])
        {
            _isThresholdLost[ch] = false;
            lpd.Distrust();
        }

        // The unit after a gap starts from no tail: what was before it may have been of either core.
        if (_isTailLost[ch] && !_prevLpd[ch])
        {
            lpd.LoseTail();
        }

        // The trial decoders are built at the first loss that leaves the core something to end, so a stream without damage pays nothing for them.
        bool isAtStart = _isAtStart[ch] || lpd.IsFromStartUp;
        bool isDistrusted = lpd.TakeDistrusted();
        UsacLpdTrial? trial = _lpdTrials[ch];
        if (trial is null && isDistrusted && !isAtStart)
        {
            _context.AddTrialWork((long)TwinSpan.Twins * LpdTrialSetupUnits * _lines);
            trial = _lpdTrials[ch] = new UsacLpdTrial(_lines, _config.SampleRate);
        }

        bool isTried = trial?.Prepare(lpd, isDistrusted, isAtStart, _fail.IsUntrusted, _prevLpd[ch]) == true;
        uint seed = _seed[ch];
        lpd.Decode(slot, ref _seed[ch], _prevLpd[ch], _tail[ch], _lastSequence[ch] == 2, output, _isAtStart[ch]);
        for (int i = 0; i < output.Length; i++)
        {
            output[i] *= 1f / 32768f;
        }

        if (isTried)
        {
            _context.AddTrialWork(TwinSpan.Twins * LpdWork(slot));
            output.CopyTo(_lpdWritten);
            trial!.Compare(slot, seed, _prevLpd[ch], _tail[ch], _lastSequence[ch] == 2, _lpdWritten);
        }

        if (lpd.IsGainUnknown)
        {
            _gainSpan = _gainUnits;
        }

        return lpd.IsTainted;
    }

    // The first frame of the frequency domain core after the linear prediction domain core (ixheaacd_windowing_long2 and long3, short1 and short2): the window of the transition has 2 * lfac samples, the
    // samples of the core that were not yet delivered take the place of the overlap of the frame before, windowed with the slope down, or (after an ACELP frame, which has aliasing cancellation data) the
    // frame's own samples come in from the middle of the slope with the cancellation added; then the bass postfilter over the first samples. A coded only-long or long-start window after an LPD unit takes this
    // path as the stop window does; libxaac's ixheaacd_windowing_long1 has its own path for them, which a conforming encoder never needs (it sends a stop or stop-start window there).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void AfterLpd(int ch, ReadOnlySpan<int> slot, int sequence, Span<float> block, Span<float> output)
    {
        UsacLpd lpd = _lpd[ch]!;
        bool isShort = sequence == 2;
        int lfac = isShort ? _lines / 16 : _lines / 8;
        int flat = (_lines - (2 * lfac)) / 2;
        int transition = 2 * lfac;
        float[] slope = isShort ? _lpdShortSlope : _lpdSlope;
        float[] overlap = _lpdOverlap;
        lpd.FillOverlap(overlap);
        for (int n = 0; n < _lines; n++)
        {
            overlap[n] *= 1f / 32768f;
        }

        if (!isShort)
        {
            for (int n = 0; n < flat; n++)
            {
                block[n] = 0f;
            }

            for (int n = 0; n < transition; n++)
            {
                block[flat + n] = _raw[flat + n] * slope[n];
            }

            for (int n = flat + transition; n < _lines; n++)
            {
                block[n] = _raw[n];
            }
        }

        if (slot[BlockRecord.FacPresent] != 0)
        {
            float[] fac = _lpdFac;
            lpd.FacForFrequencyDomain(slot, lfac, fac);
            for (int n = 0; n < _lines; n++)
            {
                float value = n < flat + lfac ? overlap[n] : block[n];
                if (n >= flat + lfac && n < flat + (3 * lfac))
                {
                    value += fac[n - flat - lfac] * (1f / 32768f);
                }

                output[n] = value;
            }
        }
        else
        {
            for (int n = 0; n < _lines; n++)
            {
                float window = n < flat ? 1f : n < flat + transition ? slope[transition - 1 - (n - flat)] : 0f;
                output[n] = (overlap[n] * window) + block[n];
            }
        }

        for (int n = 0; n < _lines; n++)
        {
            output[n] *= 32768f;
        }

        lpd.PostfilterFrequencyDomain(output, isShort);
        for (int n = 0; n < _lines; n++)
        {
            output[n] *= 1f / 32768f;
        }
    }

    // ixheaacd_win_seq_select: a long start window after a short or start window is the stop-start window.
    private static int SelectSequence(int coded, int last) => coded == 1 && last is 1 or 2 or StopStart ? StopStart : coded;

    // A pair of channel streams (ixheaacd_core_coder_data): the downmix of the previous frame for complex prediction, TNS before or after the stereo tools, and the stereo tool.
    private void Pair(int ch, ReadOnlySpan<int> first, ReadOnlySpan<int> second)
    {
        PreviousDownmix(ch, first);
        bool onLeftRight = (first[BlockRecord.UsacStereo] & BlockRecord.UsacFlagTnsOnLeftRight) != 0;
        int mask = first[BlockRecord.MsMask];
        bool isShort = first[BlockRecord.WindowSequence] == 2;
        int bins = isShort ? _shortLines : _lines;
        int offset = _lines - bins;
        float[] savedLeft = _saved[ch];
        float[] savedRight = _saved[ch + 1];

        if (!onLeftRight)
        {
            ApplyTns(ch, first);
            ApplyTns(ch + 1, second);
        }

        _usesPrevious = false;
        _isComplex = false;
        if (mask == 3)
        {
            ComplexPrediction(ch, first, second);
        }
        else if (mask > 0)
        {
            MidSide(ch, first, second);
        }

        if (onLeftRight)
        {
            ApplyTns(ch, first);
            ApplyTns(ch + 1, second);
        }

        bool differs = mask == 3 && (first[BlockRecord.UsacStereo] & BlockRecord.UsacFlagDeltaTime) != 0;
        _isAlphaLost[ch] &= differs;
        _isAlphaFailed[ch] &= differs;
        _isSavedLost[ch] = _isAlphaLost[ch] || (_isComplex && _isShapeLost) || (_usesPrevious && _isSavedLost[ch]);
        _isSavedFailed[ch] = _isAlphaFailed[ch] || (_isComplex && _isShapeFailed) || (_usesPrevious && _isSavedFailed[ch]);

        // This unit's overlap carries a wrong spectrum into the next one.
        _predictionGapSpan = _isSavedLost[ch] ? 2 : _predictionGapSpan;
        _predictionFailSpan = _isSavedFailed[ch] ? 2 : _predictionFailSpan;

        _spectrum[ch].AsSpan(offset, bins).CopyTo(savedLeft.AsSpan(offset, bins));
        _spectrum[ch + 1].AsSpan(offset, bins).CopyTo(savedRight.AsSpan(offset, bins));
    }

    // The previous frame's downmix, with the current frame's prediction direction (ixheaacd_cplx_prev_mdct_dmx).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void PreviousDownmix(int ch, ReadOnlySpan<int> first)
    {
        int bins = first[BlockRecord.WindowSequence] == 2 ? _shortLines : _lines;
        float factor = (first[BlockRecord.UsacStereo] & BlockRecord.UsacFlagPredictionDirection) != 0 ? -1f : 1f;
        int offset = _lines - bins;
        float[] savedLeft = _saved[ch];
        float[] savedRight = _saved[ch + 1];
        for (int i = 0; i < bins; i++)
        {
            _dmxPrevious[i] = (savedLeft[offset + i] + (factor * savedRight[offset + i])) * 0.5f;
        }
    }

    private void ApplyTns(int ch, ReadOnlySpan<int> slot)
    {
        if ((slot[BlockRecord.Flags] & BlockRecord.FlagTns) != 0)
        {
            TemporalNoiseShaping(_spectrum[ch], slot);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Dequantize(int ch, ReadOnlySpan<int> slot)
    {
        float[] spectrum = _spectrum[ch];
        Array.Clear(spectrum);
        bool isShort = slot[BlockRecord.WindowSequence] == 2;
        int maxSfb = Math.Min(slot[BlockRecord.MaxSfb], isShort ? _shortBands : _longBands);
        ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
        int lineLength = isShort ? _shortLines : _lines;
        int noise = slot[BlockRecord.UsacNoise];
        bool isFilling = (noise & (1 << 16)) != 0;
        int level = noise & 0xFF;
        int noiseOffset = (noise >> 8) & 0xFF;
        float noiseAmplitude = !ForComparison && level > 0 && level < NoiseLevels.Length ? NoiseLevels[level] : 0f;
        int fillStart = _lines == 768 ? (isShort ? 15 : 120) : (isShort ? 20 : 160);
        ReadOnlySpan<int> values = slot.Slice(BlockRecord.Spectrum, 1024);
        int groups = isShort ? slot[BlockRecord.Groups] : 1;
        int lengths = slot[BlockRecord.GroupLengths];
        uint seed = _seed[ch];
        int window = 0;
        for (int g = 0; g < groups; g++)
        {
            int length = isShort ? (lengths >> (4 * g)) & 15 : 1;
            for (int sfb = 0; sfb < maxSfb; sfb++)
            {
                int start = offsets[sfb];
                int end = offsets[sfb + 1];
                int factor = slot[BlockRecord.ScaleFactors + (g * 64) + sfb];
                if (isFilling)
                {
                    bool isZero = true;
                    for (int w = 0; w < length && isZero; w++)
                    {
                        int baseIndex = (window + w) * lineLength;
                        for (int k = start; k < end; k++)
                        {
                            if (values[baseIndex + k] != 0)
                            {
                                isZero = false;
                                break;
                            }
                        }
                    }

                    if (isZero)
                    {
                        factor += noiseOffset - 16;
                    }
                }

                float gain = Tables.Gain[Math.Clamp(factor, 0, 255)];
                float fill = noiseAmplitude * gain;
                bool fills = isFilling && start >= fillStart;
                for (int w = 0; w < length; w++)
                {
                    int baseIndex = (window + w) * lineLength;
                    for (int k = start; k < end; k++)
                    {
                        int value = values[baseIndex + k];
                        if (value == 0)
                        {
                            if (fills)
                            {
                                seed = unchecked((seed * 69069) + 5);
                                spectrum[baseIndex + k] = !FillsWithoutSigns && (seed & 0x10000) != 0 ? -fill : fill;
                            }

                            continue;
                        }

                        float magnitude = Tables.Pow43[Math.Min(Math.Abs(value), Tables.MaxQuantized)] * gain;
                        spectrum[baseIndex + k] = value < 0 ? -magnitude : magnitude;
                    }
                }
            }

            window += length;
        }

        _seed[ch] = seed;
    }

    // Mid/side stereo over the bands the mask flags, up to the larger max_sfb of the pair (ixheaacd_ms_stereo).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void MidSide(int ch, ReadOnlySpan<int> first, ReadOnlySpan<int> second)
    {
        bool isShort = first[BlockRecord.WindowSequence] == 2;
        ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
        int bands = Math.Min(Math.Max(first[BlockRecord.MaxSfb], second[BlockRecord.MaxSfb]), isShort ? _shortBands : _longBands);
        int lineLength = isShort ? _shortLines : _lines;
        int groups = isShort ? first[BlockRecord.Groups] : 1;
        int lengths = first[BlockRecord.GroupLengths];
        ReadOnlySpan<int> flags = first.Slice(BlockRecord.MidSide, 512);
        float[] left = _spectrum[ch];
        float[] right = _spectrum[ch + 1];
        int window = 0;
        for (int g = 0; g < groups; g++)
        {
            int length = isShort ? (lengths >> (4 * g)) & 15 : 1;
            for (int w = 0; w < length; w++)
            {
                int baseIndex = (window + w) * lineLength;
                for (int sfb = 0; sfb < bands; sfb++)
                {
                    if (flags[(g * 64) + sfb] == 0)
                    {
                        continue;
                    }

                    for (int k = baseIndex + offsets[sfb]; k < baseIndex + offsets[sfb + 1]; k++)
                    {
                        float mid = left[k];
                        float side = right[k];
                        left[k] = mid + side;
                        right[k] = mid - side;
                    }
                }
            }

            window += length;
        }
    }

    // Complex prediction stereo (ixheaacd_cplx_pred_upmixing): the downmix of the predicted bands is the first channel, whose MDST is estimated from its MDCT (and the previous frame's), and the
    // residual of the second channel gets the predicted part added before the upmix.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ComplexPrediction(int ch, ReadOnlySpan<int> first, ReadOnlySpan<int> second)
    {
        _ = second;
        int sequence = _sequence[ch];
        bool isShort = first[BlockRecord.WindowSequence] == 2;
        ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
        int bands = isShort ? _shortBands : _longBands;
        int bins = isShort ? _shortLines : _lines;
        int groups = isShort ? first[BlockRecord.Groups] : 1;
        int lengths = first[BlockRecord.GroupLengths];
        int stereo = first[BlockRecord.UsacStereo];
        float factor = (stereo & BlockRecord.UsacFlagPredictionDirection) != 0 ? -1f : 1f;
        bool isComplex = (stereo & BlockRecord.UsacFlagComplexCoefficients) != 0;
        bool usesPrevious = (stereo & BlockRecord.UsacFlagPreviousFrame) != 0;
        _usesPrevious = isComplex && usesPrevious;
        _isComplex = isComplex;
        ReadOnlySpan<int> used = first.Slice(BlockRecord.MidSide, 512);
        ReadOnlySpan<int> alphas = first.Slice(BlockRecord.Codebooks, 512);
        float[] left = _spectrum[ch];
        float[] right = _spectrum[ch + 1];
        int windows = isShort ? 8 : 1;
        int window = 0;
        for (int g = 0; g < groups; g++)
        {
            int length = isShort ? (lengths >> (4 * g)) & 15 : 1;
            for (int w = 0; w < length; w++)
            {
                int baseIndex = (window + w) * bins;
                for (int sfb = 0; sfb < bands; sfb++)
                {
                    bool isUsed = used[(g * 64) + sfb] != 0 && sfb < first[BlockRecord.UsacMaxSfbSte];
                    for (int k = baseIndex + offsets[sfb]; k < baseIndex + offsets[sfb + 1]; k++)
                    {
                        _dmxRe[k] = isUsed ? left[k] : (left[k] + (factor * right[k])) * 0.5f;
                    }
                }
            }

            window += length;
        }

        Array.Clear(_dmxIm, 0, windows * bins);
        int previousShape = _previousShape[ch];
        int shape = first[BlockRecord.WindowShape] & 1;
        if (isComplex)
        {
            short[] current = sequence switch
            {
                0 or 2 => CurrentLongShort[previousShape][shape],
                1 => CurrentStart[previousShape][shape],
                3 => CurrentStop[previousShape][shape],
                _ => CurrentStopStart[previousShape][shape],
            };
            short[] previous = sequence is 0 or 1 or 2 ? PreviousStart[previousShape] : PreviousStop[previousShape];
            for (int w = 0; w < windows; w++)
            {
                FilterAndAdd(_dmxRe.AsSpan(w * bins, bins), current, _dmxIm.AsSpan(w * bins, bins), 1f, 1f);
                if (w > 0)
                {
                    FilterAndAdd(_dmxRe.AsSpan((w - 1) * bins, bins), previous, _dmxIm.AsSpan(w * bins, bins), -1f, 1f);
                }
                else if (usesPrevious)
                {
                    FilterAndAdd(_dmxPrevious.AsSpan(0, bins), previous, _dmxIm.AsSpan(0, bins), -1f, 1f);
                }
            }
        }

        window = 0;
        for (int g = 0; g < groups; g++)
        {
            int length = isShort ? (lengths >> (4 * g)) & 15 : 1;
            for (int w = 0; w < length; w++)
            {
                int baseIndex = (window + w) * bins;
                for (int sfb = 0; sfb < Math.Min(bands, first[BlockRecord.UsacMaxSfbSte]); sfb++)
                {
                    if (used[(g * 64) + sfb] == 0)
                    {
                        continue;
                    }

                    float alphaRe = alphas[(g * 64) + sfb] * 0.1f;
                    float alphaIm = first[BlockRecord.UsacAlphaImaginary + (g * 32) + (sfb >> 1)] * 0.1f;
                    for (int k = baseIndex + offsets[sfb]; k < baseIndex + offsets[sfb + 1]; k++)
                    {
                        float mid = left[k];
                        float side = right[k] - (alphaRe * mid);
                        if (isComplex)
                        {
                            side -= alphaIm * _dmxIm[k];
                        }

                        right[k] = factor * (mid - side);
                        left[k] = mid + side;
                    }
                }
            }

            window += length;
        }
    }

    // ixheaacd_filter_and_add: the seven-tap filter over the window's lines with its ends mirrored, added to the output with the factor of even and of odd lines (the taps in sixteen-bit fixed point).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void FilterAndAdd(ReadOnlySpan<float> input, short[] filter, Span<float> output, float even, float odd)
    {
        int length = input.Length;
        for (int i = 0; i < length; i++)
        {
            float sum = 0;
            for (int k = 0; k < 7; k++)
            {
                int j = i + k - 3;
                if (j < 0)
                {
                    j = -1 - j;
                }
                else if (j >= length)
                {
                    j = (2 * length) - 1 - j;
                }

                sum += input[j] * (filter[k] / 32768f);
            }

            output[i] += sum * ((i & 1) == 0 ? even : odd);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void TemporalNoiseShaping(float[] spectrum, ReadOnlySpan<int> slot)
    {
        bool isShort = slot[BlockRecord.WindowSequence] == 2;
        ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
        int bands = isShort ? _shortBands : _longBands;
        int maxBands = isShort ? _tnsMaxShort : _tnsMaxLong;
        int maxSfb = Math.Min(slot[BlockRecord.MaxSfb], bands);
        int filters = Math.Min(slot[BlockRecord.TnsFilters], BlockRecord.TnsMaxFilters);
        int lastWindow = -1;
        int top = bands;
        for (int f = 0; f < filters; f++)
        {
            int at = BlockRecord.Tns + (f * BlockRecord.TnsFilterInts);
            int window = slot[at];
            if (window != lastWindow)
            {
                lastWindow = window;
                top = bands;
            }

            int length = slot[at + 1];
            int order = Math.Min(slot[at + 2], BlockRecord.TnsMaxCoefficients);
            int bottom = Math.Max(top - length, 0);
            int stop = top;
            top = bottom;
            if (order == 0)
            {
                continue;
            }

            bool downward = slot[at + 3] != 0;
            int resolution = slot[at + 4];
            int compress = slot[at + 5];
            int coefficientBits = resolution - compress;
            float[] table = Tables.Tns[resolution - 3];
            int levels = 1 << (resolution - 1);
            for (int i = 0; i < order; i++)
            {
                int coded = slot[at + 6 + i];
                int signed = coded >= 1 << (coefficientBits - 1) ? coded - (1 << coefficientBits) : coded;
                _parcor[i + 1] = table[signed + levels];
            }

            int start = offsets[Math.Min(Math.Min(bottom, maxBands), maxSfb)];
            int end = offsets[Math.Min(Math.Min(stop, maxBands), maxSfb)];
            if (end - start <= 0)
            {
                continue;
            }

            _lpc[0] = 1;
            for (int m = 1; m <= order; m++)
            {
                float k = _parcor[m];
                for (int i = 1; i < m; i++)
                {
                    _history[i] = _lpc[i] + (k * _lpc[m - i]);
                }

                for (int i = 1; i < m; i++)
                {
                    _lpc[i] = _history[i];
                }

                _lpc[m] = k;
            }

            Array.Clear(_history);
            int baseLine = isShort ? window * _shortLines : 0;
            int size = end - start;
            for (int n = 0; n < size; n++)
            {
                int line = baseLine + (downward ? end - 1 - n : start + n);
                float y = spectrum[line];
                int past = Math.Min(n, order);
                for (int j = 1; j <= past; j++)
                {
                    y -= _lpc[j] * _history[j - 1];
                }

                for (int j = order - 1; j > 0; j--)
                {
                    _history[j] = _history[j - 1];
                }

                y = Math.Clamp(y, -SpectrumLimit, SpectrumLimit);
                _history[0] = y;
                spectrum[line] = y;
            }
        }
    }

    // The filter bank of one channel: the inverse MDCT, the window of the sequence (long, start, stop, stop-start or eight short) with the shapes of this and the previous frame, and the
    // overlap-add with the second half of the frame before (ixheaacd_fd_frm_dec).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Synthesize(int ch, ReadOnlySpan<int> slot)
    {
        Span<float> output = _planar.AsSpan(ch * _lines, _lines);
        float[] overlap = _overlap[ch];
        int sequence = _sequence[ch];
        int shape = slot[BlockRecord.WindowShape] & 1;
        int previous = _previousShape[ch];
        Span<float> block = _window;
        if (sequence != 2)
        {
            _longTransform.Transform(_spectrum[ch], _raw);
            float[] rise = _longRise[previous];
            float[] fall = _longRise[shape];
            bool leftShort = sequence is 3 or StopStart;
            bool rightShort = sequence is 1 or StopStart;
            for (int n = 0; n < _lines; n++)
            {
                block[n] = _raw[n] * rise[n];
            }

            if (leftShort)
            {
                float[] shortRise = _shortRise[previous];
                for (int n = 0; n < _shortStart; n++)
                {
                    block[n] = 0;
                }

                for (int n = 0; n < _shortLines; n++)
                {
                    block[_shortStart + n] = _raw[_shortStart + n] * shortRise[n];
                }

                for (int n = _shortStart + _shortLines; n < _lines; n++)
                {
                    block[n] = _raw[n];
                }
            }

            if (rightShort)
            {
                float[] shortFall = _shortRise[shape];
                for (int n = 0; n < _shortStart; n++)
                {
                    block[_lines + n] = _raw[_lines + n];
                }

                for (int n = 0; n < _shortLines; n++)
                {
                    block[_lines + _shortStart + n] = _raw[_lines + _shortStart + n] * shortFall[_shortLines - 1 - n];
                }

                for (int n = _shortStart + _shortLines; n < _lines; n++)
                {
                    block[_lines + n] = 0;
                }
            }
            else
            {
                for (int n = 0; n < _lines; n++)
                {
                    block[_lines + n] = _raw[_lines + n] * fall[_lines - 1 - n];
                }
            }
        }
        else
        {
            block.Clear();
            float[] currentRise = _shortRise[shape];
            for (int w = 0; w < 8; w++)
            {
                _shortTransform.Transform(_spectrum[ch].AsSpan(w * _shortLines, _shortLines), _partial);
                float[] rise = w == 0 ? _shortRise[previous] : currentRise;
                int at = _shortStart + (w * _shortLines);
                for (int n = 0; n < _shortLines; n++)
                {
                    block[at + n] += _partial[n] * rise[n];
                    block[at + _shortLines + n] += _partial[_shortLines + n] * currentRise[_shortLines - 1 - n];
                }
            }
        }

        if (_prevLpd[ch])
        {
            AfterLpd(ch, slot, sequence, block, output);
            for (int n = 0; n < _lines; n++)
            {
                overlap[n] = block[_lines + n];
            }
        }
        else
        {
            for (int n = 0; n < _lines; n++)
            {
                float value = overlap[n] + block[n];
                output[n] = value;
                overlap[n] = block[_lines + n];
            }
        }

        // What the linear prediction domain core takes of this frame's second half when it follows: the half before any window of the sequence, except for the last of eight short windows, whose second half is unwindowed (ixheaacd_reset_acelp_data_fix).
        float[] tail = _tail[ch];
        for (int n = 0; n < _lines; n++)
        {
            tail[n] = (sequence == 2 ? block[_lines + n] : _raw[_lines + n]) * 32768f;
        }

        if (sequence == 2)
        {
            // The second half of the eighth window is kept unwindowed (ixheaacd_windowing_short4 with its flag 0); _partial still holds that window.
            int at = _shortStart + (7 * _shortLines) + _shortLines - _lines;
            for (int n = 0; n < _shortLines; n++)
            {
                tail[at + n] = _partial[_shortLines + n] * 32768f;
            }
        }
    }

    private static float[] BuildNoiseLevels()
    {
        var table = new float[8];
        for (int n = 1; n < table.Length; n++)
        {
            table[n] = (float)DetMath.Pow(2.0, (n - 14) / 3.0);
        }

        return table;
    }
}
