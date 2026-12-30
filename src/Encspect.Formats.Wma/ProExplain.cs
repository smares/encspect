namespace Encspect.Formats.Wma;

// What each node of a Windows Media Audio Professional stream is. Constants, shared by every node of their kind; nothing is built per frame.
// Microsoft has published no specification of the coding, so the texts say what the project's description of the format establishes
// (docs/design/wma-pro-format.md) and leave out what it marks as not determined.
internal static class ProExplain
{
    public const string Stream = "The stream as the packets of its container carry it: the frames Encspect reads out of them, the figures over them and the layout of each frame down to its subframes.";
    public const string EncryptedStream = "The stream as the container and the codec-specific data describe it: its packets are encrypted and their frames are not read.";
    public const string NotAnalyzedStream = "The stream as the container and the codec-specific data describe it: the data states a configuration the reader does not take, so the packets and frames are not read.";

    // Codec-specific data.
    public const string SampleSize = "The sample size of the audio the stream was encoded from, in bits (bytes 0 and 1 of the codec-specific data). It sets the start value of the quantization step.";
    public const string ChannelMask = "Which speakers the channels feed, one bit per speaker in the order of WAVEFORMATEXTENSIBLE (bytes 2 to 5 of the codec-specific data). Where it is not 0, the number of set bits is the channel count.";
    public const string Unknown = "Bytes of the codec-specific data whose meaning is not known; they read 0 in most files.";
    public const string DecodeFlags = "The decode flags (bytes 14 and 15 of the codec-specific data): the frame length adjustment (bits 1 and 2), the number of subframes (bits 3 to 5), the length prefix of frames (bit 6) and dynamic range compression (bit 7).";
    public const string ExtraData = "Bytes after the 18 the format defines, which the reader does not use.";
    public const string UnreadFlag = "A bit of the decode flags whose meaning is not known; it reads 0 in some files and 1 in others.";
    public const string FrameLengthAdjustment = "Raises or lowers the frame length from the one the sampling rate gives: 1 doubles it, 2 halves it, 3 quarters it.";
    public const string SubframeCountCode = "The base-2 logarithm of the most subframes a channel is divided into in one frame.";
    public const string HasLengthPrefix = "Set if every frame starts with its length in bits, which lets the frames of a packet be told apart without reading them.";
    public const string UsesDynamicRange = "Set if every frame carries an 8-bit gain for dynamic range compression.";
    public const string OtherFlags = "Bits of the decode flags whose meaning is not known.";

    // Packets.
    public const string Packets = "The packets of the stream, one for each media object of the container: its first block alignment's bytes, with a header, the end of the frame that began in an earlier packet, frames, and the start of a frame that goes on.";
    public const string Packet = "A packet: a header with a sequence number and the count of bits that finish the frame before, then the bits of frames, one after another.";
    public const string SequenceNumber = "Counts the packets modulo 16, so that a decoder can tell that a packet is missing.";
    public const string UnusedBits = "Two bits of the packet header whose meaning is not known; Encspect does not read them.";
    public const string BitsOfPreviousFrame = "How many bits right after the header finish the frame that began in an earlier packet. Where it covers the whole payload, the packet only continues that frame.";
    public const string FrameEnd = "The bits that finish the frame which began in the packet before.";
    public const string FrameData = "A frame that lies wholly in this packet.";
    public const string FrameStart = "The start of a frame that goes on in the next packet.";
    public const string Padding = "Bits after the last frame of the packet, which belong to no frame.";
    public const string UnfinishedFrame = "Bits after a frame that says another follows, with no frame read from them: the start of a frame that no packet finished.";

    // Frames.
    public const string Frames = "Every frame read from the packets, in order, with its layout. A frame holds the same number of samples of every channel.";
    public const string Frame = "A frame: a block of samples of every channel, coded as one string of bits that may start anywhere in a packet and may end in the next.";
    public const string FrameLength = "The length of the frame in bits, from this field to the trailer bit; a frame longer than a packet states the packet's size in bits instead.";
    public const string TileHeader = "Divides each channel's samples of the frame into subframes, and says which channels share a subframe.";
    public const string ChannelSubframes = "The lengths in samples of the subframes that hold this channel, in order.";
    public const string PostprocessingTransform = "A bit that says whether a postprocessing transform of the channels follows. Encspect reads and does not use it.";
    public const string DynamicRangeGain = "The gain for dynamic range compression the frame states, read and not used by Encspect.";
    public const string Trim = "The samples the frame states to cut at the start and at the end of the output (\"none\" at the start where it states no start trim); how they apply to the stream's count is under Samples.";
    public const string FramePadding = "A bit between the last subframe and the trailer bit, which is 1 in the files seen.";
    public const string MoreFrames = "Whether another frame starts after this one in the same packet.";

