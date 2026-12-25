namespace Encspect.Core;

// Data a tag holds for a format parser to read (mp3HD's lossless data in the ID3v2 frame XHD3, docs/design/mp3hd.md, "The route from the tag"). The bytes
// stay in the file: they are read in blocks, with the ID3v2 unsynchronization undone where the tag or the frame uses it, so a position is a position in the
// bytes as the frame's writer wrote them. One instance belongs to one analysis and is read by one thread.
public sealed class TagPayload
{
    private const int WindowSize = 1 << 16;
    private const int CheckpointSpacing = 1 << 16;

    private readonly ByteReader _reader;
    private readonly long _start;
    private readonly long _end;
    private readonly bool _isUnsynchronized;

    // Where the decoded position k * CheckpointSpacing lies in the file, so a position is found without reading from the start again.
    private readonly List<(long File, bool PreviousWasFF)> _checkpoints = [];

    // Where the last read ended, since most reads go on from there.
    private ((long File, bool PreviousWasFF) State, long Position) _last;

    private byte[] _window = [];
    private long _windowStart;
    private int _windowLength;

    // [start, end) are the file bytes that hold the payload, length how many it has once unsynchronization is undone. refusal says why the bytes cannot
    // be read (a compressed or encrypted frame); the length is then the stored one and Read gives nothing.
    public TagPayload(string id, Node node, ByteReader reader, long start, long end, long length, bool isUnsynchronized, long tagOffset, long tagSize, string? refusal = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);

        Id = id;
        Node = node;
        _reader = reader;
        _start = start;
        _end = end;
        Length = length;
        _isUnsynchronized = isUnsynchronized;
        TagOffset = tagOffset;
        TagSize = tagSize;
        Refusal = refusal;
    }

    // The frame's ID.
    public string Id { get; }

    // The node the parser adds what it reads under; findings about the whole payload point at it.
    public Node Node { get; }

    public long Length { get; }

    // Where the tag that holds the data starts.
    public long TagOffset { get; }

    // The size the tag's header states, without the header itself.
    public long TagSize { get; }

    public string? Refusal { get; }

    // Whether positions in the payload and in the file differ by more than the start.
    public bool IsUnsynchronized => _isUnsynchronized;

    // Fills buffer from position and returns how many bytes there were: fewer than asked for only at the end of the payload.
    public int Read(long position, Span<byte> buffer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        if (Refusal is not null || position >= Length)
        {
            return 0;
        }

        int count = (int)Math.Min(buffer.Length, Length - position);
        if (!_isUnsynchronized)
        {
            long at = _start + position;
            int done = 0;
            while (done < count && at < _end)
            {
                int available = Fill(at);
                int take = Math.Min(available, count - done);
                _window.AsSpan((int)(at - _windowStart), take).CopyTo(buffer[done..]);
                done += take;
                at += take;
            }

            return done;
        }

        Walker walker = Seek(position);
        int read = 0;
        while (read < count && walker.TryNext(out byte value, out _))
        {
            buffer[read++] = value;
        }

        _last = (walker.State, walker.Position);
        return read;
    }

    // The file bytes from the first to the last that holds [position, position + length), as one range: for a node over a stretch of any length, which has as
    // many runs as the stretch has inserted bytes. Empty where the payload holds none of it.
    public ByteRange SpanOf(long position, long length)
    {
        length = Math.Min(length, Math.Max(0, Length - position));
        IReadOnlyList<ByteRange> first = RangesOf(position, Math.Min(length, 1));
        if (first.Count == 0)
        {
            return default;
        }

        IReadOnlyList<ByteRange> last = RangesOf(position + length - 1, 1);
        long end = last.Count > 0 ? last[^1].End : first[0].End;
        return new ByteRange(first[0].Offset, end - first[0].Offset);
    }

    // The file bytes that hold [position, position + length), one range for each run of them, for the nodes of what is read there.
    public IReadOnlyList<ByteRange> RangesOf(long position, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        length = Math.Min(length, Math.Max(0, Length - position));
        if (Refusal is not null || length == 0)
        {
            return [];
        }

        if (!_isUnsynchronized)
        {
            return [new ByteRange(_start + position, length)];
        }

        Walker walker = Seek(position);
        var ranges = new List<ByteRange>();
        for (long i = 0; i < length && walker.TryNext(out _, out long offset); i++)
        {
            if (ranges.Count > 0 && ranges[^1].End == offset)
            {
                ranges[^1] = ranges[^1] with { Length = ranges[^1].Length + 1 };
            }
            else
            {
                ranges.Add(new ByteRange(offset, 1));
            }
        }

        _last = (walker.State, walker.Position);
        return ranges;
    }

    // Loads the window that holds the file offset and returns the bytes of it from there on. The reader's position is another's too, so it is put back.
    private int Fill(long offset)
    {
        if (offset < _windowStart || offset >= _windowStart + _windowLength)
        {
            int length = (int)Math.Min(WindowSize, _end - offset);
            long position = _reader.Position;
            _window = _window.Length == 0 ? new byte[(int)Math.Min(WindowSize, _end - _start)] : _window;
            _reader.Position = offset;
            _reader.Read(_window.AsSpan(0, length));
            _reader.Position = position;
            (_windowStart, _windowLength) = (offset, length);
        }

        return (int)(_windowStart + _windowLength - offset);
    }

    private Walker Seek(long position)
    {
        if (_checkpoints.Count == 0)
        {
            _checkpoints.Add((_start, false));
        }

        int index = (int)Math.Min(position / CheckpointSpacing, _checkpoints.Count - 1);
        long checkpoint = (long)index * CheckpointSpacing;
        Walker walker = _last.Position > checkpoint && _last.Position <= position
            ? new Walker(this, _last.State, _last.Position)
            : new Walker(this, _checkpoints[index], checkpoint);
        while (walker.Position < position && walker.TryNext(out _, out _))
        {
        }

        return walker;
    }

    // ID3v2.4 section 6.1: unsynchronization inserts $00 after every $FF that would otherwise form a false sync, so decoding drops each $00 after $FF.
    private struct Walker(TagPayload payload, (long File, bool PreviousWasFF) from, long position)
    {
        private long _file = from.File;
        private bool _previousWasFF = from.PreviousWasFF;

        public long Position { get; private set; } = position;

        public readonly (long File, bool PreviousWasFF) State => (_file, _previousWasFF);

        public bool TryNext(out byte value, out long offset)
        {
            while (_file < payload._end)
            {
                if (Position == (long)payload._checkpoints.Count * CheckpointSpacing)
                {
                    payload._checkpoints.Add((_file, _previousWasFF));
                }

                payload.Fill(_file);
                value = payload._window[_file - payload._windowStart];
                offset = _file++;
                if (_previousWasFF && value == 0)
                {
                    _previousWasFF = false;
                    continue;
                }

                _previousWasFF = value == 0xFF;
                Position++;
                return true;
            }

            (value, offset) = (0, 0);
            return false;
        }
    }
}
