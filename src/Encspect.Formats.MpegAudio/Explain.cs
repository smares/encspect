namespace Encspect.Formats.MpegAudio;

// The background articles the MPEG nodes point to, by the IDs the host's topic library serves.
internal static class Topics
{
    public const string SamplesAndLostSamples = "samples-and-lost-samples";
    public const string FrameSync = "frame-sync";
    public const string ExtensionBitstream = "mpeg-extension-bitstream";
    public const string ZeroBytesBetweenFrames = "zero-bytes-between-frames";
    public const string FrameHeader = "frame-header";
    public const string GranulesAndFrames = "granules-and-frames";
    public const string MpegVersions = "mpeg-versions";
    public const string MpegLayers = "mpeg-layers";
    public const string Crc = "crc";
    public const string BitrateModes = "bitrate-modes";
    public const string Padding = "padding";
    public const string FreeFormat = "free-format";
    public const string ChannelModes = "channel-modes";
    public const string JointStereo = "joint-stereo";
    public const string MidSideStereo = "mid-side-stereo";
    public const string IntensityStereo = "intensity-stereo";
    public const string Emphasis = "emphasis";
    public const string FilterBank = "filter-bank";
    public const string Scalefactors = "scalefactors";
    public const string Scfsi = "scfsi";
    public const string ScalefacScaleAndPreflag = "scalefac-scale-and-preflag";
    public const string GlobalGain = "global-gain";
    public const string BlockSwitching = "block-switching";
    public const string HuffmanCoding = "huffman-coding";
    public const string BitReservoir = "bit-reservoir";
    public const string SubbandCoding = "subband-coding";
    public const string AncillaryData = "ancillary-data";
    public const string Mp3Hd = "mp3hd";
    public const string Multichannel = "mpeg-multichannel";
    public const string Multilingual = "multilingual-channels";
    public const string XingHeader = "xing-header";
    public const string VbriHeader = "vbri-header";
    public const string VbrxHeader = "vbrx-header";
    public const string LameTag = "lame-tag";
    public const string GaplessPlayback = "gapless-playback";
    public const string ReplayGain = "replaygain";
    public const string Lowpass = "lowpass";
    public const string Ath = "ath";
    public const string NoiseShaping = "noise-shaping";
    public const string EncoderDetection = "encoder-detection";
    public const string Mp3Pro = "mp3pro";
    public const string Mp3Surround = "mp3-surround";
    public const string Mp3V = "mp3v";
    public const string CodedBandwidth = "coded-bandwidth";
    public const string Sbr = "sbr";
    public const string ReplicatedBands = "replicated-bands";
    public const string SlotCodedBlock = "mp3pro-slot-coded-block";
    public const string PseudoStereo = "pseudo-stereo";
    public const string DccStudio = "dcc-studio";
}

// What each MPEG node is, in the words the report shows next to it. Constants only: frame nodes
// are built by the hundred thousand, so a description picks one of these and never allocates.
internal static class Explain
{
    public const string Region = "A stretch of MPEG audio between tags: its frames, the gaps between them, and what the analyzer concludes about them.";
    public const string Frame = "One MPEG audio frame: a 4-byte header, an optional CRC, then the coded audio of 384 samples per channel in Layer I, 1152 in Layers II and III, or 576 in Layer III of MPEG-2 and 2.5.";
    public const string ZeroBytes = "One or two zero bytes between two frames that follow each other. They are not audio and not a frame, and the stream goes on past them.";

    public const string RateField = "The first two bytes of a DCC-Studio file: the sampling rate in kHz as a little-endian number, 32, 44 (for 44.1 kHz) or 48. The frames' headers state the rate again.";
    public const string RecordFilling = "The bytes of a record after its frame. At 44.1 kHz a DCC-Studio record is 420 bytes, which keeps every frame at a fixed place: a frame with its padding slot fills it, and one of 416 bytes is followed by four bytes, which are zero.";
    public const string DccAverageBitrate = "The bitrate the frame headers state. At 44.1 kHz some writers put frames without their padding slot in every record, so the frames' own bytes can give less.";

    public const string Gap = "Bytes between frames that are not a frame: data before the first frame, where sync was lost, or after the last frame.";

    public const string Header = "The 32-bit frame header: a sync word of set bits, then the fields that say how the frame is coded and how long it is (ISO/IEC 11172-3 2.4.1.3, 2.4.2.3).";
    public const string Version = "Which standard the frame follows: MPEG-1 (ISO/IEC 11172-3) at 32, 44.1 and 48 kHz, MPEG-2 (ISO/IEC 13818-3) at half those rates, or MPEG 2.5, Fraunhofer's extension, at a quarter.";
    public const string Layer = "The coding layer: Layer I is the simplest, Layer II (MP2) codes the bit allocation more finely, and Layer III (MP3) adds a transform, Huffman coding and the bit reservoir.";
    public const string IsProtected = "Whether a 16-bit CRC follows the header so decoders can detect damaged frames; the stored protection_bit is 0 when it does (ISO/IEC 11172-3 2.4.2.3).";
    public const string Bitrate = "The bitrate bitrate_index gives; with the sample rate and the padding bit it sets the frame's length (ISO/IEC 11172-3 2.4.2.3).";
    public const string FreeBitrate = "bitrate_index 0, free format: the stream has a fixed bitrate that the table does not list, so the frame's length comes from the distance to the next frame.";
    public const string ComputedBitrate = "The bitrate this frame's length gives: its bytes, padding included, times 8, over the duration of its samples. Derived from the frame length, not a header field; ISO/IEC 11172-3 2.4.3.1 gives the frame length formula this reverses, and ISO/IEC 13818-3 2.4.3.2 the one for the 576 samples of a Layer III frame at the lower sampling frequencies.";
    public const string SampleRate = "Samples per second in each channel, from sampling_frequency and the version (ISO/IEC 11172-3 2.4.2.3).";
    public const string HasPadding = "Whether the frame carries one extra slot (a byte, or 4 bytes in Layer I), which keeps the average bitrate exact where the frame length is not a whole number of slots, as at 44.1 kHz.";
    public const string IsPrivate = "A bit left to applications; the standard gives it no meaning and decoders ignore it.";
    public const string ChannelStereo = "Two channels, left and right, coded independently in every frame.";
    public const string ChannelJoint = "Two channels that may be coded together where Mode Extension says: mid/side or intensity stereo in Layer III, intensity stereo above a bound in Layers I and II.";
    public const string ChannelDual = "Two independent mono channels, such as two languages, coded separately and not meant as a stereo pair.";
    public const string ChannelMono = "A single channel.";
    public const string ModeExtensionUnused = "Selects the joint stereo tools of a frame. It has no meaning here, since the channel mode is not joint stereo.";
    public const string ModeExtensionLayer3 = "Which joint stereo tools this frame uses: mid/side stereo codes the sum and difference of the channels, intensity stereo codes high bands as one channel with a direction. (ISO/IEC 11172-3 2.4.2.3)";
    public const string ModeExtensionBound = "The subband from which on intensity stereo codes both channels as one signal with a scalefactor for each; the subbands below it are coded separately (ISO/IEC 11172-3 2.4.2.3).";
    public const string IsCopyrighted = "The copyright bit: whether the encoder marked the audio as copyrighted. Nothing enforces it.";
    public const string IsOriginal = "The original bit: set for an original, clear for a copy. Encoders set it as they are configured, so it says little about where the file came from.";
    public const string EmphasisNone = "No emphasis: the audio was not pre-emphasized before encoding, so the decoder applies no de-emphasis. Almost every file has this value (ISO/IEC 11172-3 2.4.2.3).";
    public const string Emphasis5015 = "The audio was pre-emphasized with the 50/15 µs curve before encoding (ISO/IEC 11172-3 2.4.2.3). Encspect's decoder applies the matching de-emphasis, which lowers the high frequencies, in all three layers.";
    public const string EmphasisReserved = "The reserved value: the standard names no curve for it (ISO/IEC 11172-3 2.4.2.3), so Encspect's decoder applies no de-emphasis.";
    public const string EmphasisJ17 = "The audio was pre-emphasized with the CCITT J.17 curve before encoding (ISO/IEC 11172-3 2.4.2.3; ITU-T J.17). Encspect's decoder applies the matching de-emphasis, which lowers the high frequencies (by up to 18.75 dB relative to the lows), in all three layers.";

