using System.Runtime.CompilerServices;

namespace Encspect.Formats.Dts.Decoding.Lossless;

// The two synthesis filter banks of the integer core (docs/design/dts-xll-core.md, sections 5 and 6): the transform of one slot of 32 subbands into the vectors D and E,
// and the filter over the last 16 of them. 32 subbands give 32 samples a slot (D.8), 64 (the upper 32 zero) give 64 (D.9). The history holds 16 slots of D then E, the
// newest at the slot index given, the one r slots before it at index + r. As in C.3.6, the sum over the odd taps for a slot is formed with the filter of the slot
// before it and carried (the two differ only where FILTS changes between frames).
internal static class IntegerSynthesis
{
    public const int Slots = 16;

    // Where the sum of the magnitudes of a slot's subbands is above this, the transform runs on the samples divided by 4 (C.3.6 does not say it).
    private const long LoudSum = 1 << 22;

    public static long R(long x, int shift) => shift == 0 ? x : (x + (1L << (shift - 1))) >> shift;

    public static int Clip24(long x) => (int)Math.Clamp(x, -(1L << 23), (1L << 23) - 1);

    public static long Sum(ReadOnlySpan<int> values)
    {
        long sum = 0;
        foreach (int value in values)
        {
            sum += Math.Abs((long)value);
        }

        return sum;
    }

    // One slot: the subbands (32) to samples of 32 or 64, by the length of output, over the history of 16 slots of that length and the taps of D.8 or D.9.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Run(ReadOnlySpan<int> subbands, Span<int> history, Span<long> carried, int slot, ReadOnlySpan<int> taps, Span<int> output)
    {
        int n = output.Length;
        bool isWide = n == 64;
        bool isLoud = Sum(subbands) > LoudSum;
        Span<int> x = stackalloc int[64];
        x.Clear();
        for (int i = 0; i < subbands.Length; i++)
        {
            x[i] = isLoud ? (int)R(subbands[i], 2) : subbands[i];
        }

        Span<int> a = stackalloc int[32];
        Span<int> b = stackalloc int[32];
        Span<int> t = stackalloc int[64];
        Split(x[..n], a[..(n / 2)], b[..(n / 2)]);
        Span<int> first = stackalloc int[32];
        Span<int> second = stackalloc int[32];
        if (isWide)
        {
            A32(a, first);
            B32(b, second);
            Merge(first, second, CoreTables.Merge64, t);
        }
        else
        {
            A16(a[..16], false, first[..16]);
            B16(b[..16], true, second[..16]);
            Merge(first[..16], second[..16], CoreTables.Merge32Core, t[..32]);
        }

        if (isLoud)
        {
            for (int k = 0; k < n; k++)
            {
                t[k] = Clip24(4L * t[k]);
            }
        }

        Span<int> d = history.Slice(slot * 2 * n, n);
        Span<int> e = history.Slice((slot * 2 * n) + n, n);
        for (int i = 0; i < n / 2; i++)
        {
            d[i] = Clip24((long)t[i] - t[n - 1 - i]);
            d[n - 1 - i] = -d[i];
            e[i] = -Clip24((long)t[i] + t[n - 1 - i]);
            e[n - 1 - i] = e[i];
        }

        Filter(history, carried, slot, taps, output);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Filter(ReadOnlySpan<int> history, Span<long> carried, int slot, ReadOnlySpan<int> taps, Span<int> output)
    {
        int n = output.Length;
        // Units of 2^-21 for D.8's taps, 2^-20 for D.9's.
        int shift = n == 64 ? 20 : 21;
        for (int i = 0; i < n; i++)
        {
            long even = 0;
            for (int r = 0; r < Slots; r += 2)
            {
                even += (long)taps[(n * r) + i] * history[(((slot + r) % Slots) * 2 * n) + i];
            }

            output[i] = Clip24(R(even, shift) + R(carried[i], shift));
            long odd = 0;
            for (int r = 1; r < Slots; r += 2)
            {
                // The next slot's r is this slot's r - 1.
                odd += (long)taps[(n * r) + i] * history[(((slot + r - 1) % Slots) * 2 * n) + n + i];
            }

            carried[i] = odd;
        }
    }

    // a[i] = x[2i] + x[2i + 1], b[i] = x[2i] + x[2i - 1] with x[-1] = 0, both clipped.
    private static void Split(ReadOnlySpan<int> x, Span<int> a, Span<int> b)
    {
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = Clip24((long)x[2 * i] + x[(2 * i) + 1]);
            b[i] = Clip24((long)x[2 * i] + (i == 0 ? 0 : x[(2 * i) - 1]));
        }
    }

