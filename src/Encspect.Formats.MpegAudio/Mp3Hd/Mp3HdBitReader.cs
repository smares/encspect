using System.Numerics;
using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Hd;

// The bits of the lossless frames, most significant first. With bit stuffing, a byte 0xE0 to 0xEF after 0xFF has a zero stuffed after its first three bits and so
// carries seven, and 0xF0 to 0xFF after 0xFF cannot occur (the data would hold an MP3 sync word). A granule starts on a byte, and the byte before counts as 0xFF.
// The payload is read in windows, so nothing larger than one is held.
internal sealed class Mp3HdBitReader(TagPayload payload, long end, bool isStuffed)
{
    private const int WindowSize = 1 << 16;
    private const int Ring = 16;

    private readonly byte[] _window = new byte[WindowSize];
    private readonly byte[] _widths = new byte[Ring];
    private long _windowStart;
    private int _windowLength;

    private long _start;
    private long _next;
    private ulong _cache;
    private int _count;
    private byte _previous;

    // Starts a granule at a byte of the payload.
    public void Start(long position)
    {
        (_start, _next) = (position, position);
        (_cache, _count, _previous) = (0, 0, 0xFF);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Fill()
    {
        while (_count <= 56 && _next < end)
        {
            long at = _next - _windowStart;
            if (at < 0 || at >= _windowLength)
            {
                _windowStart = _next;
                _windowLength = payload.Read(_next, _window.AsSpan(0, (int)Math.Min(WindowSize, end - _next)));
                at = 0;
                if (_windowLength == 0)
                {
                    return;
                }
            }

            byte b = _window[at];
            int width = 8;
            int value = b;
            if (isStuffed && _previous == 0xFF && b >= 0xE0)
            {
                if (b < 0xF0)
                {
                    (width, value) = (7, 0x70 | (b & 0x0F));
                }
                else if (_next != _start)
                {
                    return;
                }
            }

            _cache |= (ulong)value << (64 - width - _count);
            _count += width;
            _widths[_next % Ring] = (byte)width;
            _previous = b;
            _next++;
        }
    }

    // The next count bits, at most 32; false where the data end or break before them.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryRead(int count, out uint value)
    {
        if (_count < count)
        {
            Fill();
            if (_count < count)
            {
                value = 0;
                return false;
            }
        }

        value = count == 0 ? 0 : (uint)(_cache >> (64 - count));
        _cache <<= count;
        _count -= count;
        return true;
    }

    // The number of one bits before the next zero, which is read too. False where there are more than limit of them or the data end first.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool TryOnes(int limit, out int ones)
    {
        ones = 0;
        while (true)
        {
            if (_count < 32)
            {
                Fill();
                if (_count == 0)
                {
                    return false;
                }
            }

            int run = BitOperations.LeadingZeroCount(~_cache);
            if (run < _count)
            {
                ones += run;
                _cache = run == 63 ? 0 : _cache << (run + 1);
                _count -= run + 1;
                return ones <= limit;
            }

            ones += _count;
            (_cache, _count) = (0, 0);
            if (ones > limit)
            {
                return false;
            }
        }
    }

    // The byte that holds the next bit and how many of its bits are unread; 0 unread at a byte boundary, where the byte is the next one.
    public (long Position, int Unread) Locate()
    {
        int left = _count;
        long position = _next - 1;
        while (position >= _start && left >= _widths[position % Ring])
        {
            left -= _widths[position % Ring];
            position--;
        }

        return left > 0 ? (position, left) : (position + 1, 0);
    }

    // The number of bits of a byte the reader has loaded, or 0 where it cannot load it.
    public int WidthOf(long position)
    {
        if (position >= _next)
        {
            Fill();
        }

        return position < _next ? _widths[position % Ring] : 0;
    }
}