    public const string Crc = "The CRC-16 the encoder stored over the last 16 bits of the header and the side information or bit allocation after it, so decoders can detect damage (ISO/IEC 11172-3 2.4.3.1, Table B.5).";
    public const string ComputedCrc = "The CRC the analyzer computed over the same bits. Where it differs from the stored one, those bits changed after encoding.";

    public const string SideInfo = "Layer III side information: where the frame's main data starts and, for each granule and channel, how its spectrum is coded (ISO/IEC 11172-3 2.4.1.7, 2.4.2.7).";
    public const string HeaderFrameSideInfo = "The side information of the VBR header frame, which is zero and declares no main data, so a decoder that does not know the header plays the frame as silence. Any bytes between it and the header are also shown here.";
    public const string MainDataBegin = "How many bytes back from this frame's header its main data starts, not counting the bytes of headers and side information in between, in earlier frames' unused space, the bit reservoir. 0 means the frame does not borrow (ISO/IEC 11172-3 2.4.2.7).";
    public const string ReservoirFill = "The free bytes in the bit reservoir when this frame starts: what earlier frames left unused and main_data_begin can reach. Computed, not stored, so it points at main_data_begin, which it bounds.";
    public const string PrivateBits = "Bits left to the encoder's own use; the standard gives them no meaning.";
    public const string Scfsi = "Scalefactor selection information, four bits per channel: for each of four groups of scalefactor bands, whether granule 1 reuses granule 0's scalefactors (ISO/IEC 11172-3 2.4.2.7).";
    public const string ScfsiChannel = "This channel's four scfsi bits, for scalefactor bands 0 to 5, 6 to 10, 11 to 15 and 16 to 20; a 1 means granule 1 sends no scalefactors there and reuses granule 0's.";
    public const string Granule = "One granule: 576 samples per channel, the unit Layer III codes. An MPEG-1 frame holds two, an MPEG-2 or 2.5 frame one.";
    public const string GranuleChannel = "How this channel's 576 frequency lines are coded in the granule.";
    public const string Part23Length = "part2_3_length: the bits of main data this granule and channel use, for its scalefactors (part 2) and its Huffman-coded spectrum (part 3).";
    public const string BigValues = "big_values: how many pairs of frequency lines, from the lowest, are coded in the big-values region, where values may exceed 1. At most 288 pairs fit the 576 lines.";
    public const string GlobalGain = "global_gain: the quantizer step size of the granule and channel. One step changes the decoded level by 1.5 dB, before the scalefactors adjust it band by band.";
    public const string ScalefacCompress = "scalefac_compress: how many bits the scalefactors take, as slen1 and slen2 in MPEG-1, and as four lengths with a partition of the bands in MPEG-2 and 2.5 (ISO/IEC 13818-3 2.4.3.2).";
    public const string BlockNormal = "The window and transform of the granule. Normal: one long transform over 576 lines, used for steady sound.";
    public const string BlockStart = "The window and transform of the granule. Start: a long transform whose window leads into short blocks in the next granule.";
    public const string BlockShort = "The window and transform of the granule. Short: three transforms of 192 lines each, which keep a sudden attack from spreading ahead of it as pre-echo.";
    public const string BlockStop = "The window and transform of the granule. Stop: a long transform whose window leads back from short blocks.";
    public const string BlockReserved = "The window and transform of the granule. Block type 0 with window switching, which ISO/IEC 11172-3 reserves.";
    public const string IsMixedBlock = "mixed_block_flag: whether a short block keeps the long transform for the two lowest of the 32 subbands, where long transforms resolve frequency better.";
    public const string TableSelect = "table_select: the Huffman table of each region of the big-values region, two regions with window switching and three without; table 0 codes a region of zeros.";
    public const string SubblockGain = "subblock_gain: for each of the three short windows, a further attenuation of 12 dB per step below the global gain. Decoders apply it where the block is short.";
    public const string Region0Count = "region0_count: how many scalefactor bands, minus one, the first region of the big-values region spans; each region has its own Huffman table.";
    public const string Region1Count = "region1_count: how many scalefactor bands, minus one, the second region of the big-values region spans; the third region takes the rest.";
    public const string HasPreflag = "preflag: whether the fixed amounts of the standard's preemphasis table are added to the scalefactors of bands 11 to 20, which then need fewer bits.";
    public const string HasCoarseScalefactors = "scalefac_scale: whether the scalefactors step by 6 dB instead of 3 dB, which reaches further with the same bits at a coarser resolution.";
    public const string Count1Table = "count1table_select: the Huffman table, A or B, for the count1 region, the quadruples of lines above the big values whose values are -1, 0 or 1.";

    public const string MainData = "This frame's main data: the scalefactors and Huffman-coded spectrum of its granules. Where main_data_begin is above 0, part of it lies in earlier frames.";
    public const string ReservoirBytes = "Bytes here that hold main data of a later frame, which reaches back into this frame through the bit reservoir.";
    public const string Layer3Ancillary = "Bytes that no frame's main data uses. Encoders may fill them with their own data, such as their name or an extension like mp3PRO; decoders skip them.";
    public const string Layer12Ancillary = "Bytes after the samples that the audio does not use, including the padding slot of a padded frame, which ISO/IEC 11172-3 2.4.2.8 counts as ancillary data and the statistics leave out. Encoders may fill them with their own data; decoders skip them.";
    public const string FrameData = "The frame's bytes after its header and CRC, which the analyzer does not break down further here.";
    public const string HeaderFrameUnused = "Bytes of the VBR header frame after the header, which hold no audio.";

