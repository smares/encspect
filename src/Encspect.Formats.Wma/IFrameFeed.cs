namespace Encspect.Formats.Wma;

// What the packet reader hands to a decoding session, whichever codec: each valid frame with the bits it lies in, and the count of frames the parser counts as lost, in the order of the
// coded stage (frame i at i times the frame length).
internal interface IFrameFeed
{
    bool IsDecoding { get; }

    void Frame(byte[] data, int startBit, int bitCount, long fileStart, in FrameOutcome result, bool failsChecksum);

    // endTrim: the end trim the last of them states (Lossless), 0 where it was not read.
    void Lost(long count, bool isUnfinished = false, int endTrim = 0);

    // The container or the sequence numbers show packets missing before the next frame: what the decoder holds is from before the loss, whether or not a declared frame is lost with it.
    void Gap() { }

    // Whether the frame about to be handed over starts in a packet whose seekable bit is set (Lossless: where Microsoft's decoder restarts after a loss).
    void StartsInSeekablePacket(bool isSeekable) { }

    // Frames before the one handed over next were left unread, without being counted as lost (Lossless): what is decoded from there is in doubt.
    void Unread() { }
}
