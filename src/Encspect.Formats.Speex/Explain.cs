namespace Encspect.Formats.Speex;

// The background articles the Speex nodes point to, by the IDs the host's topic library serves.
internal static class Topics
{
    public const string SpeexModes = "speex-modes";
    public const string SpeexExcitation = "speex-excitation";
    public const string GranulePosition = "granule-position";
    public const string BitrateModes = "bitrate-modes";
    public const string EncoderDetection = "encoder-detection";
    public const string LineSpectralPairs = "line-spectral-pairs";
    public const string IntensityStereo = "intensity-stereo";
    public const string CodedBandwidth = "coded-bandwidth";
}

// What each Speex node is. Constants only, shared by every node of their kind: the header from the
// Speex manual, section 7.3 (table 7.1) and speex_header.h, the frames from sections 5.5, 9.3 and
// 10.4 and the bits per submode from speex_mode_query in libspeex 1.2.1.
internal static class Explain
{
    public const string StatCodedBandwidth = "The audio bandwidth of the layers the frames hold data for (a layer of submode 0 is its header bits alone and is not counted): at the usual sample rates, 4,000 Hz for the narrowband layer alone, 8,000 Hz with a wideband layer and 16,000 Hz with an ultra-wideband layer. It is what the stream codes, not a measurement of the sound.";
    public const string BandwidthLowest = "The lowest coded bandwidth of a frame.";
    public const string BandwidthMostCommon = "The coded bandwidth the most frames have.";
    public const string BandwidthHighest = "The highest coded bandwidth of a frame.";
    public const string Header = "The Speex header, the stream's first packet: 80 bytes that give the mode, sample rate, channels and frames per packet (Speex manual, section 7.3, table 7.1).";
    public const string HeaderShort = "A first packet too short to hold the 80-byte Speex header (Speex manual, section 7.3).";
    public const string SpeexString = "\"Speex\" and three spaces, which identify the stream (speex_string).";
    public const string SpeexVersion = "The version of Speex that encoded the stream, as text of up to 20 bytes (speex_version).";
    public const string VersionId = "The version of the header format, 1 in Speex 1.0 to 1.2 (speex_version_id).";
    public const string HeaderSize = "The header's size in bytes, 80 (header_size).";
    public const string SampleRate = "The sample rate of the audio in Hz; narrowband, wideband and ultra-wideband are built for 8, 16 and 32 kHz (rate).";
    public const string Mode = "The mode: 0 narrowband, 1 wideband, 2 ultra-wideband, which sets the frame size and the layers of each frame (mode).";
    public const string ModeInvalid = "A mode other than 0 (narrowband), 1 (wideband) and 2 (ultra-wideband), which decoders reject (mode).";
    public const string ModeBitstreamVersion = "The version of the mode's bit-stream, 4 in Speex 1.2, which decoders compare with their own (mode_bitstream_version).";
    public const string Channels = "The number of channels, 1 or 2: a stereo stream is coded as mono with intensity stereo parameters sent in-band (nb_channels).";
    public const string Bitrate = "The bitrate the encoder gave in bits per second, or -1 where it gave none (bitrate).";
    public const string FrameSize = "The samples per frame: 160 in narrowband, 320 in wideband and 640 in ultra-wideband, 20 ms in each (frame_size).";
    public const string IsVbr = "Whether the encoder ran in VBR mode, choosing each frame's submodes by the speech; speexenc and ffmpeg leave it unset in ABR (vbr).";
    public const string FramesPerPacket = "How many frames each audio packet holds; speexenc packs 1 to 10 (frames_per_packet).";
    public const string ExtraHeaders = "How many further header packets follow the comment before the audio (extra_headers).";
    public const string Reserved = "A field reserved for future use, which speex_header.h says must be 0.";
    public const string HeaderExtraData = "Bytes in the header packet after the 80-byte header, which decoders ignore.";
    public const string ExtraHeader = "A further header packet the Speex header announces, which decoders skip (extra_headers).";
    public const string CommentTrailingData = "Bytes in the comment packet after the comment, which readers ignore.";

