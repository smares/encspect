namespace Encspect.Formats.Aac;

// The values of one SBR payload (ISO/IEC 14496-3 4.4.2, sbr_data and, after it, the parametric stereo extension's ps_data), stored for the decoder in one slot of the block's record
// (BlockRecord, KindSbr) beside the channel streams' slots. The header's fields come with every payload, whether or not that frame repeats the header: the decoder compares them with
// its own. Envelope and noise values stay as coded (the deltas and the start values), and the decoder adds them up in the direction each states.
internal static class SbrRecord
{
    // Header of the slot: BlockRecord.Kind and Tag come first.
    public const int ChannelSlot = 2;
    public const int Pair = 3;
    public const int HasHeader = 4;

    // HasHeader of a USAC unit that states the whole header (sbrHeader), where 1 is its sbrInfo alone.
    public const int FullHeader = 2;

    // The header's fields, in the order of sbr_header.
    public const int AmpRes = 5;
    public const int StartFrequency = 6;
    public const int StopFrequency = 7;
    public const int XoverBand = 8;
    public const int FrequencyScale = 9;
    public const int AlterScale = 10;
    public const int NoiseBands = 11;
    public const int LimiterBands = 12;
    public const int LimiterGains = 13;
    public const int InterpolatedFrequency = 14;
    public const int SmoothingMode = 15;
    public const int Coupling = 16;

    // 1 where sbr_data was read to its end; 0 where the data is damaged or no header is known, and the decoder treats the frame as one without SBR data.
    public const int Valid = 17;

    // 1 where the extension carries ps_data, read to its end (a single channel element only).
    public const int HasPs = 18;

    // 1 where a single channel element's extension carries ps_data, read or not: until a ps_data header is known none of it is read.
    public const int CarriesPs = 25;

    // The slot of an eSBR payload of USAC (Sbr.ReadUsac) also names the unit of the access unit it came from (0 for the unit, 1 and up for the units of an audio pre-roll element) and the
    // element of the configuration it follows.
    public const int Unit = 19;
    public const int Element = 20;

    // USAC's sbr_info: bs_pvc_mode and bs_sbr_preprocessing of the header in force.
    public const int PvcMode = 21;
    public const int Preprocessing = 22;

    // 1 where this payload is USAC's (eSBR): the decoder then reads the fields after the borders as Sbr.ReadUsac stores them.
    public const int IsUsac = 23;

    // What the decoder does with a payload that cannot be used (docs/design/mp3pro.md, "Sharing with AAC's SBR"): DecisionApplied (0) for a payload read to its end, DecisionWithheld for
    // one under a header's tables that cannot be built, whose frame is decoded as the core alone and withheld, DecisionBeforeHeader for one before the first header, whose frame is the core upsampled (4.5.2.8.2) and left out of the measurements, DecisionLost for broken data or the frame of an
    // unbuildable header, whose frame is a gap.
    public const int Decision = 24;
    public const int DecisionApplied = 0;
    public const int DecisionWithheld = 2;
    public const int DecisionLost = 1;
    public const int DecisionBeforeHeader = 3;

    public const int FirstChannel = 32;
    public const int ChannelStride = 704;

    // Per channel, relative to its start.
    public const int FrameClass = 0;
    public const int EnvelopeCount = 1;
    public const int NoiseCount = 2;
    public const int ChannelAmpRes = 3;

    // The envelope that carries the transient, or -1 (bs_pointer's meaning in each frame class).
    public const int Transient = 4;
    public const int Borders = 5;
    public const int NoiseBorders = 14;
    public const int FrequencyResolution = 17;
    public const int EnvelopeTime = 25;
    public const int NoiseTime = 33;
    public const int InverseFilterMode = 35;
    public const int HasHarmonics = 40;
    public const int Harmonics = 41;

    // Per envelope 64 values: the first (the start value) and the deltas of a frequency-coded one, or one delta per band of a time-coded one.
    public const int Envelope = 112;
    public const int EnvelopeStride = 64;

    // Per noise floor 8 values.
    public const int Noise = 624;
    public const int NoiseStride = 8;

    public const int MaxEnvelopes = 5;

    // The most envelopes of USAC's SBR frame (a FIXFIX grid of 8).
    public const int MaxUsacEnvelopes = 8;

    // USAC's fields of a channel: the inter-TES mode of each envelope (0 for none, else bs_inter_temp_shape_mode + 1), sbrPatchingMode, the oversampling flag and the pitch in bins, the PVC
    // division and noise modes and the 16 prediction filter ids of a PVC frame, the position of the sinusoid of a PVC frame (the sine position, 31 where it is not sent), and the
    // length of the variable border (var_len).
    public const int InterTes = 640;
    public const int PatchingMode = 648;
    public const int Oversampling = 649;
    public const int PitchInBins = 650;
    public const int PvcDivision = 651;
    public const int PvcNoiseMode = 652;
    public const int PvcIds = 653;
    public const int SinePosition = 669;
    public const int VarLength = 670;
    public const int IsPvc = 671;

    // bs_noise_position of a PVC frame.
    public const int NoisePosition = 672;

    // ps_data, as the decoder's PsDecoder reads it.
    public const int Ps = 1440;
    public const int PsHasHeader = 0;
    public const int PsEnableIid = 1;
    public const int PsIidMode = 2;
    public const int PsIidFine = 3;
    public const int PsEnableIcc = 4;
    public const int PsIccMode = 5;
    public const int PsFrameClass = 6;
    public const int PsEnvelopes = 7;
    public const int PsBorders = 8;

    // 1 where the coherence mode (3 to 5, Table 8.27) selects mixing procedure Rb, 0 for Ra (modes 0 to 2); 1 where this frame's extension carries IPD and OPD (enable_ipdopd).
    public const int PsMixingB = 14;
    public const int PsEnableIpdopd = 15;

    // Bits of what is wrong with the phase data (Sbr.PsOverrun, Sbr.PsPhaseWithoutIntensity, Sbr.PsBorderPastFrame).
    public const int PsIssues = 28;
    public const int PsIidTime = 16;
    public const int PsIccTime = 22;
    public const int PsIid = 30;
    public const int PsIcc = 200;
    public const int PsStride = 34;
    public const int PsMaxEnvelopes = 5;

    // The IPD and OPD of each envelope as coded: the differential direction (1 across time) and per envelope PsPhaseStride symbols of the Huffman codebooks (the differences, modulo 8 of the
    // index), as many as the IID mode names (nr_ipdopd_par: 5, 11 or 17).
    public const int PsIpdTime = 370;
    public const int PsOpdTime = 375;
    public const int PsIpd = 380;
    public const int PsPhaseStride = 17;
    public const int PsOpd = PsIpd + (PsMaxEnvelopes * PsPhaseStride);
    public const int PsEnd = PsOpd + (PsMaxEnvelopes * PsPhaseStride);
}