    public const string Layer1Allocation = "Bit allocation: how many bits the samples of each subband take, per channel, with one value for both channels above the intensity stereo bound; 0 means the subband is not coded (ISO/IEC 11172-3 2.4.2.5).";
    public const string Layer2FreeFormatRealBitrateAllocation = "Bit allocation: for each subband and channel an index into the allocation table the value names. ISO/IEC 11172-3 lists free format with Tables B.2a (48 kHz) and B.2b (44.1 and 32 kHz); this stream's first frames read cleanly, or keep their CRC, only with the table of the bitrate the frame length gives, so that one is taken (2.4.3.3.1).";
    public const string Layer2Allocation = "Bit allocation: for each subband and channel an index into the allocation table the value names, which the bitrate and sample rate select (ISO/IEC 11172-3 2.4.2.6 and 2.4.3.3.1, Tables B.2a to B.2d; ISO/IEC 13818-3 Table B.1 at the lower sampling frequencies).";
    public const string Subband = "One of the 32 subbands of the polyphase filterbank, each an equal slice of the frequency range; subband 0 is the lowest.";
    public const string Layer1ChannelAllocation = "This channel's allocation in the subband: the bits per sample, or None when the subband is not coded. ISO/IEC 11172-3 2.4.2.5 forbids the value 15. Xing's encoder writes it and sends no samples for the subband, only a scalefactor.";
    public const string Layer2ChannelAllocation = "This channel's allocation in the subband, as the number of quantization levels its samples use, or None when the subband is not coded.";
    public const string SharedAllocation = "Above the intensity stereo bound one allocation serves both channels, which share their samples and keep their own scalefactors.";
    public const string Layer1Scalefactors = "A 6-bit scalefactor for each coded subband and channel, the factor its samples are scaled by, in steps of 2 dB (ISO/IEC 11172-3 Table B.1).";
    public const string Layer1Scalefactor = "This channel's scalefactor index in the subband; each step up scales the samples down by 2 dB. Table B.1 of ISO/IEC 11172-3 leaves 63 undefined.";
    public const string Layer2Scfsi = "Scalefactor selection information for each coded subband and channel: how many scalefactors it sends for the frame's three parts of 12 samples (ISO/IEC 11172-3 2.4.2.6).";
    public const string Layer2ScfsiChannel = "0: three scalefactors, one for each part; 1: two, the first for parts 1 and 2; 2: one for all three; 3: two, the second for parts 2 and 3.";
    public const string Layer2Scalefactors = "The 6-bit scalefactors of each coded subband and channel, one to three as scfsi says, in steps of 2 dB (ISO/IEC 11172-3 Table B.1).";
    public const string Layer2Scalefactor = "This channel's scalefactor indexes in the subband, for the frame's three parts as scfsi groups them; each step up scales the samples down by 2 dB.";
    public const string Layer1Samples = "The quantized subband samples: 12 for each coded subband and channel, one set for both channels above the intensity stereo bound.";
    public const string Layer2Samples = "The quantized subband samples: 36 for each coded subband and channel in three parts of 12, one set for both channels above the intensity stereo bound.";

    public const string Multichannel = "The MPEG-2 multichannel extension in this MPEG-1 Layer II frame's ancillary data: the channels that, with the stereo base, make up the configuration in the value (ISO/IEC 13818-3 2.5.1.12, 2.5.2.12).";
    public const string McHeader = "The multichannel header: which channels the extension adds and how the program was mixed into the stereo base (ISO/IEC 13818-3 2.5.1.13, 2.5.2.13).";
    public const string McHasExtension = "ext_bit_stream_present: whether the multichannel data continues in an extension bitstream, a separate stream for what the base frames cannot hold.";
    public const string McAncillaryBytes = "n_ad_bytes: how many bytes at the end of the base frame remain MPEG-1 ancillary data instead of multichannel data.";
    public const string McCenter = "center: whether a center channel is coded. Phantom: its high subbands are left out and carried in the left and right channels.";
    public const string McSurround = "surround: which surround channels are coded: none, one, two, or a second stereo program instead of surround.";
    public const string McHasLfe = "lfe: whether a low-frequency effects channel is coded.";
    public const string McAudioMix = "audio_mix: which kind of listening room, large or small, the program was mixed for, as ISO/IEC 13818-3 2.5.2.13 defines the bit, which decoders ignore.";
    public const string McDematrix = "dematrix_procedure: which matrix mixed the added channels into the stereo base, so the decoder can undo it.";
    public const string McMultilingualChannels = "no_of_multi_lingual_ch: how many additional commentary or language channels the frames carry.";
    public const string McMultilingualRate = "multi_lingual_fs: whether the multilingual channels use the main sample rate or half of it.";
    public const string McMultilingualLayer = "multi_lingual_layer (ISO/IEC 13818-3 2.5.2.13): the layer the multilingual channels are coded in, II for Layer II and III for Layer III.";
    public const string McCopyrightBit = "copyright_identification_bit: one bit of a copyright identifier that the frames carry a bit at a time.";
    public const string McCopyrightStart = "copyright_identification_start: whether the copyright identifier starts with this frame's bit.";
    public const string McCrc = "The multichannel CRC-16 over the multichannel header and the side information after it, which tells a real extension from random ancillary data (ISO/IEC 13818-3 2.5.2.14).";
    public const string McDataContinued = "This frame's part of the multichannel data. Its side information continues in the extension bitstream, a separate file, so it is not read here.";
    public const string McStatus = "The composite status information: how the added channels share data with the base channels in this frame (ISO/IEC 13818-3 2.5.1.15, 2.5.2.15).";
    public const string McHasDynamicCrosstalk = "dyn_cross_on: whether dynamic crosstalk is on, so some subband groups of a channel reuse the samples of another channel instead of carrying their own.";
    public const string McHasPrediction = "mc_prediction_on: whether the added channels are predicted from the base channels, so only the difference is coded.";
    public const string McChannelAllocation = "tc_allocation: which channels the transmission channels after the base pair carry, for all 12 subband groups at once or for each.";
    public const string McFromRight = "dyn_cross_LR: whether reused subbands come from the right base channel instead of the left.";
    public const string McDynamicModes = "dyn_cross_mode of each subband group: which channels share their samples with which.";
    public const string McPrediction = "mc_prediction of each subband group: whether prediction is used in it.";
    public const string McLfeAllocation = "The bit allocation of the LFE channel, which has one subband, or None.";
    public const string McAllocation = "The bit allocation of the subbands the added channels transmit; others are copied or left out as the status information says.";
    public const string McChannelLevels = "This transmission channel's allocation in the subband, as quantization levels, or None.";
    public const string McScfsi = "Scalefactor selection information of the added channels' coded subbands, read as in Layer II.";
    public const string McScfsiChannel = "How many scalefactors the subband sends for the frame's three parts: 0 three, 1 and 3 two, 2 one.";
    public const string ExtensionStatistics = "The extension frames that the stream's frames take from the extension bitstream (ISO/IEC 13818-3 2.5).";
    public const string ExtensionPaired = "The frames that are paired with an extension frame.";
    public const string ExtensionHeaderOnly = "The extension frames that hold a header alone, for base frames that need no continuation.";
    public const string ExtensionFrameSize = "The lengths of the extension frames (ext_length), header included.";
    public const string ExtensionSizeSmallest = "The shortest extension frame.";
    public const string ExtensionSizeMostCommon = "The most frequent extension frame length.";
    public const string ExtensionSizeLargest = "The longest extension frame.";
    public const string ExtensionSizeSeries = "The length of the extension frame that each frame takes (ext_length), 0 for a frame that has none.";
    public const string ExtensionBitrateSeries = "The bitrate of the extension frames that start in each second of audio.";
    public const string ExtensionBitrate = "The bitrate of the extension frames over the duration of the region's audio frames.";

