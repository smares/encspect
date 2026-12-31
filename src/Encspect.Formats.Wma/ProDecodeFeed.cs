using Encspect.Core;

namespace Encspect.Formats.Wma;

// The parser's side of the decoding of one stream of Windows Media Audio Professional (docs/design/lossy-decoders.md, "The parser and decoder split"): the walk of ProFrameReader
// stores each valid frame's values in the writer, and this copies them into the buffers the session lends and hands the frame over with its position at the coded stage (frame i
// at i times the frame length, the frames the parser counts as lost included: an invalid frame, the frames dropped with it or with a loss, those of a cut media object and the
// frame the last packet starts and no packet finishes). Frames the parser could not read are handed over unreadable.
//
// Microsoft's decoder writes the positions of the stream's timeline from the start cut to the end of the last frame's overlap, less the end cut (docs/design/wma-pro-decoding.md,
// "The output of a stream"), which docs/design/wma-pro-format.md's "What Microsoft's decoder outputs" counts as the stream's samples. The start cut is known with the first valid
// frame. The end cut is the last valid frame's, so the feed keeps each valid frame until the next one arrives, and hands the last one over at the end with the positions it is to
// write; the lost frames that follow a valid one wait behind it.
internal sealed class ProDecodeFeed : IFrameFeed
{
    internal const string CodecId = "wma-pro";

    private readonly ProParameters _parameters;
    private readonly Node _stream;
    private readonly IDecodeSession _session;
    private readonly ProRecordWriter _writer = new();
    private readonly List<long> _lostFirst = [];
    private int[] _held = new int[8192];
    private int _heldCount;
    private byte[] _heldBytes = [];
    private long _heldOffset;
    private long _heldFirst;
    private bool _isHeld;
    private bool _isHeldFailed;
    private long _next;
    private long _tailFrame;
    private long _validFrames;
    private bool _isLastValid;
    private long _startCut;
    private bool _isTrimmed;
    private int _lastLength;
    private int _previousLastLength;
    private long _lastTrimEnd;
    private bool _isGap;
    private bool _isHeldFollowsGap;

    public ProDecodeFeed(AnalysisContext context, Node stream, ProParameters parameters)
    {
        _parameters = parameters;
        _stream = stream;
        _session = context.StartDecoding(CodecId, new DecodeSetup
        {
            Stream = stream,
            Channels = parameters.Channels,
            BitsPerSample = 32,
            IsLossy = true,
            Shared = parameters,
        });
    }

    // The samples the decoder writes in the positions of lost frames, which are no lost samples: the tail before each gap that a valid frame ends, and the one that waits for it.
    public long RecoveredSamples { get; private set; }

    private long _pendingTail;

    // Whether frames follow the last one that the stream does not hold whole (the unfinished frame, a cut media object).
    private bool _isCutShort;

    public bool IsDecoding => _session.IsDecoding;

    // The values of the frame being read, or null where nothing is decoded.
    public ProRecordWriter? Writer => _session.IsDecoding ? _writer : null;

    // A valid frame whose values the walk stored in the writer. data and the bits in it: where the frame lies; fileStart: the offset of its first bit.
    public void Frame(byte[] data, int startBit, int bitCount, long fileStart, in FrameOutcome result, bool failsChecksum)
    {
        _validFrames++;
        if (!_isTrimmed)
        {
            _isTrimmed = true;
            int frame = _parameters.FrameLength;
            // Frames lost before the first valid one count whole, so a stream that starts with them cuts nothing at its start.
            _startCut = _next > 0 ? 0 : result.HasStartTrim ? result.TrimStart : (frame / 2) + (result.FirstSize / 2);
            _session.Trim(_startCut, long.MaxValue);
            HandOverLost();
        }

        // A valid frame after lost ones: the decoder wrote the tail of the last valid frame's overlap in the first lost frame's positions (ProFrameDecoder.FlushBeforeGap).
        RecoveredSamples += _pendingTail;
        _pendingTail = 0;
        Release(isLast: false);
        _previousLastLength = _lastLength;
        _lastLength = result.LastSize;
        _lastTrimEnd = result.TrimEnd;
        _isLastValid = true;
        _isCutShort = false;
        long first = _next++ * _parameters.FrameLength;
        _tailFrame = _next;
        if (!_session.IsDecoding)
        {
            return;
        }

        ReadOnlySpan<int> values = _writer.Values;
        if (_held.Length < values.Length)
        {
            _held = new int[values.Length];
        }

        values.CopyTo(_held);
        _heldCount = values.Length;
        int from = Math.Clamp(startBit >> 3, 0, data.Length);
        int to = Math.Clamp((startBit + bitCount + 7) >> 3, from, data.Length);
        _heldBytes = data.AsSpan(from, to - from).ToArray();
        _heldOffset = fileStart;
        _heldFirst = first;
        _isHeldFailed = failsChecksum;
        _isHeldFollowsGap = _isGap;
        _isGap = false;
        _isHeld = true;
    }

    public void Gap() => _isGap = true;

