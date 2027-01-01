using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// Follows libxaac (ixheaacd_channel.c ixheaacd_channel_pair_process, ixheaacd_stereo.c, ixheaacd_pns_js_thumb.c, ixheaacd_imdct.c, and for long-term prediction ixheaacd_lt_predict.c; Apache License 2.0, Copyright (C) 2018 The
// Android Open Source Project; the notice is in THIRD-PARTY-NOTICES.md): the noise generator and its seed, intensity stereo over the second channel's own layout, the ranges of
// the TNS filters, and the structure of long-term prediction (its window, forward transform and TNS analysis filter), with the history of unrounded output of the standard's arithmetic instead of libxaac's 16 bits. The order of the tools is the standard's (Figure 4.2, 4.1.1.2): mid/side stereo, noise substitution, intensity stereo, temporal noise shaping, the filter bank.
// The decoding state of one AAC LC stream: per channel the second half of the previous window's output (the overlap) and its window shape, and the noise generator's state.
internal sealed partial class FrameDecoder : IFrameDecoder
{
    private const int MaxLines = 1024;
    private const int MaxShortLines = 128;
    // TNS_MAX_ORDER on long windows (4.6.9.3, Table 4.174): 20 for AAC Main, 12 for the other object types; a filter of a higher order takes its first coefficients.
    private const int MainTnsOrder = 20;
    private const int OtherTnsOrder = 12;
    private const int PredictionBandsLimit = 40;

    // The forward transform of the predicted window is twice the transpose of the inverse's sum, in the units of the spectrum (the output's full scale is 32768): the pair that
    // reconstructs a window as the encoder's filter bank does (found with the ISO/IEC 14496-26 stream ap01_48, whose reference waveform the output then matches to its 24-bit rounding).
    // Long-term prediction feeds the output back into the spectrum, at a gain of up to 1.37 for as long as a stream keeps it on (4.6.7.3 bounds nothing): a spectrum value beyond this
    // (the largest a stream can code is about 2^57) is held to it, so that the loop stays finite and a crafted stream gives the same output on every platform, as the TNS filter's
    // limit and Main's predictor's do. No stream that follows the specification reaches it.
    private const float LtpLimit = 1e18f;

    private const float LtpTransformScale = 2f * 32768f;
    // The shape of the window before the first block, which has the same shape on both halves (4.6.11.3.2).
    private const int FirstShape = -1;
    private const float SpectrumLimit = 1e30f;

    // The units each stage costs (docs/design/lossy-decoders.md, "Work units per format"): inverse quantization 2 for each coded line, mid/side and intensity stereo 1 for each line
    // of a pair, the inverse transform 2 per bit of its length for each output sample, the window and overlap 2, the TNS filter its order for each line it covers, noise substitution 3.
    private const int DequantizeUnits = 2;
    private const int StereoUnits = 1;
    private const int OverlapUnits = 2;
    private const int NoiseUnits = 3;
    private const int LongTransformUnits = 22;
    // Per output sample of the SBR stage (the 64-band analysis and synthesis, the high band's generation and adjustment, and parametric stereo's hybrid bank, decorrelator and mixing
    // for the second channel): measured with DecoderWorkTests (the HE-AAC cases). At 220 they ran at 1.4 to 1.8 times the FLAC reference's time per unit on Linux x64 and
    // the envelopes case at 2.18 on macOS Intel (the nightly run of 2026-11-27); at 400 they run near the AAC LC cases.
    private const int SbrUnits = 400;

    // ER AAC ELD's window of four frames: 6 units for each output sample of the core on top of the transform, for the longer window and the sum of four frames.
    private const int EldWindowUnits = 6;

    // Parametric stereo's phases (and the matrices of procedure Rb, tabulated once): for each envelope and each of the 34 parameter bands, the smoothed angles, their cosines and sines and the rotation of
    // the four matrices, about 40 times a unit's 0.6 ns apiece, with the double-precision functions of DetMath; charged for an envelope count of 5 at most.
    private const int PsPhaseUnits = 700;
    private const int ShortTransformUnits = 16;

    // AAC Main's prediction costs PredictionUnits for each of its lines in every long block of every channel, since every predictor runs (ISO/IEC 13818-7 13.3.2.1), and the
    // reset of an eight-short block 1; long-term prediction the prediction, the window and the forward transform for each output sample of a channel that uses it, and the history
    // 1 for each output sample of every block of the stream (docs/design/aac-main-ltp-er.md, "Cost and memory", measured with DecoderWorkTests).
    private const int PredictionUnits = 10;
    private const int LtpUnits = 34;

    // The transforms of a core of 960, 480 or 768 lines (a window of 1,920, 960 or 1,536 samples) have an odd factor above one in their FFT's length, which InverseMdct combines by direct sums of
    // that many terms per output: 3 units for each term and each sample. The nightly timing runs of 2026-12-02 (docs/design/decoders.md) measured the cases at 960 and 480 lines 2.0 to 3.4 times the
    // FLAC reference's time per unit on the slowest platform (macOS on Intel) with the power-of-two weights.
    private const int OddFactorUnits = 3;
    private const int LtpHistoryUnits = 1;

    private readonly DecodeContext _context;
    private readonly DecodeConfig _config;

    // Samples per block and channel: 1,024, or for ER AAC LD 512 or 480 (the low delay codec has no block switching and its own windows, 4.6.17.2).
    private readonly int _lines;
    private readonly bool _isLowDelay;
    private readonly bool _isEld;
    private readonly float[] _eldWindow;
    private readonly float[] _eldBlock;

    // Where each of the 4 * lines samples of the extended DCT-IV is in the transform's output, and its sign, and the window with that sign applied.
    private readonly int[] _eldSource;
    private readonly float[] _eldFactor;
    private readonly float[][] _longRise;

    // The short window's lines (128, or 120 for frames of 960 samples), where it starts inside a long window of the frame's lines ((lines - short lines) / 2: 448 or 420) and its rising halves.
    private readonly int _shortLines;
    private readonly int _shortStart;
    private readonly float[][] _shortRise;
    private readonly int _ltpHistoryLength;

    // x_est(i) = ltp_coef * x_rec(i - M - ltp_lag) with M = N / 2 for ER AAC LD (4.6.7.3), which is a block's samples, and 0 otherwise.
    private readonly int _ltpOffset;
    private readonly int[] _tnsMaxBandsLong;
    private readonly int _channels;
    private readonly int _outputChannels;
    private float[] _ordered = [];
    private readonly bool _isSbr;
    private readonly bool _isPs;
    private PsDecoder? _ps;
    private readonly int[] _layout;
    private readonly SbrElement?[] _elements;
    private readonly float[] _sbrPlanar;
    private DelayedOutput _delayed;
    private readonly bool _isDownsampledSbr;

    // Low delay MPEG Surround 2-1-2 (ISO/IEC 23003-2 Annex B): the upmix of the mono core, the analysis of the core's samples where there is no SBR, the two output channels' samples, and
    // what is still withheld after upmix data were missing, broken or lost with a gap, and after a unit whose checksum failed (MpsTrust).
    private const int MpsUnits = 500;
    private readonly bool _isMps;
    private readonly UsacMpsDecoder? _mps;
    private readonly SbrQmf? _mpsAnalysis;
    private readonly float[] _mpsRe;
    private readonly float[] _mpsIm;
    private readonly float[] _mpsPlanar;
    private readonly int _mpsBands;
    private MpsTrust _mpsGap;
    private MpsTrust _mpsFail;

    // A stream whose first unit codes parameters against a unit before it (a cut stream): written, and left out of the measurements as after a loss.
    private MpsTrust _mpsStart;
    private bool _mpsStarted;
    private long _mpsAligned;
    private readonly int _sbrLines;
    private readonly ushort[] _longOffsets;
    private readonly ushort[] _shortOffsets;
    private readonly int _longBands;
    private readonly int _shortBands;
    private readonly int _rateIndex;
    private readonly InverseMdct _longTransform;
    private readonly InverseMdct _shortTransform;
    private readonly float[][] _spectrum;
    private readonly float[][] _overlap;
    private readonly int[] _previousShape;
    private readonly bool[] _isSilent;
    private readonly float[] _planar;
    private readonly float[] _raw = new float[2 * MaxLines];
    private readonly float[] _window = new float[2 * MaxLines];
    private readonly float[] _partial = new float[2 * MaxShortLines];
    private readonly int[] _quantized = new int[MaxLines];
    private readonly int[] _noiseSeeds = new int[8 * 64];
    private readonly bool[] _hasNoiseSeed = new bool[8 * 64];
    private readonly float[] _lpc = new float[BlockRecord.TnsMaxCoefficients + 1];
    private readonly float[] _parcor = new float[BlockRecord.TnsMaxCoefficients + 1];
    private readonly float[] _history = new float[BlockRecord.TnsMaxCoefficients + 1];
    private IPcmSink? _sink;
    private int _seed;
    private bool _lostBefore;
    private readonly int _maxTnsOrder;
    private readonly MainPredictor[]? _predictors;
    private readonly uint[] _bandGroups;
    private readonly int _predictionLines;
    private readonly byte[] _modes = new byte[MaxLines];
    private readonly float[][]? _ltpHistory;
    private readonly InverseMdct? _forward;
    private readonly float[]? _ltpInput;
    private readonly float[]? _ltpSpectrum;
    private readonly float[]? _ltpWindow;
    private readonly uint[] _usedGroups;
    private readonly int[] _ltpLag;

    // What the prediction of the blocks depends on after a gap, and after a block that failed its checksum: the decoder kept the state it decoded from the failed block, so the
    // samples that depend on it are withheld from the measurements (docs/design/damaged-units.md). A block after a failed one has its overlap from it.
    private readonly DependencyTrust _gap;
    private readonly DependencyTrust _fail;

    // Per channel of an SBR stream: whether its envelope and noise floor values are still wrong after a gap (_gapEnvelope) or a block that failed its checksum (_failEnvelope). The values
    // coded across time add to the ones before, so they stay wrong until a frame codes the channel's first envelope and first noise floor across frequency (docs/design/lossy-decoders.md).
    private readonly bool[] _gapEnvelope;
    private readonly bool[] _failEnvelope;

