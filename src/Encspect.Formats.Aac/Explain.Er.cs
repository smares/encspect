namespace Encspect.Formats.Aac;

// What the nodes of the error resilient syntax are (ISO/IEC 14496-3 4.4.2.3, 4.5.2.4 and 4.6.16): the channel streams of ER AAC LC, LTP and LD keep the instances of the error sensitivity
// categories one after another, and three tools make their data survive bit errors.
internal static partial class Explain
{
    public const string WindowShapeLowDelay = "window_shape: 0 sine, 1 the low-overlap window of the low delay codec, whose slopes are short; the shape of the window's second half (ISO/IEC 14496-3 4.6.17.2.3, Table 4.171).";
    public const string LowDelaySbrData = "low_delay_sbr_data: the SBR data of one single channel or channel pair element of ER AAC ELD, with an optional CRC, an optional SBR header and the envelope and noise floor data of low delay SBR (ISO/IEC 14496-3 4.6.19, Table 4.81).";

    public const string LtpLagUpdate = "ltp_lag_update: whether a new lag follows (1) or the channel's lag of the block before is repeated (0) (ISO/IEC 14496-3 4.6.7.2, Table 4.55, ER AAC LD).";
    public const string SfConcealment = "sf_concealment: whether the encoder says the scalefactors are similar to the last block's, which a decoder that conceals lost data may use; the standard fixes no criterion (ISO/IEC 14496-3 4.6.16.2.2).";
    public const string ReverseGlobalGain = "rev_global_gain: the last scalefactor, from which a decoder can decode the scalefactors backward (ISO/IEC 14496-3 4.6.16.2.2).";
    public const string RvlcLength = "length_of_rvlc_sf: the length of the RVLC scalefactor codes in bits, including the first noise energy where there is one (ISO/IEC 14496-3 4.6.16.2.2).";
    public const string RvlcFirstNoise = "dpcm_noise_nrg: the first noise energy of the channel, as the difference to global_gain less 90 and 256, which starts the forward decoding of noise energies (ISO/IEC 14496-3 4.6.2, 4.6.16.2).";
    public const string HasRvlcEscapes = "sf_escapes_present: whether some scalefactor differences are +7 or -7 and have an escape value in the escape data (ISO/IEC 14496-3 4.6.16.2.2).";
    public const string RvlcEscapeLength = "length_of_rvlc_escapes: the length of the escape data in bits (ISO/IEC 14496-3 4.6.16.2.2).";
    public const string RvlcLastNoise = "dpcm_noise_last_position: the last noise energy as a difference, which starts the backward decoding of the noise energies (ISO/IEC 14496-3 4.6.16.2.2).";
    public const string RvlcHeader = "The side information of the RVLC scalefactors: a concealment flag, the last scalefactor, the length of the codes, the first and last noise energies where a band codes noise, and the length of the escapes (ISO/IEC 14496-3 Table 4.53).";
    public const string RvlcScaleFactorData = "The scalefactors, intensity positions and noise energies as symmetric RVLC codewords that can be decoded from either end, with the last intensity position; shown by its bits (ISO/IEC 14496-3 4.6.16.2, Table 4.166).";
    public const string RvlcEscapeData = "The escape values of the RVLC scalefactor differences of +7 or -7, Huffman-coded (ISO/IEC 14496-3 4.6.16.2, Table 4.168).";
    public const string HcrLength = "length_of_reordered_spectral_data: the length of the reordered spectral data in bits (ISO/IEC 14496-3 4.6.16.3.2).";
    public const string HcrLongest = "length_of_longest_codeword: the length of the longest spectral codeword of the block in bits, which limits the width of the segments the reordered data is divided into (ISO/IEC 14496-3 4.6.16.3.2).";
    public const string HcrHeader = "The two lengths of the reordered spectral data: its own, and the longest codeword in it (ISO/IEC 14496-3 Table 4.50, 4.6.16.3.2).";
    public const string ReorderedSpectralData = "reordered_spectral_data: the codewords of the spectral values sorted by codebook and place and divided into segments, so that an error spreads little; shown by its bits (ISO/IEC 14496-3 Table 4.51, 4.6.16.3).";
}