    public const string AudioPackets = "The audio packets, each holding the frames the header gives per packet, from the third packet on (Speex manual, section 7.3).";
    public const string Packet = "An audio packet: its frames of 20 ms each, then bits that fill the last byte (Speex manual, sections 5.5 and 7.3).";
    public const string Frame = "A frame of 20 ms: a narrowband layer, followed in wideband and ultra-wideband by a layer for each higher band (Speex manual, section 10.4).";
    public const string InBandData = "Bits before the frame's narrowband layer: in-band requests and parameters such as stereo (code 14), application data (code 13), or a wideband layer a narrowband decoder skips (Speex manual, section 5.5).";
    public const string NarrowbandLayer = "The narrowband layer, which codes the band up to 4 kHz with CELP; its submode sets its bits (Speex manual, section 9.3).";
    public const string WidebandLayer = "The wideband layer, which codes the band from 4 to 8 kHz; its submode sets its bits (Speex manual, section 10.4).";
    public const string UltraWidebandLayer = "The ultra-wideband layer, which codes the band from 8 to 16 kHz as the wideband layer codes 4 to 8 kHz (libspeex, speex_uwb_mode).";
    public const string IsNarrowbandBit = "0: the narrowband layer starts here (the wideband bit, Speex manual, table 9.1).";
    public const string IsWidebandBit = "1: a layer for a higher band starts here (the wideband bit, Speex manual, table 10.1).";
    public const string NarrowbandSubmode = "The narrowband submode, 4 bits: 0 is the 5-bit frame of discontinuous transmission, 1 to 8 set bit allocations of 43 to 492 bits per frame (Speex manual, table 9.1).";
    public const string WidebandSubmode = "The wideband layer's submode, 3 bits: 0 to 4, which take 4 to 352 bits per layer (Speex manual, table 10.1).";
    public const string UltraWidebandSubmode = "The ultra-wideband layer's submode, 3 bits: 0 or 1, which take 4 or 36 bits per layer (libspeex 1.2.1, speex_uwb_mode).";
    public const string NarrowbandCoded = "The layer's coded parameters: line spectral pairs, pitch, gains and codebook indices, in the bits the submode fixes (Speex manual, table 9.1).";
    public const string HighBandCoded = "The layer's coded parameters: line spectral pairs, gains and codebook indices, without pitch prediction (Speex manual, section 10).";
    public const string Padding = "Bits after the last frame, which fill the last byte; since Speex 1.0.2 they start with the terminator code 15 (Speex manual, section 5.5).";
    public const string IgnoredData = "Bits after the frames the header gives per packet, which decoders do not read.";
    public const string Unparsed = "Bits the analyzer could not read as frames, because a submode is undefined or a frame runs past the packet's end.";

