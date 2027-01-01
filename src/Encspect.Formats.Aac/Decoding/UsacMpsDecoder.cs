using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// MPEG Surround 2-1-2 (ISO/IEC 23003-3 and 23003-1) of Extended HE-AAC for stereoConfigIndex 1 to 3: the QMF domain of the mono downmix (and, with a residual, of the residual channel) becomes the QMF
// domains of the left and the right channel. The parameters of a frame (channel level differences, inter-channel coherences, phase differences) are added up against the frame before, mapped
// to the parameter bands, interpolated over the time slots between the parameter sets, and form the upmix matrices; a hybrid filter bank splits the lowest QMF bands, a decorrelator makes
// the diffuse signal, and temporal shaping tools reshape the envelope. The structure, the parameter decoding and the tables follow libxaac (github.com/ittiam-systems/libxaac at 2fbadd5,
// Apache 2.0, Copyright (C) The Android Open Source Project; the notice is in THIRD-PARTY-NOTICES.md): ixheaacd_mps_parse.c, ixheaacd_mps_dec.c, ixheaacd_mps_pre_mix.c,
// ixheaacd_mps_smoothing.c, ixheaacd_mps_hybrid_filt.c, ixheaacd_mps_decorr.c, ixheaacd_mps_temp_process.c and ixheaacd_mps_temp_reshape.c, in single precision. libxaac's three ways to
// mix (without the pre-matrix, with it, and with a residual) give the same values, so one general way computes them; the pre-matrix of unity only counts in the first frame and where
// smoothing is on, and runs there as libxaac's does. Where libxaac reads a field it did not set (the interpolation of the last parameter set toward the next frame), the value is held.
internal sealed class UsacMpsDecoder
{
    private const int MaxSlots = 64;
    private const int Bands = 28;
    private const int Hybrid = 71;
    private const int QmfBands = 64;
    private const int MaxSets = 9;
    private const int Taps = 13;
    private const int History = Taps - 1;
    private const int MaxDelay = 11;
    // The longest decorrelator filter's coefficients, low delay's of order 15.
    private const int MaxOrder = 16;
    private const float AbsoluteThreshold = 1e-9f * 32768f * 32768f;

    // The entries of a parameter set's matrices: the pre-matrix gain, the residual matrix (rows 0 and 1 of columns 0 and 1), its imaginary part of column 0 and the decorrelated column.
    private const int M1 = 0;
    private const int R00 = 1;
    private const int R10 = 2;
    private const int R01 = 3;
    private const int R11 = 4;
    private const int I0 = 5;
    private const int I1 = 6;
    private const int D01 = 7;
    private const int D11 = 8;
    private const int Entries = 9;

    private static readonly int[] StrideTable = [1, 2, 5, 28];
    private static readonly float[] SmoothingTime = [1f / 64f, 1f / 128f, 1f / 256f, 1f / 512f];
    private static readonly int[][] ProcessingBands = [[], [], [], [], MpsTableData.ProcessingBands4, MpsTableData.ProcessingBands5, [], MpsTableData.ProcessingBands7, [], [], MpsTableData.ProcessingBands10, [], [], [], MpsTableData.ProcessingBands14, [], [], [], [], [], MpsTableData.ProcessingBands20, [], [], [], [], [], [], [], MpsTableData.ProcessingBands28];
    private static readonly float[][] DecorrelatorNumerators = [MpsTableData.DecorrelatorNumerator0, MpsTableData.DecorrelatorNumerator1, MpsTableData.DecorrelatorNumerator2, MpsTableData.DecorrelatorNumerator3];
    private static readonly float[][] DecorrelatorDenominators = [MpsTableData.DecorrelatorDenominator0, MpsTableData.DecorrelatorDenominator1, MpsTableData.DecorrelatorDenominator2, MpsTableData.DecorrelatorDenominator3];
    private const int PiQ28 = 843314880;
    private const int PiQ27 = 421657440;
    private const float OneByQ28 = 1f / 268435456f;

    private readonly int _slots;
    private readonly int _bands;
    private readonly int _phaseBands;
    private readonly int _resBands;
    private readonly bool _isResidual;
    private readonly bool _hasPhaseCoding;
    private readonly bool _highRate;
    private readonly int _phaseCoding;
    private readonly int _temporalShaping;
    private readonly int _envelopeQuantization;
    private readonly float _inputGain;
    private readonly int[] _map;
    private readonly int[] _decorrelatorBin = new int[Hybrid];
    private readonly int[] _decorrelatorDelay = new int[Hybrid];

    // The parameter decoding's state across frames, one for each kind (channel level differences, coherences, phase differences).
    private readonly int[][] _lastData = [new int[Bands], new int[Bands], new int[Bands]];
    private readonly int[][] _indexPrevious = [new int[Bands], new int[Bands], new int[Bands]];
    private readonly int[] _coarsePrevious = new int[3];
    private readonly int[][] _compact = [new int[MaxSets * Bands], new int[MaxSets * Bands], new int[MaxSets * Bands]];
    private readonly int[][] _modes = [new int[8], new int[8], new int[8]];
    private readonly int[][] _setCoarse = [new int[MaxSets], new int[MaxSets], new int[MaxSets]];
    private readonly int[][] _setStride = [new int[MaxSets], new int[MaxSets], new int[MaxSets]];
    private readonly int[][] _index = [new int[MaxSets * Bands], new int[MaxSets * Bands], new int[MaxSets * Bands]];

    private int _sets;
    private readonly int[] _paramSlots = new int[MaxSets];
    private readonly int[] _slotDiff = new int[MaxSets];
    private readonly float[] _inverseSlotDiff = new float[MaxSets];
    private readonly float[] _smoothingInverse = new float[MaxSets];
    private readonly bool[] _smoothingData = new bool[MaxSets * Bands];
    private float _previousSmoothingInverse = 1f / 256f;
    private readonly bool[] _previousSmoothingData = new bool[Bands];

    // How much of a lost state is left in the smoothed matrices of each band (1 is all of it), and whether the smoothing that was on is unknown (Distrust).
    private readonly float[] _smoothingResidue = new float[Bands];
    private bool _isSmoothingUnknown;
    private int _opdSmoothing;
    private bool _phaseMode;

    // The matrices: of each parameter set, the frame before's last, and interpolated over the time slots.
    private readonly float[][] _set = new float[Entries][];
    private readonly float[][] _previous = new float[Entries][];
    private readonly float[][] _perSlot = new float[Entries][];
    // What a loss leaves unknown of the phase smoothing, from the first loss on (null before): the states the stream's decode could be in, and per parameter set number whether
    // the resolution is the stream's.
    private MpsPhaseTrials? _trials;
    private readonly bool[] _isCoarseUnknown = new bool[MaxSets];
    private bool _isPreviousCoarseUnknown;

    // The most sets a frame with phase data has had since the loss: the stored IPD modes of the later ones are from before it.
    private int _phaseSetsSinceLoss;
    private readonly float[] _phaseLeft = new float[MaxSets * Bands];
    private readonly float[] _phaseRight = new float[MaxSets * Bands];
    private readonly float[] _phaseLeftPrevious = new float[Bands];
    private readonly float[] _phaseRightPrevious = new float[Bands];
    private readonly int[] _smoothLeft = new int[Bands];
    private readonly int[] _smoothRight = new int[Bands];
    private readonly float[] _phaseReal = new float[2 * MaxSlots * Bands];
    private readonly float[] _phaseImaginary = new float[2 * MaxSlots * Bands];
    private bool _isFirst = true;
    private bool _preMix;

    // The signals: the analysis of the downmix and of the residual, the input of the decorrelator, the decorrelated signal, the direct and the diffuse output of each channel.
    private readonly float[] _inRe = new float[MaxSlots * Hybrid];
    private readonly float[] _inIm = new float[MaxSlots * Hybrid];
    private readonly float[] _resRe = new float[MaxSlots * Hybrid];
    private readonly float[] _resIm = new float[MaxSlots * Hybrid];
    private readonly float[] _dirInRe = new float[MaxSlots * Hybrid];
    private readonly float[] _dirInIm = new float[MaxSlots * Hybrid];
    private readonly float[] _diffRe = new float[MaxSlots * Hybrid];
    private readonly float[] _diffIm = new float[MaxSlots * Hybrid];
    private readonly float[][] _outRe = [new float[MaxSlots * Hybrid], new float[MaxSlots * Hybrid]];
    private readonly float[][] _outIm = [new float[MaxSlots * Hybrid], new float[MaxSlots * Hybrid]];
    private readonly float[][] _outDiffRe = [new float[MaxSlots * Hybrid], new float[MaxSlots * Hybrid]];
    private readonly float[][] _outDiffIm = [new float[MaxSlots * Hybrid], new float[MaxSlots * Hybrid]];
    private readonly float[] _scratchRe = new float[(MaxSlots + History) * 8];
    private readonly float[] _scratchIm = new float[(MaxSlots + History) * 8];
    private readonly float[] _bufferRe = new float[MaxSlots + History];
    private readonly float[] _bufferIm = new float[MaxSlots + History];
    private readonly float[][] _hybridHistoryRe = [new float[3 * History], new float[3 * History]];
    private readonly float[][] _hybridHistoryIm = [new float[3 * History], new float[3 * History]];
    private readonly float[] _envelope = new float[2 * MaxSlots];
    private readonly float[] _downmixEnvelope = new float[MaxSlots];
    private readonly float[] _directEnvelope = new float[MaxSlots];
    private readonly bool[] _transient = new bool[MaxSlots];
    private readonly int[] _transientPhase = new int[MaxSlots];
    private readonly float[] _tsdRe = new float[MaxSlots * Hybrid];
    private readonly float[] _tsdIm = new float[MaxSlots * Hybrid];

    // The decorrelator's state.
    private readonly float[] _delayRe = new float[Hybrid * MaxDelay];
    private readonly float[] _delayIm = new float[Hybrid * MaxDelay];
    private readonly float[] _stateRe = new float[Hybrid * MaxOrder];
    private readonly float[] _stateIm = new float[Hybrid * MaxOrder];
    private readonly float[] _smoothIn = new float[Bands];
    private readonly float[] _smoothOut = new float[Bands];
    private readonly float[] _decorrelatedRe = new float[MaxSlots];
    private readonly float[] _decorrelatedIm = new float[MaxSlots];

    // The reshaping's state.
    private readonly float[] _periodEnergy = new float[3 * Bands];
    private readonly float[] _averageEnergy = [32768f * 32768f, 32768f * 32768f, 32768f * 32768f];
    private readonly float[] _frameEnergy = new float[3];
    private bool _isTemporalStarted;
    private int _updateCount;

    public bool IsLowDelay => _isLd;

    // The held energies of temporal processing are renewed by the slot's place in the stream: after a loss the count resumes from the slots that have passed, not from zero, since a low delay unit
    // (16 or 15 slots) is no multiple of the 32 slots between renewals.
    public void ResumeAt(long slots) => _updateCount = slots == 0 ? 0 : (int)((slots - 1) % 32) + 1;
    private float _directEnergy;
    private readonly float[] _diffEnergy = new float[2];
    private float _directEnergyPrevious;
    private readonly float[] _diffEnergyPrevious = new float[2];
    private readonly float[] _scaleLast = new float[2];

    // The two output channels' QMF domains.
    private readonly float[][] _qmfRe = [new float[MaxSlots * QmfBands], new float[MaxSlots * QmfBands]];
    private readonly float[][] _qmfIm = [new float[MaxSlots * QmfBands], new float[MaxSlots * QmfBands]];
    private readonly SbrQmf[] _synthesis;

