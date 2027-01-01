namespace Encspect.Formats.Aac;

// The record the walk stores for each raw data block that is decoded (docs/design/lossy-decoders.md, "The parser and decoder split"): one slot of Stride ints for each
// individual_channel_stream of a single channel, channel pair or LFE element, in the order the elements follow one another. The quantized values stay in the order the
// bitstream codes them (ISO/IEC 14496-3 4.6.3.3: per window group, per scalefactor band, the windows of the group, the lines of the band); the decoder puts them in place.
internal static class BlockRecord
{
    public const int Stride = 3264;
    public const int MaxSlots = 64;

    // Header, per slot.
    public const int Kind = 0;
    public const int Tag = 1;
    public const int WindowSequence = 2;
    public const int WindowShape = 3;
    public const int MaxSfb = 4;
    public const int Groups = 5;

    // The lengths of the window groups, four bits each, group g at bit 4 * g.
    public const int GroupLengths = 6;
    public const int GlobalGain = 7;
    public const int Flags = 8;
    public const int MsMask = 9;
    public const int PulseCount = 10;
    public const int PulseStart = 11;

    // Four pairs of (offset, amplitude).
    public const int Pulses = 12;
    public const int TnsFilters = 20;

    // Slot 0 only: what the block holds apart from channels, and how many slots it fills.
    public const int BlockFlags = 21;
    public const int Slots = 22;

    // Slot 0 only: how many slots of SBR payloads (SbrRecord) follow the channel streams' slots.
    public const int SbrSlots = 23;

    // Slot 0 only: how many slots of coupling channel elements (a CCE slot, then a slot per gain element list) follow the SBR and MPEG Surround slots.
    public const int CouplingSlots = 31;

    // Per band of a group, group g and band sfb at g * 64 + sfb.
    public const int Codebooks = 32;
    public const int ScaleFactors = Codebooks + 512;
    public const int MidSide = ScaleFactors + 512;
    public const int Spectrum = MidSide + 512;
    public const int Tns = Spectrum + 1024;

    // Per TNS filter: window, length in bands, order, direction (1 downward), coefficient resolution (3 or 4 bits), compression, then up to 20 coefficients as coded.
    public const int TnsFilterInts = 26;
    public const int TnsMaxFilters = 8;
    public const int TnsMaxCoefficients = 20;

    // Per slot, after the TNS filters: the prediction data of ics_info. Prediction: bit 0 predictor_data_present, bit 1 predictor_reset (AAC Main; ISO/IEC 13818-7 13.3.1);
    // the reset group; prediction_used as a bit mask of the bands (up to 41, so two ints). Then ltp_data of the object type AAC LTP (ISO/IEC 14496-3 4.4.2): ltp_data_present,
    // the lag, the coefficient index and ltp_long_used as a bit mask of the bands (up to 40).
    public const int Prediction = Tns + (TnsMaxFilters * TnsFilterInts);
    public const int PredictionGroup = Prediction + 1;
    public const int PredictionUsedLow = Prediction + 2;
    public const int PredictionUsedHigh = Prediction + 3;
    public const int LtpPresent = Prediction + 4;
    public const int LtpLag = Prediction + 5;
    public const int LtpCoefficient = Prediction + 6;
    public const int LtpUsedLow = Prediction + 7;
    public const int LtpUsedHigh = Prediction + 8;
    public const int PredictionInts = 9;
    public const int PredictionPresent = 1;
    public const int PredictionReset = 2;

    // USAC channel streams (docs/design/usac.md): the noise level in bits 0 to 7 and the noise offset above, the pair's stereo tools in the first slot (bit 0 prediction direction, bit 1
    // complex coefficients, bit 2 previous frame, bit 3 TNS on left and right), the pair's max_sfb_ste, the core mode (0 FD, 1 LPD), the unit the slot belongs to (0 the access unit,
    // above 0 the pre-roll access units in order) and whether a decoder is rebuilt with this unit. The real parts of the prediction coefficients are
    // full ints in the place of the codebooks (the imaginary ones after the prediction data), the used flags (mid/side or complex prediction) in that of the mid/side flags; both per group g and band sfb at g * 64 + sfb.
    public const int UsacNoise = 24;
    public const int UsacStereo = 25;
    public const int UsacMaxSfbSte = 26;
    public const int UsacCoreMode = 27;
    public const int UsacUnit = 28;
    public const int UsacRebuild = 29;
    // The bits of UsacRebuild: an audio pre-roll's configuration rebuilds the decoder before this unit; the stream's configuration is not known (a failed unit stated another);
    // a pre-roll access unit is not read, so what the decoder starts from is not the stream's.
    public const int UsacRebuilds = 1;
    public const int UsacConfigUnknown = 2;
    public const int UsacPreRollLost = 4;

