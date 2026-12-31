using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Wma;

// The words of the Windows Media Audio version 1 and 2 reader: what each node is (constants shared by every node of its kind),
// the finding messages and the reasons a frame is invalid.
internal static class StdText
{
    public const string Stream = "The stream as the container and the codec-specific data describe it, with the frames read from its superframes: statistics, superframes and frames.";
    public const string StreamNotAnalyzed = "The stream as the container and the codec-specific data describe it. Its configuration is one that the format's decoders do not open, so its frames are not read.";
    public const string Statistics = "Figures over the stream's superframes, frames and blocks, counted from the syntax read.";
    public const string SuperframeList = "The superframes of the stream: each media object holds one of the block alignment's size or several whole ones, which are read in order.";
    public const string FrameList = "The frames of the stream in the order they were read, each a run of blocks whose lengths add up to the frame length.";

    public const string CodecData = "The codec-specific data of the stream's WAVEFORMATEX.";
    public const string Unused = "Two bytes of the version 1 codec data that a decoder does not read.";
    public const string SamplesPerBlock = "The samples per block the encoder states (dwSamplesPerBlock, ASF specification section 11.1.1). A decoder does not read it.";
    public const string SuperBlockAlign = "The super block alignment the encoder states (dwSuperBlockAlign, ASF specification section 11.1.1). A decoder does not read it.";
    public const string EncodeOptions = "The encoder's options: how the exponents are coded, whether the bit reservoir and variable block lengths are used, and how many block sizes there are.";
    public const string UsesExponentVlc = "Whether the exponents are coded with the scale factor codebook; when clear they are coded as line spectral pairs.";
    public const string UsesBitReservoir = "Whether superframes have a header and a frame may continue in the next superframe.";
    public const string UsesVariableBlockLength = "Whether a frame may be divided into blocks of several sizes.";
    public const string BlockSizeCountCode = "With variable block lengths, with the bitrate sets how many block sizes there are.";
    public const string OtherOptions = "The remaining bits of the options word, which a decoder does not read.";
    public const string ExtraData = "Bytes after the codec-specific data the format defines.";

    public const string Superframe = "One superframe of the stream (a media object holds one or several whole ones): with the bit reservoir a header and the bits of several frames, without it one frame and padding.";
    public const string SuperframeIndex = "The superframe's number, 4 bits. A decoder does not read it; in Encspect's test files it counts up from 0.";
    public const string FramesInSuperframe = "How many frames begin in the superframe, 4 bits. The last one counts where it goes on in the next superframe.";
    public const string LastFrameBitOffset = "How many bits after this header finish the frame begun in an earlier superframe. The frames that begin in this superframe follow them.";
    public const string FrameEnd = "The bits after the header that finish the frame begun in an earlier superframe.";
    public const string AfterFrameEnd = "The bits after the end of the stream's last frame, in a last superframe that begins no frame; a decoder does not read them.";
    public const string FrameMiddle = "A superframe in which no frame ends: everything after its first byte is the middle of a frame that began earlier.";
    public const string FrameData = "The bits of a frame that begins in this superframe, from its first bit to its last.";
    public const string BitReservoir = "The bytes from the one the last frame ends in to the end of the superframe: the start of the frame that the next superframe finishes.";
    public const string Padding = "The bytes after the frame to the end of the superframe, which a decoder does not read.";

    public const string Frame = "One frame: a run of blocks whose lengths add up to the frame length, read to the end of its last block.";
    public const string Block = "One block of a frame: a transform of its samples per channel, with its sizes, flags, total gain, noise substitution, exponents and coefficients.";
    public const string PreviousBlockSize = "The size of the block before this one, sent at the first block after the sizes are reset.";
    public const string BlockSize = "The size of this block in samples per channel, sent at the first block after the sizes are reset.";
    public const string NextBlockSize = "The size of the next block in samples per channel.";
    public const string MidSide = "Whether the two channels of the block are coded as the sum and the difference of left and right (mid/side) rather than as left and right.";
    public const string ChannelCoded = "Whether the channel has coded data in this block.";
    public const string TotalGain = "The block's total gain: 1 plus 7-bit values, a value of 127 meaning another follows. It sets the width of the level of an escape-coded coefficient.";
    public const string NoiseSubstitution = "One flag per high band and coded channel: a set flag replaces the band by noise of a stated level, and its coefficients are not coded.";
    public const string NoiseLevels = "The levels of the noise that replaces the flagged bands: the first as 7 bits, each later one as a difference code.";
    public const string ExponentsSent = "Whether the block sends exponents; when clear every coded channel reuses the exponents it last received.";
    public const string ExponentsScaleFactors = "The channel's exponents, the envelope of its spectrum: one scale factor code per band.";
    public const string ExponentsLineSpectralPairs = "The channel's exponents, the envelope of its spectrum, as ten line spectral pair indexes.";
    public const string Coefficients = "The channel's coefficients as run-level codes, up to an end-of-block code or the last coefficient. The value is the count of non-zero coefficients and the position of the last.";

