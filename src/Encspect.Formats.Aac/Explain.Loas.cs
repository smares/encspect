namespace Encspect.Formats.Aac;

internal static partial class Explain
{
    public const string Loas = "The frames of a LOAS stream: each is an AudioSyncStream frame of a sync word, a length and one LATM AudioMuxElement (ISO/IEC 14496-3 1.7.2).";
    public const string LoasFrames = "The AudioSyncStream frames in file order, with the bytes between them.";
    public const string LoasFrame = "One AudioSyncStream frame: the sync word 0x2B7, the element's length and an AudioMuxElement with its access units (ISO/IEC 14496-3 Table 1.43).";
    public const string LoasGap = "Bytes that are not a LOAS frame.";
    public const string LoasSyncword = "The sync word of AudioSyncStream, 0x2B7 in 11 bits.";
    public const string LoasLength = "audioMuxLengthBytes: how many bytes the AudioMuxElement after this field takes.";
    public const string UseSameStreamMux = "Whether the element is read with the StreamMuxConfig of the frames before it instead of carrying one (ISO/IEC 14496-3 1.7.3.3.2).";
    public const string StreamMuxConfig = "How the elements are laid out: the programs and layers, their AudioSpecificConfig, the subframes and the payload lengths (ISO/IEC 14496-3 Table 1.49).";
    public const string RepeatedStreamMuxConfig = "A StreamMuxConfig with the same bits as the one in force, sent again so that a decoder can start here.";
    public const string LatmPayload = "The access unit of the first layer of the first program in this element's first subframe. It need not begin on a byte boundary.";
    public const string MuxVersion = "The version of the multiplex syntax: 1 adds the length of each AudioSpecificConfig and a buffer figure.";
    public const string MuxVersionA = "The syntax version; 0 is the only one defined, 1 is reserved.";
    public const string TaraBufferFullness = "The state of the bit reservoir of the bits the multiplex itself takes, as available bits divided by 32; all ones stands for a variable rate.";
    public const string SameTimeFraming = "Whether all streams of the multiplex share a time base; if not, their access units are sent in chunks.";
    public const string SubFrames = "One less than how many times each element holds a payload of every stream.";
    public const string Programs = "One less than how many programs are multiplexed.";
    public const string Layers = "One less than how many layers the program has.";
    public const string UseSameConfig = "Whether the layer has the AudioSpecificConfig of the one before instead of its own.";
    public const string AscLength = "The length in bits of the AudioSpecificConfig after it, fill bits included.";
    public const string FrameLengthType = "How payload lengths are stated: 0 in each element, 1 as one fixed length, 3 to 7 by the tables of the speech coders; 2 is reserved.";
    public const string LatmBufferFullness = "The state of the decoder's bit reservoir at the first access unit of the element; 255 stands for a variable rate (ISO/IEC 14496-3 1.7.3.3.3).";
    public const string CoreFrameOffset = "Which CELP frame is the first of the super-frame, in a scalable stream with a CELP core.";
    public const string LatmFrameLength = "The fixed payload length: in bits it is 8 times this value plus 20.";
    public const string SpeechFrameLength = "The index that gives the payload length of a speech coder.";
    public const string OtherData = "Whether the elements carry bits that are no audio payload, and how many.";
    public const string CrcCheckPresent = "Whether a CRC of the StreamMuxConfig follows.";
    public const string CrcCheckSum = "A CRC-8 (x^8 + x^2 + x + 1) of the StreamMuxConfig up to crcCheckPresent (ISO/IEC 14496-3 1.8.4.5). The analyzer does not check it.";
}