    // Frames the parser counts as lost. isUnfinished: the frame the last packet starts and no packet finishes, and the frames of a cut media object, which follow the last frame without taking away what that
    // frame's overlap completes.
    public void Lost(long count, bool isUnfinished = false, int endTrim = 0)
    {
        int length = _parameters.FrameLength;
        _isCutShort |= count > 0 && isUnfinished;
        // The 32 kbit/s mode withholds that tail, which needs the lost frame.
        if (count > 0 && _isLastValid && !isUnfinished && _validFrames > 0 && !_parameters.IsLowRate)
        {
            _pendingTail = Tail();
        }

        for (long i = 0; i < count; i++)
        {
            long first = _next++ * length;
            _isLastValid &= isUnfinished;
            _lostFirst.Add(first);
        }

        if (_isTrimmed)
        {
            HandOverLost();
        }
    }

    // Hands over the lost frames that wait. Called once a frame is not held back for them: before the first valid frame (after the start cut is stated) and when a held frame is released.
    private void HandOverLost()
    {
        if (_isHeld)
        {
            return;
        }

        foreach (long first in _lostFirst)
        {
            if (_session.IsDecoding)
            {
                _session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, _stream.Offset), "Frame", first, _parameters.FrameLength) { IsUnreadable = true, Node = _stream });
            }
        }

        _lostFirst.Clear();
    }

    // Hands the held frame over, with the positions of the timeline it is to write: from the start cut, and where it is the last, up to the end cut.
    private void Release(bool isLast, bool isNoFlush = false, bool isBeforeLoss = false)
    {
        if (!_isHeld)
        {
            return;
        }

        int length = _parameters.FrameLength;
        long end = isLast ? EndPosition() : long.MaxValue;
        _isHeld = false;
        int from = (int)Math.Clamp(_startCut - _heldFirst, 0, length);
        int to = (int)Math.Clamp(end - _heldFirst, 0, length);
        SampleBuffers lent = _session.Lend(_heldCount + 2, 1);
        if (!lent.IsEmpty)
        {
            lent.Narrow[0] = from | (_isHeldFollowsGap ? ProRecordWriter.AfterMissingInput : 0);
            lent.Narrow[1] = to | (isNoFlush ? ProRecordWriter.IsLastFrame : 0) | (isBeforeLoss ? ProRecordWriter.IsBeforeLoss : 0);
            _held.AsSpan(0, _heldCount).CopyTo(lent.Narrow[2..]);
        }

        _session.Decode(new CodedFrame(new MappedBytes(_heldBytes, _heldOffset), "Frame", _heldFirst, length) { IsWalked = !lent.IsEmpty, FailsChecksum = _isHeldFailed, FollowsGap = _isHeldFollowsGap, Node = _stream });
        HandOverLost();
    }

    // The first position that is not written: the end of the last overlap's complete part, less the last frame's end trim, as the sample count of Microsoft's decoder has it
    // (WmaPacketReader.DecoderRule; the trim cannot reach into the frame before).
    private long EndPosition()
    {
        int frame = _parameters.FrameLength;
        long end = (_tailFrame * frame) + Tail();
        long previousEnd = ((_tailFrame - 1) * frame) + ((frame - _previousLastLength) / 2);
        long endCut = _validFrames < 2 ? _lastTrimEnd : Math.Min(_lastTrimEnd, end - previousEnd);
        return Math.Max(_startCut, end - endCut);
    }

    // The positions after the last frame that its blocks no longer change: the part of the last overlap that comes before the last subframe's falling window.
    private long Tail() => (_parameters.FrameLength - _lastLength) / 2;

    // The positions the decoder writes: from the start cut to where the output ends (docs/design/samples-definition.md, question 9). Zero before a valid frame. Known after Finish.
    public long OutputPositions() => _isTrimmed ? Math.Max(0, _end - _startCut) : 0;

    private long _end;

    // isRule: Microsoft's rule counts the stream's samples (WmaPacketReader.IsDecoderRule). Off the rule the output ends at the end position of a valid last frame; after lost frames it
    // ends after the last of them (each counts a frame length), and so does it after the frames of a cut media object and the unfinished frame, with the tail of the last valid frame's
    // overlap written into the first of them.
    public StreamVerification Finish(bool isRule, bool isAudioMissing)
    {
        long boundary = _tailFrame * _parameters.FrameLength;
        bool isTrailingLost = !isRule && _isLastValid && _validFrames > 0 && _next > _tailFrame;
        long end = isTrailingLost ? _next * _parameters.FrameLength : _isLastValid && _validFrames > 0 ? EndPosition() : _next * _parameters.FrameLength;
        long tail = isTrailingLost ? Tail() : _isLastValid ? Math.Max(0, end - boundary) : 0;
        if (isTrailingLost)
        {
            RecoveredSamples += tail;
        }

        _end = end;
        // A gap that no frame follows (no frame of a failed last packet is read) is a loss all the same.
        Release(isLast: _isLastValid && !isTrailingLost, isNoFlush: tail <= 0, isBeforeLoss: !_isLastValid || _isGap || ((_isCutShort || isAudioMissing) && _parameters.IsLowRate));
        HandOverLost();
        if (tail > 0 && _session.IsDecoding)
        {
            SampleBuffers lent = _session.Lend(1, 1);
            if (!lent.IsEmpty)
            {
                lent.Narrow[0] = -1;
                _session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, _stream.Offset), "Frame", boundary, (int)tail) { IsWalked = true, Node = _stream });
            }
        }

        if (_isTrimmed)
        {
            _session.Trim(_startCut, Math.Max(_startCut, end));
        }

        return _session.Finish([]);
    }
}