    // Low delay MPEG Surround (ISO/IEC 23003-2 Annex B): no hybrid filter bank, the 32 or 64 subbands of its own bank in place of the 71 hybrid bands, its own decorrelator and band maps.
    private readonly bool _isLd;
    private readonly int _subbands;
    private readonly float[][] _numerators = DecorrelatorNumerators;
    private readonly float[][] _denominators = DecorrelatorDenominators;
    private readonly int[] _energyMap = MpsTableData.ProcessingBands28;

    public UsacMpsDecoder(UsacMpsConfig config, bool isResidual, int slots)
    {
        _synthesis = [new SbrQmf(), new SbrQmf()];
        _subbands = QmfBands;
        _slots = slots;
        _bands = config.ParameterBands;
        _isResidual = isResidual;
        _resBands = isResidual ? config.ResidualBands : 0;
        _hasPhaseCoding = config.HasPhaseCoding;
        _phaseCoding = !config.HasPhaseCoding ? 0 : isResidual ? 2 : 1;
        _phaseBands = config.PhaseBands(isResidual);
        _highRate = config.HasHighRateMode;
        _temporalShaping = config.TemporalShaping;
        _envelopeQuantization = config.EnvelopeQuantizationMode;
        _inputGain = MpsTableData.FixedGainDownmix[config.FixedGainDownmix & 7];
        _map = ProcessingBands[_bands];
        int[] regions = config.DecorrelationConfig switch { 0 => MpsTableData.DecorrelatorRegionsConfig0, 1 => MpsTableData.DecorrelatorRegionsConfig1, _ => MpsTableData.DecorrelatorRegionsConfig2 };
        Allocate(regions, MpsTableData.HybridToQmf, MpsTableData.DecorrelatorDelay);
    }

    // The upmix of low delay MPEG Surround 2-1-2: slots time slots of subbands (32 or 64) bands each.
    public UsacMpsDecoder(LdMpsConfig config, int slots, int subbands)
    {
        _isLd = true;
        _synthesis = [new SbrQmf(isLdMps: true), new SbrQmf(isLdMps: true)];
        _subbands = subbands;
        _slots = slots;
        _bands = config.ParameterBands;
        _temporalShaping = config.TemporalShaping;
        _envelopeQuantization = config.EnvelopeQuantizationMode;
        _inputGain = MpsTableData.FixedGainDownmix[config.FixedGainDownmix & 7];
        _map = _bands switch
        {
            4 => LdMpsTableData.ParameterBands4,
            5 => LdMpsTableData.ParameterBands5,
            7 => LdMpsTableData.ParameterBands7,
            9 => LdMpsTableData.ParameterBands9,
            12 => LdMpsTableData.ParameterBands12,
            15 => LdMpsTableData.ParameterBands15,
            _ => LdMpsTableData.ParameterBands23,
        };
        _energyMap = LdMpsTableData.ParameterBands23;
        _numerators = [[], LdMpsTableData.DecorrelatorNumerator1, LdMpsTableData.DecorrelatorNumerator2, LdMpsTableData.DecorrelatorNumerator3];
        _denominators = [[], LdMpsTableData.DecorrelatorDenominator1, LdMpsTableData.DecorrelatorDenominator2, LdMpsTableData.DecorrelatorDenominator3];
        int[] regions = config.DecorrelationConfig switch { 0 => LdMpsTableData.DecorrelatorRegionsConfig0, 1 => LdMpsTableData.DecorrelatorRegionsConfig1, _ => LdMpsTableData.DecorrelatorRegionsConfig2 };
        Allocate(regions, null, LdMpsTableData.DecorrelatorDelay);
    }

    // The matrices and the decorrelator's bands: regions are the limits (Table B.14 for low delay, whose bands are the subbands themselves, hybridToQmf null).
    private void Allocate(int[] regions, int[]? hybridToQmf, int[] delays)
    {
        for (int e = 0; e < Entries; e++)
        {
            _set[e] = new float[MaxSets * Bands];
            _previous[e] = new float[Bands];
            _perSlot[e] = new float[MaxSlots * Bands];
        }

        for (int i = 0; i < Hybrid; i++)
        {
            int region = 0;
            while (region < 3 && (hybridToQmf is null ? i : hybridToQmf[i]) >= regions[region] - 1)
            {
                region++;
            }

            _decorrelatorBin[i] = region;
            _decorrelatorDelay[i] = delays[region];
        }

        Reset();
    }

    public ReadOnlySpan<float> Real(int channel) => _qmfRe[channel].AsSpan(0, _slots * QmfBands);

    public ReadOnlySpan<float> Imaginary(int channel) => _qmfIm[channel].AsSpan(0, _slots * QmfBands);

    // The parameters the matrices are smoothed from are not those of the stream (a loss): what is smoothed keeps a part of them, which SmoothingResidue tells.
    public void Distrust()
    {
        Array.Fill(_smoothingResidue, 1f);
        _isSmoothingUnknown = true;
        DistrustPhases();
    }

    // The same of the phase smoothing alone.
    public void DistrustPhases()
    {
        _trials ??= new MpsPhaseTrials();
        _trials.Lose();
        Array.Fill(_isCoarseUnknown, true);
        _isPreviousCoarseUnknown = true;
        _phaseSetsSinceLoss = 0;
    }

    // Whether, in any set of the last frame, its first set's start included (the upmix interpolates from there), the stream's decode could have other smoothed phases.
    public bool PhasesDiffer { get; private set; }

    public bool IsFollowingPhases => _trials is not null && _phaseCoding == 1;

    // Subband-domain temporal processing scales the diffuse signal by energies it holds for 32 slots, which come from the matrices.
    public bool HasSubbandShaping => _temporalShaping == 1;

    public float SmoothingResidue
    {
        get
        {
            if (_isSmoothingUnknown)
            {
                return 1;
            }

            float residue = 0;
            for (int pb = 0; pb < _bands; pb++)
            {
                residue = MathF.Max(residue, _smoothingResidue[pb]);
            }

            return residue;
        }
    }

    // Everything that crosses frames, as at the start of a stream (ixheaacd_mps_create).
    public void Reset()
    {
        for (int k = 0; k < 3; k++)
        {
            Array.Clear(_lastData[k]);
            Array.Clear(_indexPrevious[k]);
            Array.Clear(_compact[k]);
            Array.Clear(_modes[k]);
            Array.Clear(_setCoarse[k]);
            Array.Clear(_setStride[k]);
            Array.Clear(_index[k]);
            _coarsePrevious[k] = 0;
        }

        for (int e = 0; e < Entries; e++)
        {
            Array.Clear(_set[e]);
            Array.Clear(_previous[e]);
        }

        Array.Clear(_phaseLeft);
        Array.Clear(_phaseRight);
        Array.Clear(_phaseLeftPrevious);
        Array.Clear(_phaseRightPrevious);
        Array.Clear(_smoothLeft);
        Array.Clear(_smoothRight);
        Array.Clear(_previousSmoothingData);
        _previousSmoothingInverse = 1f / 256f;
        Array.Clear(_smoothingResidue);
        _trials = null;
        Array.Clear(_isCoarseUnknown);
        _isPreviousCoarseUnknown = false;
        PhasesDiffer = false;
        _isSmoothingUnknown = false;
        for (int c = 0; c < 2; c++)
        {
            Array.Clear(_hybridHistoryRe[c]);
            Array.Clear(_hybridHistoryIm[c]);
            _synthesis[c].Reset();
        }

        Array.Clear(_delayRe);
        Array.Clear(_delayIm);
        Array.Clear(_stateRe);
        Array.Clear(_stateIm);
        Array.Clear(_smoothIn);
        Array.Clear(_smoothOut);
        Array.Clear(_periodEnergy);
        Array.Fill(_averageEnergy, 32768f * 32768f);
        Array.Clear(_frameEnergy);
        _isTemporalStarted = false;
        _updateCount = 0;
        _directEnergy = 0;
        Array.Clear(_diffEnergy);
        _directEnergyPrevious = 0;
        Array.Clear(_diffEnergyPrevious);
        Array.Clear(_scaleLast);
        _isFirst = true;
        _sets = 1;
    }

    // One frame: the record of its parameters (MpsRecord), the QMF domain of the downmix (with the bands above bands0 zero) and of the residual (bands1 bands, none where bands1 is 0).
    // Recursive states below 1e-30 are zero at the start of each unit (the determinism rule for decoders); Reset clears them after a gap.
    internal void FlushStates()
    {
        foreach (float[] state in (ReadOnlySpan<float[]>)[_stateRe, _stateIm, _smoothIn, _smoothOut, _periodEnergy, _averageEnergy, _frameEnergy, _diffEnergy, _diffEnergyPrevious, _scaleLast, _delayRe, _delayIm, _hybridHistoryRe[0], _hybridHistoryRe[1], _hybridHistoryIm[0], _hybridHistoryIm[1], _phaseLeftPrevious, _phaseRightPrevious])
        {
            Flush(state);
        }

        foreach (float[] matrix in _previous)
        {
            Flush(matrix);
        }

        if (Math.Abs(_directEnergy) < 1e-30f)
        {
            _directEnergy = 0;
        }

        if (Math.Abs(_directEnergyPrevious) < 1e-30f)
        {
            _directEnergyPrevious = 0;
        }
    }

    private static void Flush(float[] state)
    {
        for (int i = 0; i < state.Length; i++)
        {
            if (Math.Abs(state[i]) < 1e-30f)
            {
                state[i] = 0;
            }
        }
    }

    public void Process(ReadOnlySpan<int> record, ReadOnlySpan<float> downmixRe, ReadOnlySpan<float> downmixIm, int bands0, ReadOnlySpan<float> residualRe, ReadOnlySpan<float> residualIm, int bands1)
    {
        int hybrid0 = bands0 - 3 + 10;
        int hybrid1 = bands1 > 0 ? bands1 - 3 + 10 : 0;
        int hybridMax = _isLd ? _subbands : Math.Min(Hybrid, Math.Max(hybrid0, hybrid1));
        FlushStates();
        FrameDecode(record);
        _preMix = _isFirst;
        BuildMatrices();
        Smooth();
        bool isTsd = record[MpsRecord.TsdEnable] != 0;
        InterpolateMatrices();
        Analyze(downmixRe, downmixIm, bands0, residualRe, residualIm, bands1, hybridMax, hybrid1);
        Prepare(record, isTsd, hybridMax);
        Decorrelate(hybridMax, isTsd);
        Mix(hybridMax, hybrid1);
        if (_temporalShaping == 2 && !_isLd)
        {
            Shape(record, hybridMax);
        }

        TemporalProcess(record, hybridMax);
        Synthesize(hybridMax);
        Store();
        _isFirst = false;
    }

    private static readonly int[] NoRecord = new int[MpsRecord.End];

    // A unit of low delay MPEG Surround whose data are missing or broken: the matrices of the unit before are kept, and the state of the parameters is left as it is. Before the first
    // data the downmix goes to both channels.
    public void Hold(ReadOnlySpan<float> downmixRe, ReadOnlySpan<float> downmixIm, int bands0)
    {
        FlushStates();
        for (int e = 0; e < Entries; e++)
        {
            for (int t = 0; t < _slots; t++)
            {
                _previous[e].AsSpan(0, Bands).CopyTo(_perSlot[e].AsSpan(t * Bands, Bands));
                if (_isFirst && e is M1 or R00 or R10)
                {
                    _perSlot[e].AsSpan(t * Bands, Bands).Fill(1);
                }
            }
        }

        _preMix = false;
        Analyze(downmixRe, downmixIm, bands0, default, default, 0, _subbands, 0);
        Prepare(NoRecord, false, _subbands);
        Decorrelate(_subbands, false);
        Mix(_subbands, 0);
        TemporalProcess(NoRecord, _subbands);
        Synthesize(_subbands);
    }

