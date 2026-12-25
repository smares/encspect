namespace Encspect.Formats.MpegAudio;

// The descriptions of MP3+V: PlusV Specification revision 1.1 (2001-12-17), whose sections they cite.
internal static class ExplainPlusV
{
    public const string Frames = "The PlusV frames of the stream, one for each MP3 frame whose ancillary bytes hold blocks. A frame's blocks start right after its own main data, in bytes that belong to later frames' area of the file where the bit reservoir reaches back; the list is here, in the region, because a frame's nodes cover only the frame's own bytes.";
    public const string Frame = "The PlusV data of one MP3 frame: two or three blocks (PlusV Specification 1.1, 7.4) that describe the upper half of the spectrum, in the bytes between this frame's main data and the next frame's.";
    public const string Fat = "A Fat Data Block (PlusV Specification 1.1, 4.1.1): a sync word, the stream's settings and the values themselves. A decoder can start at one, and each frame that starts with one is called a mixed frame.";
    public const string Lean = "A Lean Data Block (PlusV Specification 1.1, 4.1.2): the changes to the values of the block before, so it can only be read after a Fat Data Block.";
    public const string Sync = "The four bytes that mark a Fat Data Block (PlusV Specification 1.1, 4.1.1).";
    public const string Version = "The version of the format; only 0 exists (PlusV Specification 1.1, 4.1.1).";
    public const string Counter = "A 2-bit counter of the lean blocks since the last fat block, 1 for the first and then 2, 0, 1 and so on; 3 is forbidden (PlusV Specification 1.1, 4.1.2). A block out of turn means data were lost.";
    public const string Length = "The length of the block in bytes, its first byte included. It may be longer than its fields need, with zeros after them, so that an encoder can hold a constant bit rate (PlusV Specification 1.1, 4.1.1).";
    public const string Bands = "How many of the lowest of the eight noise bands of the upper half are in use (PlusV Specification 1.1, 4.1.1).";
    public const string Step = "The step of the levels, in the dB of the levels shown (fQuant of the PlusV Specification 1.1, 4.1.1), which also picks the bit-code table of the lean blocks. The specification counts a factor of 2 in energy as 6 dB, so its 4, 2 and 1 dB steps are 2.0, 1.0 and 0.5 dB here.";
    public const string BadLevel = "A level value outside the range of the step: 0 to 47, 95 or 191 (PlusV Specification 1.1, 4.1.1).";
    public const string Channels = "The channels of the PlusV data, which the specification requires to be the core's (PlusV Specification 1.1, 4.1.1).";
    public const string Private = "Two bits for the container. In MP3+V the low one says how long a block is, and the high one must be 0 (PlusV Specification 1.1, 7.2).";
    public const string Duration = "The output samples one block covers: 576, two blocks a frame, or 384, three blocks a frame (PlusV Specification 1.1, 7.2).";
    public const string IsTransition = "Whether the block changes its values in one quarter of its length only instead of across all of it (PlusV Specification 1.1, 5.1), which keeps a sudden sound sharp.";
    public const string TransitionQuarter = "The quarter of the block in which the values change, counted from 0 (PlusV Specification 1.1, 5.1).";
    public const string ActiveSines = "Which of the four sine generators are active, sine 3 first (PlusV Specification 1.1, 4.1.1).";
    public const string SineFrequency = "The frequency of an active sine: (128 + value) / 512 of the output rate, between a quarter and half of it (PlusV Specification 1.1, 4.1.1). It is common to all channels.";
    public const string SineFrequencyLean = "The frequency of an active sine after adding this block's difference, which the stream holds, to the value before it, modulo 128 (PlusV Specification 1.1, 4.1.2).";
    public const string SineLevels = "The level of each active sine of this channel, in dB relative to a full-scale sine (PlusV Specification 1.1, 4.1.1).";
    public const string SineLevelsLean = "The levels of the active sines of this channel after adding this block's differences, which the stream holds, to the values before them, in dB relative to a full-scale sine (PlusV Specification 1.1, 4.1.2).";
    public const string NoiseLevels = "The energy of the noise in each band in use, lowest first, as the level of a sine with the same energy relative to a full-scale sine; mute is no noise (PlusV Specification 1.1, 4.1.1).";
    public const string NoiseLevelsLean = "The energies of the noise bands after adding this block's differences, which the stream holds, to the values before them (PlusV Specification 1.1, 4.1.2).";
    public const string Padding = "Zero bits from the last field to the block's length (PlusV Specification 1.1, 4.1.1).";
    public const string Decision = "What a decoder does with the frame: the blocks are decoded, or the core plays alone until the next Fat Data Block, because the frame has no data, a block that does not read whole, or blocks whose earlier values are unknown (PlusV Specification 1.1, 4.1), or for the whole stream where the data declare another channel count than the core's.";

