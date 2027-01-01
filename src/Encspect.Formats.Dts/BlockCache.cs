using Encspect.Core;

namespace Encspect.Formats.Dts;

// Reads the file through one cached block, so scanning for sync words and reading frames one after
// another does not seek for every few bytes.
internal sealed class BlockCache(ByteReader reader) : ISource
{
    private const int BlockSize = 1 << 16;

    private readonly byte[] _block = new byte[BlockSize];
    private long _start = -1;
    private int _length;

    public long Start => reader.Start;

    public long End => reader.End;

    public ByteReader Reader => reader;

    // The last run of zero bytes read, [_zeroStart, _zeroEnd), and whether a byte that is not zero follows it: a run that many positions lie in, or end in, is read once.
    private long _zeroStart;
    private long _zeroEnd;
    private bool _isZeroEndKnown;

    public long ZeroRunEnd(long start, long end)
    {
        if (start >= _zeroStart && start < _zeroEnd)
        {
            if (!_isZeroEndKnown && end > _zeroEnd)
            {
                ExtendZeroRun(end);
            }

            return Math.Min(_zeroEnd, end);
        }

        // A run that starts before the known one and reaches it is the same run.
        long stop = start < _zeroStart ? Math.Min(end, _zeroStart) : end;
        long found = reader.ZeroRunEnd(start, stop);
        if (found == _zeroStart && start < _zeroStart && end > stop)
        {
            _zeroStart = start;
            return ZeroRunEnd(start, end);
        }

        if (found > start)
        {
            (_zeroStart, _zeroEnd, _isZeroEndKnown) = (start, found, found < stop);
        }

        return found;
    }

    private void ExtendZeroRun(long end)
    {
        _zeroEnd = reader.ZeroRunEnd(_zeroEnd, end);
        _isZeroEndKnown = _zeroEnd < end;
    }

    // The byte at offset, or -1 outside the reader.
    public int ByteAt(long offset)
    {
        if (offset < reader.Start || offset >= reader.End)
        {
            return -1;
        }

        if (offset < _start || offset >= _start + _length)
        {
            Load(offset);
        }

        return _block[offset - _start];
    }

    // The first offset in [from, limit) that holds value, or -1, searched a block at a time.
    public long IndexOf(byte value, long from, long limit)
    {
        from = Math.Max(from, reader.Start);
        limit = Math.Min(limit, reader.End);
        while (from < limit)
        {
            if (from < _start || from >= _start + _length)
            {
                Load(from);
            }

            int index = (int)(from - _start);
            int count = (int)Math.Min(_length - index, limit - from);
            int found = _block.AsSpan(index, count).IndexOf(value);
            if (found >= 0)
            {
                return from + found;
            }

            from += count;
        }

        return -1;
    }

    // The first offset in [from, limit) that holds a byte whose entry in the 256-entry table is set, or -1, searched a block at a time. A loop
    // over a table: a vectorized search restarts at every candidate, and a file of another format has one every few dozen bytes.
    public long IndexOfAny(ReadOnlySpan<bool> table, long from, long limit)
    {
        from = Math.Max(from, reader.Start);
        limit = Math.Min(limit, reader.End);
        while (from < limit)
        {
            if (from < _start || from >= _start + _length)
            {
                Load(from);
            }

            int index = (int)(from - _start);
            int count = (int)Math.Min(_length - index, limit - from);
            int found = FirstInTable(_block, index, count, table);
            if (found >= 0)
            {
                return from + found;
            }

            from += count;
        }

        return -1;
    }

    internal static int FirstInTable(byte[] block, int index, int count, ReadOnlySpan<bool> table)
    {
        for (int i = 0; i < count; i++)
        {
            if (table[block[index + i]])
            {
                return i;
            }
        }

        return -1;
    }

    // Copies bytes from offset into buffer, as many as the reader holds; returns how many.
    public int Read(long offset, Span<byte> buffer)
    {
        int count = (int)Math.Clamp(reader.End - offset, 0, buffer.Length);
        if (offset < reader.Start || count == 0)
        {
            return 0;
        }

        if (offset >= _start && offset + count <= _start + _length)
        {
            _block.AsSpan((int)(offset - _start), count).CopyTo(buffer);
            return count;
        }

        if (count > BlockSize / 2)
        {
            reader.Position = offset;
            reader.Read(buffer[..count]);
            return count;
        }

        Load(offset);
        _block.AsSpan(0, count).CopyTo(buffer);
        return count;
    }

    private void Load(long offset)
    {
        _start = offset;
        _length = (int)Math.Min(BlockSize, reader.End - offset);
        reader.Position = offset;
        reader.Read(_block.AsSpan(0, _length));
    }
}