    // The unit's audio pre-roll element states a UsacConfig that was read: whether it differs from the one in force is UsacRebuilds.
    public const int UsacStatesConfig = 8;

    // The rebuilt decoder's first output is faded in from the old one's (applyCrossfade, ISO/IEC 23003-3 7.18.3.3).
    public const int UsacCrossfades = 16;

    // Slot 0 only: how many slots of MPEG Surround 2-1-2 frames (MpsRecord) follow the SBR payloads' slots.
    public const int MpsSlots = 30;
    public const int UsacFlagPredictionDirection = 1;
    public const int UsacFlagComplexCoefficients = 2;
    public const int UsacFlagPreviousFrame = 4;
    public const int UsacFlagTnsOnLeftRight = 8;

    // The complex prediction coefficients are coded as differences from the unit before (delta_code_time).
    public const int UsacFlagDeltaTime = 16;

    // The imaginary parts of complex prediction's coefficients (the real parts are in the place of the codebooks, as full ints), for the band pair that starts at sfb in group g at g * 32 + sfb / 2.
    public const int UsacAlphaImaginary = Prediction + PredictionInts;

    // The linear prediction domain core's header, after everything else in the slot: acelp_core_mode, lpd_mode, the four parts (0 ACELP, 1 to 3 the TCX frame's quarters as a power of two),
    // bpf_control_info, core_mode_last, fac_data_present, whether the frame is the first of the core (core_mode_last 0), and per part (at the quarter where it starts) the noise factor, the
    // global gain and the number of TCX lines. The LPC sets (LpcSet ints each: present, mode, the first stage index, 16 values of the vector quantizer) are in the place of the scalefactors,
    // five sets in the order lpc0 to lpc4; the TCX frames' spectra follow each other in the place of the spectrum.
    public const int LpdHeader = 3072;
    public const int LpdAcelpMode = LpdHeader;
    public const int LpdMode = LpdHeader + 1;
    public const int LpdParts = LpdHeader + 2;
    public const int LpdBassPostfilter = LpdHeader + 6;
    public const int LpdCoreModeLast = LpdHeader + 7;
    public const int LpdFacPresent = LpdHeader + 8;
    public const int LpdIsFirst = LpdHeader + 9;
    public const int LpdNoiseFactor = LpdHeader + 10;
    public const int LpdGlobalGain = LpdHeader + 14;
    public const int LpdLines = LpdHeader + 18;
    public const int LpdArithmeticReset = LpdHeader + 22;

    // The ACELP frames' indexes, in the place of the codebooks: per part k (the quarter where the frame starts) at k * AcelpFrameInts, the mean energy and then per subframe AcelpSubframeInts ints: the
    // adaptive codebook index, the long-term filtering flag, the gain index and the eight algebraic codebook indexes (acelp_coding, Table 40 of the 2020 edition; ixheaacd_acelp_decoding).
    public const int LpdAcelp = Codebooks;
    public const int AcelpFrameInts = 48;
    public const int AcelpSubframeInts = 11;

    // The values of the fac_data that comes before the frame of part k (coded when the frame's core differs from the one before), FacStride per part, in the place of the mid/side flags.
    public const int LpdFac = MidSide;
    public const int FacStride = 128;

    // The closing fac_data: whether the channel stream carries one (a frequency domain stream with fac_data_present, or a linear prediction domain stream whose frame before was
    // frequency domain), whether it is the short one (the closing one of the linear prediction domain stream), then its gain index and values.
    public const int FacPresent = LpdHeader + 23;
    public const int FacShort = LpdHeader + 24;
    public const int FacGain = LpdHeader + 25;
    public const int FacValues = LpdHeader + 26;
    public const int LpcSet = 20;
    public const int LpcSets = ScaleFactors;

    public const int KindSingle = 1;
    public const int KindPairFirst = 2;
    public const int KindPairSecond = 3;
    public const int KindLfe = 4;

    // The values of an SBR payload (SbrRecord), after the channel streams.
    public const int KindSbr = 5;

    // The values of an MPEG Surround 2-1-2 frame (MpsRecord), after the SBR payloads.
    public const int KindMps = 6;

    // A coupling channel element (ISO/IEC 14496-3 4.4.2), after the MPEG Surround frames: its channel stream with the header in the place of the linear prediction domain's (CceIndependent and
    // on), and then one KindCouplingGain slot for each gain element list after the first, in the order the lists follow the channel stream.
    public const int KindCoupling = 7;