    // The same for the parametric stereo parameters (IID, ICC, IPD and OPD), which a frame adds to the ones before where it codes them across time.
    private bool _gapPs;

    // Channels whose element had no SBR data before a gap: its first is taken as one after it.
    private readonly bool[] _isEnvelopeAwaited;
    private bool _failPs;

    // Per channel element (indexed by its first channel): the SBR header in force, and parametric stereo's, after a unit that failed its checksum.
    private readonly HeaderTrust[] _sbrHeader;
    private readonly HeaderTrust _psHeader = new();

    // Whether a channel's element has carried SBR data (and the stream parametric stereo data) so far: an element that never does, as the first single channel element of some 5.1 streams, has no state to wait for.
    private readonly bool[] _hadSbr;
    private bool _hadPs;

    // Frames before the first SBR header were withheld in a parametric stereo stream that had no ps_data yet (after a header whose tables cannot be built): the first ps_data that follows is waited for unless it codes across frequency.
    private bool _psAwait;

    // The same waits after the blocks before the stream's first SBR header, which are the core upsampled (4.5.2.8.2): the state the SBR stage starts from comes from the core alone, not from a lost unit, so the frames
    // that wait are written and left out of the measurements as "no SBR header" (_preEnvelope per channel, _prePsAwait until the first ps_data, _prePs while it is waited for, _preSettle in frames).
    private readonly bool[] _preEnvelope;
    private bool _prePsAwait;
    private bool _prePs;
    private int _preSettle;

    // The frames after the one that clears the flags whose output still carries the wrong frame's QMF analysis history and the generator's history of it (the design's "plus the core's 1,024").
    internal const int SbrSettleFrames = 2;

    // Parametric stereo's decorrelator rings one block longer than the filter banks: up to 56 LSB of 16 bits after a loss (8.6.5.5.2).
    private int LossSettleFrames => SbrSettleFrames + 1 + (_isPs ? 1 : 0);

    // Low delay SBR keeps up to 25 LSB of what a failed block set for two blocks more than after a lost one, and 5 LSB for 743 samples beyond those (er_eld_sbr_i_1_44 and 48): three blocks, the largest measured
    // plus a margin, since no bound follows from the filter banks alone.
    private int FailSettleFrames => LossSettleFrames + (_isEld ? 3 : 0);
    private int _gapSettle;
    private int _failSettle;
    // As _gapSettle for the chirp factors, which leave a block written and only out of the measurements.
    private int _chirpSettle;

    // The position of the next block in samples of the core, which the history of long-term prediction counts in.
    private long _clock;

    public FrameDecoder(DecodeContext context, DecodeConfig config)
    {
        _context = context;
        _config = config;
        _isLowDelay = config.ObjectType == 23;
        _isEld = config.ObjectType == 39;
        _lines = config.FrameLength;
        _longRise = _isLowDelay ? [Tables.SineRise(_lines), Tables.LowOverlapRise(_lines)] : _lines == 960 ? Tables.LongRise960 : Tables.LongRise;
        _shortLines = _lines == 960 ? 120 : MaxShortLines;
        _shortStart = (_lines - _shortLines) / 2;
        _shortRise = _lines == 960 ? Tables.ShortRise120 : Tables.ShortRise;
        _shortTransform = new InverseMdct(2 * _shortLines, 1f / (_shortLines * 32768f));
        _longTransform = new InverseMdct(2 * _lines, (_isEld ? -1f : 1f) / (_lines * 32768f));
        _eldWindow = _isEld ? (_lines == 512 ? EldTableData.Window512 : EldTableData.Window480) : [];
        _eldBlock = _isEld ? new float[4 * _lines] : [];
        _eldSource = new int[_isEld ? 4 * _lines : 0];
        _eldFactor = new float[_isEld ? 4 * _lines : 0];
        for (int n = 0; n < _eldSource.Length; n++)
        {
            int m = ((n - (_lines / 2)) % (4 * _lines) + (4 * _lines)) % (4 * _lines);
            if (m >= 2 * _lines)
            {
                m = (4 * _lines) - 1 - m;
            }

            bool mirrored = m < _lines / 2;
            _eldSource[n] = mirrored ? (2 * _lines) - 1 - m - (_lines / 2) : m - (_lines / 2);
            _eldFactor[n] = (mirrored ? -1f : 1f) * _eldWindow[n];
        }
        _ltpHistoryLength = _isLowDelay ? 4 * _lines : Math.Max(2 * _lines, 2048);
        _ltpOffset = _isLowDelay ? _lines : 0;
        _tnsMaxBandsLong = _isLowDelay || _isEld ? Tables.TnsMaxBandsLowDelay(_lines) : [.. Tables.TnsMaxBands.Select(row => row[0])];
        _outputChannels = context.Setup.Channels;
        _isSbr = config.IsSbrSignaled;
        _isPs = config.IsSbrSignaled && config.IsPsSignaled;
        _isMps = config.IsLdMpsApplied && config.LdMps is not null;
        _channels = _isPs || _isMps ? 1 : _outputChannels;
        _elements = new SbrElement?[_channels];
        _isDownsampledSbr = _isSbr && config.IsDownsampled;
        _sbrLines = _isDownsampledSbr ? _lines : 2 * _lines;
        _sbrPlanar = _isSbr ? new float[_outputChannels * _sbrLines] : [];
        // Table 1.34's delays of the standard SBR. Low delay SBR's bank delays by 64.5 samples (32 downsampled) and rings on: after a lost unit, more than 4 LSB of 16 bits were left for up to 181
        // samples of the conformance streams, so three times the delay is left out.
        _delayed = new DelayedOutput(!_isSbr ? 0 : _isEld ? (_isDownsampledSbr ? 96 : 192) : _isDownsampledSbr ? 481 : 962);
        if (_isMps)
        {
            LdMpsConfig mps = config.LdMps!;
            _mpsBands = mps.FilterBankBands;
            _mps = new UsacMpsDecoder(mps, mps.TimeSlots, _mpsBands);
            _mpsAnalysis = _isSbr ? null : new SbrQmf(analysisBands: _mpsBands, isLdMps: true);

            // LdMpsConfig.NotApplied leaves no other: the upmix takes a unit's slots of its bands, and with SBR the subbands of the core's channel, one slot for each 32 samples of the core.
            if (mps.TimeSlots * _mpsBands != (_isSbr ? _sbrLines : _lines) || (_isSbr && mps.TimeSlots != _lines / 32))
            {
                throw new InvalidDataException("The configuration of low delay MPEG Surround does not fit the stream's filter bank.");
            }
        }

        _mpsRe = _isMps ? new float[config.LdMps!.TimeSlots * 64] : [];
        _mpsIm = _isMps ? new float[config.LdMps!.TimeSlots * 64] : [];
        _mpsPlanar = _isMps ? new float[2 * (_isSbr ? _sbrLines : _lines)] : [];
        int index = Math.Min(config.SampleRateIndex, BandTables.Long.Length - 1);
        _rateIndex = index;
        _longOffsets = _lines switch { 512 => BandTables.Long512[index], 480 => BandTables.Long480[index], 960 => BandTables.Long960[index], _ => BandTables.Long[index] };
        _shortOffsets = _lines == 960 ? BandTables.Short120[index] : BandTables.Short[index];
        _longBands = _longOffsets.Length - 1;
        _shortBands = _lines == 960 ? BandTables.NumShort120[index] : BandTables.NumShort[index];
        _spectrum = new float[_channels + MaxCoupling][];
        _overlap = new float[_channels + MaxCoupling][];
        for (int ch = 0; ch < _channels; ch++)
        {
            _spectrum[ch] = new float[_lines];
            _overlap[ch] = new float[_isEld ? 3 * _lines : _lines];
        }

        _layout = new int[_channels];
        Array.Fill(_layout, -1);
        _previousShape = new int[_channels + MaxCoupling];
        Array.Fill(_previousShape, FirstShape);
        _isSilent = new bool[_channels + MaxCoupling];
        _planar = new float[(_channels + MaxCoupling) * _lines];
        _maxTnsOrder = config.ObjectType == 1 ? MainTnsOrder : OtherTnsOrder;
        _usedGroups = new uint[_channels];
        _ltpLag = new int[_channels];
        _gap = new DependencyTrust(_channels, _isEld ? 3 : 1);
        _fail = new DependencyTrust(_channels, _isEld ? 3 : 1);
        _gapEnvelope = new bool[_channels];
        _isEnvelopeAwaited = new bool[_channels];
        _failEnvelope = new bool[_channels];
        _sbrHeader = [.. Enumerable.Range(0, _channels).Select(static _ => new HeaderTrust())];
        _preEnvelope = new bool[_channels];
        _hadSbr = new bool[_channels];
        _bandGroups = new uint[_longBands + 1];
        _predictionLines = _longOffsets[Math.Min(BandTables.PredictionMax[index], _longBands)];
        for (int sfb = 0; sfb < _longBands; sfb++)
        {
            uint groups = 0;
            for (int k = _longOffsets[sfb]; k < _longOffsets[sfb + 1]; k++)
            {
                groups |= 1u << (k % 30);
            }

            _bandGroups[sfb] = groups;
        }

        if (config.ObjectType == 1)
        {
            _predictors = new MainPredictor[_channels];
            for (int ch = 0; ch < _channels; ch++)
            {
                _predictors[ch] = new MainPredictor(_predictionLines);
            }
        }
        else if (config.ObjectType is 4 or 19 or 23)
        {
            _ltpHistory = new float[_channels][];
            for (int ch = 0; ch < _channels; ch++)
            {
                _ltpHistory[ch] = new float[_ltpHistoryLength];
            }

            _forward = new InverseMdct(2 * _lines, 1f);
            _ltpInput = new float[2 * _lines];
            _ltpSpectrum = new float[_lines];
            _ltpWindow = new float[2 * _lines];
        }
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
    {
        if (_config.LdMpsNotApplied is { } reason)
        {
            _context.AddFinding(Severity.Info, "decode.mps-not-applied", $"The stream holds low-delay MPEG Surround, which Encspect does not apply: {reason}. The core is decoded, and the measurements are of it.");
        }
        else if (_mpsAligned > 0)
        {
            _context.AddFinding(Severity.Info, "decode.mps-not-applied", $"{Counts.Number(_mpsAligned)} access units state a time alignment of their MPEG Surround data (ldsacTimeAlign), which Encspect does not apply: they keep the matrices of the unit before and are left out.");
        }

        return [];
    }

    public int Decode(in CodedFrame frame)
    {
        SampleBuffers lent = _context.LentBuffers;
        if (!frame.IsWalked || lent.IsEmpty)
        {
            _context.AddFinding(Severity.Info, "decode.frame-too-large", $"The block at 0x{frame.Bytes.FileStart:X} could hold more channel streams than the host lends buffers for, so it is not decoded.");
            _lostBefore = true;
            _clock += _lines;
            _fail.Clear(_clock);
            return 0;
        }

        ReadOnlySpan<int> record = lent.Narrow;
        Validate(record);
        FindCoupling(record);

        // A block whose channel elements differ from the last block's (another kind in a slot) is a loss as a change of the slot count is: the per-slot state (the core's overlap and window shape, which belong to one element in a block and to another in the next, and the SBR state of the elements) no longer fits it.
        bool layoutChanged = false;
        for (int ch = 0; ch < _channels; ch++)
        {
            int kind = record[(ch * BlockRecord.Stride) + BlockRecord.Kind];
            layoutChanged |= _layout[ch] != kind && _layout[ch] >= 0;
            _layout[ch] = kind;
        }

        bool follows = frame.FollowsGap || _lostBefore || layoutChanged;
        _lostBefore = false;
        long position = _clock;
        _clock += _lines;
        if (follows)
        {
            Reset();
            foreach (SbrElement? element in _elements)
            {
                element?.ForgetChirp(false);
            }

            _chirpSettle = 0;

            _mps?.ResumeAt(frame.FirstSample / Math.Max(1, _mpsBands));
            _gap.Lose(position, true);
            _fail.Clear(position);
            for (int ch = 0; ch < _channels; ch++)
            {
                // An LFE channel has no SBR data, so no state to wait for.
                _gapEnvelope[ch] = _hadSbr[ch] && _layout[ch] != BlockRecord.KindLfe;
            }

            _gapPs = _isPs && _hadPs;
            // A stream that starts late has had no SBR or parametric stereo data yet: each element's first is waited for.
            _psAwait |= _isPs && !_hadPs;
            for (int ch = 0; ch < _channels; ch++)
            {
                _isEnvelopeAwaited[ch] = _isSbr && !_hadSbr[ch];
            }

            _failPs = false;
            _gapSettle = _isSbr ? LossSettleFrames : 0;
            _failSettle = 0;

            Array.Clear(_failEnvelope);
            _mpsFail = default;
            _mpsStart = default;
            if (_isMps)
            {
                _mpsGap.Lose(_mps!);
            }
        }

        FlushStates();
        _context.CancellationToken.ThrowIfCancellationRequested();
        Charge(record);
        bool gapDepends = false;
        bool failDepends = false;
        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
            _usedGroups[ch] = UsedGroups(slot);
            _ltpLag[ch] = UsedLtpLag(slot);
            bool lagLost = _ltpLag[ch] >= 0 && (slot[BlockRecord.Flags] & BlockRecord.FlagLagLost) != 0;
            gapDepends |= lagLost || _gap.Depends(ch, _usedGroups[ch], _ltpLag[ch], position);
            failDepends |= _fail.Depends(ch, _usedGroups[ch], _ltpLag[ch], position);
        }

        for (int ch = 0; ch < _channels; ch++)
        {
            Dequantize(ch, record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride));
        }