    // Whether the frame's parameters no longer depend on the frame before: it is independent, or in every kind of data in use its first set resets to the default (data mode 0) or carries values
    // that do not add to the previous ones (not coded across time; a pair predicted from its second set looks at the second). The sets after the first add to the frame's own.
    internal static bool CodesAcrossFrequency(ReadOnlySpan<int> r)
    {
        if (r[MpsRecord.Valid] != 1)
        {
            return false;
        }

        if (r[MpsRecord.Independent] != 0)
        {
            return true;
        }

        int kinds = r[MpsRecord.PhaseMode] != 0 ? 3 : 2;
        for (int kind = 0; kind < kinds; kind++)
        {
            int mode = r[MpsRecord.KindAt(kind) + MpsRecord.Modes];
            if (mode == 0)
            {
                continue;
            }

            if (mode != 3)
            {
                return false;
            }

            ReadOnlySpan<int> first = r.Slice(MpsRecord.SetAt(kind, 0), MpsRecord.SetStride);
            bool dependsOnTheFrameBefore = first[MpsRecord.Pair] == 1 && first[MpsRecord.Direction] != 0
                ? r[MpsRecord.SetAt(kind, 1) + MpsRecord.Coding] == MpsRecord.CodingTime
                : first[MpsRecord.Coding] == MpsRecord.CodingTime;
            if (dependsOnTheFrameBefore)
            {
                return false;
            }
        }

        return true;
    }

    // ---- The parameters of the frame (ixheaacd_mps_ecdata_decoding, ixheaacd_mps_frame_decode)

    private void FrameDecode(ReadOnlySpan<int> r)
    {
        _sets = Math.Clamp(r[MpsRecord.Sets], 1, MaxSets - 1);
        for (int i = 0; i < _sets; i++)
        {
            _paramSlots[i] = r[MpsRecord.ParameterSlots + i];
        }

        _phaseMode = _hasPhaseCoding && r[MpsRecord.PhaseMode] != 0;
        _opdSmoothing = _phaseMode ? r[MpsRecord.OpdSmoothing] : 0;
        DecodeKind(MpsRecord.Cld, r, _bands);
        DecodeKind(MpsRecord.Icc, r, _bands);
        if (_phaseMode)
        {
            DecodeKind(MpsRecord.Ipd, r, _phaseBands);
        }
        else
        {
            for (int pb = 0; pb < _phaseBands; pb++)
            {
                _lastData[MpsRecord.Ipd][pb] = 0;
                _indexPrevious[MpsRecord.Ipd][pb] = 0;
                for (int i = 0; i < _sets; i++)
                {
                    _compact[MpsRecord.Ipd][(i * Bands) + pb] = 0;
                }
            }
        }

        bool extended = _paramSlots[_sets - 1] != _slots - 1;
        MapKind(MpsRecord.Cld, extended);
        MapKind(MpsRecord.Icc, extended);
        if (_hasPhaseCoding)
        {
            MapKind(MpsRecord.Ipd, extended);
        }

        MapSmoothing(r, extended);
        if (extended)
        {
            _sets++;
            _paramSlots[_sets - 1] = _slots - 1;
        }

        _slotDiff[0] = Math.Min(_paramSlots[0] + 1, MaxSlots);
        _inverseSlotDiff[0] = 1f / _slotDiff[0];
        for (int i = 1; i < _sets; i++)
        {
            _slotDiff[i] = _paramSlots[i] - _paramSlots[i - 1];
            if (_slotDiff[i] <= 0 || _slotDiff[0] + _slotDiff[i] > MaxSlots)
            {
                throw new InvalidDataException("The parameter sets of the MPEG Surround frame do not follow each other");
            }

            _inverseSlotDiff[i] = 1f / _slotDiff[i];
        }
    }

    // The data sets of one kind, added up against the sets before (ixheaacd_mps_ecdata_decoding and the combining of ixheaacd_mps_ecdatapairdec): the values of each set land in _compact.
    private void DecodeKind(int kind, ReadOnlySpan<int> r, int bandStop)
    {
        int at = MpsRecord.KindAt(kind);
        int[] modes = _modes[kind];
        for (int i = 0; i < _sets; i++)
        {
            modes[i] = r[at + MpsRecord.Modes + i];
        }

        int[] last = _lastData[kind];
        int oldCoarse = _coarsePrevious[kind];
        int setIndex = 0;
        bool pair = false;
        Span<int> strides = stackalloc int[Bands + 2];
        for (int i = 0; i < _sets; i++)
        {
            if (modes[i] == 0)
            {
                Array.Clear(last, 0, bandStop);
                oldCoarse = 0;
            }

            if (modes[i] != 3)
            {
                continue;
            }

            if (pair)
            {
                pair = false;
                continue;
            }

            ReadOnlySpan<int> first = r.Slice(MpsRecord.SetAt(kind, setIndex), MpsRecord.SetStride);
            pair = first[MpsRecord.Pair] == 1;
            int coarse = first[MpsRecord.Coarse];
            int stride = first[MpsRecord.Stride];
            _setCoarse[kind][setIndex] = coarse;
            if (kind == MpsRecord.Ipd)
            {
                _isCoarseUnknown[setIndex] = false;
                if (pair)
                {
                    _isCoarseUnknown[setIndex + 1] = false;
                }
            }

            _setStride[kind][setIndex] = stride;
            if (pair)
            {
                _setCoarse[kind][setIndex + 1] = coarse;
                _setStride[kind][setIndex + 1] = stride;
            }

            if (coarse != oldCoarse)
            {
                if (oldCoarse != 0)
                {
                    CoarseToFine(last, kind, 0, bandStop);
                }
                else
                {
                    for (int b = 0; b < bandStop; b++)
                    {
                        last[b] /= 2;
                    }
                }
            }

            int dataBands = StrideMap(stride, bandStop, strides);
            for (int pb = 0; pb < dataBands; pb++)
            {
                last[pb] = last[strides[pb]];
            }

            ReadOnlySpan<int> second = pair ? r.Slice(MpsRecord.SetAt(kind, setIndex + 1), MpsRecord.SetStride) : default;
            Combine(kind, first, second, coarse != 0, dataBands, last, setIndex);
            int[] compact = _compact[kind];
            int lastSet = setIndex + (pair ? 1 : 0);
            for (int pb = 0; pb < dataBands; pb++)
            {
                for (int j = strides[pb]; j < strides[pb + 1]; j++)
                {
                    int value = compact[(lastSet * Bands) + pb];
                    last[j] = kind == MpsRecord.Ipd ? value & (coarse != 0 ? 7 : 15) : value;
                }
            }

            oldCoarse = coarse;
            setIndex += pair ? 2 : 1;
        }
    }

    private void Combine(int kind, ReadOnlySpan<int> first, ReadOnlySpan<int> second, bool coarse, int bands, int[] history, int setIndex)
    {
        bool pair = !second.IsEmpty;
        int[] compact = _compact[kind];
        int at0 = setIndex * Bands;
        int at1 = (setIndex + 1) * Bands;
        if (first[MpsRecord.Coding] == MpsRecord.CodingPcm)
        {
            for (int i = 0; i < bands; i++)
            {
                compact[at0 + i] = first[MpsRecord.Values + i];
                if (pair)
                {
                    compact[at1 + i] = second[MpsRecord.Values + i];
                }
            }

            return;
        }

        int offset = kind == MpsRecord.Cld ? (coarse ? 7 : 15) : 0;
        int lsb = kind == MpsRecord.Ipd && !coarse ? 1 : 0;
        bool mixed = first[MpsRecord.MixedTime] != 0;
        bool forwards = pair && first[MpsRecord.Direction] != 0;
        Span<int> acc0 = stackalloc int[Bands];
        Span<int> acc1 = stackalloc int[Bands];
        bool time0 = first[MpsRecord.Coding] == MpsRecord.CodingTime;
        bool time1 = pair && second[MpsRecord.Coding] == MpsRecord.CodingTime;
        if (!forwards)
        {
            if (!time0)
            {
                Accumulate(first, bands, acc0);
            }
            else
            {
                for (int i = 0; i < bands; i++)
                {
                    int msb = history[i] + offset;
                    if (lsb != 0)
                    {
                        msb >>= 1;
                    }

                    acc0[i] = msb + first[MpsRecord.Values + i];
                }

                if (mixed)
                {
                    acc0[0] = first[MpsRecord.Values];
                }
            }

            if (pair)
            {
                if (!time1)
                {
                    Accumulate(second, bands, acc1);
                }
                else
                {
                    for (int i = 0; i < bands; i++)
                    {
                        acc1[i] = acc0[i] + second[MpsRecord.Values + i];
                    }

                    if (mixed)
                    {
                        acc1[0] = second[MpsRecord.Values];
                    }
                }
            }
        }
        else
        {
            Accumulate(second, bands, acc1);
            if (!time0)
            {
                Accumulate(first, bands, acc0);
            }
            else
            {
                for (int i = 0; i < bands; i++)
                {
                    acc0[i] = acc1[i] - first[MpsRecord.Values + i];
                }

                if (mixed)
                {
                    acc0[0] = first[MpsRecord.Values];
                }
            }
        }

        for (int i = 0; i < bands; i++)
        {
            compact[at0 + i] = ((acc0[i] << lsb) | ((first[MpsRecord.Lsb] >> i) & lsb)) - offset;
            if (pair)
            {
                compact[at1 + i] = ((acc1[i] << lsb) | ((second[MpsRecord.Lsb] >> i) & lsb)) - offset;
            }
        }
    }

    private static void Accumulate(ReadOnlySpan<int> set, int bands, Span<int> output)
    {
        int sum = 0;
        for (int i = 0; i < bands; i++)
        {
            sum += set[MpsRecord.Values + i];
            output[i] = sum;
        }
    }

    private static void CoarseToFine(int[] data, int kind, int start, int count)
    {
        for (int i = start; i < start + count; i++)
        {
            data[i] <<= 1;
            if (kind == MpsRecord.Cld)
            {
                if (data[i] == -14)
                {
                    data[i] = -15;
                }
                else if (data[i] == 14)
                {
                    data[i] = 15;
                }
            }
        }
    }

    // ixheaacd_mps_getstridemap: the bands where each data band starts.
    private static int StrideMap(int stride, int bandStop, Span<int> strides)
    {
        int factor = StrideTable[stride];
        int dataBands = ((bandStop - 1) / factor) + 1;
        strides[0] = 0;
        for (int pb = 1; pb <= dataBands; pb++)
        {
            strides[pb] = strides[pb - 1] + factor;
        }

        int offset = 0;
        while (strides[dataBands] > bandStop)
        {
            if (offset < dataBands)
            {
                offset++;
            }
            else
            {
                offset = 1;
            }

            for (int i = offset; i <= dataBands; i++)
            {
                strides[i]--;
            }
        }

        return dataBands;
    }

    // ixheaacd_mps_createmapping: the parameter bands each of the data bands of a stride spans.
    private static void CreateMapping(Span<int> map, int bands, int factor)
    {
        int outBands = Math.Max(((bands - 1) / factor) + 1, 1);
        int achieved = outBands * factor;
        int difference = bands - achieved;
        Span<int> widths = stackalloc int[Bands + 1];
        for (int i = 0; i < outBands; i++)
        {
            widths[i] = factor;
        }

        int increment;
        int k;
        if (difference > 0)
        {
            increment = -1;
            k = outBands - 1;
        }
        else
        {
            increment = 1;
            k = 0;
        }

        while (difference != 0)
        {
            widths[k] -= increment;
            k += increment;
            difference += increment;
            if (k >= outBands)
            {
                if (difference > 0)
                {
                    k = outBands - 1;
                }
                else if (difference < 0)
                {
                    k = 0;
                }
            }
        }

        map[0] = 0;
        for (int i = 0; i < outBands; i++)
        {
            map[i + 1] = map[i] + widths[i];
        }
    }