    // The gain element list of a coupling channel element: Flags 1 where one common_gain_element serves the list (GlobalGain), else the values per group g and band sfb at g * 64 + sfb in the place of the scalefactors.
    public const int KindCouplingGain = 8;
    public const int CceIndependent = LpdHeader;
    public const int CceDomain = LpdHeader + 1;
    public const int CceSign = LpdHeader + 2;
    public const int CceScale = LpdHeader + 3;
    public const int CceTargets = LpdHeader + 4;
    public const int CceLists = LpdHeader + 5;

    // Per target, four ints: is_cpe, the tag, cc_l, cc_r.
    public const int CceTarget = LpdHeader + 8;
    public const int CceTargetInts = 4;
    public const int MaxCouplingSlots = 32;
    public const int GainCommon = 1;

    public const int FlagPulse = 1;
    public const int FlagTns = 2;
    public const int FlagCommonWindow = 4;
    public const int FlagLagLost = 8;

    public const int BlockHasSbr = 1;
    public const int BlockHasCoupling = 2;
    public const int BlockHasPs = 4;

    // An SBR payload after a single channel, channel pair or LFE element: the evidence that makes an unsignaled stream HE-AAC (BlockResult.HasSbrEvidence).
    public const int BlockHasSbrEvidence = 8;

    // A single channel or channel pair element with no SBR payload after it: a stream decoded with SBR loses the block.
    public const int BlockMissingSbr = 16;

    // The same before the stream's first accepted SBR header: the decoder writes the core upsampled, as it does for a payload before the first header, and the measurements leave it out.
    public const int BlockNoSbrBeforeHeader = 32;

    // A unit after a loss, before a statement of the settings (SBR's header, Extended HE-AAC's UsacConfig) that differs from the one it was read with (SettingsAhead).
    public const int BlockSettingsDoubted = 64;

    // The same after a unit that failed its checksum, which may have held the change (SettingsAhead): the block is left out as the failed unit is.
    public const int BlockFailDoubted = 128;
}

// The slots of the block being read, in an array of the reader's own that the block log copies into the buffers the session lends.
internal sealed class RecordStore
{
    private int[] _data = [];

    public int Slots { get; private set; }

    private int[] _sbr = [];
    private int[] _mps = [];
    private int[] _cce = [];

    // The slot numbers of a coupling channel element's slots start here, so that the walk reaches them as it does a channel stream's; Seal puts them after the other slots.
    public const int CouplingBase = 1000;

    public int CouplingCount { get; private set; }

    // How many SBR payloads the block holds; their slots follow the channel streams' in what Seal returns.
    public int SbrCount { get; private set; }

    // How many MPEG Surround 2-1-2 frames the block holds; their slots follow the SBR payloads' in what Seal returns.
    public int MpsCount { get; private set; }

    // More channel streams than a slot count of MaxSlots: nothing is stored for the rest, and the block is handed over not walked.
    public bool IsOverflow { get; private set; }

    public int Flags { get; set; }

    // The channels of the program config element the block holds; null where it holds none.
    public PceChannels? Program { get; set; }

    // The block's slots, with the number of slots and the block's flags in the header of the first; a block without a channel stream is one empty slot.
    public ReadOnlySpan<int> Seal()
    {
        if (Slots == 0)
        {
            if (_data.Length < BlockRecord.Stride)
            {
                Array.Resize(ref _data, BlockRecord.Stride);
            }

            _data.AsSpan(0, BlockRecord.Codebooks).Clear();
        }

        Span<int> first = At(0);
        first[BlockRecord.Slots] = Slots;
        first[BlockRecord.BlockFlags] = Flags;
        first[BlockRecord.SbrSlots] = SbrCount;
        first[BlockRecord.MpsSlots] = MpsCount;
        first[BlockRecord.CouplingSlots] = CouplingCount;
        int channelSlots = Math.Max(1, Slots);
        int total = channelSlots + SbrCount + MpsCount + CouplingCount;
        if (SbrCount + MpsCount + CouplingCount > 0 && _data.Length < total * BlockRecord.Stride)
        {
            Array.Resize(ref _data, total * BlockRecord.Stride);
        }

        if (SbrCount > 0)
        {
            _sbr.AsSpan(0, SbrCount * BlockRecord.Stride).CopyTo(_data.AsSpan(channelSlots * BlockRecord.Stride));
        }

        if (MpsCount > 0)
        {
            _mps.AsSpan(0, MpsCount * BlockRecord.Stride).CopyTo(_data.AsSpan((channelSlots + SbrCount) * BlockRecord.Stride));
        }

        if (CouplingCount > 0)
        {
            _cce.AsSpan(0, CouplingCount * BlockRecord.Stride).CopyTo(_data.AsSpan((channelSlots + SbrCount + MpsCount) * BlockRecord.Stride));
        }

        return _data.AsSpan(0, total * BlockRecord.Stride);
    }