    public const string StatSuperframes = "How many superframes the stream has, short ones included; a media object of several whole superframes counts each.";
    public const string StatFrames = "How many frames were read, valid or not.";
    public const string StatInvalidFrames = "How many frames broke a rule of the syntax and ended their superframe.";
    public const string StatFrameLength = "The samples per channel in a frame, from the sampling rate.";
    public const string StatSamples = "The valid frames less the first, plus the lost frames, times the frame length (FFmpeg's decoder outputs this less the lost frames, which drops the first frame's overlap, on a stream without a bit reservoir), plus the tail the decoder writes after its last valid frame where the stream has a bit reservoir and is damaged. Used where the rule fitted to Microsoft's decoder is not applied: a stream of version 1, one without a bit reservoir or without variable block lengths, one with an invalid frame or superframe, one over the records limit, or one with fewer than two complete frames. Each invalid frame, each frame a superframe declares and the stream does not read (after an invalid frame, in a superframe that is short, cut or rejected, or one the reservoir cannot finish) and the frame the last superframe announces and no superframe finishes counts a frame length and is lost (Lost Samples), less the tail the decoder writes in the positions of the first lost frame after each valid frame; the first two frames, which the decoder drops, count in neither.";
    public const string StatSamplesDecoder = "The samples per channel Microsoft's decoder outputs (wmadmod.dll 10.0.26100.33438), by the rule fitted to its output for Windows-written version 2 streams: the complete frames, the frame the last superframe announces included, less two, times the frame length, plus half of the frame length less the smaller of the last block and its next block size. It assumes the stream starts at its first coded frame.";
    public const string StatSamplesWithoutAnnouncedLast = StatSamples + " Where the stream has a bit reservoir and the frame the last superframe announces is not whole, as here, the count is one frame length less than the start of this text says: the decoder drops two frames, and no announced frame stands for the second.";