    public const string Multilingual = "The multilingual data: further programs in channels of their own, coded as mono Layer II channels, that follow the multichannel data (ISO/IEC 13818-3 2.5.1.18, 2.5.2.18). No CRC covers them.";
    public const string MultilingualAudio = "The multilingual channels of the MPEG-2 multichannel extension as a stream of their own: further programs, coded as mono Layer II channels beside the main ones (ISO/IEC 13818-3 2.5.1.18).";
    public const string MultilingualBandwidth = "The coded bandwidth of the multilingual channels in each frame in whole hertz: the upper edge of the highest subband with a bit allocation other than 0 in any of them, at their own sample rate (ISO/IEC 13818-3 2.5.2.18).";
    public const string MultilingualBitShare = "How the bits of the multilingual data of each frame divide between the channels, in percent: allocation, scalefactor selection information (scfsi), scalefactors and samples (ISO/IEC 13818-3 2.5.2.18).";
    public const string MlAllocation = "The bit allocation of each subband and multilingual channel (ISO/IEC 13818-3 2.5.2.18).";
    public const string MlChannelLevels = "How many levels the channel's samples in this subband are quantized with, or none (ISO/IEC 11172-3 Table B.2, ISO/IEC 13818-3 Table B.1 at half rate).";
    public const string MlScalefactors = "The scalefactors of the multilingual channels' allocated subbands (ISO/IEC 13818-3 2.5.2.18).";
    public const string MlScalefactor = "The scalefactor indexes of the frame's three parts, as far as scfsi repeats them (ISO/IEC 11172-3 Table B.1); -1 where none is coded.";
    public const string MlSamples = "The sample codes: groups of three samples of each allocated subband and channel, 12 at the full sample rate and 6 at half of it (ISO/IEC 13818-3 2.5.2.18).";
    public const string McData = "The rest of the multichannel data: the added channels' scalefactors and samples, and any multilingual channels.";

    public const string Xing = "The Xing header: frame and byte counts and a seek table for the stream after it. LAME writes 'Info' instead of 'Xing' for a CBR stream.";
    public const string XingFlags = "Which optional fields follow, one bit each.";
    public const string HasFrameCount = "Whether the header holds the stream's frame count.";
    public const string HasByteCount = "Whether the header holds the stream's byte count.";
    public const string HasToc = "Whether the header holds a table of contents of 100 entries for seeking.";
    public const string HasQuality = "Whether the header holds a quality indicator.";
    public const string FrameCount = "The stream's frames by the encoder's count, from which players take the duration without reading every frame. LAME leaves out the header's own frame, Xing's encoder counts it.";
    public const string ByteCount = "The stream's bytes by the encoder's count.";
    public const string Toc = "The table of contents for seeking: entry i gives where i percent of the playing time is reached, in 256ths of the byte count.";
    public const string TocEntry = "Where this percentage of the playing time is reached, in 256ths of the byte count.";
    public const string Quality = "A quality indicator the encoder chose; what its number means depends on the encoder.";
    public const string GogoQuality = "Gogo writes \"GOGO\" here instead of a quality indicator.";
    public const string EncoderNote = "Text Velvet MP3 writes after the LAME tag where the frame has room. It names the encoder in full, since the tag's own string starts with LAME for players that look for it.";
    public const string EncoderString = "Text after the Xing header that does not start a LAME tag, such as the version string of LAME before 3.90 or the name, version and setting M3E writes.";

    public const string LameTag = "The LAME tag (Mp3 Info Tag revision 1): the encoder's version and settings, gapless delay and padding, ReplayGain and two CRCs (LAME tag specification, Gabriel Bouvigne).";
    public const string LameEncoder = "The encoder's short version string, nine bytes.";
    public const string Revision = "The revision of the tag's layout, the high four bits of this byte.";
    public const string VbrMethod = "The bitrate mode the encoder used: CBR, ABR or one of LAME's VBR methods.";
    public const string Lowpass = "The frequency above which the encoder filtered out the audio before encoding, in steps of 100 Hz.";
    public const string Peak = "The largest sample value found while encoding, as a fraction of full scale, where 1.0 is the largest a sample can be without clipping. As LAME 3.94 and later store it: an unsigned fixed-point number with 23 fraction bits; zero means unknown.";
    public const string RadioGain = "The track gain: by how much a player changes the level to play this track at the ReplayGain reference loudness.";
    public const string AudiophileGain = "The album gain: by how much a player changes the level to play the album at the reference loudness, keeping the differences between its tracks.";
    public const string StatedTrackGain = "The LAME tag's radio replay gain: by how much a player changes the level to play this track at the ReplayGain reference (89 dB SPL; 83 dB for LAME before 3.95). Written by the file's creator, not checked here.";
    public const string StatedAlbumGain = "The LAME tag's audiophile replay gain: by how much a player changes the level to play the album at the ReplayGain reference (89 dB SPL; 83 dB for LAME before 3.95). Written by the file's creator, not checked here.";
    public const string StatedPeak = "The LAME tag's peak: the largest sample the encoder found, as a fraction of full scale, given here in dB relative to full scale. It does not say whether it is a sample peak or a true peak. Written by the file's creator, not checked here.";
    public const string GainName = "Which gain the field holds: radio (track) or audiophile (album).";
    public const string GainOriginator = "Who set the gain: the artist, the user, or the encoder from its own measurement.";
    public const string GainReference = "The loudness the gain was computed against: LAME before 3.95 used 83 dB, later versions 89 dB.";
    public const string EncodingFlags = "Four flags of the encoding: two noise shaping options and the place of the file in a gapless sequence.";
    public const string UsesNsPsytune = "Whether LAME's --nspsytune psychoacoustic tuning was on.";
    public const string UsesNsSafeJoint = "Whether LAME's --nssafejoint option was on.";
    public const string IsNoGapContinued = "Whether the next file of a gapless (--nogap) sequence continues this one's audio.";
    public const string IsNoGapContinuation = "Whether this file continues the audio of the previous file of a gapless (--nogap) sequence.";
    public const string AthType = "Which curve of the absolute threshold of hearing LAME's psychoacoustic model used (its --athtype).";
    public const string LameBitrate = "The bitrate the encoder was set to in CBR; 255 means 255 kbps or more.";
    public const string LameAverageBitrate = "The average bitrate the encoder aimed at in ABR; 255 means 255 kbps or more.";
    public const string LameMinimumBitrate = "The lowest bitrate the encoder was allowed in VBR; 255 means 255 kbps or more.";
    public const string EncoderDelay = "Samples the encoder added before the audio, which a gapless player drops.";
    public const string EncoderPadding = "Samples the encoder added after the audio to fill the last frame, which a gapless player drops.";
    public const string PlusVEncoderDelay = "Samples the encoder added before the audio, which a gapless player drops: twice the stored figure, as the MP3+V output has twice the core's rate.";
    public const string PlusVEncoderPadding = "Samples the encoder added after the audio to fill the last frame, which a gapless player drops: twice the stored figure, as the MP3+V output has twice the core's rate.";
    public const string NoiseShaping = "The noise shaping mode of LAME's quantization, 0 to 3.";
    public const string StereoMode = "The stereo mode the encoder was set to, which the frame headers do not show, such as forced mid/side or auto.";
    public const string HasUnwiseSettings = "The LAME tag's 'unwise settings used' bit.";
    public const string SourceSampleRate = "The sample rate of the audio the encoder was given, in bands, before any resampling: the frames may use another rate. The analyzer reports the field as written.";
    public const string Mp3Gain = "A level change applied to every frame's global_gain after encoding, as MP3Gain records it. One step is one step of global_gain, a factor of 2^(1/4) in amplitude, 1.505 dB (ISO/IEC 11172-3 2.4.3.4.7.1); LAME's documentation rounds it to 1.5 dB.";
    public const string Surround = "The surround encoding of the source: none, Dolby Pro Logic, Pro Logic II or Ambisonic.";
    public const string Preset = "The LAME preset used, such as V2 or a bitrate; None when no preset was named.";
    public const string SettingsMatch = "LAME 3.90 to 3.92 leave out the preset, so this names the preset whose settings this tag holds.";
    public const string MusicLength = "Bytes from the start of this frame to the end of the audio, which the music CRC covers.";
    public const string MusicCrc = "A CRC-16 of the audio frames after this one, up to the music length (polynomial 0x8005, bits reflected, initial value 0, which is not the MPEG frame CRC). Where it no longer matches, the audio changed after encoding.";
    public const string TagCrc = "A CRC-16 of the frame's bytes before this field (polynomial 0x8005, bits reflected, initial value 0, which is not the MPEG frame CRC), which shows whether the tag itself is intact.";
    public const string ComputedTagCrc = "The CRC the analyzer computed over the same bytes.";

