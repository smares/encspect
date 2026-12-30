namespace Encspect.Formats.MpegAudio.Mp3Hd;

// The descriptions of mp3HD's lossless data. No specification of the format is published; the fields are those of the clean-room description (docs/design/mp3hd.md).
internal static class ExplainMp3Hd
{
    public const string Header = "The header of mp3HD's lossless data: the sizes of the original audio, of the MP3 stream and of the data that follows. No specification of it is published; the fields are those of the clean-room description.";
    public const string Signature = "The three bytes \"hd3\" that start the lossless data.";
    public const string Version = "The version of the data. It is 0 in the encodes of mp3HD encoder 1.5.0; 255 is refused by Fraunhofer's mp3HD decoder.";
    public const string Unknown = "A field whose meaning is unknown; its value is shown as stored. It has no effect on the output of Fraunhofer's mp3HD decoder.";
    public const string Flags1 = "Flags that tell which variant the data are and which extra layers have a size here.";
    public const string IsVersionFlag = "Set in the encodes of mp3HD encoder 1.5.0.";
    public const string ReservedFlags = "Three bits that must be 0: Fraunhofer's mp3HD decoder reports an unsupported bit stream version otherwise.";
    public const string IsStreaming = "A streaming variant, which Fraunhofer's mp3HD decoder refuses.";
    public const string IsOtherVariant = "Another variant, which Fraunhofer's mp3HD decoder refuses as not supported.";
    public const string HasHighResolutionLayer = "Whether the header states the size of a high-resolution layer.";
    public const string HasSurroundLayer = "Whether the header states the size of a surround layer.";
    public const string Flags2 = "Flags that tell which further fields the header has.";
    public const string HasExtensionLayer = "Whether the header states the size of an extension layer.";
    public const string HasUnnamedLayer = "Whether the header states one more size, of a layer that has no name.";
    public const string HasMp3DataCheck = "Whether the header holds a 4-byte field for the MP3 data.";
    public const string HasStartOffset = "Whether the header gives a number of samples to drop at the start of the output.";
    public const string SizeWidth = "The width in bytes of the integers that follow, which are stored in groups of 15 bits so that no MPEG sync word can occur in them.";
    public const string SampleCount = "The number of samples per channel of the original audio.";
    public const string Mp3Size = "The size in bytes of the MP3 stream, from its information frame on, without a trailing ID3v1 tag; 0 means unknown.";
    public const string LayerSize = "The size in bytes of the lossless layer that follows the header.";
    public const string ExtraSize = "The size in bytes of an extra layer, which follows the lossless layer in the order of these sizes. No known decoder reads its content.";
    public const string Mp3DataCheck = "Four bytes that by their name are a checksum of the MP3 data. Fraunhofer's mp3HD decoder does not compare them, how they would be computed is unknown, and the encoder leaves them out.";
    public const string StartOffset = "Samples dropped at the start of the decoded output, which is that much shorter.";
    public const string StartFrames = "Whole frames of 1,152 samples to drop.";
    public const string StartSamples = "Further samples to drop.";
    public const string Unread = "Bytes not read: the variant of the data they belong to is not one that is described.";
    public const string Layer = "The lossless layer: a short header, an optional table of frame sizes and then the lossless frames. The first audio frame of the MP3 stream has none, and the last lossless frames have no MP3 frame.";
    public const string LayerHeader = "The header of the lossless layer.";
    public const string LayerSignature = "The two bytes \"cd\" that start the lossless layer.";
    public const string LayerFlags = "Flags of the lossless layer.";
    public const string StereoModeWidth = "The width in bits of the field in each frame that says how the channels are coded; 0 means there is none.";
    public const string HasExtension = "Whether an extension of its own length follows the flags.";
    public const string HasTable = "Whether a frame access table follows.";
    public const string UsesBitStuffing = "Whether the coded data hold stuffed bits, which keep an MPEG sync word out of them.";
    public const string ReservedLayerFlags = "Three bits that have no effect on the output.";
    public const string ExtensionLength = "The number of bytes of the extension that follows.";
    public const string Extension = "An extension that Fraunhofer's mp3HD decoder skips; its meaning is unknown.";
    public const string Table = "The frame access table: sizes of the lossless frames and, optionally, of the MP3 frames, each entry the sum over a group of frames. It serves only to find a place again; playing from the start does not need it.";
    public const string EntryWidths = "The widths of the table's entries, in bytes: two bits for the lossless entries and two for the MP3 entries, where a width of 1 for the latter means there are none.";
    public const string EntryCount = "The number of entries of each kind. The encoder writes at most 100.";
    public const string FramesPerEntry = "How many frames each entry covers; the frames after the last entry have none.";
    public const string Mp3Entries = "The sizes of the MP3 frames: entry j is the sum of the sizes of g frames, counted from the first after the information frame.";
    public const string LosslessEntries = "The sizes of the lossless frames: entry j is the sum of g sizes of the list 0, size of frame 0, size of frame 1 and so on.";
    public const string FrameData = "The coded lossless frames. They are not read, since the lossless layer's header cannot be followed.";
    public const string LosslessFrames = "The coded lossless frames, one after the other with nothing between them. Each belongs to one MP3 frame, from the second frame of audio on.";
    public const string LostFrame = "One of a run of lossless frames that cannot be told apart or read; each of them covers the bytes of the whole run.";
    public const string LosslessFrame = "One lossless frame: what two granules of the MP3 frame it belongs to leave of the original samples, after their lines.";
    public const string LosslessGranule = "One granule of a lossless frame: the stereo coding of its residual, a coded block for each channel and a check.";
    public const string ResidualStereo = "How the two coded blocks of the granule give the residuals of the left and right channel.";
    public const string Check = "The low bits of the sum, over all channels and lines, of the MP3 line and its residual, or that no check is made. It does not cover the restored samples.";
    public const string KeptBits = "How many bits of the sum the check keeps. A wrong granule passes a check of this width once in two to the power of this number.";
    public const string FramesPast = "How many lossless frames no entry of the table counts, since the encoder writes at most 100 entries and each has the same number of frames.";
    public const string UnreadFrames = "Bytes of the lossless data that were not read as frames.";
    public const string Statistics = "Figures of the stream with its lossless data, then, under Core, those of the MP3 frames.";