    public const string StatCodedSamples = "The valid frames and the lost frames times the frame length, before any overlap is taken off, and the frame the last superframe announces where the file holds its bits whole. FFmpeg's decoder outputs the valid frames less one.";
    public const string StatDuration = "The samples at the sampling rate.";
    public const string StatBlockAlignment = "The size of each superframe, the container's block alignment.";
    public const string StatAverageBitrate = "The bytes of the superframes over the duration.";
    public const string StatSmallestFrame = "The fewest bytes a valid frame takes.";
    public const string StatLargestFrame = "The most bytes a valid frame takes.";
    public const string StatMinimumFrameBitrate = "The bitrate of the smallest valid frame if frames of that size followed one another.";
    public const string StatMaximumFrameBitrate = "The bitrate of the largest valid frame if frames of that size followed one another.";
    public const string StatUsesBitReservoir = "Whether the encode options turn the bit reservoir on.";
    public const string StatFramesPerSuperframe = "The most frames read in one superframe.";
    public const string StatFramesSpanning = "Frames that began in one superframe and ended in a later one.";
    public const string StatLargestReservoir = "The largest bit reservoir fill any superframe starts with: the most bytes the superframe before it left for it to finish, superframes inside a frame included.";
    public const string StatAverageReservoir = "The mean bit reservoir fill the superframes start with (0 for the first), over all superframes.";
    public const string StatFramesFollowedByFiller = "Frames that began in one superframe and are followed by bits up to the bit offset the next superframe states.";
    public const string StatFillerBits = "The bits between the end of such a frame and the bit offset.";
    public const string StatSuperframesInsideFrame = "Superframes in which no frame ends.";
    public const string StatExponentCoding = "How the exponents are coded, by the encode options.";
    public const string StatUsesVariableBlockLength = "Whether frames may be divided into blocks of several sizes; the setting a decoder works with.";
    public const string StatUsesNoiseSubstitution = "Whether noise substitution is on, derived from the sampling rate and the bitrate.";
    public const string StatBlocks = "How many blocks were read, failed ones included.";
    public const string StatBlockSizes = "How many block sizes occur, with the share of blocks at each.";
    public const string StatStereoCoding = "How the valid frames of a stream of two channels code them: with mid/side in at least one block, or as left and right in all.";
    public const string StereoCodingSeries = "How each valid frame codes its two channels, as the tally of Stereo Coding counts them; an invalid frame has none.";
    public const string StereoLeftRight = "Valid frames in which no block is coded as mid/side, with their share.";
    public const string StereoMidSide = "Valid frames in which at least one block is coded as mid/side, with their share.";
    public const string StatMidSideBlocks = "Blocks coded as mid/side, as a share of the blocks whose size is known.";
    public const string StatNoiseSubstitutedBlocks = "Blocks with a coded channel and a band replaced by noise, as a share of all blocks.";
    public const string StatBlocksWithoutCoded = "Blocks in which no channel is coded.";
    public const string StatBlocksReusingExponents = "Blocks with a coded channel that send no exponents.";
    public const string StatSmallestGain = "The smallest total gain over blocks with a coded channel.";
    public const string StatLargestGain = "The largest total gain over blocks with a coded channel.";
    public const string StatNonZero = "Non-zero coefficients over blocks with a coded channel: every run-level code and every escape.";
    public const string StatCodedBandwidth = "The upper edge of the last non-zero coefficient that any channel of a block codes, in whole hertz: the first coded coefficient (3 in version 1, 0 in version 2) plus the position of the last non-zero coefficient plus 1, times half the sample rate over the block length. The position is mapped to its line through the channel's own noise substitution flags, since a flagged band takes no positions. It is a value read from the run-level codes at coefficient resolution, not a bound the stream states, not the encoder's lowpass setting and not a measurement of decoded audio.";
    public const string BandwidthLowest = "The lowest coded bandwidth of any block of a valid frame that has one.";
    public const string BandwidthMostCommon = "The coded bandwidth most blocks have; the lowest of them where several are equally common.";
    public const string BandwidthHighest = "The highest coded bandwidth of any block of a valid frame.";
    public const string CodedBandwidthSeries = "The coded bandwidth of each block of a valid frame in whole hertz: the upper edge of the last non-zero coefficient that any channel of the block codes, mapped to its line through the channel's noise substitution flags, since a flagged band takes no positions. It is a value read from the run-level codes, not a bound the stream states and not the encoder's lowpass setting. A block with no non-zero coefficient has none; the blocks of a frame lie at the frame's first byte, so they share an x value.";
    public const string CodedBandwidthOverTimeSeries = "The highest coded bandwidth of the blocks of the valid frames that start in each second of audio.";
    public const string BlockSizesSeries = "The size of each block in samples, as the tally of Block Sizes counts them: the blocks of a frame follow one another and add up to its length, and the blocks of a frame lie at its first byte. A block whose size the frame does not state with a valid code has none. This is the form of block switching that names lengths, where MPEG audio and AAC name long and short transforms.";
    public const string CategoryBlockSize = "Blocks of this length in samples, as a share of the blocks read.";
    public const string NoiseSubstitutedBlocksSeries = "Whether each block read has a band replaced by noise, as the tally of Noise-Substituted Blocks counts them: a block with a coded channel and at least one flagged high band is with noise substitution. A stream with noise substitution turned off has no such series.";
    public const string CategoryWithNoise = "Blocks with a coded channel and a band replaced by noise, as a share of all blocks.";
    public const string CategoryWithoutNoise = "Blocks without a band replaced by noise, those with no coded channel included. A complement of the blocks with noise substitution, not a figure of its own.";
    public const string StatNoiseLevel = "The noise level of a block with noise substitution: the mean over its flagged bands, of all its coded channels, to the nearest decibel (halves up), as the noise level of the decoding description (the first flagged band of a channel is its 7-bit value less 19, each later band adds a coded difference). Over the blocks of valid frames.";
    public const string NoiseLevelLowest = "The lowest block noise level, in decibels.";
    public const string NoiseLevelHighest = "The highest block noise level, in decibels.";
    public const string NoiseLevelSeries = "The noise level of each block of a valid frame that has a band replaced by noise, at its frame's first byte, in decibels: the mean over its flagged bands, of all its coded channels, to the nearest decibel (halves up), as the decoding description's noise level l in 10^(l/20).";
    public const string TotalGainSeries = "The total gain of each block of a valid frame that has a coded channel and states its gain, at its frame's first byte, in decibels: the decoding description scales the block by 10^(t/20) for the total gain t.";
    public const string TotalGainOverTimeSeries = "The largest total gain, in decibels, of the blocks of the valid frames that start in each second of audio.";
    public const string EscapesSeries = "The share of the non-zero coefficients of each block of a valid frame that are coded as an escape, whatever their level, in percent to a tenth, at its frame's first byte; a block with no non-zero coefficient has no value.";
    public const string BlocksReusingExponentsSeries = "Whether each block read with a coded channel sends no exponents and reuses the last ones, as the tally of Blocks Reusing Exponents counts them. A block with no coded channel, one that sends its exponents and one that stops before the flag count as without.";
    public const string CategoryWithReusedExponents = "Blocks with a coded channel that send no exponents, as a share of all blocks.";
    public const string CategoryWithoutReusedExponents = "Blocks that send their exponents and blocks with no coded channel. A complement of the blocks that reuse exponents, not a figure of its own.";
    public const string StatEscapes = "Coefficients coded as an escape, whatever their level.";