        DequantizeCoupling(record);

        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
            if (slot[BlockRecord.Kind] == BlockRecord.KindPairFirst)
            {
                MidSide(slot, record.Slice((ch + 1) * BlockRecord.Stride, BlockRecord.Stride), ch);
            }
        }

        Array.Clear(_hasNoiseSeed);
        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
            NoiseSubstitution(ch, slot, ch > 0 && slot[BlockRecord.Kind] == BlockRecord.KindPairSecond ? record.Slice((ch - 1) * BlockRecord.Stride, BlockRecord.Stride) : default);
        }

        // AAC Main's prediction follows mid/side stereo and the noise substitution that precedes intensity stereo, and precedes intensity stereo (ISO/IEC 13818-7 1.1, the decoder's order
        // of tools). The predictors of an intensity band of the second channel take the zero the stream codes there, and the intensity values enter after them: the wording of
        // 13818-7 12.2.4 and 14496-3 4.6.8.2.4 have them fed with the intensity values; this is a deliberate difference from that wording (the lead's decision, 2026-11-27): the reference
        // waveform of am02_44 is 24.11 LSB of 16 bits RMS (largest 414.95) off in its second channel with the wording's reading and 0.0055 (0.097) with the zero, and the reference software
        // feeds the values from before intensity stereo (Alex Converse, ffmpeg-devel, 2008-12-04, a record only; docs/formats/aac.md).
        if (_predictors is not null)
        {
            for (int ch = 0; ch < _channels; ch++)
            {
                Predict(ch, record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride));
            }
        }

        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
            if (slot[BlockRecord.Kind] == BlockRecord.KindPairFirst)
            {
                IntensityStereo(slot, record.Slice((ch + 1) * BlockRecord.Stride, BlockRecord.Stride), ch);
            }
        }

        if (_ltpHistory is not null)
        {
            for (int ch = 0; ch < _channels; ch++)
            {
                if (_ltpLag[ch] >= 0)
                {
                    LongTermPrediction(ch, record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride));
                }
            }
        }

        CoupleDependent(record, false);
        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
            if ((slot[BlockRecord.Flags] & BlockRecord.FlagTns) != 0)
            {
                TemporalNoiseShaping(_spectrum[ch], ch, slot, false);
            }
        }

        CoupleDependent(record, true);
        for (int ch = 0; ch < _channels; ch++)
        {
            Synthesize(ch, record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride));
        }

        CoupleIndependent(record);
        if (_ltpHistory is not null)
        {
            for (int ch = 0; ch < _channels; ch++)
            {
                float[] history = _ltpHistory[ch];
                Array.Copy(history, _lines, history, 0, _ltpHistoryLength - _lines);
                _planar.AsSpan(ch * _lines, _lines).CopyTo(history.AsSpan(_ltpHistoryLength - _lines));
            }
        }

        int count = _lines;
        float[] pcm = _planar;
        int stride = _lines;
        bool gapPending = _gapPs || Array.IndexOf(_gapEnvelope, true) >= 0;
        bool failPending = _failPs || Array.IndexOf(_failEnvelope, true) >= 0;
        bool sbrWithheld = false;
        bool noHeader = false;
        bool beforeHeader = false;
        bool prePending = _prePs || Array.IndexOf(_preEnvelope, true) >= 0 || _preSettle > 0;
        if (_isSbr)
        {
            (sbrWithheld, noHeader, beforeHeader) = RunSbr(record, frame.FailsChecksum, follows);
            count = _sbrLines;
            pcm = _sbrPlanar;
            stride = _sbrLines;
        }

        bool mpsFailed = false;
        bool mpsStarting = false;
        if (_isMps)
        {
            if (!_isSbr)
            {
                AnalyzeForMps();
            }

            (bool isAfterLoss, mpsFailed, mpsStarting) = Upmix(record);
            sbrWithheld |= isAfterLoss;
            count = _mpsPlanar.Length / 2;
            pcm = _mpsPlanar;
            stride = count;
        }

        // A block is wrong where it uses what was lost, and the one after it adds to its second half (DependencyTrust).
        bool isGapWithheld = _gap.IsOverlapUntrusted || gapDepends || gapPending || _gapSettle > 0 || sbrWithheld;
        bool isFailWithheld = _fail.IsOverlapUntrusted || failDepends || failPending || _failSettle > 0 || mpsFailed;
        _gapSettle = Math.Max(0, _gapSettle - 1);
        _failSettle = Math.Max(0, _failSettle - 1);
        bool isChirpSettling = _chirpSettle > 0;
        _chirpSettle = Math.Max(0, _chirpSettle - 1);
        _preSettle = beforeHeader ? SbrSettleFrames : Math.Max(0, _preSettle - 1);

        _gap.Settle(isGapWithheld, gapDepends, position + _lines);
        _fail.Settle(isFailWithheld, failDepends, position + _lines);
        if (frame.FailsChecksum)
        {
            _fail.Lose(position + _lines, true);
            for (int ch = 0; ch < _channels; ch++)
            {
                _failEnvelope[ch] = _hadSbr[ch] && _layout[ch] != BlockRecord.KindLfe;
            }

            _failPs = _isPs && _hadPs;
            _failSettle = _isSbr ? FailSettleFrames : 0;
            if (_isMps)
            {
                _mpsFail.Lose(_mps!);
            }
        }

        if (_predictors is not null)
        {
            for (int ch = 0; ch < _channels; ch++)
            {
                Resynchronize(ch, record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride), frame.FailsChecksum);
            }
        }

        bool isUnheaded = !isFailWithheld && (noHeader || prePending);
        int skip = _delayed.Next(_context, frame.FirstSample, count, isGapWithheld, isFailWithheld, isUnheaded);
        if (isGapWithheld)
        {
            _context.Withhold(frame.FirstSample, count, WithholdReason.AfterGap);
            return 0;
        }

        if (isFailWithheld)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skip, count - skip);
        }
        else if (isUnheaded)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skip, count - skip, WithholdReason.NoSbrHeader);
        }
        else if (isChirpSettling)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skip, count - skip, WithholdReason.AfterGap);
        }
        else if (mpsStarting)
        {
            _context.WithholdFromMeasurements(frame.FirstSample, count, WithholdReason.StartUpFilter);
        }

        _sink ??= _context.DeclareOutput(new PcmFormat(_isSbr && !_isDownsampledSbr ? 2 * _config.SampleRate : _config.SampleRate, _outputChannels, 32, SampleFormat.Float32) { ChannelLayout = _config.Layout });
        pcm = InProgramOrder(record, pcm, stride, count);
        if (skip > 0)
        {
            DelayedOutput.DropStart(pcm, _outputChannels, stride, count, skip);
        }

        if (count > skip)
        {
            _sink.Write(new PcmBlock(frame.FirstSample + skip, count - skip, _outputChannels, stride, pcm));
        }

        return count - skip;
    }

    // Without SBR the upmix works on the core's samples, through the analysis bank of low delay MPEG Surround at 16 bits' full scale.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void AnalyzeForMps()
    {
        Span<float> block = stackalloc float[64];
        for (int t = 0; t < _config.LdMps!.TimeSlots; t++)
        {
            for (int n = 0; n < _mpsBands; n++)
            {
                block[n] = _planar[(t * _mpsBands) + n] * 32768f;
            }

            _mpsAnalysis!.Analyze(block[.._mpsBands], _mpsRe.AsSpan(t * 64, _mpsBands), _mpsIm.AsSpan(t * 64, _mpsBands));
        }
    }

    // The block's channels in the order of the program config element's lists, each matched with its element by kind and instance tag (ISO/IEC 13818-7:2006 8.5.3.2): an element
    // may stand in the block in another order than the lists name it. A block whose elements are not those listed keeps its own order.
    private float[] InProgramOrder(ReadOnlySpan<int> record, float[] pcm, int stride, int count)
    {
        int[]? elements = _config.Elements;
        if (elements is null || _isPs || _isMps || elements.Length != _outputChannels || record[BlockRecord.Slots] != _outputChannels)
        {
            return pcm;
        }

        Span<int> targets = stackalloc int[_outputChannels];
        bool isMoved = false;
        ulong taken = 0;
        for (int slot = 0; slot < _outputChannels; slot++)
        {
            int at = slot * BlockRecord.Stride;
            int target = Array.IndexOf(elements, (record[at + BlockRecord.Kind] << 8) | record[at + BlockRecord.Tag]);
            if (target < 0 || (taken & (1UL << target)) != 0)
            {
                return pcm;
            }

            taken |= 1UL << target;
            targets[slot] = target;
            isMoved |= target != slot;
        }

        if (!isMoved)
        {
            return pcm;
        }

        if (_ordered.Length < _outputChannels * stride)
        {
            _ordered = new float[_outputChannels * stride];
        }

        for (int slot = 0; slot < _outputChannels; slot++)
        {
            pcm.AsSpan(slot * stride, count).CopyTo(_ordered.AsSpan(targets[slot] * stride, count));
        }

        return _ordered;
    }

    // The two channels of the block's upmix. Returns whether it is withheld as after a gap (its upmix data are missing or broken, so the matrices of the unit before are kept, or depend on
    // ones that were), whether it follows a unit whose checksum failed too closely to be measured, and whether it still depends on units before the stream's first one.
    private (bool IsAfterLoss, bool IsAfterFailure, bool IsAtStart) Upmix(ReadOnlySpan<int> record)
    {
        ReadOnlySpan<int> data = default;
        int first = record[BlockRecord.Slots] + record[BlockRecord.SbrSlots];
        if (record[BlockRecord.MpsSlots] > 0)
        {
            data = record.Slice(first * BlockRecord.Stride, BlockRecord.Stride);
        }

        if (!data.IsEmpty && data[MpsRecord.TimeAlignment] != 0)
        {
            _mpsAligned++;
            data = default;
        }

        bool missing = data.IsEmpty || data[MpsRecord.Valid] != 1;
        if (missing)
        {
            data = default;
            _mpsGap.Lose(_mps!);
        }

        if (!_mpsStarted && !missing && !UsacMpsDecoder.CodesAcrossFrequency(data))
        {
            _mpsStart.Lose(_mps!);
        }

        _mpsStarted = true;
        _mpsGap.Read(data, _mps!);
        _mpsFail.Read(data, _mps!);
        _mpsStart.Read(data, _mps!);

        if (missing)
        {
            _mps!.Hold(_mpsRe, _mpsIm, _mpsBands);
        }
        else
        {
            _mps!.Process(data, _mpsRe, _mpsIm, _mpsBands, [], [], 0);
        }

        int slots = _config.LdMps!.TimeSlots;
        bool afterLoss = _mpsGap.Step(slots, _mps, _gapSettle > 0 || _chirpSettle > 0 || Array.IndexOf(_gapEnvelope, true) >= 0);
        bool afterFailure = _mpsFail.Step(slots, _mps, _failSettle > 0 || Array.IndexOf(_failEnvelope, true) >= 0);
        bool atStart = _mpsStart.Step(slots, _mps, false);
        int count = _mpsPlanar.Length / 2;
        for (int c = 0; c < 2; c++)
        {
            _mps.SynthesizeSamples(c, _mpsPlanar.AsSpan(c * count, count));
        }

        return (afterLoss, afterFailure, atStart);
    }

    // The SBR stage of every channel element of the block: the high band of its channels, and the 64-band synthesis to samples at twice the core's rate (ISO/IEC 14496-3 4.6.18).
    // Returns whether a payload of the block cannot be used under a header whose tables cannot be built, or parametric stereo waits for its ps_data after such a header: the block is the core alone, upsampled, and its output
    // and what depends on it is withheld like an after-gap span, never measured as the stream's (docs/design/mp3pro.md, "Sharing with AAC's SBR"); and whether an element of the block has no header yet
    // (no payload, or a payload before the first header): until one is present the SBR decoder only upsamples the core (4.5.2.8.2), so the block is written and the measurements leave it out.
    private (bool Withheld, bool NoHeader, bool BeforeHeader) RunSbr(ReadOnlySpan<int> record, bool failsChecksum, bool follows)
    {
        bool withheld = false;
        bool noHeader = false;
        bool beforeHeader = false;
        int channelSlots = record[BlockRecord.Slots];
        int sbrSlots = record[BlockRecord.SbrSlots];
        int ch = 0;
        int output = 0;
        while (ch < _channels)
        {
            int kind = record[(ch * BlockRecord.Stride) + BlockRecord.Kind];
            int width = kind == BlockRecord.KindPairFirst ? 2 : 1;
            SbrElement element = _elements[ch] ??= new SbrElement(2 * _config.SampleRate, _lines, _isEld, _isDownsampledSbr, isLdMps: _isMps);
            element.Configure(width);
            ReadOnlySpan<int> slot = default;
            if (kind != BlockRecord.KindLfe)
            {
                for (int s = 0; s < sbrSlots; s++)
                {
                    ReadOnlySpan<int> candidate = record.Slice((channelSlots + s) * BlockRecord.Stride, BlockRecord.Stride);
                    if (candidate[SbrRecord.ChannelSlot] == ch)
                    {
                        slot = candidate;
                        break;
                    }
                }
            }

            bool isBeforeHeader = (!slot.IsEmpty && slot[SbrRecord.Decision] == SbrRecord.DecisionBeforeHeader) || (kind != BlockRecord.KindLfe && (record[BlockRecord.BlockFlags] & BlockRecord.BlockNoSbrBeforeHeader) != 0);
            if (isBeforeHeader)
            {
                // The block is written and left out of the measurements, and so are the frames after the last such block until the envelope and noise floor values the header starts from are coded across frequency.
                beforeHeader = true;
                noHeader = true;
                for (int c = 0; c < width; c++)
                {
                    _preEnvelope[ch + c] = true;
                }

                _prePsAwait |= _isPs && !_hadPs;
            }

            // A header that a lost unit may have changed (BlockRecord.BlockSettingsDoubted) is as unusable as one whose tables cannot be built.
            bool isUnusable = (record[BlockRecord.BlockFlags] & BlockRecord.BlockSettingsDoubted) != 0 || (!slot.IsEmpty && slot[SbrRecord.Decision] == SbrRecord.DecisionWithheld);
            if (isUnusable)
            {
                withheld = true;
                _gapSettle = LossSettleFrames;
                for (int c = 0; c < width; c++)
                {
                    _gapEnvelope[ch + c] = true;
                }

                _gapPs |= _isPs && _hadPs;
                _psAwait |= _isPs && !_hadPs;
            }

            bool isFailDoubted = (record[BlockRecord.BlockFlags] & BlockRecord.BlockFailDoubted) != 0;
            bool isDoubtful = isFailDoubted && kind != BlockRecord.KindLfe;
            if (kind != BlockRecord.KindLfe)
            {
                ReadOnlySpan<int> header = !slot.IsEmpty && slot[SbrRecord.Valid] == 1 ? slot[SbrRecord.AmpRes..(SbrRecord.SmoothingMode + 1)] : default;
                isDoubtful |= _sbrHeader[ch].Read(header, !slot.IsEmpty && slot[SbrRecord.HasHeader] != 0, failsChecksum);
            }

            // An element that had no SBR data before a gap, which need not exist then, is one whose chirp factors before are not known.
            // After a loss, an element whose width changed with it was reset by Configure, and its factors are not known either.
            if (_isEnvelopeAwaited[ch] || follows)
            {
                element.ForgetChirp(false);
            }

            element.Process(_planar, ch, _lines, slot);

            // This block and the one after it, which the filter bank's history reaches, while the chirp factors may differ.
            if (failsChecksum)
            {
                // Before the element's first SBR data there are no factors to lose.
                if (element.IsActive || _hadSbr[ch])
                {
                    element.ForgetChirp(true);
                }
            }
            else if (element.IsChirpUnsettled && element.IsChirpUnsettledByFailure)
            {
                _failSettle = Math.Max(_failSettle, 2);
            }
            else if (element.IsChirpUnsettled)
            {
                _chirpSettle = 2;
            }

            for (int c = 0; c < width; c++)
            {
                if (element.IsActive && _isEnvelopeAwaited[ch + c])
                {
                    _isEnvelopeAwaited[ch + c] = false;
                    _gapEnvelope[ch + c] = true;
                }

                _hadSbr[ch + c] |= element.IsActive;
                if ((_gapEnvelope[ch + c] || _failEnvelope[ch + c] || _preEnvelope[ch + c]) && SbrElement.CodesAcrossFrequency(element.IsActive, slot, c, false))
                {
                    _gapSettle = _isEld && _gapEnvelope[ch + c] ? Math.Max(_gapSettle, 3) : _gapSettle;
                    _failSettle = _isEld && _failEnvelope[ch + c] ? Math.Max(_failSettle, 3) : _failSettle;
                    _preEnvelope[ch + c] = false;
                    _gapEnvelope[ch + c] = false;
                    _failEnvelope[ch + c] = false;
                }
            }

            if (isDoubtful && !failsChecksum)
            {
                // As after the failed unit itself, for as long as its header is in force.
                for (int c = 0; c < width; c++)
                {
                    _failEnvelope[ch + c] = _hadSbr[ch + c];
                }

                _failPs |= _isPs && _hadPs;
                _failSettle = FailSettleFrames;
            }

            if (_isMps)
            {
                // The upmix works on the single channel's subbands, which have the slots of the filter bank it shares with SBR.
                element.Real(0)[..(_mpsRe.Length)].CopyTo(_mpsRe);
                element.Imaginary(0)[..(_mpsIm.Length)].CopyTo(_mpsIm);
                ch += width;
                continue;
            }

            if (_isPs)
            {
                // Parametric stereo: the single channel's QMF domain becomes two, which the two syntheses turn into the output's left and right.
                PsDecoder ps = _ps ??= new PsDecoder(_lines / 32);
                ReadOnlySpan<int> data = !slot.IsEmpty && slot[SbrRecord.HasPs] == 1 ? slot.Slice(SbrRecord.Ps) : default;
                _hadPs |= !data.IsEmpty;
                if (_psAwait && !slot.IsEmpty && slot[SbrRecord.CarriesPs] == 1)
                {
                    _psAwait = false;
                    if (!PsDecoder.StartsDecoding(data))
                    {
                        _gapPs = true;
                        withheld = true;
                    }
                }

                if (_prePsAwait && !data.IsEmpty)
                {
                    _prePsAwait = false;
                    if (!PsDecoder.StartsDecoding(data))
                    {
                        _prePs = true;
                        noHeader = true;
                    }
                }

                // After a loss or a late header parametric stereo starts again (8.6.6.2); a frame that failed its checksum left it running.
                if ((_gapPs || _prePs) && PsDecoder.StartsDecoding(data))
                {
                    // The decorrelator starts from nothing, one block longer off than the rest: the block that restarts it and the one after it are left out.
                    if (_gapPs)
                    {
                        _gapSettle = Math.Max(_gapSettle, 2);
                    }

                    _gapPs = false;
                    _prePs = false;
                }

                ReadOnlySpan<int> modes = !data.IsEmpty ? data[SbrRecord.PsEnableIid..(SbrRecord.PsIccMode + 1)] : default;
                if (_psHeader.Read(modes, !data.IsEmpty && data[SbrRecord.PsHasHeader] != 0, failsChecksum) && !failsChecksum)
                {
                    _failPs = true;
                    _failSettle = FailSettleFrames;
                }

                if (_failPs && PsDecoder.CodesAcrossFrequency(data))
                {
                    _failPs = false;
                    _failSettle = Math.Max(_failSettle, 2);
                }

                // Parameters read with modes that may not be the stream's are not those the next frames add to.
                _failPs |= isFailDoubted && _hadPs;

                ps.Process(element.Real(0), element.Imaginary(0), element.LookAheadReal(0), element.LookAheadImaginary(0), data, element.K2);
                element.Synthesize(0, ps.LeftRe, ps.LeftIm, _sbrPlanar.AsSpan(0, _sbrLines));
                element.SynthesizeSecond(ps.RightRe, ps.RightIm, _sbrPlanar.AsSpan(_sbrLines, _sbrLines));
                output += 2;
                ch += width;
                continue;
            }

            for (int c = 0; c < width; c++)
            {
                element.Synthesize(c, element.Real(c), element.Imaginary(c), _sbrPlanar.AsSpan((output + c) * _sbrLines, _sbrLines));
            }

            output += width;
            ch += width;
        }

        return (withheld, noHeader, beforeHeader);
    }

    // What the walk stored must be something the reconstruction can take; a block that is not is not decoded, and what follows it follows a loss.
    private void Validate(ReadOnlySpan<int> record)
    {
        int slots = record[BlockRecord.Slots];
        if (slots != _channels)
        {
            _lostBefore = true;
            throw new InvalidDataException($"the block holds {Counts.Number(slots)} channel {(slots == 1 ? "stream" : "streams")}, the stream {_channels}");
        }

        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
            int kind = slot[BlockRecord.Kind];
            bool isPairFirst = kind == BlockRecord.KindPairFirst;
            if (isPairFirst && (ch + 1 >= _channels || record[((ch + 1) * BlockRecord.Stride) + BlockRecord.Kind] != BlockRecord.KindPairSecond))
            {
                _lostBefore = true;
                throw new InvalidDataException("the block's channel pair has no second channel");
            }

            int count = slot[BlockRecord.TnsFilters];
            if (count > BlockRecord.TnsMaxFilters)
            {
                _lostBefore = true;
                throw new InvalidDataException("a channel stream has more TNS filters than the decoder takes");
            }
        }
    }

    private void Reset()
    {
        for (int ch = 0; ch < _channels; ch++)
        {
            Array.Clear(_overlap[ch]);
            _previousShape[ch] = FirstShape;
            _elements[ch]?.Reset();
            _ps?.Reset();
        }

        ResetCoupling();
        _mps?.Reset();
        _mpsAnalysis?.Reset();

        _seed = 0;
        if (_predictors is not null)
        {
            foreach (MainPredictor predictor in _predictors)
            {
                predictor.ResetAll();
            }
        }

        if (_ltpHistory is not null)
        {
            foreach (float[] history in _ltpHistory)
            {
                Array.Clear(history);
            }
        }
    }

    // The states of the recursive tools are flushed at the start of each block (docs/design/lossy-decoders.md, "Determinism").
    private void FlushStates()
    {
        if (_predictors is not null)
        {
            foreach (MainPredictor predictor in _predictors)
            {
                predictor.Flush();
            }
        }

        if (_ltpHistory is not null)
        {
            foreach (float[] history in _ltpHistory)
            {
                for (int i = 0; i < history.Length; i++)
                {
                    if (Math.Abs(history[i]) < 1e-30f)
                    {
                        history[i] = 0;
                    }
                }
            }
        }
    }

    // The work of the phases a block's parametric stereo extension carries: every parameter band of every envelope, whatever the resolution.
    private static long PsPhaseWork(ReadOnlySpan<int> record)
    {
        int channelSlots = record[BlockRecord.Slots];
        int sbrSlots = record[BlockRecord.SbrSlots];
        long units = 0;
        for (int s = 0; s < sbrSlots; s++)
        {
            ReadOnlySpan<int> slot = record.Slice((channelSlots + s) * BlockRecord.Stride, BlockRecord.Stride);
            if (slot[SbrRecord.HasPs] == 1 && slot[SbrRecord.Ps + SbrRecord.PsEnableIpdopd] != 0)
            {
                units += (long)PsPhaseUnits * 34 * (slot[SbrRecord.Ps + SbrRecord.PsEnvelopes] + 1);
            }
        }

        return units;
    }

    // The work of the block before it is done: the floor of every output sample, and the stages of each channel that has anything to transform.
    private void Charge(ReadOnlySpan<int> record)
    {
        long units = DecodeWork.ForSample(4) * _lines * (_isMps ? _channels : _outputChannels) * (_isSbr && !_isDownsampledSbr ? 2 : 1);
        if (_isSbr)
        {
            units += (long)SbrUnits * _sbrLines * (_isMps ? _channels : _outputChannels);
        }

        if (_isMps)
        {
            units += (long)MpsUnits * (_mpsPlanar.Length);
        }

        if (_isPs)
        {
            units += PsPhaseWork(record);
        }

        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
            _isSilent[ch] = IsSilent(slot) && !UsesPrediction(slot);
        }

        for (int ch = 0; ch + 1 < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
            if (slot[BlockRecord.Kind] == BlockRecord.KindPairFirst
                && (slot[BlockRecord.MsMask] is 1 or 2 || HasIntensity(record.Slice((ch + 1) * BlockRecord.Stride, BlockRecord.Stride))))
            {
                // Mid/side and intensity stereo mix the pair: its channels are silent only together.
                bool both = _isSilent[ch] && _isSilent[ch + 1];
                _isSilent[ch] = both;
                _isSilent[ch + 1] = both;
            }
        }

        WakeCoupledTargets(record);

        for (int ch = 0; ch < _channels; ch++)
        {
            ReadOnlySpan<int> slot = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
            bool isShort = slot[BlockRecord.WindowSequence] == 2;
            ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
            int coded = offsets[Math.Min(slot[BlockRecord.MaxSfb], isShort ? _shortBands : _longBands)] * (isShort ? 8 : 1);
            units += (long)OverlapUnits * _lines;
            if (_predictors is not null)
            {
                units += (long)(isShort ? 1 : PredictionUnits) * _predictionLines;
            }

            if (_ltpHistory is not null)
            {
                units += (long)LtpHistoryUnits * _lines;
                if (UsedLtpLag(slot) >= 0)
                {
                    units += (long)LtpUnits * _lines;
                    units += (long)OddFactorUnits * OddFactor(_lines) * _lines;
                }
            }

            if (_isSilent[ch])
            {
                continue;
            }

            units += (long)DequantizeUnits * coded;
            units += (long)(isShort ? ShortTransformUnits : LongTransformUnits) * _lines;
            units += (long)OddFactorUnits * OddFactor(isShort ? _shortLines : _lines) * _lines;
            if (_isEld || _isLowDelay)
            {
                units += (long)EldWindowUnits * _lines;
            }
            if (slot[BlockRecord.Kind] is BlockRecord.KindPairFirst or BlockRecord.KindPairSecond)
            {
                units += (long)StereoUnits * coded;
            }

            if (HasNoise(slot))
            {
                units += (long)NoiseUnits * coded;
            }

            if ((slot[BlockRecord.Flags] & BlockRecord.FlagTns) != 0)
            {
                int filters = Math.Min(slot[BlockRecord.TnsFilters], BlockRecord.TnsMaxFilters);
                for (int f = 0; f < filters; f++)
                {
                    // The TNS analysis filter of long-term prediction's loop does the work of the synthesis filter again.
                    units += (long)Math.Min(slot[BlockRecord.Tns + (f * BlockRecord.TnsFilterInts) + 2], _maxTnsOrder) * (isShort ? _shortLines : _lines) * (UsedLtpLag(slot) >= 0 ? 2 : 1);
                }
            }
        }

        units += CouplingWork(record);
        _context.AddWork(units);
    }

    // The odd factor of the FFT length (lines / 2) of a transform of lines coefficients: 15 for 960, 480 and 120, 3 for 768, 1 for the powers of two.
    private static int OddFactor(int lines)
    {
        int half = lines / 2;
        int odd = half / (half & -half);
        return odd > 1 ? odd : 0;
    }

    // A channel stream with no quantized value, no noise substitution and no intensity stereo reconstructs to nothing.
    private static bool IsSilent(ReadOnlySpan<int> slot)
    {
        if ((slot[BlockRecord.Flags] & BlockRecord.FlagPulse) != 0 && slot[BlockRecord.PulseCount] > 0)
        {
            return false;
        }

        int groups = slot[BlockRecord.Groups];
        int maxSfb = slot[BlockRecord.MaxSfb];
        for (int g = 0; g < groups; g++)
        {
            for (int sfb = 0; sfb < maxSfb; sfb++)
            {
                if (slot[BlockRecord.Codebooks + (g * 64) + sfb] >= 13)
                {
                    return false;
                }
            }
        }

        ReadOnlySpan<int> values = slot.Slice(BlockRecord.Spectrum, MaxLines);
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasIntensity(ReadOnlySpan<int> second)
    {
        int groups = second[BlockRecord.Groups];
        int maxSfb = second[BlockRecord.MaxSfb];
        for (int g = 0; g < groups; g++)
        {
            for (int sfb = 0; sfb < maxSfb; sfb++)
            {
                if (second[BlockRecord.Codebooks + (g * 64) + sfb] >= 14)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasNoise(ReadOnlySpan<int> slot)
    {
        int groups = slot[BlockRecord.Groups];
        int maxSfb = slot[BlockRecord.MaxSfb];
        for (int g = 0; g < groups; g++)
        {
            for (int sfb = 0; sfb < maxSfb; sfb++)
            {
                if (slot[BlockRecord.Codebooks + (g * 64) + sfb] == 13)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Inverse quantization (4.6.2.1) and the scalefactors (4.6.2.3) into the channel's spectrum, in the order of the windows' lines: for eight short windows, window w's line k at
    // w * 128 + k. The values of bands that code noise or intensity stereo stay zero.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Dequantize(int ch, ReadOnlySpan<int> slot)
    {
        float[] spectrum = _spectrum[ch];
        Array.Clear(spectrum);
        if (_isSilent[ch])
        {
            return;
        }

        int sequence = slot[BlockRecord.WindowSequence];
        bool isShort = sequence == 2;
        int maxSfb = Math.Min(slot[BlockRecord.MaxSfb], isShort ? _shortBands : _longBands);
        ReadOnlySpan<int> values = slot.Slice(BlockRecord.Spectrum, MaxLines);
        if (!isShort && (slot[BlockRecord.Flags] & BlockRecord.FlagPulse) != 0)
        {
            // Pulse data (4.6.3.3) adds to the magnitudes of long windows; a value of zero takes the pulse as a negative one, as libxaac's ixheaacd_huffman_dec does.
            values.CopyTo(_quantized);
            int count = slot[BlockRecord.PulseCount];
            int start = slot[BlockRecord.PulseStart];
            if (start < _longBands)
            {
                int k = _longOffsets[start];
                for (int i = 0; i < count && i < 4; i++)
                {
                    k += slot[BlockRecord.Pulses + (2 * i)];
                    if (k >= _lines)
                    {
                        break;
                    }

                    int amplitude = slot[BlockRecord.Pulses + (2 * i) + 1];
                    _quantized[k] += _quantized[k] > 0 ? amplitude : -amplitude;
                }
            }

            values = _quantized;
        }

        if (!isShort)
        {
            for (int sfb = 0; sfb < maxSfb; sfb++)
            {
                int book = slot[BlockRecord.Codebooks + sfb];
                if (book is < 1 or > 11)
                {
                    continue;
                }

                float gain = Tables.Gain[Math.Clamp(slot[BlockRecord.ScaleFactors + sfb], 0, 255)];
                for (int k = _longOffsets[sfb]; k < _longOffsets[sfb + 1]; k++)
                {
                    spectrum[k] = Dequantized(values[k], gain);
                }
            }

            return;
        }

        int groups = slot[BlockRecord.Groups];
        int lengths = slot[BlockRecord.GroupLengths];
        int window = 0;
        int position = 0;
        for (int g = 0; g < groups; g++)
        {
            int length = (lengths >> (4 * g)) & 15;
            for (int sfb = 0; sfb < maxSfb; sfb++)
            {
                int width = _shortOffsets[sfb + 1] - _shortOffsets[sfb];
                int book = slot[BlockRecord.Codebooks + (g * 64) + sfb];
                if (book is >= 1 and <= 11)
                {
                    float gain = Tables.Gain[Math.Clamp(slot[BlockRecord.ScaleFactors + (g * 64) + sfb], 0, 255)];
                    for (int w = 0; w < length; w++)
                    {
                        int target = ((window + w) * _shortLines) + _shortOffsets[sfb];
                        int source = position + (w * width);
                        for (int k = 0; k < width; k++)
                        {
                            spectrum[target + k] = Dequantized(values[source + k], gain);
                        }
                    }
                }

                position += length * width;
            }

            window += length;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Dequantized(int value, float gain)
    {
        if (value == 0)
        {
            return 0;
        }

        float magnitude = Tables.Pow43[Math.Min(Math.Abs(value), Tables.MaxQuantized)] * gain;
        return value < 0 ? -magnitude : magnitude;
    }

    // Mid/side stereo (4.6.8.1) where the pair's common window sets it, in the order of the tools of Figure 4.2 (4.1.1.2): mid/side first, then noise substitution
    // (NoiseSubstitution), then intensity stereo (IntensityStereo). Mid/side needs the common window, so both channels share their layout; it skips a band where either channel codes noise
    // (4.6.8.1.3, 4.6.13.3: the shared noise of a band that both code is NoiseSubstitution's) and a band of intensity stereo in the second channel (4.6.8.1.3).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void MidSide(ReadOnlySpan<int> first, ReadOnlySpan<int> second, int ch)
    {
        int mask = first[BlockRecord.MsMask];
        if (!IsMidSide(first, second))
        {
            return;
        }

        float[] left = _spectrum[ch];
        float[] right = _spectrum[ch + 1];
        bool isShort = second[BlockRecord.WindowSequence] == 2;
        int groups = second[BlockRecord.Groups];
        int lengths = second[BlockRecord.GroupLengths];
        ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
        int bands = isShort ? _shortBands : _longBands;
        int maxSfb = Math.Min(first[BlockRecord.MaxSfb], bands);
        int rightMaxSfb = Math.Min(second[BlockRecord.MaxSfb], bands);
        int window = 0;
        for (int g = 0; g < groups; g++)
        {
            int length = isShort ? (lengths >> (4 * g)) & 15 : 1;
            for (int sfb = 0; sfb < maxSfb; sfb++)
            {
                int band = (g * 64) + sfb;
                int rightBook = sfb < rightMaxSfb ? second[BlockRecord.Codebooks + band] : 0;
                if ((mask == 2 || first[BlockRecord.MidSide + band] != 0) && first[BlockRecord.Codebooks + band] != 13 && rightBook < 13)
                {
                    for (int w = 0; w < length; w++)
                    {
                        int at = ((window + w) * (isShort ? _shortLines : 0)) + offsets[sfb];
                        for (int k = 0; k < offsets[sfb + 1] - offsets[sfb]; k++)
                        {
                            float l = left[at + k];
                            float r = right[at + k];
                            left[at + k] = l + r;
                            right[at + k] = l - r;
                        }
                    }
                }
            }

            window += length;
        }
    }

    private static bool IsMidSide(ReadOnlySpan<int> first, ReadOnlySpan<int> second) => first[BlockRecord.MsMask] is 1 or 2
        && first[BlockRecord.WindowSequence] == second[BlockRecord.WindowSequence] && first[BlockRecord.Groups] == second[BlockRecord.Groups]
        && first[BlockRecord.GroupLengths] == second[BlockRecord.GroupLengths];

    // Intensity stereo (4.6.8.2) from the first channel, noise included, into the bands of the second that code it, as libxaac does: it follows the second channel's own layout (its
    // window sequence, groups and bands) over the first channel's spectrum at the same lines, whatever the first channel's window is (ixheaacd_intensity_stereo_process). The
    // sign inverts where the band's mid/side flag is set and the mask is 1 (4.6.8.2.3: invert_intensity is 1 - 2 * ms_used only for ms_mask_present 1, else 1).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void IntensityStereo(ReadOnlySpan<int> first, ReadOnlySpan<int> second, int ch)
    {
        float[] left = _spectrum[ch];
        float[] right = _spectrum[ch + 1];
        bool isFlagged = first[BlockRecord.MsMask] == 1 && IsMidSide(first, second);
        bool isShort = second[BlockRecord.WindowSequence] == 2;
        int groups = second[BlockRecord.Groups];
        int lengths = second[BlockRecord.GroupLengths];
        ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
        int bands = isShort ? _shortBands : _longBands;
        int maxSfb = Math.Min(first[BlockRecord.MaxSfb], bands);
        int rightMaxSfb = Math.Min(second[BlockRecord.MaxSfb], bands);
        int window = 0;
        for (int g = 0; g < groups; g++)
        {
            int length = isShort ? (lengths >> (4 * g)) & 15 : 1;
            for (int sfb = 0; sfb < rightMaxSfb; sfb++)
            {
                int band = (g * 64) + sfb;
                int rightBook = second[BlockRecord.Codebooks + band];
                if (rightBook >= 14)
                {
                    float scale = Tables.IntensityGain[Math.Clamp(second[BlockRecord.ScaleFactors + band], -255, 255) + 255];
                    bool isInverted = isFlagged && sfb < maxSfb && first[BlockRecord.MidSide + band] != 0;
                    if (isInverted == ((rightBook & 1) != 0))
                    {
                        scale = -scale;
                    }

                    for (int w = 0; w < length; w++)
                    {
                        int at = ((window + w) * (isShort ? _shortLines : 0)) + offsets[sfb];
                        for (int k = 0; k < offsets[sfb + 1] - offsets[sfb]; k++)
                        {
                            right[at + k] = left[at + k] * scale;
                        }
                    }
                }
            }

            window += length;
        }
    }

    // Noise substitution (4.6.13) after mid/side stereo and before intensity stereo (Figure 4.2): each band of codebook 13 takes random values of the energy its noise energy gives. The generator is the
    // linear congruential one of ixheaacd_gen_rand_vec (seed 0 at the start of the stream and after a gap, one for all channels); a band that mid/side stereo flags in a pair gets the
    // same noise in both channels, the second channel starting from the seed the first started that band with. libxaac keeps that seed for each band and not for each window of a
    // group, which gives the second channel another noise than the first in eight short windows grouped; here each window of the group has its own.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void NoiseSubstitution(int ch, ReadOnlySpan<int> slot, ReadOnlySpan<int> first)
    {
        int groups = slot[BlockRecord.Groups];
        int maxSfb = slot[BlockRecord.MaxSfb];
        bool isShort = slot[BlockRecord.WindowSequence] == 2;
        ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
        maxSfb = Math.Min(maxSfb, isShort ? _shortBands : _longBands);
        int lengths = slot[BlockRecord.GroupLengths];
        float[] spectrum = _spectrum[ch];
        bool isPair = slot[BlockRecord.Kind] is BlockRecord.KindPairFirst or BlockRecord.KindPairSecond;
        int mask = slot[BlockRecord.MsMask];
        int window = 0;
        for (int g = 0; g < groups; g++)
        {
            int length = isShort ? (lengths >> (4 * g)) & 15 : 1;
            for (int w = 0; w < length; w++)
            {
                for (int sfb = 0; sfb < maxSfb; sfb++)
                {
                    int band = (g * 64) + sfb;
                    if (slot[BlockRecord.Codebooks + band] != 13)
                    {
                        continue;
                    }

                    bool isCorrelated = isPair && mask is 1 or 2 && (mask == 2 || (first.IsEmpty ? slot[BlockRecord.MidSide + band] : first[BlockRecord.MidSide + band]) != 0);
                    int index = ((window + w) * 64) + sfb;
                    bool isSecond = slot[BlockRecord.Kind] == BlockRecord.KindPairSecond;
                    bool isShared = isCorrelated && isSecond && _hasNoiseSeed[index];
                    int seed;
                    if (isShared)
                    {
                        seed = _noiseSeeds[index];
                    }
                    else
                    {
                        seed = _seed;
                        if (isCorrelated && !isSecond)
                        {
                            _noiseSeeds[index] = seed;
                            _hasNoiseSeed[index] = true;
                        }
                    }

                    int energy = Math.Clamp(slot[BlockRecord.ScaleFactors + band], -100, 155);
                    int at = ((window + w) * (isShort ? _shortLines : 0)) + offsets[sfb];
                    Noise(spectrum.AsSpan(at, offsets[sfb + 1] - offsets[sfb]), ref seed, Tables.NoiseGain[energy + 100]);
                    if (!isShared)
                    {
                        _seed = seed;
                    }
                }
            }

            window += length;
        }
    }

    // ixheaacd_gen_rand_vec: seed = 1664525 * seed + 1013904223, each value the seed shifted right by 3, scaled to the energy 'gain' squared.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Noise(Span<float> band, ref int seed, float gain)
    {
        double energy = 0;
        for (int k = 0; k < band.Length; k++)
        {
            seed = unchecked((1664525 * seed) + 1013904223);
            int value = seed >> 3;
            band[k] = value;
            energy += (double)value * value;
        }

        if (energy <= 0)
        {
            return;
        }

        float scale = (float)(gain / Math.Sqrt(energy));
        for (int k = 0; k < band.Length; k++)
        {
            band[k] *= scale;
        }
    }

    // Temporal noise shaping (4.6.9.3): per window the filters of the stored list, each an all-pole filter over the lines of the bands it covers, as libxaac's
    // ixheaacd_aac_tns_process takes the ranges: the filters of a window chain downward from the window's last band, clamped to the most bands TNS covers at the sample rate and to
    // max_sfb.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void TemporalNoiseShaping(float[] spectrum, int ch, ReadOnlySpan<int> slot, bool isAnalysis)
    {
        if (_isSilent[ch])
        {
            return;
        }

        bool isShort = slot[BlockRecord.WindowSequence] == 2;
        ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
        int bands = isShort ? _shortBands : _longBands;
        int maxBands = isShort ? Tables.TnsMaxBands[Math.Min(_rateIndex, Tables.TnsMaxBands.Length - 1)][1] : _tnsMaxBandsLong[Math.Min(_rateIndex, _tnsMaxBandsLong.Length - 1)];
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
            int order = Math.Min(slot[at + 2], _maxTnsOrder);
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

            // The parcor coefficients to the filter's: a(m, i) = a(m - 1, i) + k(m) a(m - 1, m - i) (4.6.9.3).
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
            if (isAnalysis)
            {
                // The analysis filter of the long-term prediction's loop (4.6.7.4.1): the inverse of the synthesis, an all-zero filter over the values before filtering.
                for (int n = 0; n < size; n++)
                {
                    int line = baseLine + (downward ? end - 1 - n : start + n);
                    float x = spectrum[line];
                    float y = x;
                    int past = Math.Min(n, order);
                    for (int j = 1; j <= past; j++)
                    {
                        y += _lpc[j] * _history[j - 1];
                    }

                    for (int j = order - 1; j > 0; j--)
                    {
                        _history[j] = _history[j - 1];
                    }

                    _history[0] = x;
                    spectrum[line] = y;
                }

                continue;
            }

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

                // A filter near its poles on crafted values can reach infinity, and an infinity minus an infinity in the transform is a NaN whose sign depends on the platform: the values
                // saturate, as libxaac's do (a spectrum of 10^30 sums to 10^33 over 1,024 lines).
                y = Math.Clamp(y, -SpectrumLimit, SpectrumLimit);
                _history[0] = y;
                spectrum[line] = y;
            }
        }
    }

    // The groups of Table 63 that the bands using prediction cover (ISO/IEC 13818-7 13.3.3), for the trust of DependencyTrust; zero where the block uses none.
    private uint UsedGroups(ReadOnlySpan<int> slot)
    {
        if (_predictors is null || (slot[BlockRecord.Prediction] & BlockRecord.PredictionPresent) == 0 || slot[BlockRecord.WindowSequence] == 2)
        {
            return 0;
        }

        ulong used = (uint)slot[BlockRecord.PredictionUsedLow] | ((ulong)(uint)slot[BlockRecord.PredictionUsedHigh] << 32);
        int bands = Math.Min(Math.Min(slot[BlockRecord.MaxSfb], _longBands), BandTables.PredictionMax[_rateIndex]);
        uint groups = 0;
        for (int sfb = 0; sfb < bands; sfb++)
        {
            if (((used >> sfb) & 1) != 0 && slot[BlockRecord.Codebooks + sfb] < 13)
            {
                groups |= _bandGroups[sfb];
            }
        }

        return groups;
    }

    // The lag of the long-term prediction of the block where it predicts at all, else -1: ltp_data_present with a band that takes it (a long window; noise bands do not).
    private int UsedLtpLag(ReadOnlySpan<int> slot)
    {
        if (_ltpHistory is null || slot[BlockRecord.LtpPresent] == 0 || slot[BlockRecord.WindowSequence] == 2)
        {
            return -1;
        }

        ulong used = (uint)slot[BlockRecord.LtpUsedLow] | ((ulong)(uint)slot[BlockRecord.LtpUsedHigh] << 32);
        int bands = Math.Min(Math.Min(slot[BlockRecord.MaxSfb], _longBands), PredictionBandsLimit);
        for (int sfb = 0; sfb < bands; sfb++)
        {
            if (((used >> sfb) & 1) != 0 && slot[BlockRecord.Codebooks + sfb] != 13)
            {
                return slot[BlockRecord.LtpLag] + _ltpOffset;
            }
        }

        return -1;
    }

    // A channel stream whose prediction adds to what it codes, so that it is not silent where it codes nothing.
    private bool UsesPrediction(ReadOnlySpan<int> slot) => UsedGroups(slot) != 0 || UsedLtpLag(slot) >= 0;

    // AAC Main's prediction (ISO/IEC 13818-7 13.3.2) of one channel's block: the lines of the bands that use it add the estimate to what the stream codes, noise bands reset
    // their predictors, and every predictor adapts to the value the line ends with. An eight-short block resets them all (13.3.3).
    private void Predict(int ch, ReadOnlySpan<int> slot)
    {
        MainPredictor predictor = _predictors![ch];
        if (slot[BlockRecord.WindowSequence] == 2)
        {
            predictor.ResetAll();
            return;
        }

        Span<byte> modes = _modes;
        modes.Clear();
        bool isPresent = (slot[BlockRecord.Prediction] & BlockRecord.PredictionPresent) != 0;
        ulong used = (uint)slot[BlockRecord.PredictionUsedLow] | ((ulong)(uint)slot[BlockRecord.PredictionUsedHigh] << 32);
        int bands = Math.Min(Math.Min(slot[BlockRecord.MaxSfb], _longBands), BandTables.PredictionMax[_rateIndex]);
        for (int sfb = 0; sfb < bands; sfb++)
        {
            int book = slot[BlockRecord.Codebooks + sfb];
            byte mode = book == 13 ? (byte)2 : isPresent && ((used >> sfb) & 1) != 0 && book < 14 ? (byte)1 : (byte)0;
            if (mode != 0)
            {
                modes.Slice(_longOffsets[sfb], _longOffsets[sfb + 1] - _longOffsets[sfb]).Fill(mode);
            }
        }

        predictor.Process(_spectrum[ch], modes[.._predictionLines]);
        if ((slot[BlockRecord.Prediction] & BlockRecord.PredictionReset) != 0 && slot[BlockRecord.PredictionGroup] is >= 1 and <= 30)
        {
            predictor.ResetGroup(slot[BlockRecord.PredictionGroup]);
        }
    }

    // The trust the reset of a group gives back (DependencyTrust), after the block.
    // A block that fails its checksum gives nothing back to the failed-checksum trust: its window sequence and reset group are data the failed CRC covers, so the decoder's reset of a group
    // may not be the encoder's.
    private void Resynchronize(int ch, ReadOnlySpan<int> slot, bool failsChecksum)
    {
        if (slot[BlockRecord.WindowSequence] == 2)
        {
            _gap.ResynchronizeAll(ch);
            if (!failsChecksum)
            {
                _fail.ResynchronizeAll(ch);
            }
        }
        else if ((slot[BlockRecord.Prediction] & BlockRecord.PredictionReset) != 0 && slot[BlockRecord.PredictionGroup] is >= 1 and <= 30)
        {
            _gap.Resynchronize(ch, slot[BlockRecord.PredictionGroup]);
            if (!failsChecksum)
            {
                _fail.Resynchronize(ch, slot[BlockRecord.PredictionGroup]);
            }
        }
    }

    // Long-term prediction (ISO/IEC 14496-3 4.6.7.3): the prediction of the window from the decoder's output at the lag, scaled by the coefficient, windowed as the block is and
    // moved to the frequency domain, through the TNS analysis filter where the block has TNS (4.6.7.4.1), added to the bands the stream flags. x_rec(i - lag) is the output before
    // the block for i - lag below 0, the overlap, the windowed second half of the last block's transform, for the next 1,024 samples, and zero after.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void LongTermPrediction(int ch, ReadOnlySpan<int> slot)
    {
        float[] input = _ltpInput!;
        float[] history = _ltpHistory![ch];
        float[] overlap = _overlap[ch];
        int lag = slot[BlockRecord.LtpLag];
        float coefficient = Tables.LtpCoefficients[slot[BlockRecord.LtpCoefficient] & 7];
        int sequence = slot[BlockRecord.WindowSequence];
        int shape = slot[BlockRecord.WindowShape] & 1;
        int previous = _previousShape[ch] == FirstShape ? shape : _previousShape[ch];
        BuildWindow(sequence, previous, shape, _ltpWindow!);
        float[] window = _ltpWindow!;
        for (int i = 0; i < 2 * _lines; i++)
        {
            int at = i - _ltpOffset - lag;
            float value = at < 0 ? history[_ltpHistoryLength + at] : at < _lines ? overlap[at] : 0f;
            input[i] = coefficient * value * window[i];
        }

        float[] spectrum = _ltpSpectrum!;
        _forward!.Forward(input, spectrum, LtpTransformScale);
        if ((slot[BlockRecord.Flags] & BlockRecord.FlagTns) != 0)
        {
            TemporalNoiseShaping(spectrum, ch, slot, true);
        }

        ulong used = (uint)slot[BlockRecord.LtpUsedLow] | ((ulong)(uint)slot[BlockRecord.LtpUsedHigh] << 32);
        int bands = Math.Min(Math.Min(slot[BlockRecord.MaxSfb], _longBands), PredictionBandsLimit);
        float[] target = _spectrum[ch];
        for (int sfb = 0; sfb < bands; sfb++)
        {
            if (((used >> sfb) & 1) == 0 || slot[BlockRecord.Codebooks + sfb] == 13)
            {
                continue;
            }

            for (int k = _longOffsets[sfb]; k < _longOffsets[sfb + 1]; k++)
            {
                target[k] = Math.Clamp(target[k] + Math.Clamp(spectrum[k], -LtpLimit, LtpLimit), -LtpLimit, LtpLimit);
            }
        }
    }

    // The window of a long block (4.6.11.3): the rising half of the previous block's shape, or for a long stop the short one between flat parts, and the falling half of this
    // block's shape, or for a long start the short one.
    private void BuildWindow(int sequence, int previous, int shape, float[] window)
    {
        float[] rise = _longRise[previous];
        float[] fall = _longRise[shape];
        if (sequence == 3)
        {
            float[] shortRise = _shortRise[previous];
            for (int n = 0; n < _shortStart; n++)
            {
                window[n] = 0;
            }

            for (int n = 0; n < _shortLines; n++)
            {
                window[_shortStart + n] = shortRise[n];
            }

            for (int n = _shortStart + _shortLines; n < _lines; n++)
            {
                window[n] = 1;
            }
        }
        else
        {
            for (int n = 0; n < _lines; n++)
            {
                window[n] = rise[n];
            }
        }

        if (sequence == 1)
        {
            float[] shortFall = _shortRise[shape];
            for (int n = 0; n < _shortStart; n++)
            {
                window[_lines + n] = 1;
            }

            for (int n = 0; n < _shortLines; n++)
            {
                window[_lines + _shortStart + n] = shortFall[_shortLines - 1 - n];
            }

            for (int n = _shortStart + _shortLines; n < _lines; n++)
            {
                window[_lines + n] = 0;
            }
        }
        else
        {
            for (int n = 0; n < _lines; n++)
            {
                window[_lines + n] = fall[_lines - 1 - n];
            }
        }
    }

    // The inverse MDCT of ER AAC ELD (4.6.20.2): the DCT-IV of the lines extended to 4 frames of samples, x[n] = -(1/N) * sum spec[k] cos(2 pi/N (n + n0)(k + 1/2)) with N = 2 lines and
    // n0 = (-N/2 + 1)/2, windowed by w_LD of four frames, and each frame's output is the sum of the first frame of its own window and the later frames of the three before.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void SynthesizeEld(int ch, Span<float> output, float[] overlap, bool silent)
    {
        int lines = _lines;
        if (silent)
        {
            Array.Clear(_raw);
        }
        else
        {
            _longTransform.Transform(_spectrum[ch], _raw);
        }


        // _raw[i] is D(i + lines / 2) of the DCT-IV D(m) of the lines, for m = lines / 2 to 5 * lines / 2 - 1; D(-1 - m) = D(m), D(2 * lines - 1 - m) = -D(m), and the period is 4 * lines.
        // Locals here and CopyTo below, not fields read at every index and copy loops: on ARM64 (Neoverse-N2) some processes ran that form at under
        // half of its usual speed (DecoderWorkTests, "aac-eld").
        Span<float> block = _eldBlock;
        float[] raw = _raw;
        ReadOnlySpan<int> source = _eldSource;
        ReadOnlySpan<float> factor = _eldFactor;
        for (int n = 0; n < source.Length; n++)
        {
            block[n] = raw[source[n]] * factor[n];
        }

        // The sum of the four overlapping windows on the timeline of the block's first sample: the first lines / 4 samples of the window are zero, so the samples from lines / 4 on are final
        // with this block and are its output (the decoder has no delay for them), and the rest is kept for the blocks after.
        for (int n = 0; n < 3 * lines; n++)
        {
            block[n] += overlap[n];
        }

        int skip = lines / 4;
        block.Slice(skip, lines).CopyTo(output);
        block.Slice(lines, 3 * lines).CopyTo(overlap);
    }

    // The filter bank (4.6.11): the inverse MDCT of the window or windows, the window shape of the sequence, and the overlap-add with the previous window's second half, into the
    // channel's samples; the second half of this window's output is kept.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Synthesize(int ch, ReadOnlySpan<int> slot)
    {
        Span<float> output = _planar.AsSpan(ch * _lines, _lines);
        float[] overlap = _overlap[ch];
        int sequence = slot[BlockRecord.WindowSequence];
        int shape = slot[BlockRecord.WindowShape] & 1;
        int previous = _previousShape[ch] == FirstShape ? shape : _previousShape[ch];
        _previousShape[ch] = shape;
        if (_isEld)
        {
            SynthesizeEld(ch, output, overlap, _isSilent[ch]);
            return;
        }

        if (_isSilent[ch])
        {
            overlap.AsSpan(0, _lines).CopyTo(output);
            Array.Clear(overlap);
            return;
        }

        Span<float> block = _window;
        if (sequence != 2)
        {
            _longTransform.Transform(_spectrum[ch], _raw);
            float[] rise = _longRise[previous];
            float[] fall = _longRise[shape];
            for (int n = 0; n < _lines; n++)
            {
                block[n] = _raw[n] * rise[n];
            }

            if (sequence == 3)
            {
                // Long stop: the left half is zero up to the short window's start, then the short rise of the previous shape, then one.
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

            if (sequence == 1)
            {
                // Long start: one up to the short window's start, then the short fall, then zero.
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

        for (int n = 0; n < _lines; n++)
        {
            output[n] = overlap[n] + block[n];
            overlap[n] = block[_lines + n];
        }
    }
}