    // ixheaacd_mps_mapindexdata: the parameter sets of a kind in the parameter bands, interpolated where a set only says so.
    private void MapKind(int kind, bool extended)
    {
        int[] index = _index[kind];
        int[] previous = _indexPrevious[kind];
        int[] modes = _modes[kind];
        int[] compact = _compact[kind];
        Span<bool> interpolate = stackalloc bool[MaxSets];
        Span<int> coarse = stackalloc int[MaxSets];
        Span<int> map = stackalloc int[Bands + 2];
        int setIndex = 0;
        bool isLastUnknown = false;
        for (int i = 0; i < _sets; i++)
        {
            interpolate[i] = false;
            int at = i * Bands;
            switch (modes[i])
            {
                case 0:
                    coarse[i] = 0;
                    Array.Clear(index, at, _bands);
                    Array.Clear(previous, 0, _bands);
                    _coarsePrevious[kind] = 0;
                    isLastUnknown = false;
                    if (kind == MpsRecord.Ipd)
                    {
                        _isPreviousCoarseUnknown = false;
                    }

                    break;
                case 1:
                case 2:
                    Array.Copy(previous, 0, index, at, _bands);
                    coarse[i] = _coarsePrevious[kind];
                    isLastUnknown = _isPreviousCoarseUnknown;
                    interpolate[i] = modes[i] == 2;
                    break;
                default:
                    int factor = StrideTable[_setStride[kind][setIndex]];
                    int dataBands = ((_bands - 1) / factor) + 1;
                    CreateMapping(map, _bands, factor);
                    for (int d = 0; d < dataBands; d++)
                    {
                        int value = compact[(setIndex * Bands) + d];
                        for (int j = map[d]; j < map[d + 1]; j++)
                        {
                            index[at + j] = value;
                        }
                    }

                    Array.Copy(index, at, previous, 0, _bands);
                    _coarsePrevious[kind] = _setCoarse[kind][setIndex];
                    coarse[i] = _setCoarse[kind][setIndex];
                    if (kind == MpsRecord.Ipd)
                    {
                        isLastUnknown = _isCoarseUnknown[setIndex];
                        _isPreviousCoarseUnknown = isLastUnknown;
                    }

                    setIndex++;
                    break;
            }
        }

        if (kind == MpsRecord.Ipd)
        {
            // A frame without phase data walks the stored modes. Past the sets a frame with phase data has had since the loss, they are from before it.
            if (_phaseMode)
            {
                _phaseSetsSinceLoss = Math.Max(_phaseSetsSinceLoss, _sets);
            }
            else if (_trials is not null && _sets > _phaseSetsSinceLoss)
            {
                isLastUnknown = true;
                _isPreviousCoarseUnknown = true;
            }
        }

        // The set added at the frame's end has the last one's resolution, by the number the threshold of the phase smoothing is read with (IsIpdCoarse). libxaac leaves that entry as it was; FDK AAC's
        // output, as a black box, is this decoder's.
        if (kind == MpsRecord.Ipd && extended)
        {
            _setCoarse[kind][_sets] = coarse[_sets - 1];
            _isCoarseUnknown[_sets] = isLastUnknown;
        }

        for (int i = 0; i < _sets; i++)
        {
            if (coarse[i] == 1)
            {
                CoarseToFine(index, kind, i * Bands, _bands);
            }
        }

        int i1 = -1;
        for (int i = 0; i < _sets; i++)
        {
            if (!interpolate[i])
            {
                i1 = i;
            }

            int i2 = i;
            while (i2 < _sets && interpolate[i2])
            {
                i2++;
            }

            int x1;
            if (i1 == -1)
            {
                x1 = 0;
                i1 = 0;
            }
            else
            {
                x1 = _paramSlots[i1];
            }

            if (!interpolate[i])
            {
                continue;
            }

            int xi = _paramSlots[i];
            int x2 = i2 < _sets ? _paramSlots[i2] : _slots - 1;
            for (int band = 0; band < _bands; band++)
            {
                int y1 = index[(i1 * Bands) + band];
                int y2 = i2 < _sets ? index[(i2 * Bands) + band] : y1;
                int yi = 0;
                if (kind == MpsRecord.Ipd)
                {
                    if (y2 - y1 > 8)
                    {
                        y1 += 16;
                    }

                    if (y1 - y2 > 8)
                    {
                        y2 += 16;
                    }

                    if (x2 != x1)
                    {
                        yi = (y1 + ((xi - x1) * (y2 - y1) / (x2 - x1))) % 16;
                    }
                }
                else if (x2 != x1)
                {
                    yi = y1 + ((xi - x1) * (y2 - y1) / (x2 - x1));
                }

                index[(i * Bands) + band] = yi;
            }
        }

        for (int ps = 0; ps < _sets; ps++)
        {
            for (int band = 0; band < _bands; band++)
            {
                if (kind == MpsRecord.Cld)
                {
                    index[(ps * Bands) + band] = Math.Clamp(index[(ps * Bands) + band], -15, 15);
                }
                else if (kind == MpsRecord.Icc)
                {
                    index[(ps * Bands) + band] = Math.Clamp(index[(ps * Bands) + band], 0, 7);
                }
            }
        }

        if (extended)
        {
            Array.Copy(index, (_sets - 1) * Bands, index, _sets * Bands, _bands);
        }
    }

    // ixheaacd_mps_dec_and_mapframesmg: the time constant and the bands of the smoothing of each set.
    private void MapSmoothing(ReadOnlySpan<int> r, bool extended)
    {
        Span<int> map = stackalloc int[Bands + 2];
        for (int ps = 0; ps < _sets; ps++)
        {
            int at = ps * Bands;
            switch (r[MpsRecord.SmoothMode + ps])
            {
                case 0:
                    _smoothingInverse[ps] = 1f / 256f;
                    Array.Clear(_smoothingData, at, _bands);
                    break;
                case 1:
                    _smoothingInverse[ps] = ps > 0 ? _smoothingInverse[ps - 1] : _previousSmoothingInverse;
                    for (int pb = 0; pb < _bands; pb++)
                    {
                        _smoothingData[at + pb] = ps > 0 ? _smoothingData[at - Bands + pb] : _previousSmoothingData[pb];
                    }

                    break;
                case 2:
                    _smoothingInverse[ps] = SmoothingTime[r[MpsRecord.SmoothTime + ps] & 3];
                    Array.Fill(_smoothingData, true, at, _bands);
                    break;
                default:
                    _smoothingInverse[ps] = SmoothingTime[r[MpsRecord.SmoothTime + ps] & 3];
                    int factor = StrideTable[r[MpsRecord.SmoothStride + ps] & 3];
                    int groups = ((_bands - 1) / factor) + 1;
                    CreateMapping(map, _bands, factor);
                    int flags = r[MpsRecord.SmoothData + ps];
                    for (int g = 0; g < groups; g++)
                    {
                        for (int pb = map[g]; pb < map[g + 1]; pb++)
                        {
                            _smoothingData[at + pb] = ((flags >> g) & 1) != 0;
                        }
                    }

                    break;
            }
        }

        for (int ps = 0; ps < _sets; ps++)
        {
            // Mode 1 keeps the smoothing before it; any other states its own.
            _isSmoothingUnknown &= r[MpsRecord.SmoothMode + ps] == 1;
        }

        _previousSmoothingInverse = _smoothingInverse[_sets - 1];
        for (int pb = 0; pb < _bands; pb++)
        {
            _previousSmoothingData[pb] = _smoothingData[((_sets - 1) * Bands) + pb];
        }

        if (extended)
        {
            _smoothingInverse[_sets] = _smoothingInverse[_sets - 1];
            Array.Copy(_smoothingData, (_sets - 1) * Bands, _smoothingData, _sets * Bands, _bands);
        }
    }