    public const string BitrateSeries = "The bitrate of each frame if frames of its size followed one another, at the frame's first byte; 0 for an invalid frame.";
    public const string BitrateOverTimeSeries = "The bitrate over each second of the stream, from the valid frames that begin in it.";
    public const string ReservoirFillSeries = "The bit reservoir fill as each superframe starts: the bytes the superframe before it left for it to finish (0 for the first), at the superframe's first byte.";
    public const string ReservoirFillOverTimeSeries = "The mean bit reservoir fill, as each superframe starts, of the superframes that start in each second of audio.";

    public static string Sizes(long count) => Counts.Of(count, "size", "sizes");

    public static string Reason(FrameFault fault) => fault switch
    {
        FrameFault.BlockSize => "a block size index outside the stream's block sizes",
        FrameFault.FrameOverflow => "its blocks add up to more samples than a frame holds",
        FrameFault.GainOverread => "the total gain runs past the data",
        FrameFault.ExponentRange => "an exponent is outside the range of the table of powers",
        FrameFault.ExponentsMissing => "a block codes a channel but reuses exponents it never received",
        FrameFault.CoefficientOverflow => "coefficients run past the end of the block",
        _ => "the frame needs more bits than it has (FFmpeg accepts a frame read from a superframe's bit offset that ends up to 7 bits past the superframe, and does not check the other frames; this analysis reports any)",
    };

    private static string Number(long value) => Counts.Number(value);

    private static string Hex(long offset) => "0x" + offset.ToString("X", CultureInfo.InvariantCulture);

    public static string SuperframeShort(int count, int align, long offset) =>
        $"{(count == 1 ? "A unit of the stream's data holds" : $"{Number(count)} units of the stream's data hold")} fewer bytes than the block alignment of {Number(align)}, which a decoder rejects (FFmpeg's decoder); the first is at {Hex(offset)}.";

    public static string SuperframeLong(int count, int align) =>
        $"{(count == 1 ? "A media object holds" : $"{Number(count)} media objects hold")} bytes after its last whole superframe of the block alignment's {Number(align)} {(align == 1 ? "byte" : "bytes")}, fewer than a superframe; a decoder rejects them as a packet that is too short (FFmpeg's decode.c), and this analysis does not read them.";

    public static string SuperframeHeader(int count, long offset) =>
        $"{(count == 1 ? "A superframe states" : $"{Number(count)} superframes state")} no frame ending in {(count == 1 ? "it" : "them")}, or fewer than none, with no room for the middle of a frame; a decoder rejects {(count == 1 ? "it" : "them")}. The first is at {Hex(offset)}.";

    public static string BitOffset(int count, long offset) =>
        $"{(count == 1 ? "A superframe gives" : $"{Number(count)} superframes give")} a last frame bit offset past {(count == 1 ? "its" : "their")} end, or {(count == 1 ? "is" : "are")} too short to hold that field; a decoder rejects {(count == 1 ? "it" : "them")}. The first is at {Hex(offset)}.";

