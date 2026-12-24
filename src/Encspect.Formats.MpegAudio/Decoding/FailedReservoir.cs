namespace Encspect.Formats.MpegAudio.Decoding;

// The Layer III frames whose main data reach back into a frame that failed its checksum (main_data_begin, ISO/IEC 11172-3 2.4.2.7): they are decoded from bytes that cannot be trusted, as
// the frames after a lost one cannot be decoded at all (docs/design/damaged-units.md). The CRC-16 of the frame covers no main data, but a container's checksum over the frame does, and the
// two give the same flag.
internal struct FailedReservoir
{
    private bool _isReaching;

    // The main data bytes of the frames after the failed one, up to the frame at hand.
    private int _since;

    // True for a frame after a failed one whose main data begin inside the failed frame or before it.
    public bool Next(MpegHeader header, ReadOnlySpan<byte> frame, bool failsChecksum)
    {
        if (failsChecksum)
        {
            (_isReaching, _since) = (true, 0);
            return false;
        }

        if (!_isReaching)
        {
            return false;
        }

        int side = 4 + (header.IsProtected ? 2 : 0);
        int length = header.MinimumLength;
        if (frame.Length < length)
        {
            return true;
        }

        int begin = header.IsMpeg1 ? (frame[side] << 1) | (frame[side + 1] >> 7) : frame[side];
        _isReaching = begin > _since;
        _since += frame.Length - length;
        return _isReaching;
    }

    public void Reset() => _isReaching = false;
}