    // Drops the slots after the first slots: a unit that broke its syntax leaves none.
    public void Truncate(int slots) => Slots = Math.Min(Slots, slots);

    public void Reset()
    {
        Slots = 0;
        SbrCount = 0;
        MpsCount = 0;
        CouplingCount = 0;
        IsOverflow = false;
        Flags = 0;
        Program = null;
    }

    // The next slot, cleared where the walk does not write every int; -1 where the block holds too many.
    public int Begin(int kind, int tag)
    {
        if (Slots >= BlockRecord.MaxSlots)
        {
            IsOverflow = true;
            return -1;
        }

        int slot = Slots++;
        if (_data.Length < Slots * BlockRecord.Stride)
        {
            Array.Resize(ref _data, Math.Min(BlockRecord.MaxSlots, Math.Max(Slots, _data.Length / BlockRecord.Stride * 2)) * BlockRecord.Stride);
        }

        Span<int> span = At(slot);
        span[..BlockRecord.Codebooks].Clear();
        span.Slice(BlockRecord.Spectrum, 1024).Clear();
        span.Slice(BlockRecord.Prediction, BlockRecord.PredictionInts).Clear();
        span[BlockRecord.Kind] = kind;
        span[BlockRecord.Tag] = tag;
        return slot;
    }

    // The next SBR payload's slot, cleared where the walk does not write every int; empty where the block holds more than MaxSbr, which is an overflow like the channel slots' (the unit is not decoded).
    public Span<int> BeginSbr(int tag)
    {
        if (SbrCount >= MaxSbr)
        {
            IsOverflow = true;
            return default;
        }

        if (_sbr.Length < (SbrCount + 1) * BlockRecord.Stride)
        {
            Array.Resize(ref _sbr, Math.Min(MaxSbr, Math.Max(SbrCount + 1, _sbr.Length / BlockRecord.Stride * 2)) * BlockRecord.Stride);
        }

        Span<int> span = _sbr.AsSpan(SbrCount * BlockRecord.Stride, BlockRecord.Stride);
        span[..SbrRecord.FirstChannel].Clear();
        span[BlockRecord.Kind] = BlockRecord.KindSbr;
        span[BlockRecord.Tag] = tag;
        SbrCount++;
        return span;
    }

    private const int MaxSbr = 16;

    // The next MPEG Surround 2-1-2 frame's slot, cleared up to MpsRecord.End; empty where the block holds more than MaxSbr, an overflow like the SBR payloads'.
    public Span<int> BeginMps(int tag)
    {
        if (MpsCount >= MaxSbr)
        {
            IsOverflow = true;
            return default;
        }

        if (_mps.Length < (MpsCount + 1) * BlockRecord.Stride)
        {
            Array.Resize(ref _mps, Math.Min(MaxSbr, Math.Max(MpsCount + 1, _mps.Length / BlockRecord.Stride * 2)) * BlockRecord.Stride);
        }

        Span<int> span = _mps.AsSpan(MpsCount * BlockRecord.Stride, BlockRecord.Stride);
        span[..MpsRecord.End].Clear();
        span[BlockRecord.Kind] = BlockRecord.KindMps;
        span[BlockRecord.Tag] = tag;
        MpsCount++;
        return span;
    }

    // The next slot of a coupling channel element, cleared like a channel stream's; its number starts at CouplingBase, -1 where the block holds too many.
    public int BeginCoupling(int kind, int tag)
    {
        if (CouplingCount >= BlockRecord.MaxCouplingSlots)
        {
            IsOverflow = true;
            return -1;
        }

        if (_cce.Length < (CouplingCount + 1) * BlockRecord.Stride)
        {
            Array.Resize(ref _cce, Math.Min(BlockRecord.MaxCouplingSlots, Math.Max(CouplingCount + 1, _cce.Length / BlockRecord.Stride * 2)) * BlockRecord.Stride);
        }

        Span<int> span = _cce.AsSpan(CouplingCount * BlockRecord.Stride, BlockRecord.Stride);
        span.Clear();
        span[BlockRecord.Kind] = kind;
        span[BlockRecord.Tag] = tag;
        return CouplingBase + CouplingCount++;
    }

    public Span<int> At(int slot) => slot >= CouplingBase
        ? _cce.AsSpan((slot - CouplingBase) * BlockRecord.Stride, BlockRecord.Stride)
        : _data.AsSpan(slot * BlockRecord.Stride, BlockRecord.Stride);
}