    public const string Vbri = "Fraunhofer's VBRI header: byte and frame counts and a seek table, 36 bytes into the frame.";
    public const string VbriVersion = "The header's version; only 1 is known.";
    public const string VbriDelay = "The delay in samples the encoder stores, reported as stored. Encoders fill it differently, and Encspect trims nothing with it.";
    public const string VbriQuality = "The quality setting the encoder stores, reported as stored.";
    public const string VbriTocEntries = "How many entries the seek table has.";
    public const string VbriTocScale = "The factor each seek table entry is multiplied by to give bytes.";
    public const string VbriEntrySize = "Bytes per seek table entry, 1 to 4.";
    public const string VbriFramesPerEntry = "How many frames each seek table entry spans.";
    public const string Vbrx = "Poikosoft's VBRX header (LAME-X): a private extension of VBRI, 56 bytes right after the seek table, that holds the exact source length and a LAME tag's gapless delay and padding with their own CRC-16.";
    public const string VbrxVersion = "The extension's version; only 1 is known.";
    public const string VbrxLength = "The extension's size, which is 56 bytes in version 1.";
    public const string VbrxSamples = "The exact number of sample frames per channel the encoder was given, at the source's full sample rate, odd counts included. A count above 2^63 - 1 is shown in hex.";
    public const string VbrxQuality = "The encoder's quality value as stored, in the place where a Xing header has its quality field.";
    public const string VbrxLameDelay = "Samples before the audio, as the VBRX header stores them: the core's samples, half the source's rate in an mp3PRO stream.";
    public const string VbrxLamePadding = "Samples after the audio to fill the last frame, as the VBRX header stores them: the core's samples, half the source's rate in an mp3PRO stream.";
    public const string VbrxOriginalLength = "The length of the audio the encoder was given, in samples per channel at the rate below, as the VBRX header states it exactly where the frames only give whole frames.";
    public const string VbrxOriginalRate = "The sample rate the original length counts in: twice the core's, the rate an mp3PRO decoder outputs.";
    public const string VbrxGaplessDelayPro = "Samples per channel before the audio at the decoder's output rate: twice the delay the VBRX header stores, which counts the core's samples. A gapless player drops these and the decoder's own delay, 2 x 529 samples.";
    public const string VbrxGaplessPaddingPro = "Samples per channel after the audio at the decoder's output rate: twice the padding the VBRX header stores, which counts the core's samples. The decoder's own delay, 2 x 529 samples, comes out of them.";
    public const string VbrxGaplessSamplesProExact = "Samples per channel at the decoder's output rate left once the delay, the decoder's delay and the padding are dropped: the source's exact length, which a gapless player outputs. For an odd length the doubled delay, count and padding add up to one less than the stream's samples, the extra final sample being dropped.";
    public const string VbrxGaplessSamplesPro = "Samples per channel at the decoder's output rate left once the delay and padding are dropped, counted from the frames: twice the core's samples between them. The VBRX header's sample count is not used.";
    public const string VbrxGaplessDelayCore = "Samples per channel before the audio at the core's rate, as the VBRX header stores them. A gapless player drops these and the decoder's own delay, 529 samples.";
    public const string VbrxGaplessPaddingCore = "Samples per channel after the audio at the core's rate, as the VBRX header stores them. The decoder's own delay, 529 samples, comes out of them.";
    public const string VbrxGaplessSamplesCoreDerived = "Samples per channel at the core's rate left once the delay and padding are dropped, counted from the frames. The VBRX header's sample count is not used.";
    public const string VbrxGaplessSamplesCore = "Samples per channel at the core's rate left once the delay and padding are dropped: half the source's length, rounded up.";
    public const string VbriToc = "The seek table: the bytes each stretch of frames takes, in order.";
    public const string VbriTocEntry = "The bytes one stretch of frames takes, already multiplied by the scale.";