    // Subframes.
    public const string Subframe = "A stretch of the frame's samples in one or more channels: the channels whose next subframes start at the same sample and have the same length are coded together.";
    public const string ExtendedHeader = "A flag, and where it is set a count of fill bits that follow. In low-bitrate files they code what Microsoft's decoder adds to the coefficients: an upper band layer, or at 32 kbit/s the stereo part and two forms of an upper band. Encspect rebuilds those of the forms it has seen.";
    public const string LayerHeader = "The header of the upper band layer: where the layer ends, how many bands each channel has and which shapes they use (Tables 35 and 37 of Microsoft's patent US 7,885,819 B2).";
    public const string LayerChannel = "The bands of the upper band layer of one channel, from the line after its last coded line to the end of the layer: each band copies lower lines or takes noise and is scaled to its level.";
    public const string LayerNotRebuilt = "The extended header's bits hold header options or codes that Microsoft's encoder was not seen to write, so they are not rebuilt.";

    public const string SuperframeHeader = "The header of every tenth frame of the 32 kbit/s mode: 74 bits that are the same in every one, the line at which the upper band starts and 8 more fixed bits. Frames between it and the next one build on it.";
    public const string NoSuperframeHeader = "The first bit of the frame's first extended header: 0, so no superframe header follows.";
    public const string StereoPart = "The stereo part of the 32 kbit/s mode: from one coded signal, the sum of the channels, it gives each of 20 bands a level ratio, a correlation and a phase between left and right (Tables 55 and 56 of Microsoft's patent US 7,885,819 B2).";
    public const string CodingExtension = "Bands above the subframe's last coded line, up to 15.5 kHz, that Microsoft's decoder adds to the coefficients before the inverse transform: each copies lower lines or takes noise, at a level of its own (Tables 44, 46 and 52 of the patent).";
    public const string UpperBandPart = "The upper band of the frame's region in the tiles of the second transform: six bands from the start line to 15.5 kHz, each with levels per tile and one vector that copies lower lines or takes noise (Tables 41, 44, 45 and 47 of the patent).";
    public const string HeaderNotRead = "The extended header holds a form that Microsoft's encoder was not seen to write, so its parts are not read and Encspect adds nothing from them or from the headers after it, up to the next superframe header.";
    public const string LosslessBit = "Whether the subframe is coded losslessly: in place of spectral coefficients its folded samples follow (windowed and aliased, before the transform). Seen only in a few loud onsets of 16-bit stereo files.";
    public const string LosslessHead = "The 20 bits that start a lossless subframe, the same in every one seen; six of them hold 61, the factor of the predictor in 64ths. Another value is refused.";
    public const string LosslessSamples = "One channel's folded samples of a lossless subframe: a Rice parameter, the first sample in 17 bits, then each further sample as the Rice-coded difference from 61/64 of the sample before.";
    public const string ChannelTransform = "How the channels of the subframe are grouped for a channel transform such as mid/side coding, and where in the spectrum each group's transform applies.";
    public const string ChannelGroup = "A group of channels that share a transform, and the scale factor bands the transform applies in.";
    public const string CoefficientsSent = "Whether each channel of the subframe sends spectral coefficients; a channel that does not is silent in the subframe.";
    public const string VectorCoefficients = "How many of each channel's coefficients are coded as vectors of four values: all of them, or the count the subframe states.";
    public const string QuantizationStep = "The quantization step of the subframe, before the per-channel modifiers: a start value from the sample size, a signed 6-bit change and, for a change at either end of its range, escape groups.";
    public const string ScaleFactors = "How the channel's scale factors, which set the step of each band of the spectrum, are coded in this subframe: as a new set, as differences from the last set, or not at all.";
    public const string Coefficients = "The channel's spectral coefficients: a choice of codebook, then vectors and run-level codes.";

