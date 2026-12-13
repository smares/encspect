namespace Encspect.Formats.Wma;

// Whether Microsoft's decoder is decoding after a loss: it waits for a packet whose seekable bit is set and then decodes on from there, whatever the later packets' bits say
// (docs/design/wma-lossless-decoding.md, "Microsoft's decoder after a loss").
internal struct SeekablePacketLatch
{
    private bool _isAwaiting;

    public void Loss() => _isAwaiting = true;

    // Called for each frame in order: true unless a loss is still waiting for a frame that starts in a packet with the seekable bit.
    public bool IsRestarted(bool startsInSeekablePacket)
    {
        if (startsInSeekablePacket)
        {
            _isAwaiting = false;
        }

        return !_isAwaiting;
    }
}