    public const string Statistics = "Figures the analyzer computed over the region's complete audio frames, without the VBR header frame; a frame cut by the end of the data or the next frame is left out of the frame count and the bitrates, but its declared samples count in the samples, the duration and the lost samples.";
    public const string StatFrames = "How many complete audio frames the region has.";
    public const string StatSamples = "Samples per channel in those frames and in a last frame cut by the end of the data or the next frame, which declares its samples all the same.";
    public const string StatDuration = "The playing time of the samples above, a cut frame's included, before any gapless trimming.";
    public const string BitrateMode = "Whether the bitrate is constant or variable: variable where the frames differ in bitrate, constant where they do not, and unknown for a single frame, since one frame shows no variation. A VBR header alone does not make a file variable.";
    public const string AverageBitrate = "The bits of those frames divided by their playing time.";
    public const string MinimumBitrate = "The lowest bitrate a frame header gives.";
    public const string MaximumBitrate = "The highest bitrate a frame header gives.";
    public const string Distribution = "How many frames use each bitrate.";
    public const string DistributionEntry = "The frames at this bitrate, with their share of all frames. For free format, the name carries the average bitrate the frame lengths give.";
    public const string Unpadded = "The frames at this bitrate without a padding slot, by length.";
    public const string Padded = "The frames at this bitrate with a padding slot, by length.";
    public const string AverageFill = "The mean bit reservoir fill the frames start with.";
    public const string MaximumFill = "The largest bit reservoir fill any frame starts with.";
    public const string HeaderCounts = "The counts the VBR header claims, next to those the analyzer counted in the frames it describes.";
    public const string ClaimedFrames = "The frame count the header gives.";
    public const string CountedFrames = "The frames the analyzer counted after the header.";
    public const string ClaimedBytes = "The byte count the header gives.";
    public const string CountedBytes = "The bytes the analyzer counted, the header's frame included.";
    public const string Gapless = "What the LAME tag's delay and padding, or the iTunSMPB comment of an ID3v2 tag, give for gapless playback of the frames they describe.";
    public const string SmpbDelay = "The encoder delay iTunSMPB states: the samples per channel at the start of the decoded audio that are not part of the source.";
    public const string SmpbPadding = "The padding iTunSMPB states: the samples per channel after the source that fill the last frame.";
    public const string SmpbSamples = "The samples per channel of the source between the delay and the padding, as iTunSMPB states them, which a gapless player outputs.";
    public const string GaplessSamples = "Samples per channel left once the delay and padding are dropped, which a gapless player outputs.";
    public const string GaplessDuration = "The playing time of those samples.";
    public const string ChannelModes = "How many frames use each channel mode.";
    public const string EmphasisTally = "How many frames name each value of the header's emphasis field (ISO/IEC 11172-3 2.4.2.3).";
    public const string EmphasisCategoryNone = "Frames whose header names no emphasis.";
    public const string EmphasisCategory5015 = "Frames whose header names the 50/15 µs curve.";
    public const string EmphasisCategoryReserved = "Frames whose header holds the reserved value, which names no curve.";
    public const string EmphasisCategoryJ17 = "Frames whose header names the CCITT J.17 curve.";
    public const string ChannelModeCount = "The frames in this channel mode, with their share.";
    public const string JointStereoModes = "Of the joint stereo frames, how many use each Layer III stereo coding.";
    public const string JointStereoMode = "The joint stereo frames coded this way, with their share.";
    public const string IntensityStereoBound = "The lowest frequency from which the joint stereo frames code intensity stereo, in whole hertz: the lower edge of the bound subband, the first that the mode_extension codes in intensity stereo (Layers I and II, ISO/IEC 11172-3 2.4.2.3), or of the first scalefactor band of the right channel's intensity positions (Layer III, 11172-3 2.4.3.4.9.3 and, for MPEG-2 and 2.5, ISO/IEC 13818-3). The figure is what the coded frame states, not a measurement of the sound.";
    public const string BoundLowest = "The lowest intensity stereo bound of any frame.";
    public const string BoundHighest = "The highest intensity stereo bound of any frame.";
    public const string IntensityBounds = "Of the joint stereo frames, how many start intensity stereo at each subband (Layers I and II).";
    public const string IntensityBound = "The joint stereo frames with this intensity stereo bound, with their share.";
    public const string BlockUsage = "Granules by block type, counted for each channel as mp3guessenc and EncSpot count them.";
    public const string BlockKind = "The granules of this block type, with their share.";
    public const string BlockKindMixed = "The granules of short blocks with mixed_block_flag set, with their share.";

    public const string StereoCoding = "How the complete frames code their channels, counted over all of them whatever their channel mode: left/right stereo, the joint stereo tools (mid/side stereo and intensity stereo in Layer III, intensity stereo above a bound in Layers I and II), dual channel and mono (ISO/IEC 11172-3 2.4.2.3). EncSpot counts left/right stereo, dual channel and mono together as its mode 0. The coding is what the header selects: a Layer II frame whose intensity stereo bound lies at or above its highest coded subband has no band in intensity stereo and still counts as intensity stereo.";
    public const string CodingLeftRight = "The channels are coded on their own: a stereo frame, or a joint stereo frame whose mode_extension selects no joint stereo tool (ISO/IEC 11172-3 2.4.2.3).";
    public const string CodingMidSide = "A Layer III joint stereo frame that codes the sum and the difference of the channels: mode_extension bit 1 set and bit 0 clear (ISO/IEC 11172-3 2.4.2.3).";
    public const string CodingIntensity = "A joint stereo frame that codes high frequencies once for both channels: Layer III with mode_extension bit 0 set and bit 1 clear, Layers I and II above the subband mode_extension gives (ISO/IEC 11172-3 2.4.2.3).";
    public const string CodingMidSideAndIntensity = "A Layer III joint stereo frame with both mode_extension bits set: mid/side stereo in the bands below the intensity stereo region, intensity stereo above it (ISO/IEC 11172-3 2.4.2.3, 2.4.3.4).";
    public const string CodingDual = "Two independent channels, such as two languages, coded separately; no joint stereo tool applies (ISO/IEC 11172-3 2.4.2.3).";
    public const string CodingMono = "A single channel (ISO/IEC 11172-3 2.4.2.3).";

    public const string JointLeftRight = "The joint stereo frames whose mode_extension selects no tool, coded as left and right, with their share.";
    public const string JointMidSide = "The joint stereo frames coded as mid and side (mode_extension bit 1 only), with their share.";
    public const string JointIntensity = "The joint stereo frames with intensity stereo (mode_extension bit 0 only), with their share.";
    public const string JointMidSideAndIntensity = "The joint stereo frames with both tools (both mode_extension bits), with their share.";

    public const string BlockSizes = "Granules by the size of their transform, counted for each channel and grouped as EncSpot counts them: long (with start and stop blocks), short and mixed, and the reserved block type apart, which EncSpot counts as long.";
    public const string SizeLong = "Granules with a long transform: normal blocks and the start and stop blocks, whose long transforms use the windows that lead into and out of short blocks (ISO/IEC 11172-3 2.4.2.7), with their share.";
    public const string SizeShort = "The granules of short blocks without mixed_block_flag: three short transforms in every subband (ISO/IEC 11172-3 2.4.2.7), with their share.";
    public const string SizeMixed = "The granules of short blocks with mixed_block_flag set: long transforms in the two lowest subbands, short ones above (ISO/IEC 11172-3 2.4.2.7), with their share.";
    public const string SizeReserved = "The granules with window_switching_flag set and block_type 0, which ISO/IEC 11172-3 2.4.2.7 reserves, with their share.";