    public const string Enhancement = "The PlusV extension of the MP3 core: parametric data for the upper half of the spectrum in the ancillary bytes of the frames, found by reading them.";
    public const string Mode = "Half-rate: the core codes the lower half of the spectrum at half the output rate and PlusV the upper half. Full-rate: the core has the output rate and PlusV only part of the upper half (PlusV Specification 1.1, 2.2 and 2.3).";

    public const string Statistics = "The PlusV data of the stream, counted over its frames.";
    public const string StatFrames = "The frames whose ancillary bytes hold PlusV blocks, broken or not.";
    public const string StatFat = "Fat Data Blocks, which carry the values themselves and let a decoder start (PlusV Specification 1.1, 4.1.1).";
    public const string StatLean = "Lean Data Blocks, which carry the changes to the values before (PlusV Specification 1.1, 4.1.2).";
    public const string StatDistance = "The most blocks from one Fat Data Block to the next; the specification asks for one at least every 66th block (PlusV Specification 1.1, 7.5).";
    public const string StatPresence = "Whether each frame has PlusV data.";
    public const string WithData = "A frame whose ancillary bytes hold PlusV blocks.";
    public const string WithoutData = "A frame without PlusV data, or with data the reservoir could not place.";
    public const string StatDataRate = "The bytes of the PlusV blocks per second of audio, and their share of the stream's bits.";
    public const string StatDataSize = "The bytes of the PlusV blocks of one frame.";
    public const string StatCoreRate = "The sample rate of the MP3 core, the one a decoder without PlusV plays at.";
    public const string StatRange = "From the lower edge of the first noise band in use to the upper edge of the last one, in Hz at the output rate (PlusV Specification 1.1, 4.1.1).";
    public const string StatDuration = "How long a block is in output samples, which the low private bit of the fat blocks says (PlusV Specification 1.1, 7.2).";
    public const string Long576 = "Two blocks of 576 output samples for a frame.";
    public const string Short384 = "Three blocks of 384 output samples for a frame.";
    public const string StatStep = "The step of the levels that the fat blocks use, in the dB of the levels shown; the specification, which counts a factor of 2 in energy as 6 dB, calls them 4, 2 and 1 dB (PlusV Specification 1.1, 4.1.1).";
    public const string StatFatFrames = "Frames that start with a Fat Data Block (mixed frames) against frames with Lean Data Blocks only.";
    public const string MixedFrame = "A frame whose first block is a Fat Data Block.";
    public const string LeanFrame = "A frame with Lean Data Blocks only.";
    public const string StatSines = "The blocks by the number of active sines, 0 to 4.";
    public const string SinesCategory = "A block with this many active sine generators.";
    public const string StatTransitions = "Blocks that change their values within one quarter of their length, against normal ones (PlusV Specification 1.1, 5.1).";
    public const string TransitionBlock = "A transition block: the values change within one quarter of it.";
    public const string NormalBlock = "A normal block: the values change over its whole length.";
    public const string StatDecisions = "What a decoder does with each frame's PlusV data.";
    public const string Decoded = "The blocks read whole and are decoded.";
    public const string Off = "The core plays alone: the frame has no data, a block does not read whole, a block's earlier values are unknown, or the data declare another channel count than the core's.";
    public const string OffNoData = "The frame has no PlusV data, so the high band stops until the next Fat Data Block.";
    public const string OffInvalid = "A block of the frame breaks a rule of the format, so none of the frame's blocks is used.";
    public const string OffChannels = "The stream's Fat Data Blocks declare another channel count than the MP3 core has, which the specification forbids (4.1.1), so the core plays alone.";
    public const string OffOtherExtension = "The frame's ancillary data are another extension's, as in files joined one behind the other, so the core plays alone.";
    public const string OffWaiting = "Lean blocks whose values cannot be known, after missing or broken data, until the next Fat Data Block.";

    public const string PresenceSeries = "Whether each frame has PlusV data.";
    public const string DecisionsSeries = "What a decoder does with each frame's PlusV data.";
    public const string DataSizeSeries = "The bytes of the PlusV blocks in each frame.";
    public const string CrossoverSeries = "Where the noise bands start: a quarter of the output rate in a half-rate stream, and in a full-rate one the lower edge of the lowest band that is not mute.";
    public const string UpperEdgeSeries = "The upper edge of the last noise band in use.";
    public const string DurationsSeries = "The blocks' length in each frame.";
    public const string FatSeries = "Which frames start with a Fat Data Block.";
    public const string SinesSeries = "The number of active sines of each block.";
    public const string TransitionsSeries = "Which blocks are transition blocks.";
    public const string NoiseSeries = "The energy of all noise bands of a block together, as the level of a sine of the same energy relative to a full-scale sine; no point where all are mute.";
}
