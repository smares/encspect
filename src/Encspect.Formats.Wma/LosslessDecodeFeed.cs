using Encspect.Core;

namespace Encspect.Formats.Wma;

// The parser's side of the decoding of one stream of Windows Media Audio Lossless (docs/design/lossy-decoders.md, "The parser and decoder split"): the walk of LosslessFrameReader stores each
// valid frame's values in the writer, and this copies them into the buffers the session lends and hands the frame over with its position at the coded stage (frame i at i times the frame
// length, the frames the parser counts as lost included: those that start where a packet header points and are invalid, and those a loss throws away). A lost frame is handed over
// unreadable, so the next frame follows a gap; the decoder withholds the frames after a gap up to the next seekable subframe (docs/design/wma-lossless-decoding.md, "What crosses a lost frame").
internal sealed class LosslessDecodeFeed : IFrameFeed
{
    internal const string CodecId = "wma-lossless";

    private readonly LosslessParameters _parameters;
    private readonly Node _stream;
    private readonly IDecodeSession _session;
    private readonly LosslessRecordWriter _writer = new();
    private long _next;

    // Where the samples of the last frame end, lost or not: the positions the frame's end trim leaves are Trimmed Samples, not lost ones.
    private long? _end;

    public LosslessDecodeFeed(AnalysisContext context, Node stream, LosslessParameters parameters)
    {
        _parameters = parameters;
        _stream = stream;
        _session = context.StartDecoding(CodecId, new DecodeSetup
        {
            Stream = stream,
            Channels = parameters.Channels,
            BitsPerSample = parameters.SampleSize,
            Shared = parameters,
        });
    }

    public bool IsDecoding => _session.IsDecoding;

    // The values of the frame being read, or null where nothing is decoded.
    public LosslessRecordWriter? Writer => _session.IsDecoding ? _writer : null;

    private bool _isGap;

    private SeekablePacketLatch _latch;

    private bool _isInSeekablePacket;
    private bool _isUnread;
    private bool _hasLost;

    public void Gap()
    {
        _isGap = true;
        _latch.Loss();
    }

    public void Unread() => _isUnread = true;

    public void StartsInSeekablePacket(bool isSeekable) => _isInSeekablePacket = isSeekable;

    public void Frame(byte[] data, int startBit, int bitCount, long fileStart, in FrameOutcome result, bool failsChecksum)
    {
        long first = _next++ * _parameters.FrameLength;
        _end = first + Math.Max(0, _parameters.FrameLength - result.TrimEnd);
        bool follows = _isGap;
        // After a gap or a counted loss the decoder waits for a seekable subframe anyway.
        bool isInDoubt = _isUnread && !follows && !_hasLost;
        _isGap = false;
        _isUnread = false;
        _hasLost = false;
        if (!_session.IsDecoding)
        {
            return;
        }

        ReadOnlySpan<int> values = _writer.Values;
        SampleBuffers lent = _session.Lend(values.Length, 1);
        // The latch opens at the first frame in a seekable packet even when that frame is too large to lend buffers for.
        bool isRestarted = _latch.IsRestarted(_isInSeekablePacket);
        if (!lent.IsEmpty)
        {
            values.CopyTo(lent.Narrow);
            if (isRestarted)
            {
                lent.Narrow[1] |= LosslessRecordWriter.RestartedFlag;
            }
        }

        int from = Math.Clamp(startBit >> 3, 0, data.Length);
        int to = Math.Clamp((startBit + bitCount + 7) >> 3, from, data.Length);
        _session.Decode(new CodedFrame(new MappedBytes(data.AsMemory(from, to - from), fileStart), "Frame", first, _parameters.FrameLength) { IsWalked = !lent.IsEmpty, FailsChecksum = failsChecksum, FollowsGap = follows, IsInDoubt = isInDoubt, Node = _stream });
    }

    // A lost frame is one frame whatever follows it: Lossless has no unfinished-frame tail, so isUnfinished is ignored.
    public void Lost(long count, bool isUnfinished = false, int endTrim = 0)
    {
        // A lost frame is a loss like a gap: what follows it may be read from bits that are no frame start until a packet's seekable bit is set.
        if (count > 0)
        {
            _hasLost = true;
            _latch.Loss();
        }

        for (long i = 0; i < count; i++)
        {
            long first = _next++ * _parameters.FrameLength;
            if (_session.IsDecoding)
            {
                _session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, _stream.Offset), "Frame", first, _parameters.FrameLength) { IsUnreadable = true, Node = _stream });
            }
        }

        if (count > 0)
        {
            _end = (_next * _parameters.FrameLength) - Math.Min(endTrim, _parameters.FrameLength);
        }
    }

    public StreamVerification Finish()
    {
        if (_end is { } end)
        {
            _session.Trim(0, end);
        }

        return _session.Finish([]);
    }
}
