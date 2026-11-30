namespace Encspect.Formats.Aac;

// What the nodes of a USAC access unit are (ISO/IEC 23003-3 5.3; the syntax element names are the standard's).
internal static partial class Explain
{
    public const string UsacChannelElement = "A channel element of the access unit: its core coder data, then the SBR data where the stream has SBR and, for a pair with stereoConfigIndex above 0, the MPEG Surround 2-1-2 frame. Elements have no IDs and no lengths; the configuration lists them in order.";
    public const string UsacCoreMode = "core_mode: which core codes the channel stream, 0 for the frequency domain core (an AAC-like transform coder) and 1 for the linear prediction domain core (speech tools: ACELP and TCX).";
    public const string UsacTnsActive = "tns_active: whether the pair's channels may use temporal noise shaping; the fields after it say which do.";
    public const string UsacCommonMaxSfb = "common_max_sfb: whether the second channel uses the first channel's max_sfb; if not, its own follows.";
    public const string UsacCommonTimeWarping = "common_tw: whether the pair shares one set of time warping data, which then follows.";
    public const string UsacCommonTns = "common_tns: whether the pair shares one set of temporal noise shaping data, which then follows.";
    public const string UsacTnsOnLeftRight = "tns_on_lr: whether temporal noise shaping applies to the left and right channels after stereo decoding, not to the coded channels before it.";
    public const string UsacTnsInBoth = "tns_present_both: whether both channels have temporal noise shaping data; if not, the next flag says which one does.";
    public const string UsacTnsData = "tns_data_present: whether the channel stream has temporal noise shaping data.";
    public const string UsacTnsDataNode = "tns_data: the temporal noise shaping filters of the channel stream, per window up to four filters (one for short windows), each with its band range, order, direction and coefficients.";
    public const string UsacMsMaskPresent = "ms_mask_present: how the pair is coded in the common window: 0 as left and right, 1 as mid and side in the bands the flags select, 2 as mid and side in every band, 3 with complex prediction.";
    public const string MsUsed = "ms_used: for each band of each window group, whether it is coded as mid and side.";
    public const string UsacCplxData = "Complex prediction data: the bands that predict the residual from the downmix, the direction, whether the imaginary part is coded and the prediction coefficients.";
    public const string UsacCplxPredAll = "complex_pred_all: whether every band uses complex prediction; if not, a flag per pair of bands says which do.";
    public const string UsacCplxPredUsed = "pred_used: a flag for each pair of bands saying whether it uses complex prediction.";
    public const string UsacCplxPredDirection = "pred_dir: which channel is predicted from which, the residual from the downmix or the other way round.";
    public const string UsacCplxCoef = "complex_coef: whether the prediction coefficients have an imaginary part (prediction from an estimate of the downmix's imaginary part), or only a real one.";
    public const string UsacCplxUsePrevious = "use_prev_frame: whether the estimate of the downmix's imaginary part also uses the previous frame's downmix.";
    public const string UsacCplxDelta = "delta_code_time: whether the prediction coefficients are coded as differences from the previous frame's, not from the band below.";
    public const string UsacCplxAlpha = "The prediction coefficients, one Huffman-coded difference (the scalefactor codebook) for the real part of each predicted band pair and one more for its imaginary part where it is coded.";
    public const string UsacNoiseLevel = "noise_level: the strength of the noise that fills the spectrum's zeros above the noise offset, 0 for none.";
    public const string UsacNoiseOffset = "noise_offset: the shift applied to the noise filling's scalefactors.";
    public const string UsacFdChannelStream = "fd_channel_stream: a channel stream of the frequency domain core: its global gain, window, scalefactors, temporal noise shaping and arithmetic-coded spectrum.";
    public const string UsacScaleFactors = "scale_factor_data: for each band of each window group but the first, the difference from the band before it, a Huffman code of the scalefactor codebook; the first band takes the global gain.";
    public const string UsacArithReset = "arith_reset_flag: whether the arithmetic coder forgets the context of the previous frame before this spectrum; a frame that is independent resets it without the flag.";
    public const string UsacSpectralData = "ac_spectral_data: the quantized spectral values, coded in pairs by the arithmetic coder under a context of the neighboring pairs, with escape codes for large values and a sign bit for each nonzero value.";
    public const string UsacFacPresent = "fac_data_present: whether forward aliasing cancellation data follows, which bridges the transition to or from the linear prediction domain core.";
    public const string UsacFacData = "fac_data: the forward aliasing cancellation data, a gain and blocks of eight values coded by the algebraic vector quantizer, which cancel the aliasing of the transform window at a switch between the cores.";
    public const string UsacTimeWarping = "tw_data_present and tw_ratio: whether the frame uses time-warped MDCT and the 16 ratios of its warp contour. The analyzer reads them and the decoder does not apply them.";
    public const string UsacExtElement = "An extension element: a payload of the kind the configuration states for it (audio pre-roll, DRC gains, MPEG Surround or SAOC data, or fill), with its presence flag and length.";
    public const string UsacExtPresent = "usacExtElementPresent: whether the element carries a payload in this frame.";
    public const string UsacExtUseDefaultLength = "usacExtElementUseDefaultLength: whether the payload has the default length the configuration states; if not, its length follows.";
    public const string UsacExtLength = "usacExtElementPayloadLength: the payload's length in bytes (8 bits, and 16 more if the first is 255, less 2).";
    public const string UsacExtFragmentation = "The payload's fragmentation flags: whether this segment starts and whether it ends a payload that spans several frames.";
    public const string UsacExtPayload = "usacExtElementSegmentData: the payload's bytes, which the analyzer does not read further for this extension type.";
    public const string CodingComplexPrediction = "Mid/side stereo with complex prediction: the second channel is predicted from the first channel's downmix and an estimate of its imaginary part (ISO/IEC 23003-3).";
    public const string CodingMps212 = "MPEG Surround 2-1-2: a downmix with stereo parameters, optionally with a residual (ISO/IEC 23003-3).";
    public const string UsacPreRoll = "An audio pre-roll element (AudioPreRoll): a UsacConfig and the access units that precede this one, with which a decoder that starts here rebuilds the state its first frames need.";
    public const string UsacPreRollConfigLength = "The length in bytes of the UsacConfig that follows, 0 where the configuration is left out.";
    public const string UsacPreRollConfig = "The UsacConfig the pre-roll access units are decoded with, which a decoder compares with the one it has.";
    public const string UsacPreRollCrossfade = "applyCrossfade: whether the decoder crossfades from what it output before into the audio of this frame.";
    public const string UsacPreRollReserved = "A reserved bit of AudioPreRoll.";
    public const string UsacPreRollCount = "numPreRollFrames: how many access units follow the configuration.";
    public const string UsacPreRollUnit = "An access unit that precedes this one in the stream and that the decoder decodes, dropping its output, before this one.";
    public const string UsacPreRollUnitLength = "The pre-roll access unit's length in bytes (16 bits, and 16 more where they are all ones).";
}
