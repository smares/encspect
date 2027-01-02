namespace Encspect.Formats.Dts.Decoding.Lossless;

// Joins the two frequency bands of a channel set above 96 kHz: n samples of each band give 2n samples (docs/design/dts-xll-decoding.md, "Two frequency bands"). The
// specification does not give the filter (ETSI TS 102 114 calls it the final filter bank interpolation); its steps, constants and rounding are as observed in the
// output of FFmpeg, run as a program. It is a lattice of eight rotations, each as three lifting steps, with a delay between two of them on one branch; ahead of
// them four steps scale the bands by the square root of 2 and by its reciprocal. Nothing is carried from frame to frame.
internal static class XllBandJoin
{
    public const int HistoryLength = XllLentLayout.HistoryLength;

    // The products in units of 2^-23, rounded to the nearest with a tie up, or for three of them down.
    private static long Up(long factor, long value) => ((factor * value) + (1 << 22)) >> 23;

    private static long Down(long factor, long value) => ((factor * value) + (1 << 22) - 1) >> 23;

    private static void Rotate(ref long first, ref long second, long outer, long inner)
    {
        long x = first - Up(outer, second);
        long y = second + Up(inner, x);
        first = x - Up(outer, y);
        second = y;
    }

    // The last rotation, whose angle is taken from the other side.
    private static void RotateLast(ref long first, ref long second)
    {
        long x = first + Down(6791313, second);
        long y = Down(8204883, x) - second;
        first = y;
        second = x - Up(6791313, y);
    }

    // history is the decimator history of the channel's band 1, which the delays hold at the start: the first value is the one nearest the output. output holds twice
    // the samples of a band, and a sample outside the resolution one step beyond its range, limit being 1 << (resolution - 1): the caller counts and limits it.
    public static void Join(ReadOnlySpan<int> low, ReadOnlySpan<int> high, ReadOnlySpan<int> history, Span<int> output, int limit)
    {
        Span<long> delays = stackalloc long[HistoryLength];
        for (int i = 0; i < HistoryLength; i++)
        {
            delays[i] = history[i];
        }

        for (int t = 0; t < low.Length; t++)
        {
            long q = low[t] - Up(1737338, high[t]);
            long p = high[t] + Down(11863284, q);
            long second = q - Up(5931642, p);
            long first = p + second;
            Rotate(ref first, ref second, 20577, 41153);
            Pass(delays, 6, ref first);
            Rotate(ref first, ref second, -122631, -245210);
            Pass(delays, 5, ref first);
            Rotate(ref first, ref second, 393647, 785564);
            Pass(delays, 4, ref first);
            Rotate(ref first, ref second, -904476, -1788164);
            Pass(delays, 3, ref first);
            Rotate(ref first, ref second, 1696305, 3259333);
            Pass(delays, 2, ref first);
            Rotate(ref first, ref second, -2825313, -5074941);
            Pass(delays, 1, ref first);
            Rotate(ref first, ref second, 4430736, 6928550);
            Pass(delays, 0, ref first);
            RotateLast(ref first, ref second);
            output[2 * t] = (int)Math.Clamp(first, -limit - 1, limit);
            output[(2 * t) + 1] = (int)Math.Clamp(second, -limit - 1, limit);
        }
    }

    private static void Pass(Span<long> delays, int at, ref long value) => (delays[at], value) = (value, delays[at]);
}