    public const string CodedBandwidth = "Layers I and II: the upper edge of the highest subband with a bit allocation other than 0 in either channel (ISO/IEC 11172-3 2.4.2.5, 2.4.2.6). Layer III: the upper edge of the highest line that the big-values and count1 regions of a granule code (2.4.2.7), found by decoding its Huffman data. It is a bound the coded data states, not the encoder's lowpass setting and not a measurement of decoded audio.";
    public const string BandwidthLowest = "The lowest coded bandwidth of any frame.";
    public const string BandwidthMostCommon = "The coded bandwidth most frames have; the lowest of them where several are equally common.";
    public const string BandwidthHighest = "The highest coded bandwidth of any frame.";
    public const string ChannelBitShare = "How the audio bits of stereo, joint stereo and dual channel frames divide between the two channels, as the first channel's share. Layer III counts part2_3_length of every granule and channel; Layers I and II count each channel's allocation, scalefactor selection information (scfsi), scalefactors and samples, leaving out the allocation and samples above the intensity stereo bound that both channels share. The first channel is left in left/right stereo, dual channel and intensity stereo frames and mid in mid/side frames (in a frame with both tools, only below the intensity stereo region), so a stream that switches between them mixes the two.";
    public const string TransmissionChannelCoding = "How the frames with the multichannel extension code the additional channels: how many use dynamic crosstalk and prediction, and how the audio bits divide between the transmission channels (ISO/IEC 13818-3 2.5.2.15, 2.5.2.17). Counted over the frames whose multichannel CRC holds.";
    public const string TransmissionCrosstalk = "The subband groups (12 a frame) of the frames that use dynamic crosstalk, and how many frames use it in none, up to half or more than half of them: a channel that crosstalk leaves out sends no allocation or samples of its own and copies those of another channel (2.5.2.15, dyn_cross_mode; a second stereo program's dyn_second_stereo counts too).";
    public const string TransmissionPrediction = "The subband groups of the first eight (8 a frame) that use prediction, and how many frames use it in none, up to half or more than half of them: an additional channel is then coded as its difference from a prediction from the two base channels (2.5.3.2.1.3, mc_prediction).";
    public const string TransmissionBits = "The share of the audio bits of the frames with the extension that each transmission channel takes, in percent. T0 and T1 are the base channels, counted as the channel bit share counts them; T2 to T4 count the allocation fields they transmit, scfsi, scalefactors and samples; the LFE its allocation, scalefactor and samples. The composite status information and the predictors belong to no channel and are left out.";
    public static readonly string[] TransmissionChannelBits =
    [
        "The share of the bits taken by T0, the base channel that carries Lo (the left channel, or the matrix of the left, center and left surround channels).",
        "The share of the bits taken by T1, the base channel that carries Ro.",
        "The share of the bits taken by T2, the first additional transmission channel.",
        "The share of the bits taken by T3, the second additional transmission channel.",
        "The share of the bits taken by T4, the third additional transmission channel.",
        "The share of the bits taken by the LFE channel.",
    ];
    public const string UseNone = "No subband group of the frame uses it.";
    public const string UseSome = "Up to half of the frame's subband groups use it.";
    public const string UseMost = "More than half of the frame's subband groups use it.";
    public const string ShareLowest = "The smallest first channel share of any frame.";
    public const string ShareOverall = "The first channel's bits over both channels' bits in all frames.";
    public const string ShareHighest = "The largest first channel share of any frame.";
    public const string GainRange = "The smallest and largest global_gain of each channel.";
    public const string GainChannel = "This channel's range of global_gain.";
    public const string GainMinimum = "The smallest global_gain of the channel.";
    public const string GainMaximum = "The largest global_gain of the channel.";
    public const string AncillaryTotal = "Bytes of ancillary data in the frames (the count mp3guessenc prints).";
    public const string AncillaryShare = "Their share of the frames' bytes.";
    public const string AncillaryRate = "Ancillary bits per second of audio.";
    public const string StatFrameChecksums = "The frames whose stored CRC-16 equals the one computed over the header bits and the side information or bit allocation it covers.";
    public const string StatFrameChecksumsFailed = "The frames whose stored CRC-16 differs from the one computed.";
    public const string AncillarySmallest = "The least ancillary data of a frame that has any.";
    public const string AncillaryLargest = "The most ancillary data of any frame.";
    public const string UsesPadding = "Whether any frame carries a padding slot.";
    public const string UsesScfsi = "Whether any frame reuses granule 0's scalefactors through scfsi.";
    public const string UsesScaling = "Whether any granule sets scalefac_scale.";
    public const string ScalingWith = "Granules and channels whose scalefac_scale is 1 (ISO/IEC 11172-3, 2.4.2.7).";
    public const string ScalingWithout = "Granules and channels whose scalefac_scale is 0 (ISO/IEC 11172-3, 2.4.2.7).";
    public const string ScalingShare = "The share of granules, counted per channel, with scalefac_scale set (EncSpot's 'Scalefac').";
    public const string AverageMainDataBegin = "The mean main_data_begin, how far back frames start their main data (EncSpot's 'Av. Reservoir', which truncates it to whole bytes).";
    public const string MaximumMainDataBegin = "The largest main_data_begin of any frame (EncSpot's 'Max. Reservoir', mp3guessenc's 'Max reservoir').";

    public const string Encoder = "Which program encoded these frames, as the analyzer concludes from the evidence below.";
    public const string Confidence = "How sure the naming is: high when the encoder wrote its name into a header whose checks hold, medium for weaker but specific evidence, low when only habits or text other software may have written point to it.";
    public const string Evidence = "What points to the encoder, at the bytes it was found in.";
    public const string Lookalikes = "Other encoders that show the same habits in Encspect's test files, so the name given is not exclusive to this encoder.";

    public const string SurroundElements = "MP3 Surround's elements, one in each frame's ancillary data. No specification describes them; the layout is that of docs/formats/mpeg-audio.md.";
    public const string SurroundElement = "One frame's MP3 Surround element: a sync pattern, the element's length, a CRC-12 and the spatial data. It lies in the frame's ancillary data: at their start, behind the Original File Length block of the first frame, or behind other ancillary bytes such as an encoder's version string.";
    public const string SurroundHeaderElement = "An MP3 Surround element in the VBR header frame, behind the header's own bytes, as a converter that adds elements to an existing MP3 writes it. The frame has no audio, so the element is not used; its CRC-12 is checked and counted.";
    public const string SurroundInfoElement = "An MP3 Surround element in the Info frame before the audio, behind the header's own bytes, as a converter that adds elements to an existing MP3 writes it. The frame has no audio, but a decoder that restores 5.1 channels applies the element; its CRC-12 is checked and counted.";
    public const string SurroundSync = "The pattern that starts the element, 0xCF3 in every element of Encspect's test files.";
    public const string SurroundLength = "The element's length in bytes, its four header bytes included.";
    public const string SurroundBadLength = "The element's length in bytes. It runs past the frame's ancillary data, or is shorter than the four bytes of the header, so the element is not checked.";
    public const string SurroundCrcVerified = "The CRC-12 of the element (polynomial 0x80F, initial value 0xFFF) over the bytes after it. It matches the one computed.";
    public const string SurroundCrcFailed = "The CRC-12 of the element (polynomial 0x80F, initial value 0xFFF) over the bytes after it. It differs from the one computed: the element is damaged, or laid out in a way the analyzer does not know.";
    public const string SurroundCrcUnchecked = "The CRC-12 of the element. It is not checked, since the element's length is wrong.";
    public const string StatSurround = "MP3 Surround's elements and what they hold.";
    public const string StatSurroundFrames = "The frames that have an MP3 Surround element.";
    public const string StatSurroundWithout = "The frames whose ancillary data hold no MP3 Surround element.";
    public const string StatSurroundChecksums = "The elements whose CRC-12 matches the covered bytes.";
    public const string StatSurroundChecksumsFailed = "The elements whose CRC-12 differs from the one computed.";
    public const string StatSurroundRate = "The bit rate of the elements: their bytes over the duration of the region's frames, with its share of the stream's bit rate. Padding in the ancillary data after an element is not counted.";
    public const string StatSurroundSize = "The element sizes in bytes per frame: the smallest, the most common and the largest.";
    public const string SurroundSizeSeries = "The size of each frame's MP3 Surround element in bytes.";
    public const string Enhancement = "An extension carried in the ancillary data of every frame, found by its signature.";
    public const string EnhancementBytes = "The ancillary bytes that carry the extension.";
    public const string MixedEnhancement = "An extension carried in the ancillary data of the frames, named by its elements' checksums; other frames of the stream carry MP3+V data.";
    public const string ElementEnhancement = "An extension carried in the ancillary data of the frames, named by its elements' checksums: not every frame holds its signature.";
    public const string MixedEnhancementBytes = "The ancillary bytes of the stream, those of the frames with MP3+V data included.";
    public const string SurroundDownmix = "The channels the MP3 frames carry: the downmix that decoders without MP3 Surround support play.";
    public const string SurroundOutput = "The channels the elements' levels restore from the downmix, which are decoded and measured here.";
    public const string StatSurroundDelay = "The samples by which the 5.1 channels lag behind the downmix that a decoder without MP3 Surround support plays.";
    public const string StatBackDelay = "The samples by which the back channels lag behind the front ones, 27 ms, on top of the delay of all six channels.";
    public const string SurroundEnhancement = "MP3 Surround's spatial data in the ancillary data of the frames, recognized by its elements: a sync pattern, a length that fits and a CRC-12.";
    public const string SurroundEnhancementBytes = "The ancillary bytes of the stream's frames, which hold the elements and any padding behind them.";
    public const string EnhancementRate = "The data rate of those bytes.";
    public const string Ofl = "Fraunhofer's Original File Length block: the encoder's delay and the length of the audio it was given, in samples.";
    public const string OflDelay = "Samples before the audio in a decoder's output, the decoder's own delay included.";
    public const string OflLength = "The length of the audio the encoder was given, in samples.";
    public const string OflRate = "The sample rate these counts use; for mp3PRO twice the core's, the rate its decoder outputs.";
    public const string OflDuration = "The original length as playing time.";
}