    // ---- The matrices (ixheaacd_pre_and_mix_matrix_calculation, ixheaacd_mps_pre_matrix_mix_matrix_smoothing)

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void BuildMatrices()
    {
        Span<float> h = stackalloc float[6 * Bands];
        Span<float> hi = stackalloc float[2 * Bands];
        int[] cld = _index[MpsRecord.Cld];
        int[] icc = _index[MpsRecord.Icc];
        int[] ipd = _index[MpsRecord.Ipd];
        for (int ps = 0; ps < _sets; ps++)
        {
            h.Clear();
            hi.Clear();
            switch (_phaseCoding)
            {
                case 0:
                    if (_isResidual)
                    {
                        Prediction(ps, h, hi, cld, icc, ipd);
                    }
                    else
                    {
                        UpmixCore(ps, h, cld, icc);
                    }

                    break;
                case 1:
                    UpmixCore(ps, h, cld, icc);
                    PhaseDifferences(ps, cld, icc, ipd);
                    break;
                default:
                    Prediction(ps, h, hi, cld, icc, ipd);
                    break;
            }

            for (int pb = 0; pb < _bands; pb++)
            {
                int at = (ps * Bands) + pb;
                _set[M1][at] = 1f;
                _set[R00][at] = h[(pb * 6) + 0];
                _set[R10][at] = h[(pb * 6) + 1];
                _set[D01][at] = h[(pb * 6) + 2];
                _set[D11][at] = h[(pb * 6) + 3];
                _set[R01][at] = h[(pb * 6) + 4];
                _set[R11][at] = h[(pb * 6) + 5];
                _set[I0][at] = hi[(pb * 2) + 0];
                _set[I1][at] = hi[(pb * 2) + 1];
            }
        }

        SmoothPhases();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void UpmixCore(int ps, Span<float> h, int[] cld, int[] icc)
    {
        for (int band = 0; band < _bands; band++)
        {
            int c = cld[(ps * Bands) + band] + 15;
            int i = icc[(ps * Bands) + band] & 7;
            float left = MpsTableData.LevelGain[c];
            float right = MpsTableData.LevelGain[30 - c];
            h[band * 6] = MpsTableData.CosineTable[(i * 31) + c] * left;
            h[(band * 6) + 1] = MpsTableData.CosineTable[(i * 31) + 30 - c] * right;
            h[(band * 6) + 2] = MpsTableData.SineTable[(i * 31) + c] * left;
            h[(band * 6) + 3] = -MpsTableData.SineTable[(i * 31) + 30 - c] * right;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void PhaseDifferences(int ps, int[] cld, int[] icc, int[] ipd)
    {
        int bands = _phaseMode ? _phaseBands : 0;
        for (int band = 0; band < bands; band++)
        {
            int c = cld[(ps * Bands) + band] + 15;
            int p = ipd[(ps * Bands) + band] & 15;
            int i = icc[(ps * Bands) + band];
            int opd = c == 15 && p == 8 ? 0 : MpsTableData.PhaseAngleQ28[(((p * 8) + i) * 31) + c];
            _phaseLeft[(ps * Bands) + band] = Wrap(opd) * OneByQ28;
            _phaseRight[(ps * Bands) + band] = Wrap(opd - MpsTableData.IpdDequantizationQ28[p]) * OneByQ28;
        }

        for (int band = bands; band < _bands; band++)
        {
            _phaseLeft[(ps * Bands) + band] = 0;
            _phaseRight[(ps * Bands) + band] = 0;
        }
    }

    private static int Wrap(int phase)
    {
        const int twoPi = 2 * PiQ28;
        while (phase < 0)
        {
            phase += twoPi;
        }

        while (phase >= twoPi)
        {
            phase -= twoPi;
        }

        return phase;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Prediction(int ps, Span<float> h, Span<float> hi, int[] cld, int[] icc, int[] ipd)
    {
        for (int band = 0; band < _bands; band++)
        {
            int c = cld[(ps * Bands) + band] + 15;
            int i = icc[(ps * Bands) + band];
            int p = ipd[(ps * Bands) + band] & 15;
            int o = band * 6;
            if (band < _phaseBands && c == 15 && i == 0 && p == 8)
            {
                const float gain = 0.416666667f;
                if (band < _resBands)
                {
                    h[o] = gain;
                    h[o + 1] = gain;
                    h[o + 4] = gain;
                    h[o + 5] = -gain;
                }
                else
                {
                    h[o] = gain;
                    h[o + 1] = -gain;
                }

                continue;
            }

            int ip = band < _phaseBands ? p : 0;
            int at = (((ip * 8) + i) * 31) + c;
            float weight = MpsTableData.PredictionWeight[at];
            float real = MpsTableData.PredictionRealWeight[at];
            float imaginary = MpsTableData.PredictionImaginaryWeight[at];
            h[o] = weight - real;
            hi[band * 2] = -imaginary;
            h[o + 1] = weight + real;
            hi[(band * 2) + 1] = imaginary;
            if (band < _resBands)
            {
                h[o + 4] = weight;
                h[o + 5] = -weight;
            }
            else
            {
                float beta = MpsTableData.PredictionBeta[(((p * 8) + i) * 31) + c];
                h[o + 2] = beta;
                h[o + 3] = -beta;
            }
        }
    }

    // ixheaacd_mps_smoothing_opd: the phases of the sets, smoothed over time in the fixed point of libxaac (Q27 and Q28) where the frame asks for it.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void SmoothPhases()
    {
        PhasesDiffer = false;
        if (!_hasPhaseCoding || _phaseCoding != 1)
        {
            return;
        }

        PhasesDiffer = TrialsDiffer();
        int last = (_sets - 1) * Bands;
        if (_opdSmoothing == 0)
        {
            for (int pb = 0; pb < _bands; pb++)
            {
                _smoothLeft[pb] = (int)(_phaseLeft[last + pb] * 268435456f) >> 1;
                _smoothRight[pb] = (int)(_phaseRight[last + pb] * 268435456f) >> 1;
                _trials?.Restate(pb);
            }

            return;
        }

        const int fifty = 117127067;
        const int twentyFive = 58563533;
        for (int ps = 0; ps < _sets; ps++)
        {
            int threshold = IsIpdCoarse(ps) ? fifty : twentyFive;
            bool unknown = _trials is not null && _isCoarseUnknown[ps];
            for (int pb = 0; pb < _bands; pb++)
            {
                int l = (int)(_phaseLeft[(ps * Bands) + pb] * 268435456f) >> 1;
                int r = (int)(_phaseRight[(ps * Bands) + pb] * 268435456f) >> 1;
                _trials?.Step(pb, _smoothLeft[pb], _smoothRight[pb], l, r, _slotDiff[ps], unknown ? twentyFive : threshold, unknown ? fifty : threshold);
                SmoothPhase(ref _smoothLeft[pb], ref _smoothRight[pb], l, r, _slotDiff[ps], threshold);
                _phaseLeft[(ps * Bands) + pb] = (_smoothLeft[pb] << 1) * OneByQ28;
                _phaseRight[(ps * Bands) + pb] = (_smoothRight[pb] << 1) * OneByQ28;
            }

            PhasesDiffer |= TrialsDiffer();
        }
    }

    private bool TrialsDiffer()
    {
        if (_trials is null)
        {
            return false;
        }

        for (int pb = 0; pb < _bands; pb++)
        {
            if (_trials.Differs(pb, _smoothLeft[pb], _smoothRight[pb]))
            {
                return true;
            }
        }

        return false;
    }

    // One step of the smoothing of one band's two phases toward l and r, which the threshold switches off where the difference between them moves too fast (ISO/IEC 23003-3 7.11.2.3).
    // Returns how far the phase difference moved, which the threshold is compared with.
    internal static int SmoothPhase(ref int smoothLeft, ref int smoothRight, int l, int r, int slots, int threshold)
    {
        int delta = slots * 8388608;
        int oneMinusDelta = 1073741824 - delta;
        while (l > smoothLeft + PiQ27)
        {
            l -= 2 * PiQ27;
        }

        while (l < smoothLeft - PiQ27)
        {
            l += 2 * PiQ27;
        }

        while (r > smoothRight + PiQ27)
        {
            r -= 2 * PiQ27;
        }

        while (r < smoothRight - PiQ27)
        {
            r += 2 * PiQ27;
        }

        smoothLeft = (MultiplyShift(delta, l) + MultiplyShift(oneMinusDelta, smoothLeft)) << 1;
        smoothRight = (MultiplyShift(delta, r) + MultiplyShift(oneMinusDelta, smoothRight)) << 1;
        int tmp = (l - r) - (smoothLeft - smoothRight);
        while (tmp > PiQ27)
        {
            tmp -= 2 * PiQ27;
        }

        while (tmp < -PiQ27)
        {
            tmp += 2 * PiQ27;
        }

        int moved = Math.Abs(tmp);
        if (moved > threshold)
        {
            smoothLeft = l;
            smoothRight = r;
        }

        while (smoothLeft > 2 * PiQ27)
        {
            smoothLeft -= 2 * PiQ27;
        }

        while (smoothLeft < 0)
        {
            smoothLeft += 2 * PiQ27;
        }

        while (smoothRight > 2 * PiQ27)
        {
            smoothRight -= 2 * PiQ27;
        }

        while (smoothRight < 0)
        {
            smoothRight += 2 * PiQ27;
        }

        return moved;
    }

    // bsQuantCoarseIpd is read by the number of the parameter set where the data sets are numbered, as libxaac does and FDK AAC's output shows (a quirk kept as it is).
    private bool IsIpdCoarse(int ps) => ps < MaxSets && _setCoarse[MpsRecord.Ipd][ps] != 0;

    private static int MultiplyShift(int a, int b) => (int)(((long)a * b) >> 32) << 1;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Smooth()
    {
        int start = _isResidual ? _resBands : 0;
        for (int ps = 0; ps < _sets; ps++)
        {
            float delta = _slotDiff[ps] * _smoothingInverse[ps];
            float oneMinus = 1f - delta;
            for (int pb = start; pb < _bands; pb++)
            {
                if (!_smoothingData[(ps * Bands) + pb])
                {
                    _smoothingResidue[pb] = 0;
                    continue;
                }

                _smoothingResidue[pb] *= oneMinus;

                for (int e = 0; e < Entries; e++)
                {
                    float[] set = _set[e];
                    float before = ps == 0 ? _previous[e][pb] : set[((ps - 1) * Bands) + pb];
                    set[(ps * Bands) + pb] = (delta * set[(ps * Bands) + pb]) + (oneMinus * before);
                }

                _preMix = true;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void InterpolateMatrices()
    {
        for (int e = 0; e < Entries; e++)
        {
            Interpolate(_set[e], _previous[e], _perSlot[e]);
        }

        if (_phaseCoding == 1)
        {
            for (int pb = 0; pb < _bands; pb++)
            {
                InterpolatePhase(pb, _phaseLeft, _phaseLeftPrevious, 0);
                InterpolatePhase(pb, _phaseRight, _phaseRightPrevious, 1);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Interpolate(float[] set, float[] previous, float[] output)
    {
        for (int pb = 0; pb < _bands; pb++)
        {
            int ts = 0;
            float ks = _inverseSlotDiff[0];
            float ms = set[pb];
            float ls = previous[pb];
            float step = ks * (ms - ls);
            float value = ls + step;
            for (int i = 1; i <= _slotDiff[0]; i++)
            {
                output[(ts * Bands) + pb] = value;
                value += step;
                ts++;
            }

            for (int ps = 1; ps < _sets; ps++)
            {
                ks = _inverseSlotDiff[ps];
                ms = set[(ps * Bands) + pb];
                ls = set[((ps - 1) * Bands) + pb];
                step = ks * (ms - ls);
                value = ls + step;
                for (int i = 1; i <= _slotDiff[ps]; i++)
                {
                    output[(ts * Bands) + pb] = value;
                    value += step;
                    ts++;
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static float AngleInterpolation(float angle1, float angle2, float alpha, out float step)
    {
        const float pi = (float)Math.PI;
        while (angle2 - angle1 > pi)
        {
            angle1 += 2f * pi;
        }

        while (angle1 - angle2 > pi)
        {
            angle2 += 2f * pi;
        }

        step = angle2 - angle1;
        return ((1 - alpha) * angle1) + (alpha * angle2);
    }

    // ixheaacd_mps_phase_interpolation: the cosine and sine of the phase of each time slot, row 0 for the left and 1 for the right channel.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void InterpolatePhase(int pb, float[] phase, float[] previous, int row)
    {
        int ts = 0;
        float alpha = _inverseSlotDiff[0];
        float t = AngleInterpolation(previous[pb], phase[pb], alpha, out float step);
        step *= alpha;
        for (int i = 1; i <= _slotDiff[0]; i++)
        {
            _phaseReal[(((row * MaxSlots) + ts) * Bands) + pb] = (float)DetMath.Cos(t);
            _phaseImaginary[(((row * MaxSlots) + ts) * Bands) + pb] = (float)DetMath.Sin(t);
            t += step;
            ts++;
        }

        for (int ps = 1; ps < _sets; ps++)
        {
            alpha = _inverseSlotDiff[ps];
            t = AngleInterpolation(phase[((ps - 1) * Bands) + pb], phase[(ps * Bands) + pb], alpha, out step);
            step *= alpha;
            for (int i = 1; i <= _slotDiff[ps]; i++)
            {
                _phaseReal[(((row * MaxSlots) + ts) * Bands) + pb] = (float)DetMath.Cos(t);
                _phaseImaginary[(((row * MaxSlots) + ts) * Bands) + pb] = (float)DetMath.Sin(t);
                t += step;
                ts++;
            }
        }
    }

    // The matrices of the last set become the previous ones of the next frame.
    private void Store()
    {
        int last = (_sets - 1) * Bands;
        for (int e = 0; e < Entries; e++)
        {
            Array.Copy(_set[e], last, _previous[e], 0, _bands);
        }

        Array.Copy(_phaseLeft, last, _phaseLeftPrevious, 0, _bands);
        Array.Copy(_phaseRight, last, _phaseRightPrevious, 0, _bands);
    }

    // ---- The hybrid filter bank (ixheaacd_mps_qmf_hybrid_analysis, ixheaacd_mps_qmf_hybrid_synthesis)

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Analyze(ReadOnlySpan<float> downmixRe, ReadOnlySpan<float> downmixIm, int bands0, ReadOnlySpan<float> residualRe, ReadOnlySpan<float> residualIm, int bands1, int hybridMax, int hybrid1)
    {
        Array.Clear(_inRe);
        Array.Clear(_inIm);
        Array.Clear(_resRe);
        Array.Clear(_resIm);
        if (_isLd)
        {
            SubbandAnalysis(downmixRe, downmixIm, Math.Min(bands0, _subbands));
            return;
        }

        HybridAnalysis(0, downmixRe, downmixIm, bands0, _inRe, _inIm);
        if (_resBands > 0 && bands1 > 0)
        {
            HybridAnalysis(1, residualRe, residualIm, bands1, _resRe, _resIm);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void HybridAnalysis(int channel, ReadOnlySpan<float> qmfRe, ReadOnlySpan<float> qmfIm, int bands, float[] outRe, float[] outIm)
    {
        float[] historyRe = _hybridHistoryRe[channel];
        float[] historyIm = _hybridHistoryIm[channel];
        for (int band = 0; band < 3; band++)
        {
            for (int n = 0; n < History; n++)
            {
                _bufferRe[n] = historyRe[(band * History) + n];
                _bufferIm[n] = historyIm[(band * History) + n];
            }

            for (int t = 0; t < _slots; t++)
            {
                _bufferRe[History + t] = _inputGain * qmfRe[(t * QmfBands) + band];
                _bufferIm[History + t] = _inputGain * qmfIm[(t * QmfBands) + band];
            }

            if (band == 0)
            {
                EightBandFilter(outRe, outIm);
            }
            else
            {
                TwoBandFilter(band, outRe, outIm);
            }

            for (int n = 0; n < History; n++)
            {
                historyRe[(band * History) + n] = _bufferRe[_slots + n];
                historyIm[(band * History) + n] = _bufferIm[_slots + n];
            }
        }

        for (int band = 3; band < bands; band++)
        {
            for (int t = 0; t < _slots; t++)
            {
                outRe[(t * Hybrid) + band + 7] = _inputGain * qmfRe[(t * QmfBands) + band];
                outIm[(t * Hybrid) + band + 7] = _inputGain * qmfIm[(t * QmfBands) + band];
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void SubbandAnalysis(ReadOnlySpan<float> qmfRe, ReadOnlySpan<float> qmfIm, int bands)
    {
        Array.Clear(_inRe);
        Array.Clear(_inIm);
        for (int t = 0; t < _slots; t++)
        {
            for (int band = 0; band < bands; band++)
            {
                _inRe[(t * Hybrid) + band] = _inputGain * qmfRe[(t * QmfBands) + band];
                _inIm[(t * Hybrid) + band] = _inputGain * qmfIm[(t * QmfBands) + band];
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void EightBandFilter(float[] outRe, float[] outIm)
    {
        Span<float> x0Re = stackalloc float[Taps];
        Span<float> x0Im = stackalloc float[Taps];
        Span<float> x1Re = stackalloc float[8];
        Span<float> x1Im = stackalloc float[8];
        Span<float> accRe = stackalloc float[8];
        Span<float> accIm = stackalloc float[8];
        Span<float> scratchRe = stackalloc float[8];
        Span<float> scratchIm = stackalloc float[8];
        float[] filter = MpsTableData.HybridFilter8;
        float[] sine = MpsTableData.HybridSine;
        float[] cosine = MpsTableData.HybridCosine;
        for (int i = 0; i < _slots; i++)
        {
            for (int n = 0; n < Taps; n++)
            {
                float coefficient = filter[Taps - 1 - n];
                x0Re[n] = coefficient * _bufferRe[n + i];
                x0Im[n] = coefficient * _bufferIm[n + i];
            }

            x1Re[0] = x0Re[6];
            x1Im[0] = x0Im[6];
            x1Re[1] = x0Re[7];
            x1Im[1] = x0Im[7];
            for (int n = 2; n < 7; n++)
            {
                x1Re[n] = x0Re[n + 6] - x0Re[n - 2];
                x1Im[n] = x0Im[n + 6] - x0Im[n - 2];
            }

            x1Re[7] = -x0Re[5];
            x1Im[7] = -x0Im[5];
            accRe[0] = x1Re[0];
            accRe[1] = x1Re[1] - x1Re[7];
            accRe[2] = x1Re[2] - x1Re[6];
            accRe[3] = x1Re[3] - x1Re[5];
            accRe[4] = x1Im[1] + x1Im[7];
            accRe[5] = x1Im[2] + x1Im[6];
            accRe[6] = x1Im[3] + x1Im[5];
            accRe[7] = x1Im[4];
            accIm[0] = x1Im[0];
            accIm[1] = x1Im[1] - x1Im[7];
            accIm[2] = x1Im[2] - x1Im[6];
            accIm[3] = x1Im[3] - x1Im[5];
            accIm[4] = x1Re[1] + x1Re[7];
            accIm[5] = x1Re[2] + x1Re[6];
            accIm[6] = x1Re[3] + x1Re[5];
            accIm[7] = x1Re[4];
            for (int q = 0; q < 4; q++)
            {
                float reLow = 0;
                reLow += accRe[0];
                reLow += accRe[1] * cosine[(q * 8) + 1];
                reLow += accRe[2] * cosine[(q * 8) + 2];
                reLow += accRe[3] * cosine[(q * 8) + 3];
                float reHigh = reLow;
                reLow -= accRe[4] * sine[(q * 8) + 1];
                reLow -= accRe[5] * sine[(q * 8) + 2];
                reLow -= accRe[6] * sine[(q * 8) + 3];
                reLow -= accRe[7] * sine[(q * 8) + 4];
                reHigh -= reLow - reHigh;
                float imLow = 0;
                imLow += accIm[0];
                imLow += accIm[1] * cosine[(q * 8) + 1];
                imLow += accIm[2] * cosine[(q * 8) + 2];
                imLow += accIm[3] * cosine[(q * 8) + 3];
                float imHigh = imLow;
                imLow += accIm[4] * sine[(q * 8) + 1];
                imLow += accIm[5] * sine[(q * 8) + 2];
                imLow += accIm[6] * sine[(q * 8) + 3];
                imLow += accIm[7] * sine[(q * 8) + 4];
                imHigh -= imLow - imHigh;
                scratchRe[q] = reLow;
                scratchIm[q] = imLow;
                scratchRe[7 - q] = reHigh;
                scratchIm[7 - q] = imHigh;
            }

            int at = i * Hybrid;
            for (int k = 0; k < 2; k++)
            {
                outRe[at + k] = scratchRe[k + 6];
                outRe[at + k + 2] = scratchRe[k];
                outRe[at + k + 4] = scratchRe[k + 2] + scratchRe[5 - k];
                outIm[at + k] = scratchIm[k + 6];
                outIm[at + k + 2] = scratchIm[k];
                outIm[at + k + 4] = scratchIm[k + 2] + scratchIm[5 - k];
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void TwoBandFilter(int band, float[] outRe, float[] outIm)
    {
        float[] filter = MpsTableData.HybridFilter2;
        for (int i = 0; i < _slots; i++)
        {
            float sumRe = 0;
            float sumIm = 0;
            float oddRe1 = 0;
            float oddIm1 = 0;
            for (int n = 1; n < 6; n += 2)
            {
                float inRe = _bufferRe[n + i] + _bufferRe[12 - n + i];
                float inIm = _bufferIm[n + i] + _bufferIm[12 - n + i];
                float coefficient = filter[Taps - 1 - n];
                if (n == 1)
                {
                    oddRe1 = coefficient * inRe;
                    oddIm1 = coefficient * inIm;
                }
                else
                {
                    oddRe1 = oddRe1 + (coefficient * inRe);
                    oddIm1 = oddIm1 + (coefficient * inIm);
                }
            }

            float centerRe = filter[Taps - 1 - 6] * _bufferRe[6 + i];
            float centerIm = filter[Taps - 1 - 6] * _bufferIm[6 + i];
            sumRe = centerRe + oddRe1;
            sumIm = centerIm + oddIm1;
            float diffRe = centerRe - oddRe1;
            float diffIm = centerIm - oddIm1;
            int at = i * Hybrid;
            if (band == 1)
            {
                outRe[at + 6] = diffRe;
                outIm[at + 6] = diffIm;
                outRe[at + 7] = sumRe;
                outIm[at + 7] = sumIm;
            }
            else
            {
                outRe[at + 8] = sumRe;
                outIm[at + 8] = sumIm;
                outRe[at + 9] = diffRe;
                outIm[at + 9] = diffIm;
            }
        }
    }

    // ---- The downmix as the matrices see it, and the decorrelator

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Prepare(ReadOnlySpan<int> record, bool isTsd, int hybridMax)
    {
        if (_preMix || isTsd)
        {
            Array.Clear(_dirInRe);
            Array.Clear(_dirInIm);
            for (int t = 0; t < _slots; t++)
            {
                for (int qs = 0; qs < hybridMax; qs++)
                {
                    int at = (t * Hybrid) + qs;
                    float gain = _preMix ? _perSlot[M1][(t * Bands) + _map[qs]] : 1f;
                    _dirInRe[at] = _inRe[at] * gain;
                    _dirInIm[at] = _inIm[at] * gain;
                }
            }
        }
        else
        {
            Array.Copy(_inRe, _dirInRe, _inRe.Length);
            Array.Copy(_inIm, _dirInIm, _inIm.Length);
        }

        Array.Clear(_transient);
        if (isTsd)
        {
            for (int t = 0; t < _slots; t++)
            {
                _transient[t] = ((record[MpsRecord.TsdMask + (t >> 5)] >> (t & 31)) & 1) != 0;
                _transientPhase[t] = record[MpsRecord.TsdPhase + t] & 7;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Decorrelate(int hybridMax, bool isTsd)
    {
        Array.Clear(_diffRe);
        Array.Clear(_diffIm);
        int start = _resBands > 0 ? MpsTableData.ResidualStartBand[_resBands] : 0;
        if (_resBands == 28)
        {
            return;
        }

        const int bandStart = 7;
        if (isTsd)
        {
            Array.Clear(_tsdRe);
            Array.Clear(_tsdIm);
            for (int t = 0; t < _slots; t++)
            {
                if (!_transient[t])
                {
                    continue;
                }

                for (int qs = bandStart; qs < hybridMax; qs++)
                {
                    int at = (t * Hybrid) + qs;
                    _tsdRe[at] = _dirInRe[at];
                    _tsdIm[at] = _dirInIm[at];
                }
            }
        }

        DecorrelatorFilter(start, hybridMax, isTsd);
        EnergyAdjustment(start, hybridMax, isTsd);
        if (isTsd)
        {
            for (int t = 0; t < _slots; t++)
            {
                if (!_transient[t])
                {
                    continue;
                }

                float re = MpsTableData.TsdRotationReal[_transientPhase[t]];
                float im = MpsTableData.TsdRotationImaginary[_transientPhase[t]];
                for (int qs = bandStart; qs < hybridMax; qs++)
                {
                    int at = (t * Hybrid) + qs;
                    _diffRe[at] += (re * _tsdRe[at]) - (im * _tsdIm[at]);
                    _diffIm[at] += (im * _tsdRe[at]) + (re * _tsdIm[at]);
                }
            }
        }
    }

    // ixheaacd_mps_decor_apply: for each hybrid band a delay and an all-pass filter, the input of a time slot going out the delay later.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void DecorrelatorFilter(int start, int hybridMax, bool isTsd)
    {
        Span<float> tailRe = stackalloc float[MaxDelay];
        Span<float> tailIm = stackalloc float[MaxDelay];
        for (int qs = start; qs < hybridMax; qs++)
        {
            int region = _decorrelatorBin[qs];
            int delay = _decorrelatorDelay[qs];
            float[] numerator = _numerators[region];
            float[] denominator = _denominators[region];
            int length = numerator.Length;
            int stateAt = qs * MaxOrder;
            for (int t = 0; t < _slots; t++)
            {
                float inRe;
                float inIm;
                if (t < delay)
                {
                    inRe = _delayRe[(qs * MaxDelay) + t];
                    inIm = _delayIm[(qs * MaxDelay) + t];
                }
                else
                {
                    int source = ((t - delay) * Hybrid) + qs;
                    bool isSeparated = isTsd && qs >= 7 && _transient[t - delay];
                    inRe = isSeparated ? 0f : _dirInRe[source];
                    inIm = isSeparated ? 0f : _dirInIm[source];
                }

                float outRe = _stateRe[stateAt] + (inRe * numerator[0]);
                float outIm = _stateIm[stateAt] + (inIm * numerator[0]);
                for (int j = 1; j < length; j++)
                {
                    _stateRe[stateAt + j - 1] = _stateRe[stateAt + j] + (numerator[j] * inRe) - (denominator[j] * outRe);
                    _stateIm[stateAt + j - 1] = _stateIm[stateAt + j] + (numerator[j] * inIm) - (denominator[j] * outIm);
                }

                _diffRe[(t * Hybrid) + qs] = outRe;
                _diffIm[(t * Hybrid) + qs] = outIm;
            }

            // The last delay time slots of the input (including the ones before) wait for the next frame.
            for (int s = 0; s < delay; s++)
            {
                int t = _slots - delay + s;
                if (t < 0)
                {
                    tailRe[s] = _delayRe[(qs * MaxDelay) + _slots + s];
                    tailIm[s] = _delayIm[(qs * MaxDelay) + _slots + s];
                }
                else
                {
                    int source = (t * Hybrid) + qs;
                    bool isSeparated = isTsd && qs >= 7 && _transient[t];
                    tailRe[s] = isSeparated ? 0f : _dirInRe[source];
                    tailIm[s] = isSeparated ? 0f : _dirInIm[source];
                }
            }

            for (int s = 0; s < delay; s++)
            {
                _delayRe[(qs * MaxDelay) + s] = tailRe[s];
                _delayIm[(qs * MaxDelay) + s] = tailIm[s];
            }
        }
    }

    // ixheaacd_mps_decor_energy_adjustment: the energy of the decorrelated signal in each parameter band follows the input's, within a gain of 2 above and the limit below it.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void EnergyAdjustment(int start, int hybridMax, bool isTsd)
    {
        const float alpha = 0.8f;
        const float oneMinusAlpha = 1 - alpha;
        const float gamma = 1.5f;
        int startBand = _resBands > 0 ? _resBands : 0;
        Span<float> inEnergy = stackalloc float[Bands];
        Span<float> outEnergy = stackalloc float[Bands];
        Span<float> gain = stackalloc float[Bands];
        int[] map = _energyMap;
        for (int t = 0; t < _slots; t++)
        {
            inEnergy.Clear();
            outEnergy.Clear();
            for (int j = start; j < hybridMax; j++)
            {
                int k = map[j];
                int at = (t * Hybrid) + j;

                // libxaac measures the input of the decorrelator, which for a transient slot is the one the transient separation emptied.
                float inRe = isTsd && j >= 7 && _transient[t] ? 0f : _dirInRe[at];
                float inIm = isTsd && j >= 7 && _transient[t] ? 0f : _dirInIm[at];
                inEnergy[k] += (inRe * inRe) + (inIm * inIm);
                outEnergy[k] += (_diffRe[at] * _diffRe[at]) + (_diffIm[at] * _diffIm[at]);
            }

            for (int k = startBand; k < Bands; k++)
            {
                _smoothIn[k] = (_smoothIn[k] * alpha) + (inEnergy[k] * oneMinusAlpha);
                _smoothOut[k] = (_smoothOut[k] * alpha) + (outEnergy[k] * oneMinusAlpha);
                gain[k] = 1f;
                if (_smoothOut[k] > _smoothIn[k] * gamma)
                {
                    gain[k] = (float)Math.Sqrt(_smoothIn[k] * gamma / (_smoothOut[k] + AbsoluteThreshold));
                }

                if (_smoothIn[k] > _smoothOut[k] * gamma)
                {
                    gain[k] = Math.Min(2f, (float)Math.Sqrt(_smoothIn[k] / ((gamma * _smoothOut[k]) + AbsoluteThreshold)));
                }
            }

            for (int j = start; j < hybridMax; j++)
            {
                int k = map[j];
                if (k < startBand)
                {
                    continue;
                }

                int at = (t * Hybrid) + j;
                _diffRe[at] *= gain[k];
                _diffIm[at] *= gain[k];
            }
        }
    }

    // ---- The mix (ixheaacd_mps_apply_mix_matrix_type2)

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Mix(int hybridMax, int hybrid1)
    {
        bool complex = _phaseCoding != 0;
        bool phaseInterpolation = _phaseCoding == 1;
        int columns = _resBands == 0 ? 1 : 2;
        for (int c = 0; c < 2; c++)
        {
            Array.Clear(_outRe[c]);
            Array.Clear(_outIm[c]);
            Array.Clear(_outDiffRe[c]);
            Array.Clear(_outDiffIm[c]);
        }

        float[] r00 = _perSlot[R00];
        float[] r10 = _perSlot[R10];
        float[] r01 = _perSlot[R01];
        float[] r11 = _perSlot[R11];
        float[] d01 = _perSlot[D01];
        float[] d11 = _perSlot[D11];
        float[] i0 = _perSlot[I0];
        float[] i1 = _perSlot[I1];
        Span<float> re = stackalloc float[4];
        Span<float> im = stackalloc float[4];
        Span<float> dre = stackalloc float[2];
        Span<float> dim = stackalloc float[2];
        for (int t = 0; t < _slots; t++)
        {
            for (int pb = 0; pb < _bands; pb++)
            {
                int at = (t * Bands) + pb;
                re[0] = r00[at];
                re[1] = r01[at];
                re[2] = r10[at];
                re[3] = r11[at];
                dre[0] = d01[at];
                dre[1] = d11[at];
                if (phaseInterpolation)
                {
                    float leftRe = _phaseReal[at];
                    float leftIm = _phaseImaginary[at];
                    float rightRe = _phaseReal[(MaxSlots * Bands) + at];
                    float rightIm = _phaseImaginary[(MaxSlots * Bands) + at];
                    im[0] = re[0] * leftIm;
                    im[1] = re[1] * leftIm;
                    im[2] = re[2] * rightIm;
                    im[3] = re[3] * rightIm;
                    re[0] *= leftRe;
                    re[1] *= leftRe;
                    re[2] *= rightRe;
                    re[3] *= rightRe;
                    dim[0] = dre[0] * leftIm;
                    dim[1] = dre[1] * rightIm;
                    dre[0] *= leftRe;
                    dre[1] *= rightRe;
                }
                else if (complex)
                {
                    im[0] = i0[at];
                    im[2] = i1[at];
                }

                _slotMatrix[(pb * 14) + 0] = re[0];
                _slotMatrix[(pb * 14) + 1] = re[1];
                _slotMatrix[(pb * 14) + 2] = re[2];
                _slotMatrix[(pb * 14) + 3] = re[3];
                _slotMatrix[(pb * 14) + 4] = im[0];
                _slotMatrix[(pb * 14) + 5] = im[1];
                _slotMatrix[(pb * 14) + 6] = im[2];
                _slotMatrix[(pb * 14) + 7] = im[3];
                _slotMatrix[(pb * 14) + 8] = dre[0];
                _slotMatrix[(pb * 14) + 9] = dre[1];
                _slotMatrix[(pb * 14) + 10] = phaseInterpolation ? dim[0] : 0f;
                _slotMatrix[(pb * 14) + 11] = phaseInterpolation ? dim[1] : 0f;
            }

            for (int qs = 0; qs < hybridMax; qs++)
            {
                int pb = _map[qs];
                int at = (t * Hybrid) + qs;
                int m = pb * 14;
                float w0Re = _dirInRe[at];
                float w0Im = _dirInIm[at];
                float w1Re = 0f;
                float w1Im = 0f;
                if (_resBands > 0 && pb < _resBands && qs < hybrid1)
                {
                    w1Re = _resRe[at];
                    w1Im = _resIm[at];
                }

                float wdRe = _diffRe[at];
                float wdIm = _diffIm[at];
                float sign = qs < 2 ? 1f : -1f;
                for (int row = 0; row < 2; row++)
                {
                    float sumRe = w0Re * _slotMatrix[m + (row * 2)];
                    float sumIm = w0Im * _slotMatrix[m + (row * 2)];
                    if (columns == 2)
                    {
                        sumRe += w1Re * _slotMatrix[m + (row * 2) + 1];
                        sumIm += w1Im * _slotMatrix[m + (row * 2) + 1];
                    }

                    float diffRe = wdRe * _slotMatrix[m + 8 + row];
                    float diffIm = wdIm * _slotMatrix[m + 8 + row];
                    if (phaseInterpolation)
                    {
                        sumRe += sign * (w0Im * _slotMatrix[m + 4 + (row * 2)]);
                        sumIm -= sign * (w0Re * _slotMatrix[m + 4 + (row * 2)]);
                        if (columns == 2)
                        {
                            sumRe += sign * (w1Im * _slotMatrix[m + 4 + (row * 2) + 1]);
                            sumIm -= sign * (w1Re * _slotMatrix[m + 4 + (row * 2) + 1]);
                        }

                        diffRe += sign * (wdIm * _slotMatrix[m + 10 + row]);
                        diffIm -= sign * (wdRe * _slotMatrix[m + 10 + row]);
                    }
                    else if (complex)
                    {
                        sumRe += sign * (w0Im * _slotMatrix[m + 4 + (row * 2)]);
                        sumIm -= sign * (w0Re * _slotMatrix[m + 4 + (row * 2)]);
                    }

                    _outRe[row][at] = sumRe;
                    _outIm[row][at] = sumIm;
                    _outDiffRe[row][at] = diffRe;
                    _outDiffIm[row][at] = diffIm;
                }
            }
        }
    }

    private readonly float[] _slotMatrix = new float[Bands * 14];

    // ---- Temporal shaping

    // ixheaacd_mps_time_env_shaping: the direct signal's envelope follows the one the frame sends.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Shape(ReadOnlySpan<int> record, int hybridMax)
    {
        const float lambda = 4f;
        EstimateEnvelope(true, 0, hybridMax, _downmixEnvelope);
        for (int ch = 0; ch < 2; ch++)
        {
            EstimateEnvelope(false, ch, hybridMax, _directEnvelope);
            if (record[MpsRecord.GesEnable + ch] == 0)
            {
                continue;
            }

            for (int t = 0; t < _slots; t++)
            {
                float shape = (float)DetMath.Pow(2, (record[MpsRecord.EnvelopeShape + (ch * MpsRecord.MaxSlots) + t] / (float)(_envelopeQuantization + 2)) - 1);
                float gain = shape * _downmixEnvelope[t] / (_directEnvelope[t] + 1e-9f);
                float direct = 0;
                float diffuse = 0;
                for (int j = 6; j < hybridMax; j++)
                {
                    int at = (t * Hybrid) + j;
                    direct += (_outRe[ch][at] * _outRe[ch][at]) + (_outIm[ch][at] * _outIm[ch][at]);
                    diffuse += (_outDiffRe[ch][at] * _outDiffRe[ch][at]) + (_outDiffIm[ch][at] * _outDiffIm[ch][at]);
                }

                float amplitudeRatio = (float)Math.Sqrt(diffuse / (direct + AbsoluteThreshold));
                float ratio = Math.Min(Math.Max(gain + (amplitudeRatio * (gain - 1)), 1 / lambda), lambda);
                for (int j = 6; j < hybridMax; j++)
                {
                    int at = (t * Hybrid) + j;
                    _outRe[ch][at] *= ratio;
                    _outIm[ch][at] *= ratio;
                }
            }
        }
    }

    // ixheaacd_mps_est_normalized_envelope: the envelope of the downmix or of a channel's direct and diffuse signal in the parameter bands 10 to 18 of the 20-band map, whitened and normalized.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void EstimateEnvelope(bool isDownmix, int channel, int hybridMax, float[] envelope)
    {
        const float alpha = 0.99637864f;
        const float beta = 0.9643691f;
        const int start = 10;
        const int stop = 18;
        int state = isDownmix ? 2 : channel;
        int[] map = MpsTableData.ProcessingBands20;
        Span<float> slotEnergy = stackalloc float[Bands];
        Span<float> bandEnergy = stackalloc float[Bands];
        Span<float> whitening = stackalloc float[Bands];
        for (int k = start; k <= stop; k++)
        {
            bandEnergy[k] = _periodEnergy[(state * Bands) + k];
        }

        float average = _averageEnergy[state];
        for (int t = 0; t < _slots; t++)
        {
            slotEnergy.Clear();
            for (int j = 0; j < hybridMax; j++)
            {
                int at = (t * Hybrid) + j;
                if (isDownmix)
                {
                    slotEnergy[map[j]] += (_inRe[at] * _inRe[at]) + (_inIm[at] * _inIm[at]);
                }
                else
                {
                    float re = _outRe[channel][at] + _outDiffRe[channel][at];
                    float im = _outIm[channel][at] + _outDiffIm[channel][at];
                    slotEnergy[map[j]] += (re * re) + (im * im);
                }
            }

            float total = 0;
            for (int k = start; k <= stop; k++)
            {
                bandEnergy[k] = ((1 - alpha) * slotEnergy[k]) + (alpha * bandEnergy[k]);
                total += slotEnergy[k];
            }

            total /= stop - start + 1;
            total = ((1 - alpha) * total) + (alpha * _frameEnergy[state]);
            _frameEnergy[state] = total;
            for (int k = start; k <= stop; k++)
            {
                whitening[k] = total / (bandEnergy[k] + AbsoluteThreshold);
            }

            float value = 0;
            for (int k = start; k <= stop; k++)
            {
                value += slotEnergy[k] * whitening[k];
            }

            average = ((1 - beta) * value) + (beta * average);
            envelope[t] = (float)Math.Sqrt(value / (average + AbsoluteThreshold));
        }

        for (int k = start; k <= stop; k++)
        {
            _periodEnergy[(state * Bands) + k] = bandEnergy[k];
        }

        _averageEnergy[state] = average;
    }

    // ixheaacd_mps_temp_process: the diffuse signal goes to the direct one, scaled to the temporal envelope where the subband temporal processing is on.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void TemporalProcess(ReadOnlySpan<int> record, int hybridMax)
    {
        if (_resBands == 28)
        {
            return;
        }

        int difference = _resBands == 0 ? 0 : MpsTableData.ResidualStartBand[_resBands];
        if (_temporalShaping == 1)
        {
            // Low delay has the subbands the subband temporal processing is defined in (ISO/IEC 23003-1 6.7): below subband 5 the diffuse signal goes on unscaled, which the hybrid
            // bands make 12, and subband sb is hybrid band sb + 7 above.
            int unscaled = _isLd ? 5 : 12;
            for (int ch = 0; ch < 2; ch++)
            {
                for (int t = 0; t < _slots; t++)
                {
                    for (int h = difference; h < unscaled && h < hybridMax; h++)
                    {
                        int at = (t * Hybrid) + h;
                        _outRe[ch][at] += _outDiffRe[ch][at];
                        _outIm[ch][at] += _outDiffIm[ch][at];
                        _outDiffRe[ch][at] = 0;
                        _outDiffIm[ch][at] = 0;
                    }
                }
            }

            Span<float> scale = stackalloc float[2];
            for (int t = 0; t < _slots; t++)
            {
                ScaleOfSlot(t, scale);
                for (int ch = 0; ch < 2; ch++)
                {
                    bool noScaling = record[MpsRecord.StpEnable + ch] == 0;
                    for (int n = 0; n < hybridMax; n++)
                    {
                        float temp;
                        if (noScaling)
                        {
                            temp = 1f;
                        }
                        else if (_isLd)
                        {
                            temp = n < 9 ? scale[ch] * MpsTableData.TemporalProcessingBandPass[n] : scale[ch];
                        }
                        else if (n < 10)
                        {
                            temp = scale[ch] * MpsTableData.TemporalProcessingBandPass[MpsTableData.HybridToQmf[n]];
                        }
                        else if (n < 16)
                        {
                            temp = n < 7 ? 0f : scale[ch] * MpsTableData.TemporalProcessingBandPass[n - 7];
                        }
                        else
                        {
                            temp = scale[ch];
                        }

                        int at = (t * Hybrid) + n;
                        _outRe[ch][at] += _outDiffRe[ch][at] * temp;
                        _outIm[ch][at] += _outDiffIm[ch][at] * temp;
                    }
                }
            }
        }
        else
        {
            for (int ch = 0; ch < 2; ch++)
            {
                for (int t = 0; t < _slots; t++)
                {
                    for (int h = difference; h < hybridMax; h++)
                    {
                        int at = (t * Hybrid) + h;
                        _outRe[ch][at] += _outDiffRe[ch][at];
                        _outIm[ch][at] += _outDiffIm[ch][at];
                    }
                }
            }
        }
    }

    // ixheaacd_mps_temp_process_scale_calc.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ScaleOfSlot(int t, Span<float> scale)
    {
        const float lowPass1 = 0.950f;
        const float lowPass2 = 0.450f;
        const float damp = 0.1f;
        const float limit = 2.82f;
        float[] bandPass = MpsTableData.TemporalProcessingBandPass;
        float[] guard = MpsTableData.TemporalProcessingGuardFilter;
        if (!_isTemporalStarted)
        {
            for (int ch = 0; ch < 2; ch++)
            {
                _scaleLast[ch] = 1f;
                _diffEnergyPrevious[ch] = 32768f * 32768f;
            }

            _directEnergyPrevious = 32768f * 32768f;
            _isTemporalStarted = true;
        }

        // The held energies are renewed in slot 32 and every 32nd after it, from the envelopes through the slot before, as libxaac does. ISO/IEC 23003-1 6.7.4's counter, raised before
        // use, reads as slot 31, that slot included, but ISO's reference of Mps_2_c3_fr1_Sc1_Tse1 (the one Extended HE-AAC stream with this tool) fits slot 32: largest difference 1.4e-6 of full
        // scale and RMS 1.7e-7, against 7.5e-3 and 4.4e-5 with slot 31 (docs/design/usac.md).
        if (_updateCount == 32)
        {
            _updateCount = 1;
            _directEnergyPrevious = _directEnergy;
            for (int ch = 0; ch < 2; ch++)
            {
                _diffEnergyPrevious[ch] = _diffEnergy[ch];
            }
        }
        else
        {
            _updateCount++;
        }

        float direct = 0;
        for (int n = 6; n < 25; n++)
        {
            int left = (t * Hybrid) + n + (_isLd ? 0 : 7);
            float re = _outRe[0][left] + _outRe[1][left];
            float im = _outIm[0][left] + _outIm[1][left];
            float temp = (re * re) + (im * im);
            direct += temp * bandPass[n] * bandPass[n] * guard[n] * guard[n];
        }

        _directEnergy = (float)((lowPass1 * _directEnergy) + ((1.0 - lowPass1) * direct));
        direct /= _directEnergyPrevious + AbsoluteThreshold;
        Span<float> diffuse = stackalloc float[2];
        for (int ch = 0; ch < 2; ch++)
        {
            diffuse[ch] = 0;
            for (int n = 6; n < 25; n++)
            {
                int at = (t * Hybrid) + n + (_isLd ? 0 : 7);
                float temp = (_outDiffRe[ch][at] * _outDiffRe[ch][at]) + (_outDiffIm[ch][at] * _outDiffIm[ch][at]);
                diffuse[ch] += temp * bandPass[n] * bandPass[n] * guard[n] * guard[n];
            }

            _diffEnergy[ch] = (float)((lowPass1 * _diffEnergy[ch]) + ((1.0 - lowPass1) * diffuse[ch]));
            diffuse[ch] /= _diffEnergyPrevious[ch] + AbsoluteThreshold;
        }

        for (int ch = 0; ch < 2; ch++)
        {
            scale[ch] = (float)Math.Sqrt(direct / (diffuse[ch] + 1e-9));
            scale[ch] = damp + ((1 - damp) * scale[ch]);
            scale[ch] = Math.Min(Math.Max(scale[ch], (float)(1.0 / limit)), limit);
            scale[ch] = (float)((lowPass2 * scale[ch]) + ((1.0 - lowPass2) * _scaleLast[ch]));
            _scaleLast[ch] = scale[ch];
        }
    }

    // ---- Synthesis

    // ixheaacd_mps_qmf_hybrid_synthesis and the 64-band synthesis: the QMF domains of the channels, in the scale of the eSBR analysis, as the SBR's synthesis takes them.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Synthesize(int hybridMax)
    {
        for (int c = 0; c < 2; c++)
        {
            float[] re = _qmfRe[c];
            float[] im = _qmfIm[c];
            Array.Clear(re);
            Array.Clear(im);
            for (int t = 0; t < _slots; t++)
            {
                int at = t * Hybrid;
                int to = t * QmfBands;
                if (_isLd)
                {
                    _outRe[c].AsSpan(at, _subbands).CopyTo(re.AsSpan(to));
                    _outIm[c].AsSpan(at, _subbands).CopyTo(im.AsSpan(to));
                    continue;
                }

                float sumRe = _outRe[c][at];
                float sumIm = _outIm[c][at];
                for (int k = 1; k < 6; k++)
                {
                    sumRe += _outRe[c][at + k];
                    sumIm += _outIm[c][at + k];
                }

                re[to] = sumRe;
                im[to] = sumIm;
                re[to + 1] = _outRe[c][at + 6] + _outRe[c][at + 7];
                im[to + 1] = _outIm[c][at + 6] + _outIm[c][at + 7];
                re[to + 2] = _outRe[c][at + 8] + _outRe[c][at + 9];
                im[to + 2] = _outIm[c][at + 8] + _outIm[c][at + 9];
                for (int k = 3; k < QmfBands; k++)
                {
                    re[to + k] = _outRe[c][at + k + 7];
                    im[to + k] = _outIm[c][at + k + 7];
                }
            }
        }
    }

    // The 64-band synthesis of an output channel's QMF domain into samples.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void SynthesizeSamples(int channel, Span<float> output) => SynthesizeSamples(channel, _qmfRe[channel], _qmfIm[channel], output);

    // The same for a QMF domain made from the upmix's (stereoConfigIndex 3: the high band added).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void SynthesizeSamples(int channel, ReadOnlySpan<float> re, ReadOnlySpan<float> im, Span<float> output)
    {
        Span<float> block = stackalloc float[QmfBands];
        for (int l = 0; l < _slots; l++)
        {
            if (_isLd)
            {
                _synthesis[channel].SynthesizeMps(re.Slice(l * QmfBands, _subbands), im.Slice(l * QmfBands, _subbands), block, _subbands);
            }
            else
            {
                _synthesis[channel].Synthesize(re.Slice(l * QmfBands, QmfBands), im.Slice(l * QmfBands, QmfBands), block, QmfBands);
            }

            for (int k = 0; k < _subbands; k++)
            {
                output[(l * _subbands) + k] = block[k] * SbrElement.OutputScale;
            }
        }
    }
}