    // y of N from two halves a and b of N / 2. The product with the factor is clipped, or where clipsSums is set the sum before it instead.
    private static void Merge(ReadOnlySpan<int> a, ReadOnlySpan<int> b, CoreTables.Factor[] f, Span<int> y, bool clipsSums = false)
    {
        int n = y.Length;
        for (int k = 0; k < n / 2; k++)
        {
            y[k] = Scaled((long)a[k] + b[k], f[k], clipsSums);
            y[n - 1 - k] = Scaled((long)b[k] - a[k], f[n - 1 - k], clipsSums);
        }
    }

    private static int Scaled(long sum, CoreTables.Factor f, bool clipsSum) => clipsSum ? (int)R(Clip24(sum) * (long)f.Value, f.Shift) : Clip24(R(sum * f.Value, f.Shift));

    private static void Mirror(ReadOnlySpan<int> p, ReadOnlySpan<int> q, Span<int> y)
    {
        int n = y.Length;
        for (int k = 0; k < n / 2; k++)
        {
            y[k] = Clip24((long)p[k] + q[k]);
            y[n - 1 - k] = Clip24((long)p[k] - q[k]);
        }
    }

    private static void Direct(ReadOnlySpan<int> x, int[] cosines, Span<int> y)
    {
        for (int k = 0; k < 8; k++)
        {
            long sum = 0;
            for (int i = 0; i < 8; i++)
            {
                sum += (long)x[i] * cosines[(k * 8) + i];
            }

            y[k] = Clip24(R(sum, 23));
        }
    }

    private static void Halved(ReadOnlySpan<int> x, Span<int> y)
    {
        Span<int> a = stackalloc int[4];
        Span<int> b = stackalloc int[4];
        Split(x, a, b);
        CoreTables.Factor[] f = CoreTables.Halved8;
        for (int k = 0; k < 4; k++)
        {
            long p = 0;
            long q = 0;
            for (int i = 0; i < 4; i++)
            {
                p += (long)a[i] * CoreTables.HalvedA4[(k * 4) + i];
                q += (long)b[i] * CoreTables.HalvedB4[(k * 4) + i];
            }

            y[k] = (int)R((long)Clip24(R(p + q, 23)) * f[k].Value, f[k].Shift);
            y[7 - k] = (int)R((long)Clip24(R(q - p, 23)) * f[7 - k].Value, f[7 - k].Shift);
        }
    }

    // A transform of 8 as the leaf of the transforms of 16: direct, or halved.
    private static void Leaf(ReadOnlySpan<int> x, bool isHalved, Span<int> y)
    {
        if (isHalved)
        {
            Halved(x, y);
        }
        else
        {
            Direct(x, CoreTables.DirectA8, y);
        }
    }

    private static void A16(ReadOnlySpan<int> x, bool isHalved, Span<int> y)
    {
        Span<int> a = stackalloc int[8];
        Span<int> b = stackalloc int[8];
        Span<int> first = stackalloc int[8];
        Span<int> second = stackalloc int[8];
        Split(x, a, b);
        Leaf(a, isHalved, first);
        Direct(b, CoreTables.DirectB8, second);
        Merge(first, second, CoreTables.Merge16, y, clipsSums: isHalved);
    }

    private static void B16(ReadOnlySpan<int> x, bool isHalved, Span<int> y)
    {
        Span<int> even = stackalloc int[8];
        Span<int> odd = stackalloc int[8];
        Span<int> p = stackalloc int[8];
        Span<int> q = stackalloc int[8];
        Unzip(x, even, odd);
        Direct(even, CoreTables.DirectB8, p);
        Leaf(odd, isHalved, q);
        Mirror(p, q, y);
    }

    private static void A32(ReadOnlySpan<int> x, Span<int> y)
    {
        Span<int> a = stackalloc int[16];
        Span<int> b = stackalloc int[16];
        Span<int> first = stackalloc int[16];
        Span<int> second = stackalloc int[16];
        Split(x, a, b);
        A16(a, false, first);
        B16(b, true, second);
        Merge(first, second, CoreTables.Merge32Wide, y);
    }

    private static void B32(ReadOnlySpan<int> x, Span<int> y)
    {
        Span<int> even = stackalloc int[16];
        Span<int> odd = stackalloc int[16];
        Span<int> p = stackalloc int[16];
        Span<int> q = stackalloc int[16];
        Unzip(x, even, odd);
        B16(even, true, p);
        A16(odd, true, q);
        Mirror(p, q, y);
    }

    private static void Unzip(ReadOnlySpan<int> x, Span<int> even, Span<int> odd)
    {
        for (int i = 0; i < even.Length; i++)
        {
            even[i] = x[2 * i];
            odd[i] = x[(2 * i) + 1];
        }
    }
}