    // Statistics.
    public const string Statistics = "Figures over the frames Encspect read: counts, sizes, bitrates and how often each coding tool is used.";
    public const string StatPackets = "How many media objects the stream has.";
    public const string StatFrames = "How many frames were read, including invalid ones.";
    public const string StatInvalidFrames = "How many frames failed one of the rules of the syntax and were dropped.";
    public const string StatFrameLength = "How many samples of each channel a frame holds.";
    public const string StatSamples = "The samples counted from the frames read, where the rule fitted to Microsoft's decoder does not apply: the positions the decoder writes, from the first valid frame's start cut (nothing where lost frames come first) to the end of the last overlap's complete part, less the last frame's end trim where that frame is valid, capped as Microsoft's rule caps it. A frame that is invalid, that a loss throws away, that the last packet starts and no packet finishes, or that a media object cut by the file declares counts a frame length and is lost (Lost Samples). A stream with no valid frame counts the frames read, less the first.";
    // The rule is in docs/design/wma-pro-format.md, "What Encspect reports".
    public const string StatSamplesDecoder = "Counted by the rule fitted to the output of Microsoft's WMA decoder in black-box runs: frames × frame length + (frame length − the largest last subframe of the last frame) / 2, less the first frame's start trim (or half a frame and half its largest first subframe where it states none) and the last frame's end trim, at most that frame's output.";
    public const string StatCodedSamples = "The samples the frames declare before any trim: a frame length for every valid and every invalid frame, for the frames a loss throws away or a cut media object declares, and for the frame the last packet starts and no packet finishes.";