    public const string Statistics = "Figures over the stream's audio packets, counted from their frames and the granule positions.";
    public const string Packets = "How many audio packets the stream holds, not counting a packet the container cuts.";
    public const string Frames = "How many frames the audio packets hold.";
    public const string CodedSamples = "The samples the frames code: the number of frames times the frame size.";
    public const string EncoderDelay = "Samples the first audio page's packets code beyond its granule position, which speexenc and ffmpeg set to the encoder's lookahead.";
    public const string EndTrimming = "Samples the packets code beyond the last granule position, which a decoder drops from the end.";
    public const string Samples = "The samples the granule positions give: the stream's length once the delay and the end trimming are dropped.";
    public const string Duration = "The samples over the sample rate, in seconds.";
    public const string AverageBitrate = "The bits of the audio packets over the samples they code.";
    public const string MinimumBitrate = "The bitrate of the smallest audio packet.";
    public const string MaximumBitrate = "The bitrate of the largest audio packet.";
    public const string PacketSizes = "How many audio packets have each size, with the bitrate that size gives.";
    public const string PacketSize = "Audio packets of this size, their share of all packets, and the bitrate one of them gives.";
    public const string NarrowbandSubmodes = "How many frames use each narrowband submode, with the bits per frame it takes (Speex manual, table 9.1).";
    public const string WidebandSubmodes = "How many frames use each wideband submode, with the bits per layer it takes (Speex manual, table 10.1).";
    public const string UltraWidebandSubmodes = "How many frames use each ultra-wideband submode, with the bits per layer it takes (libspeex 1.2.1, speex_uwb_mode).";
    public static readonly string[] NarrowbandSubmodeCategories =
    [
        "Frames whose narrowband layer is submode 0, the 5-bit frame of discontinuous transmission, which carries no speech data (Speex manual, table 9.1).",
        "Frames whose narrowband layer uses submode 1, which takes 43 bits per frame (Speex manual, table 9.1).",
        "Frames whose narrowband layer uses submode 2, which takes 119 bits per frame (Speex manual, table 9.1).",
        "Frames whose narrowband layer uses submode 3, which takes 160 bits per frame (Speex manual, table 9.1).",
        "Frames whose narrowband layer uses submode 4, which takes 220 bits per frame (Speex manual, table 9.1).",
        "Frames whose narrowband layer uses submode 5, which takes 300 bits per frame (Speex manual, table 9.1).",
        "Frames whose narrowband layer uses submode 6, which takes 364 bits per frame (Speex manual, table 9.1).",
        "Frames whose narrowband layer uses submode 7, which takes 492 bits per frame (Speex manual, table 9.1).",
        "Frames whose narrowband layer uses submode 8, which takes 79 bits per frame (Speex manual, table 9.1).",
    ];

    public static readonly string[] WidebandSubmodeCategories =
    [
        "Frames whose wideband layer uses submode 0, which takes 4 bits per layer (Speex manual, table 10.1).",
        "Frames whose wideband layer uses submode 1, which takes 36 bits per layer (Speex manual, table 10.1).",
        "Frames whose wideband layer uses submode 2, which takes 112 bits per layer (Speex manual, table 10.1).",
        "Frames whose wideband layer uses submode 3, which takes 192 bits per layer (Speex manual, table 10.1).",
        "Frames whose wideband layer uses submode 4, which takes 352 bits per layer (Speex manual, table 10.1).",
    ];

    public static readonly string[] UltraWidebandSubmodeCategories =
    [
        "Frames whose ultra-wideband layer uses submode 0, which takes 4 bits per layer (libspeex 1.2.1, speex_uwb_mode).",
        "Frames whose ultra-wideband layer uses submode 1, which takes 36 bits per layer (libspeex 1.2.1, speex_uwb_mode).",
    ];

    public const string SubmodeShare = "Frames of this submode, and their share of all frames.";
    public const string LayerAbsent = "Frames without a layer for this band, and their share of all frames.";
    public const string InBandRequests = "How many in-band requests, parameters and application data the frames carry (codes 14 and 13, Speex manual, section 5.5).";
    public const string StereoParameters = "How many of them are intensity stereo parameters (in-band code 9), which turn the mono frames into stereo.";