    public const string StatSamples = "The samples per channel of the original audio, as the mp3HD header states them, as far as the frames give them.";

    public const string StatCodedSamples = "The samples a decoder writes before trimming: 576 for each granule past the first MP3 audio frame. The first 961 are the delay of the transforms, and padding follows the original's samples.";

    public const string StatLostSamples = "The samples of the original audio that are not restored: those of cut MP3 frames and, in a cut stream, those past its last MP3 frame. The share beside the count is of Samples, the original's, not of Coded Samples.";

    public const string StatDuration = "The playing time of the original audio.";

    public const string StatLowestRatio = "The lowest compression ratio of any unit that has both an MP3 frame and a lossless frame.";
    public const string StatHighestRatio = "The highest compression ratio of any unit that has both an MP3 frame and a lossless frame.";
    public const string RatioSeries = "The coded size of each MP3 frame with its lossless frame as a share of the size of its audio as PCM, in percent. Frames without a lossless frame are left out.";
    public const string RatioOverTimeSeries = "The compression ratio of each second of audio, over the MP3 frames starting in it that have a lossless frame.";
    public const string StatAverageBitrate = "The bits of the MP3 frames and of the lossless frames together, over the playing time of the MP3 frames.";
    public const string StatBitrateMode = "Whether the units of one MP3 frame and its lossless frame have the same bitrate (constant) or different ones (variable).";

    public const string StatCoreBitrate = "The bits of the MP3 frames over their playing time.";

    public const string StatLosslessBitrate = "The bits of the lossless frames over the playing time of the MP3 frames.";

    public const string StatCore = "The figures of the MP3 frames, which are a lossy coding of the audio that any MP3 decoder plays.";

    public const string StatLosslessSize = "The sizes of the lossless frames.";
    public const string StatLosslessStereo = "The stereo coding of the lossless residual, counted over the granules.";
    public const string BitrateSeries = "Each MP3 frame's bits and those of its lossless frame over the frame's playing time.";
    public const string BitrateOverTimeSeries = "The bits of the MP3 frames and of their lossless frames in each second of audio.";
    public const string LosslessSizeSeries = "The bytes of the lossless frame that belongs to each MP3 frame.";
    public const string LosslessStereoSeries = "The stereo coding of the lossless residual of each MP3 frame's two granules.";
    public const string HighResolutionLayer = "An extra layer by the name \"high resolution\". Its content is unknown and no file with one is known.";
    public const string SurroundLayer = "An extra layer by the name \"surround\". Its content is unknown and no file with one is known.";
    public const string ExtensionLayer = "An extra layer by the name \"extension\". Its content is unknown and no file with one is known.";
    public const string UnnamedLayer = "An extra layer without a name. Its content is unknown and no file with one is known.";
    public const string InfoBlock = "What mp3HD encoder 1.5.0 writes into the information frame after the Xing fields.";
    public const string InfoSignature = "The five bytes \"mp3HD\", by which Fraunhofer's mp3HD decoder finds the lossless data.";
    public const string InfoCount = "The number of frame IDs that follow.";
    public const string InfoFrameId = "The ID of the ID3v2 frame that holds the lossless data.";
    public const string InfoUnknown = "A 4-byte field whose meaning is unknown.";
    public const string InfoCommentLength = "The number of bytes of the comment that follows.";
    public const string InfoComment = "The comment given to the encoder. The format states no character set, so a comment that is not printable ASCII is shown by its length.";
}