    public const string StatTrimmedSamples = "The sum of the start and end trims the frames state; what a decoder cuts can differ (see Samples).";
    public const string StatDuration = "The samples divided by the sampling rate.";
    public const string StatBlockAlignment = "The size of each packet, the container's block alignment.";
    public const string StatAverageBitrate = "The bytes of the full packets over the stream's duration, as a bitrate.";
    public const string StatSmallestFrame = "The fewest bytes a frame read without error takes.";
    public const string StatLargestFrame = "The most bytes a frame read without error takes.";
    public const string StatMinimumFrameBitrate = "The bitrate of the smallest frame, were every frame that size.";
    public const string StatMaximumFrameBitrate = "The bitrate of the largest frame, were every frame that size.";
    public const string StatFramesSpanningPackets = "How many frames begin in one packet and end in the next.";
    public const string StatMostFramesInPacket = "The most frames read while one packet is read.";
    public const string StatHasLengthPrefix = "Whether every frame starts with its length.";
    public const string StatMostSubframes = "The most subframes a channel may be divided into in one frame.";
    public const string StatSubframes = "How many subframes were read, counting a subframe shared by channels once.";
    public const string StatSubframeSizes = "How many different subframe lengths occur; each size lists how many subframes have it.";
    public const string SubframeSizesSeries = "The length in samples of each subframe, in the order the subframes of a frame follow one another, as the tally of Subframe Sizes counts them; a subframe that codes several channels is one value. This is the form of block switching that names lengths, as WMA versions 1 and 2 name block lengths, where MPEG audio and AAC name long and short transforms.";
    public const string StatSubframeSize = "How many subframes have this length, and their share of all.";
    public const string StatChannelsPerSubframe = "The average number of channels a subframe is shared by.";
    public const string StatStereoCoding = "How the valid frames of a stream of two channels code them: with the channel transform of the pair on, which is sum and difference, so mid/side, in at least one scale factor band, or as left and right in all (the channel transform of a subframe).";
    public const string StereoCodingSeries = "How each valid frame of a stream of two channels codes them, as the tally of Stereo Coding counts them; a frame with no pair of channels read has none.";
    public const string StereoLeftRight = "Frames whose pairs of channels have the transform off in every band, with their share.";
    public const string StereoMidSide = "Frames with a pair of channels whose transform, sum and difference, is on in at least one band, with their share.";
    public const string StatChannelGroups = "How many channel groups use a transform, and their share of all groups.";
    public const string StatBandsTransformed = "In how many scale factor bands of the groups with a transform the transform applies, and their share.";
    public const string StatPostprocessingFrames = "How many frames set the postprocessing bit.";
    public const string StatDynamicRangeFrames = "How many frames carry a dynamic range gain.";
    public const string StatTrimmedFrames = "How many frames state a trim at the start or the end.";
    public const string StatExtendedHeaders = "How many subframes have an extended header, which in low-bitrate files holds the upper band layer.";
    public const string StatLosslessSubframes = "The subframes coded losslessly, their folded samples in place of spectral coefficients.";
    public const string LosslessSeries = "Whether each subframe is coded losslessly or with a transform's coefficients, a frame being the unit and its subframes the values.";
    public const string CategoryLossless = "A subframe whose folded samples are coded losslessly.";
    public const string CategoryTransformed = "A subframe coded as spectral coefficients.";
    public const string StatLayerSubframes = "The subframes whose upper band layer is read: the bands that Microsoft's decoder adds above the coded coefficients, which Encspect rebuilds.";
    public const string StatLayerBands = "How many bands of the upper band layer there are of each kind.";
    public const string StatLayerCopies = "Bands that copy lines below the layer.";
    public const string StatLayerNoise = "Bands filled with noise.";
    public const string StatLayerCopiesWithNoise = "Bands that copy lines below the layer and fill the lines that are 0 with noise.";
    public const string StatLayerQuiet = "Bands whose level is below 1, which take the noise table from its start.";
    public const string StatLayerEnd = "The frequency the upper band layer reaches: the upper edge of its highest band.";
    public const string StatLayerLowestEnd = "The lowest end of the layer of any channel of a subframe.";
    public const string StatLayerHighestEnd = "The highest end of the layer of any channel of a subframe.";
    public const string LayerSeries = "Whether each subframe codes an upper band layer, a frame being the unit and its subframes the values.";
    public const string StatSuperframeHeaders = "How many superframe headers there are; the 32 kbit/s mode writes one every tenth frame.";
    public const string StatParametricStereo = "The frames whose stereo part has parameters, with their share: the level, correlation and phase between the channels, from which Microsoft's decoder rebuilds both channels from the one coded signal.";
    public const string StatRefusedFrames = "Frames whose extended headers are not read, either because one holds a form Microsoft's encoder was not seen to write or because they depend on frames that are missing.";
    public const string StatBitsAfterUpper = "Frames whose extended header holds bits that are not 0 after the upper band, its last part; Microsoft's decoder ignores them, and so does Encspect.";
    public const string ParametricStereoSeries = "Whether each frame's stereo part has parameters.";
    public const string CategoryWithStereoParameters = "A frame whose stereo part has parameters.";
    public const string CategoryWithoutStereoParameters = "A frame without parameters, whose channels are equal, or whose headers are not read.";
    public const string CategoryWithLayer = "A subframe whose extended header codes an upper band layer.";
    public const string CategoryWithoutLayer = "A subframe without an upper band layer, or with one that is not rebuilt.";
    public const string StatVectorCounts = "How many subframes state how many coefficients are coded as vectors.";
    public const string StatCodedChannels = "How many channels of subframes send coefficients, and their share of all channels of subframes.";
    public const string StatScaleFactorsSent = "Of the channels of subframes that send coefficients, those whose scale factors are sent in the subframe.";
    public const string StatScaleFactorDifferences = "Of the scale factors sent, those coded as differences from the last set.";
    public const string StatSecondCodebook = "Of the channels of subframes that send coefficients, those that use the second coefficient codebook.";
    public const string StatSmallestStep = "The smallest quantization step of a subframe that sends coefficients.";
    public const string StatLargestStep = "The largest quantization step of a subframe that sends coefficients.";
    public const string StatNonZero = "How many coefficients are not 0.";
    public const string StatEscapes = "How many run-level codes are escape codes, which carry a level and a run in a field of their own; the escapes of the vector codes are not counted.";
    public const string StatDamaged = "How many channels of subframes have a coefficient code that breaks the syntax.";
    public const string StatLowFrequencyChannel = "The channel the channel mask names as low-frequency, counted from 1.";