    public const string LspIndexShare = "Frames that use this entry of the codebook, and their share of the frames that have this stage.";
    public const string IndexShare = "Subframes that use this entry of the codebook, and their share of the subframes that have this index.";
    public const string PitchGainTally = "How many subframes pick each entry of the pitch predictor's tap codebook (32 entries in submodes 2 to 4, 128 in 5 to 7; libspeex 1.2.1, ltp.c).";
    public const string GainCorrectionTally = "How many subframes pick each gain correction: 1 bit (2 entries) in submodes 3 and 4, 3 bits (8 entries) in 5 to 7 (libspeex 1.2.1, nb_celp.c).";
    public const string PitchGainIndexCategory = "Subframes whose index picks this entry of the pitch predictor's tap codebook (libspeex 1.2.1, ltp.c).";
    public const string GainCorrectionIndexCategory = "Subframes whose gain correction has this index (libspeex 1.2.1, nb_celp.c).";
    public const string LspIndex = "Frames whose index for this stage picks this entry of its codebook of 64 (libspeex 1.2.1, quant_lsp.c).";
    public const string PitchCoding = "How many frames of the narrowband layer send their pitch lag in each way: coded for each subframe (submodes 3 to 7), or as the frame's one open-loop value (submodes 1, 2 and 8).";
    public const string PitchCoded = "Frames whose four subframes each code their pitch lag in 7 bits, from 17 to 144 samples (libspeex 1.2.1, nb_celp.c).";
    public const string PitchOpenLoop = "Frames whose four subframes all use the frame's open-loop pitch, a 7-bit lag from 17 to 144 samples (libspeex 1.2.1, nb_celp.c).";
    public const string StereoBalanceSeries = "The balance of each in-band stereo request, in dB: the energy of the left channel over the right channel's, from the request's sign and 5-bit exponent (the balance is exp(0.25 times the signed exponent), libspeex 1.2.1, stereo.c). Positive values are louder on the left. A stream with one channel decodes without applying it.";
    public const string StereoEnergyRatioSeries = "The energy ratio of each in-band stereo request, in percent: the energy of the mono mix over the sum of the two channels' energies, one of four values the request's 2-bit index picks (25.0, 31.5, 39.7 and 50.0, libspeex 1.2.1, stereo.c). A stream with one channel decodes without applying it.";

    public const string Encoder = "Which program encoded the stream, as the analyzer concludes from the evidence below.";
    public const string Confidence = "How sure the naming is: high when speexenc's vendor string and the header's version agree, medium for an encoder's name alone, low when only the library's version points to it.";
    public const string Evidence = "What points to the encoder, at the bytes it was found in.";
    public const string CutCommentData = "The bytes of the comment header that the file holds. The container cuts the header (its finding says where), so it is not read as a comment.";
}