// What each series of a stream shows, for the graphs.
internal static class SeriesText
{
    public const string Bitrate = "The bitrate of each frame, as its header gives it; a free-format frame's from its length.";
    public const string BitrateOverTime = "The bitrate of each second of audio: the bits of the frames that start in it over their playing time.";
    public const string ReservoirFill = "The free bytes in the bit reservoir as each frame starts, which the frame may borrow for its main data.";
    public const string ReservoirFillOverTime = "The mean bit reservoir fill of the frames that start in each second of audio.";
    public const string CodedBandwidth = "The coded bandwidth of each frame in whole hertz: in Layers I and II the upper edge of the highest subband with a bit allocation other than 0 in either channel (ISO/IEC 11172-3 2.4.2.5, 2.4.2.6), in Layer III the upper edge of the highest line that the big-values and count1 regions of its granules code (2.4.2.7). It is the bound the frame's own data states, read without reconstructing audio; a band below it may still be quiet, and it is not the encoder's lowpass setting.";
    public const string GlobalGain = "The highest global_gain of each complete Layer III audio frame over its granules and channels (ISO/IEC 11172-3, 2.4.2.7): the field gives the quantizer step size of a granule and channel; a frame without side information has none.";
    public const string GlobalGainOverTime = "The highest global_gain of the frames that start in each second of audio.";
    public const string CodedBandwidthOverTime = "The highest coded bandwidth of the frames that start in each second of audio.";
    public const string DynamicCrosstalkUse = "How many of each frame's 12 subband groups use dynamic crosstalk, in the frames with the multichannel extension: none, up to half or more than half. A channel that crosstalk leaves out copies another channel's samples and sends only its scalefactors.";
    public const string PredictionUse = "How many of each frame's 8 subband groups that can use prediction do so, in the frames with the multichannel extension: none, up to half or more than half. A predicted channel sends only its difference from a prediction from the two base channels.";
    public static readonly string[] TransmissionChannelBitShare =
    [
        "Each frame's share of its audio bits that T0 takes, in percent, among the transmission channels T0 to T4 and the LFE; the base channel that carries Lo.",
        "Each frame's share of its audio bits that T1 takes, in percent, among the transmission channels; the base channel that carries Ro.",
        "Each frame's share of its audio bits that T2 takes, in percent: allocation, scfsi, scalefactors and samples of the first additional channel.",
        "Each frame's share of its audio bits that T3 takes, in percent: allocation, scfsi, scalefactors and samples of the second additional channel.",
        "Each frame's share of its audio bits that T4 takes, in percent: allocation, scfsi, scalefactors and samples of the third additional channel.",
        "Each frame's share of its audio bits that the LFE channel takes, in percent.",
    ];
    public const string ChannelBitShare = "The first channel's share of the audio bits of each stereo, joint stereo or dual channel frame, in percent; the second channel has the rest. Layer III counts part2_3_length of every granule and channel, the scalefactors and the Huffman-coded values (ISO/IEC 11172-3 2.4.2.7). Layers I and II count each channel's allocation, scalefactor selection information (scfsi), scalefactors and samples; above the intensity stereo bound both channels share the allocation and the samples, and those bits count toward neither channel nor the total. The first channel is left in left/right stereo, dual channel and intensity stereo frames and mid in mid/side frames (in a frame with both tools, only below the intensity stereo region).";
    public const string ChannelBitShareOverTime = "The first channel's share of the audio bits of the frames that start in each second of audio, bits over bits, in percent; seconds without a stereo frame have no point. A stream that switches between left/right and mid/side frames mixes the two in one share.";

    public const string ChannelModesSeries = "The channel mode of each complete audio frame (ISO/IEC 11172-3 2.4.2.3).";
    public const string EmphasisSeries = "The emphasis field of each complete audio frame, the curve a decoder undoes (ISO/IEC 11172-3 2.4.2.3).";
    public const string StereoCodingSeries = "How each complete audio frame codes its channels, whatever its channel mode: left/right stereo, mid/side stereo, intensity stereo, both tools, dual channel or mono (ISO/IEC 11172-3 2.4.2.3). A joint stereo frame of Layer I or II counts as intensity stereo, which is all its mode_extension selects, even where a Layer II bound lies at or above the highest coded subband.";
    public const string JointStereoModesSeries = "The Layer III stereo coding of each joint stereo frame, which its mode_extension selects (ISO/IEC 11172-3 2.4.2.3); frames of the other channel modes have no value.";
    public const string IntensityStereoBoundsSeries = "The subband from which each joint stereo frame of Layer I or II codes intensity stereo, which its mode_extension selects (ISO/IEC 11172-3 2.4.2.3); frames of the other channel modes have no value.";
    public const string IntensityStereoBound = "The lowest frequency from which each joint stereo frame codes intensity stereo, in whole hertz: in Layers I and II the lower edge of the bound subband, the first that its mode_extension codes in intensity stereo (ISO/IEC 11172-3 2.4.2.3), in Layer III the lower edge of the first scalefactor band, in any granule, whose right channel carries intensity positions (2.4.3.4.9.3; ISO/IEC 13818-3 for MPEG-2 and 2.5). A frame without such a band has none.";
    public const string ScalingSeries = "Whether each granule and channel of every complete Layer III audio frame has scalefac_scale set, counted per channel as the tally of Scalefactor Scaling counts them; a frame without side information has none.";
    public const string BlockUsageSeries = "The block type of each granule and channel of every complete Layer III audio frame, counted per channel as the Block Usage statistics count them (ISO/IEC 11172-3 2.4.2.7); the second channel of a mono frame has no value.";
    public const string BlockSizesSeries = "The granules of Block Usage grouped by the size of their transform, as EncSpot counts them: long with start and stop blocks, short, mixed, and the reserved block type apart.";
}