    // Series.
    public const string BitrateSeries = "The bitrate of each frame, as the frame's size over the time its samples last.";
    public const string TotalGainSeries = "The quantization step of the subframes of each valid frame, in decibels: the largest of the subframes that code a channel (WMA versions 1 and 2 plot each block), at its frame's first byte. The dequantization multiplies each coefficient by 10 to the power of the step over 20, less the offset of its band's scale factor. The step includes the start value of 90 for 16-bit and 135 for 24-bit streams (the sample size times 90, over 16), which versions 1 and 2 have no counterpart of.";
    public const string TotalGainOverTimeSeries = "The largest quantization step of the frames that start in each second of audio, in decibels, with the start value of the sample size included.";
    public const string StatCodedBandwidth = "The upper edge of the last non-zero coefficient that any channel of a subframe codes, in whole hertz: the position of that coefficient plus 1, times half the sample rate over the subframe's length. It is a value read from the vector and run-level codes at coefficient resolution, not a bound the stream states, not the encoder's lowpass setting and not a measurement of decoded audio.";
    public const string BandwidthLowest = "The lowest coded bandwidth of any subframe of a valid frame that has one.";
    public const string BandwidthMostCommon = "The coded bandwidth most subframes have; the lowest of them where several are equally common.";
    public const string BandwidthHighest = "The highest coded bandwidth of any subframe of a valid frame.";
    public const string CodedBandwidthSeries = "The coded bandwidth of each subframe of a valid frame in whole hertz: the upper edge of the last non-zero coefficient that any channel of the subframe codes. It is a value read from the codes, not a bound the stream states and not the encoder's lowpass setting; the upper band layer of a subframe's extended header is not counted. A subframe with no non-zero coefficient has none; the subframes of a frame lie at the frame's first byte, so they share an x value.";
    public const string CodedBandwidthOverTimeSeries = "The highest coded bandwidth of the subframes of the valid frames that start in each second of audio.";
    public const string StatReusedScaleFactors = "The channel subframes that code coefficients and send no scale factors, so the channel's last set is carried over to the subframe's size.";
    public const string ScaleFactorReuseSeries = "Whether each channel subframe that codes coefficients sends scale factors or reuses its channel's last set, a frame being the unit and its channel subframes the values.";
    public const string CategoryWithReusedScaleFactors = "A channel subframe that codes coefficients and sends no scale factors: its channel's last set is carried over.";
    public const string CategoryWithoutReusedScaleFactors = "A channel subframe that codes coefficients and sends scale factors, as a new set or as differences.";
    public const string EscapesSeries = "The share of the non-zero coefficients of each valid frame that are coded as an escape, whatever their level, in percent to a tenth, at its frame's first byte; a frame with no non-zero coefficient has no value.";
    public const string BitrateOverTimeSeries = "The bitrate of the frames that start in each second of audio.";

    public static string Reason(ProFault fault) => fault switch
    {
        ProFault.TileHeader => "its tile header lays out subframes the stream cannot have",
        ProFault.FillBits => "an extended header skips more bits than the frame has",
        ProFault.LosslessForm => "a lossless subframe is in a form Encspect does not read",
        ProFault.LosslessSample => "a lossless subframe's samples leave the range a decoder holds",
        ProFault.ChannelTransform => "a channel transform that FFmpeg's decoder does not support",
        ProFault.VectorCount => "a subframe states more vector-coded coefficients than it has coefficients",
        ProFault.ScaleFactorRun => "a scale factor run goes past the last band",
        ProFault.NeedsMoreBits => "it needs more bits than it has",
        ProFault.LengthPrefix => "its length prefix is not where its data ends",
        _ => string.Empty,
    };

    public static string Refused(LowRateRefusal refusal) => refusal switch
    {
        LowRateRefusal.SuperframeHeader => "a superframe header whose fixed bits or start line are not those seen",
        LowRateRefusal.SecondChannel => "the second channel sends coefficients, or the channel transform is not the pair's in every band",
        LowRateRefusal.Stereo => "stereo parameters in a form not seen",
        LowRateRefusal.Coding => "a coding-domain extension in a form not seen",
        LowRateRefusal.UpperBand => "an upper band part in a form not seen",
        LowRateRefusal.BitsLeft => "bits are left after the last part",
        LowRateRefusal.Truncated => "the bits end inside a part",
        _ => "no reason",
    };
}
