using System.Numerics;
using System.Runtime.CompilerServices;

namespace Encspect.Formats.MpegAudio.Mp3Hd;

// One coded block: 576 values of one channel of one granule in an adaptive Golomb code, whose parameter follows the last ten codes. The first value is that of
// line 575, the last that of line 0.
internal static class Mp3HdResidual
{
    public const int Lines = 576;

    // Past these a block is unreadable: the description is confirmed no further, and 16-bit audio needs at most 28 bits of prefix and a parameter of 2^22.
    public const int MaxPrefix = 37;
    public const uint MaxParameter = 1 << 26;

    private const int History = 10;

    // About 1.3 ln 2 / n in units of 2^-16, for n of 1 to 10.
    private static ReadOnlySpan<int> Scale => [0, 59053, 29526, 19684, 14763, 11810, 9842, 8435, 7381, 6561, 5905];

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static bool TryRead(Mp3HdBitReader reader, Span<int> values)
    {
        Span<uint> history = stackalloc uint[History];
        history.Clear();
        uint sum = 0;
        int count = 0;
        int index = 0;
        for (int line = Lines - 1; line >= 0; line--)
        {
            uint m = sum <= (uint)count ? (count == 0 ? 32u : 1u) : (uint)((((ulong)sum * (uint)Scale[count]) + 32768) >> 16);
            if (m > MaxParameter || !reader.TryOnes(MaxPrefix, out int k))
            {
                return false;
            }

            uint q = (uint)k;
            if (k >= 7)
            {
                if (!reader.TryRead(k - 6, out uint high))
                {
                    return false;
                }

                q = (1u << (k - 6)) + (~high & (uint.MaxValue >> (38 - k))) + 5;
            }

            uint v = q;
            if (m > 1)
            {
                int b = 32 - BitOperations.LeadingZeroCount(m - 1);
                uint unused = (1u << b) - m;
                if (!reader.TryRead(b - 1, out uint r))
                {
                    return false;
                }

                r = ~r & ((1u << (b - 1)) - 1);
                if (r >= unused)
                {
                    if (!reader.TryRead(1, out uint e))
                    {
                        return false;
                    }

                    r = (2 * r) + (e ^ 1) - unused;
                }

                v = unchecked((q * m) + r);
            }

            sum = unchecked(sum + v - history[index]);
            history[index] = v;
            index = index == History - 1 ? 0 : index + 1;
            count = Math.Min(count + 1, History);
            values[line] = (v & 1) != 0 ? (int)(unchecked(v + 1) / 2) : -(int)(v / 2);
        }

        return true;
    }
}
