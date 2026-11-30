namespace Encspect.Formats.Wma;

// What the packet reader hands to a decoding session, whichever codec: each valid frame with the bits it lies in, and the count of frames the parser counts as lost, in the order of the
// coded stage (frame i at i times the frame length).
internal interface IFrameFeed
{
    bool IsDecoding { get; }

    void Frame(byte[] data, int startBit, int bitCount, long fileStart, in FrameOutcome result, bool failsChecksum);

    void Lost(long count, bool isUnfinished = false);
}