    public static string Filler(int count, bool isStuffing, long bits, long offset) =>
        $"{(count == 1 ? "A frame that began in the superframe before is" : $"{Number(count)} frames that began in the superframe before are")} followed by {(isStuffing ? "zero bits" : "bits that are not zero")} up to the bit offset the superframe states, which a decoder skips; the first has {Number(bits)} (in the superframe at {Hex(offset)}).";

    public static string ReservoirLength(int count, bool isTooLarge) =>
        $"{(count == 1 ? "The last frame of a superframe ends" : $"The last frame of {Number(count)} superframes ends")} {(isTooLarge ? "leaving more than 32,768 bytes" : "past its end")}; a decoder rejects {(count == 1 ? "it" : "them")}.";

    public static string FrameInvalid(int count, FrameFault fault, long offset) =>
        $"{(count == 1 ? "A frame is" : $"{Number(count)} frames are")} invalid: {Reason(fault)}; a decoder drops the superframe and its bit reservoir. The first is at {Hex(offset)}.";

    public static string ReservoirAtEnd(long bits, bool isCounted, long frameBits, long unusedBits) =>
        isCounted
            ? $"The bytes after the last frame the superframes finish hold the frame they announce last, whole, in {Counts.Of(frameBits, "bit", "bits")}, {(unusedBits > 0 ? $"and then {Counts.Of(unusedBits, "bit", "bits")} that no frame uses" : "and nothing after it")}; the frame is counted in the samples."
            : $"The last superframe ends with {Counts.Of(bits, "bit", "bits")} after its last frame; they are not counted in the samples.";

    public static string RecordsLimit(long skipped, int limit) =>
        $"The stream has more than {Number(limit)} superframes; the {Number(skipped)} after them are not read, so the statistics and the series cover the first {Number(limit)}.";

    public static string BlocksUndetailed(long superframes, long bytes) =>
        $"The bytes of the first {Number(bytes / (1 << 20))} MiB of superframes are kept to list the blocks of their frames; the {Number(superframes)} superframes after them are read for the statistics and the series, and their frames list no blocks.";

    public static string CodecDataSize(int version, int bytes, bool isTooShort) =>
        $"The codec-specific data of Windows Media Audio {Number(version)} is {Counts.Bytes(bytes)}; {(version == 1 ? "FFmpeg's encoder writes 4, the specification defines no version 1 layout" : "the ASF specification, section 11.1.1, has 10")}, and FFmpeg's decoder reads the options from {(version == 1 ? "4" : "6")} bytes on{(isTooShort ? ", so it takes none here" : string.Empty)}.";

    public const string VoiceData = " That is the size of the data of Windows Media Audio Voice, so the data are probably not of the coding the container states.";

    public const string AnotherCodingsData = " That is the size of the data of Windows Media Audio Professional and Lossless (18 bytes) or Voice (46), so the data are probably not of the coding the container states.";

    public const string VariableBlocksDisabled = "The encode options are 0x000D with variable block length. FFmpeg's decoder disables variable block length for them (its issue 1503), so frames are read with one block size.";

    public static string FormatUnsupported(string reason) => $"The stream is not analyzed: {reason}.";

    public const string PayloadNotAnalyzed = "Windows Media Audio handed over as one payload is not analyzed; only the media objects of a container are.";
    public const string NoFormat = "The container states no WAVEFORMATEX for the stream, so its Windows Media Audio is not analyzed.";

    public static string FFmpegEvidence(int version, long padded, bool isAfterUnreadBits) =>
        isAfterUnreadBits
            ? $"{(padded == 1 ? "The superframe ends" : $"All {Number(padded)} padded superframes end")} in 'N' (0x4E) bytes, after the frame and the coefficient bits that version 1 stereo's coefficient limit leaves unread, which ffmpeg's wmav{Number(version)} encoder writes, with no bit reservoir and no variable block lengths"
            : padded == 1
            ? $"The superframe has bytes after the frame that are all 'N' (0x4E), which ffmpeg's wmav{Number(version)} encoder writes, with no bit reservoir and no variable block lengths"
            : $"All {Number(padded)} padded superframes have bytes after the frame that are all 'N' (0x4E), which ffmpeg's wmav{Number(version)} encoder writes, with no bit reservoir and no variable block lengths";

    public static string MicrosoftEvidence(long samplesPerBlock) =>
        $"The codec data states {Number(samplesPerBlock)} samples per block (17 frames) with the bit reservoir and variable block lengths, as the encoders of the Windows Media Format SDK and of Media Foundation write them";
}
