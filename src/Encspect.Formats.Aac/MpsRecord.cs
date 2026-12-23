namespace Encspect.Formats.Aac;

// The values of one MPEG Surround 2-1-2 frame (Mps212Data, ISO/IEC 23003-3 Table 41), stored for the decoder in one slot of the block's record (BlockRecord, KindMps) after the SBR slots.
// The walk stores what the syntax codes, in the form libxaac's parser hands to its frame decoding (ixheaacd_mps_frame_parsing): the decoder adds up the differences against the frame
// before and maps the bands (ixheaacd_mps_frame_decode), so the slot holds no state of the stream.
//
// The CLD, ICC and IPD data are kept per kind (Cld, Icc, Ipd). A kind has a data mode for each of the frame's parameter sets (0 default, 1 keep the previous values, 2 interpolate,
// 3 coded); the sets of mode 3 are numbered in order as data sets, and a data set that starts a pair is followed by its second one. A data set has Bands values (the data bands of its
// stride): per value either its PCM index (the quantization offset already taken off, as libxaac's data_pair), or the difference as coded (frequency differential: against the band
// before, the first value absolute; time differential: against the same band of the set the Direction names), with the least significant bit of a fine IPD value apart in Lsb.
internal static class MpsRecord
{
    // Header of the slot, as SbrRecord's: BlockRecord.Kind and Tag come first.
    public const int ChannelSlot = 2;
    public const int Unit = 3;
    public const int Element = 4;

    // 1 where the frame was read to its end; 0 where the data is damaged.
    public const int Valid = 5;

    // 1 where the frame is independent (the unit's usacIndependencyFlag or the frame's own bsIndependencyFlag): the time differential coding of its first set then has no frame before.
    public const int Independent = 6;
    public const int Sets = 7;

    // 1 where bsFramingType is set, the slots of the sets coded; else spread evenly (libxaac's formula).
    public const int Framed = 8;

    // The time slot at which each parameter set ends, one for each of the Sets.
    public const int ParameterSlots = 9;

    // bsPhaseMode (1 where this frame codes IPD) and bsOpdSmoothingMode.
    public const int PhaseMode = 17;
    public const int OpdSmoothing = 18;

    // The temporal shaping tools of the frame: whether bsTsdEnable is set, the channels with bsTempShapeEnableChannelSTP and with GES (ges: two each), the number of transient slots
    // (bsTsdNumTrSlots + 1) and which time slots are transient, as a mask over the slots (slot 0 is bit 0 of the first int). The phase of each transient slot is at TsdPhase + slot.
    public const int TsdEnable = 19;
    public const int StpEnable = 20;
    public const int GesEnable = 22;
    public const int TsdSlots = 24;
    public const int TsdMask = 25;

    // Smoothing of each parameter set: bsSmoothMode, bsSmoothTime (modes 2 and 3), bsFreqResStrideSmg (mode 3) and the bsSmgData flags of the groups as a bit mask (group 0 is bit 0).
    public const int SmoothMode = 64;
    public const int SmoothTime = 72;
    public const int SmoothStride = 80;
    public const int SmoothData = 88;

    // Of low delay MPEG Surround only: ldsacTimeAlign of the header that precedes the frame, 0 where there is none.
    public const int TimeAlignment = 100;

    public const int MaxSets = 8;
    public const int MaxBands = 28;

    // The kinds of parameter data.
    public const int Cld = 0;
    public const int Icc = 1;
    public const int Ipd = 2;

    // Per kind: the data mode of each parameter set, the number of data sets, then DataSets sets of SetStride ints.
    public const int Data = 128;
    public const int Modes = 0;
    public const int DataSets = 8;
    public const int FirstSet = 16;
    public const int MaxDataSets = 9;
    public const int SetStride = 36;
    public const int KindStride = FirstSet + (MaxDataSets * SetStride);

    // Per data set: whether the quantizer is coarse (bsQuantCoarse), the stride index (bsFreqResStride), 0 for a set coded alone, 1 for the first of a pair and 2 for its second, how
    // the values are coded (CodingPcm, CodingFrequency, CodingTime), for a pair the direction of its time differences (1 where the first set is predicted from the second) and whether
    // its two sets are coded differently across time with one tree (libxaac's mixed_time_pair), the least significant bits of a fine IPD set (band b at bit b), the data bands.
    public const int Coarse = 0;
    public const int Stride = 1;
    public const int Pair = 2;
    public const int Coding = 3;
    public const int Direction = 4;
    public const int MixedTime = 5;
    public const int Lsb = 6;
    public const int Bands = 7;
    public const int Values = 8;
    public const int CodingPcm = 0;
    public const int CodingFrequency = 1;
    public const int CodingTime = 2;

    // The envelope reshaping data of the two channels (bs_env_shape_data, as coded: the value of each time slot) and the phases of the transient slots.
    public const int EnvelopeShape = Data + (3 * KindStride);
    public const int MaxSlots = 64;
    public const int TsdPhase = EnvelopeShape + (2 * MaxSlots);
    public const int End = TsdPhase + MaxSlots;

    public static int KindAt(int kind) => Data + (kind * KindStride);

    public static int SetAt(int kind, int set) => KindAt(kind) + FirstSet + (set * SetStride);
}