internal static class SeriesText
{
    public const string Bitrate = "The bitrate of each audio packet: its bits over the samples its frames code.";
    public const string CodedBandwidth = "The coded bandwidth of each frame: the upper edge of its highest layer with data, narrowband, wideband or ultra-wideband; a frame whose layers are all of submode 0 and a packet the container cut has no points.";
    public const string CodedBandwidthOverTime = "The highest coded bandwidth of the frames of the packets that start in each second of audio.";
    public const string NarrowbandSubmodes = "The narrowband submode of each frame of an audio packet, which sets its bit allocation (Speex manual, table 9.1), as the tally of Narrowband Submodes counts them; a packet the container cut holds none.";
    public const string WidebandSubmodes = "The wideband layer's submode of each frame of an audio packet (Speex manual, table 10.1), or no layer where the frame has none, as the tally of Wideband Submodes counts them; a packet the container cut holds none.";
    public const string UltraWidebandSubmodes = "The ultra-wideband layer's submode of each frame of an audio packet (libspeex 1.2.1, speex_uwb_mode), or no layer where the frame has none, as the tally of Ultra-Wideband Submodes counts them; a packet the container cut holds none.";
    public const string NarrowbandLspFirst = "The index of the first codebook that quantizes a narrowband frame's ten line spectral pairs, 64 vectors of ten values (libspeex 1.2.1, quant_lsp.c); a frame of submode 0 has none.";
    public const string NarrowbandLspLow1 = "The index of the first codebook of 64 vectors of five values that refines the lower five of a narrowband frame's line spectral pairs (libspeex 1.2.1, quant_lsp.c); a frame of submode 0 has none.";
    public const string NarrowbandLspLow2 = "The index of the second refinement of the lower five line spectral pairs of a narrowband frame, which the submodes of the full quantizer (5 to 7) send; the others have none.";
    public const string NarrowbandLspHigh1 = "The index of the first codebook of 64 vectors of five values that refines the upper five of a narrowband frame's line spectral pairs (libspeex 1.2.1, quant_lsp.c); a frame of submode 0 has none.";
    public const string NarrowbandLspHigh2 = "The index of the second refinement of the upper five line spectral pairs of a narrowband frame, which the submodes of the full quantizer (5 to 7) send; the others have none.";
    public const string WidebandLsp1 = "The index of the first codebook of 64 vectors of eight values that quantizes the line spectral pairs of a frame's wideband layer (libspeex 1.2.1, quant_lsp.c); a layer of submode 0 has none.";
    public const string WidebandLsp2 = "The index of the second codebook of 64 vectors of eight values that refines the line spectral pairs of a frame's wideband layer (libspeex 1.2.1, quant_lsp.c); a layer of submode 0 has none.";
    public const string UltraWidebandLsp1 = "The index of the first codebook of 64 vectors of eight values that quantizes the line spectral pairs of a frame's ultra-wideband layer (libspeex 1.2.1, quant_lsp.c); a layer of submode 0 has none.";
    public const string UltraWidebandLsp2 = "The index of the second codebook of 64 vectors of eight values that refines the line spectral pairs of a frame's ultra-wideband layer (libspeex 1.2.1, quant_lsp.c); a layer of submode 0 has none.";
    public const string Pitch = "The pitch of each subframe of the narrowband layer, in samples: the lag of the long-term predictor, 17 to 144, coded for each subframe or the frame's open-loop value. The four subframes of a frame share its offset; a frame of submode 0 sends none.";
    public const string PitchGainIndex = "The index of each subframe's three pitch predictor taps in their codebook, 32 entries in submodes 2 to 4 and 128 in submodes 5 to 7; as the tally of Pitch Gain Index counts them. The four subframes of a frame are four values of its packet.";
    public const string ExcitationGain = "The gain of each narrowband frame's excitation in dB, from the frame's 5-bit global excitation gain index q (the gain that scales the excitation, not a quantizer's global gain): the amplitude is exp(q / 3.5), about 2.48 dB for each step, 0 dB at index 0 (libspeex 1.2.1, nb_celp.c, ol_gain). The subframes' gain corrections scale it; a frame of submode 0 sends none.";
    public const string GainCorrectionIndex = "The index of each subframe's gain correction against the frame's global gain: 1 bit in submodes 3 and 4, 3 bits in submodes 5 to 7, as the tally of Gain Correction Index counts them. The four subframes of a frame are four values of its packet.";
    public const string WidebandGain = "The gain of each subframe of a wideband layer of submode 1, which codes no codebook entries, in dB: the amplitude is exp(0.125 (q - 10)) for the 5-bit index q, about 1.09 dB for each step (libspeex 1.2.1, sb_celp.c). It is the coded gain: the decoder divides it by the layer's filter ratio afterwards. The four subframes of a frame share its offset.";
    public const string WidebandGainIndex = "The 4-bit index of each subframe's gain in a wideband layer of submodes 2 to 4, which the decoder's gain table turns into a gain relative to the low band's excitation (libspeex 1.2.1, sb_celp.c); its codebook is the format's, so it stays an index. The four subframes of a frame are four values of its packet.";
    public const string UltraWidebandGain = "The gain of each subframe of an ultra-wideband layer, whose only coded submode is 1, in dB: the amplitude is exp(0.125 (q - 10)) for the 5-bit index q, about 1.09 dB for each step (libspeex 1.2.1, sb_celp.c). It is the coded gain: the decoder divides it by the layer's filter ratio afterwards. The four subframes of a frame share its offset.";
    public const string PitchCoding = "Whether each narrowband frame sends its pitch lag coded for each subframe or as one open-loop value, as the tally of Pitch Coding counts them; a frame without either holds no value, and a packet the container cut holds none.";
    public const string BitrateOverTime = "The bitrate in each second of audio: the bits of the packets that start in it over their duration.";
}
