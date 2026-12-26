using System.Numerics;
using System.Runtime.CompilerServices;
using Tables = Encspect.Formats.MpegAudio.Decoding.Lossless.Mp3HdMappingTables;

namespace Encspect.Formats.MpegAudio.Decoding.Lossless;

// The mapping of the MP3 hybrid filter bank's lines of one channel to the lines of an MDCT over the whole band (the clean-room description; docs/design/mp3hd.md,
// "How a frame is decoded"). One call per granule; the lines of a granule reach the output of this and the four following calls. All sums wrap at 32 bits, products
// are 64-bit and every product is floored by itself.
internal sealed class Mp3HdMapping
{
    private const int Lines = 576;

    private int[] _b0 = new int[Lines];
    private int[] _b1 = new int[Lines];
    private int[] _b2 = new int[Lines];
    private int[] _q0 = new int[Lines];
    private int[] _q1 = new int[Lines];
    private int[] _q2 = new int[Lines];
    private int[] _q3 = new int[Lines];
    private readonly int[] _a = new int[Lines];
    private readonly int[] _f = new int[Lines];
    private readonly int[] _g = new int[Lines];
    private readonly int[] _x = new int[Lines];
    private readonly int[] _t = new int[Lines];

    // The block type of the call before.
    private int _previousType;

    // The length of each collection: the highest line that its contributions can touch, plus one.
    private int _length0;
    private int _length1;
    private int _length2;

    // y: the scaled lines, type: the block type (0 long, 1 start, 2 short, 3 stop), count: the number of coded lines. output receives the MDCT lines.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Map(ReadOnlySpan<int> y, int type, int count, Span<int> output)
    {
        Array.Clear(_b0);
        (_b0, _b1, _b2) = (_b1, _b2, _b0);
        int[] sum = _q0;
        (_q0, _q1, _q2, _q3) = (_q1, _q2, _q3, _q0);
        Span<int> finished = stackalloc int[Lines];
        sum.CopyTo(finished);
        Array.Clear(_q3);
        (_length0, _length1, _length2) = (_length1, _length2, 0);
        int previous = _previousType;
        _previousType = type;

        int n = count;
        if (type == 2)
        {
            n = Lines;
            while (n > 0 && y[n - 1] == 0)
            {
                n--;
            }

            n = Math.Max(n, 1);
        }

        Collect(y, type, n);
        Lengthen(type, n);

        // x is B0 with the sign of lines 18 to 35 of every 36 changed.
        Span<int> x = _x;
        _b0.CopyTo(x);
        for (int i = 18; i < Lines; i += 36)
        {
            for (int k = i; k < i + 18; k++)
            {
                x[k] = unchecked(-x[k]);
            }
        }

        // A collection of very few low lines ends at its length: above it x is zero, and its line takes part in the middle step only. It is so only for a length of
        // 9 or 10, which granules of short blocks with a last line below 8 among granules as short give; any longer collection is worked on in all 576 lines.
        bool isCut = _length0 is 9 or 10;
        int edge = 0;
        if (isCut)
        {
            edge = x[_length0];
            x[_length0..].Clear();
        }

        Span<int> t = _t;
        bool isShortSlope = previous >= 2;
        Scale(isShortSlope ? Tables.WB : Tables.WA, x, t);
        if (isShortSlope)
        {
            Fir(Tables.H29, false, true, t, finished, 1);
            Fir(Tables.H28, false, false, t, finished, 1);
        }
        else
        {
            Fir(Tables.H57, false, true, t, finished, 1);
            Half(t, finished);
        }

        if (isCut)
        {
            x[_length0] = edge;
        }

        Middle(x, previous, isCut ? _length0 : Lines - 1);
        if (isCut)
        {
            x[_length0] = 0;
        }

        Last(x, previous, t);
        Direct(y, type);

        for (int i = 0; i < Lines; i++)
        {
            int v = finished[i];
            output[i] = unchecked(v + 256 + (v >> 31)) >> 9;
        }
    }

    // The contributions of this granule to the three collections' lengths (the description's len_A, len_B, len_C and len_C2).
    private void Lengthen(int type, int n)
    {
        int a = n <= 8 ? 9 : n >= 567 ? n : 27 + (18 * ((n - 9) / 18));
        int first = a, second = a, third = a;
        if (type == 0)
        {
            second = n <= 9 ? 9 : n == 10 ? 10 : n >= 567 ? n : Math.Max(n, 7 + (18 * ((n - 9 + 17) / 18)));
        }
        else if (type == 2)
        {
            first = second = n <= 8 ? 18 : n >= 549 ? Lines : 36 + (18 * ((n - 9) / 18));
            third = n <= 8 ? 9 : first;
        }

        _length0 = Math.Max(_length0, first);
        _length1 = Math.Max(_length1, second);
        _length2 = Math.Max(_length2, third);
    }

    private static int Mul(int coefficient, int x) => (int)(((long)coefficient * x) >> 16);

    private void Collect(ReadOnlySpan<int> y, int type, int n)
    {
        if (type != 2)
        {
            Array.Clear(_a);
            Array.Clear(_f);
            Array.Clear(_g);
            Blocks18(Tables.A, y, n, _a);
            Half576(y, n);
        }

        switch (type)
        {
            case 0:
            case 1:
            case 3:
                if (type == 3)
                {
                    Blocks18(Tables.S0Stop, y, n, _b0);
                    Low(Tables.S0StopLow, 10, 3, y, _b0);
                }
                else
                {
                    Low(Tables.S0Low01, 10, 1, y, _b0);
                    Add(_f, _a, 1, _b0);
                }

                Low(Tables.S1Low, 10, 1, y, _b1);
                for (int i = 0; i < Lines; i++)
                {
                    _b1[i] = unchecked(_b1[i] + y[i] + _g[i]);
                }

                if (type == 1)
                {
                    Blocks18(Tables.S1Start, y, n, _b1);
                    Low(Tables.S1StartLow, 10, 3, y, _b1);
                    Blocks18(Tables.S2Start, y, n, _b2);
                    Low(Tables.S2StartLow, 10, 3, y, _b2);
                    break;
                }

                if (type == 3)
                {
                    Blocks18(Tables.S1Stop, y, n, _b1);
                    Low(Tables.S1StopLow, 10, 3, y, _b1);
                }

                Low(Tables.S2Low03, 10, 1, y, _b2);
                Add(_f, _a, -1, _b2);
                break;
            default:
                ShortBlocks(Tables.S0Short, 6, 0, y, n, _b0);
                Low(Tables.S0ShortLow, 10, 2, y, _b0);
                ShortBlocks(Tables.S1Short, 18, 0, y, n, _b1);
                Low(Tables.S1ShortLow, 10, 0, y, _b1);
                ShortBlocks(Tables.S2Short, 6, 2, y, n, _b2);
                Low(Tables.S2ShortLow, 10, 2, y, _b2);
                break;
        }
    }

    private static void Add(int[] f, int[] a, int sign, int[] to)
    {
        for (int i = 0; i < Lines; i++)
        {
            to[i] = unchecked(to[i] + f[i] + (sign * a[i]));
        }
    }

    private static void Blocks18(ReadOnlySpan<short> matrix, ReadOnlySpan<int> y, int n, int[] to)
    {
        if (n < 9)
        {
            return;
        }

        for (int v = 9; v <= Math.Min(n, 558); v += 18)
        {
            for (int r = 0; r < 18; r++)
            {
                int sum = 0;
                for (int c = 0; c < 18; c++)
                {
                    sum = unchecked(sum + Mul(matrix[(r * 18) + c], y[v + c]));
                }

                to[v + r] = unchecked(to[v + r] + (2 * sum));
            }
        }
    }

    // 36 rows, added to lines v-9 to v+26. Of 18 columns they are y[v..v+17], of 6 columns y[v+w], y[v+w+3], ...
    private static void ShortBlocks(ReadOnlySpan<short> matrix, int columns, int w, ReadOnlySpan<int> y, int n, int[] to)
    {
        if (n < 9)
        {
            return;
        }

        int step = columns == 18 ? 1 : 3;
        for (int v = 9; v <= Math.Min(n, 558); v += 18)
        {
            for (int r = 0; r < 36 && v - 9 + r < Lines; r++)
            {
                int sum = 0;
                for (int c = 0; c < columns; c++)
                {
                    int at = v + (columns == 18 ? 0 : w) + (step * c);
                    if (at < Lines)
                    {
                        sum = unchecked(sum + Mul(matrix[(r * columns) + c], y[at]));
                    }
                }

                to[v - 9 + r] = unchecked(to[v - 9 + r] + (2 * sum));
            }
        }
    }

    // Added to the lowest lines: the product with y[0..columns-1], each term shifted down by shift.
    private static void Low(ReadOnlySpan<short> matrix, int columns, int shift, ReadOnlySpan<int> y, int[] to)
    {
        for (int r = 0; r < matrix.Length / columns; r++)
        {
            int sum = 0;
            for (int c = 0; c < columns; c++)
            {
                sum = unchecked(sum + (Mul(matrix[(r * columns) + c], y[c]) >> shift));
            }

            to[r] = unchecked(to[r] + (2 * sum));
        }
    }

    // The parts F and G of the description, over the blocks of 36 lines that start every 18 lines.
    private void Half576(ReadOnlySpan<int> y, int n)
    {
        ReadOnlySpan<short> b = Tables.B;
        ReadOnlySpan<short> g = Tables.S1Alias;
        Span<int> q = stackalloc int[36];
        for (int p = 0; p + 9 < Math.Min(n, 567); p += 18)
        {
            q.Clear();
            y.Slice(p, Math.Min(36, Lines - p)).CopyTo(q);
            for (int j = 0; j < 6; j++)
            {
                (int low, int high) = (10 + j, 25 - j);
                Put(_f, p + low, Mul(b[2 + (2 * j)], q[high]));
                Put(_f, p + high, Mul(b[3 + (2 * j)], q[low]));
            }

            Put(_f, p + 16, unchecked(Mul(b[0], q[16]) + Mul(b[14], q[19])));
            Put(_f, p + 19, unchecked(Mul(b[0], q[19]) + Mul(b[15], q[16])));
            Put(_f, p + 17, unchecked(Mul(b[1], q[17]) + Mul(b[16], q[18])));
            Put(_f, p + 18, unchecked(Mul(b[1], q[18]) + Mul(b[17], q[17])));
            if (n <= 10)
            {
                continue;
            }

            for (int j = 0; j < 3; j++)
            {
                (int low, int high) = (11 + j, 24 - j);
                Put(_g, p + low, Mul(g[4 + (2 * j)], q[high]));
                Put(_g, p + high, Mul(g[5 + (2 * j)], q[low]));
            }

            for (int j = 0; j < 4; j++)
            {
                (int low, int high) = (14 + j, 21 - j);
                Put(_g, p + low, unchecked(Mul(g[10 + (2 * j)], q[high]) + Mul(g[j], q[low])));
                Put(_g, p + high, unchecked(Mul(g[j], q[high]) + Mul(g[11 + (2 * j)], q[low])));
            }
        }
    }

    // Adds twice the value to a line, if there is such a line.
    private static void Put(int[] to, int line, int value)
    {
        if (line < Lines)
        {
            to[line] = unchecked(to[line] + (2 * value));
        }
    }

    private static void Scale(ReadOnlySpan<short> window, ReadOnlySpan<int> x, Span<int> t)
    {
        for (int i = 0; i < Lines; i++)
        {
            t[i] = unchecked(2 * Mul(window[i], x[i]));
        }
    }

    // A symmetric filter whose half h ends with its center: odd lengths tap the even distances, even lengths the odd ones. negates the coefficients before the products.
    private static void Fir(ReadOnlySpan<short> h, bool isNegated, bool isOdd, ReadOnlySpan<int> t, Span<int> to, int sign)
    {
        int last = h.Length - 1;
        Span<int> coefficients = stackalloc int[16];
        for (int d = 0; d <= last; d++)
        {
            coefficients[d] = isNegated ? -h[last - d] : h[last - d];
        }

        for (int i = 0; i < Lines; i++)
        {
            int sum = isOdd ? Mul(coefficients[0], t[i]) : 0;
            for (int d = isOdd ? 1 : 0; d <= last; d++)
            {
                int offset = isOdd ? 2 * d : (2 * d) + 1;
                int pair = unchecked((i >= offset ? t[i - offset] : 0) + (i + offset < Lines ? t[i + offset] : 0));
                sum = unchecked(sum + Mul(coefficients[d], pair));
            }

            to[i] = unchecked(to[i] + (sign * 2 * sum));
        }
    }

    // HALF(t)[i] = 2 floor((t[i-1] + t[i+1]) / 4), added.
    private static void Half(ReadOnlySpan<int> t, Span<int> to)
    {
        for (int i = 0; i < Lines; i++)
        {
            int pair = unchecked((i > 0 ? t[i - 1] : 0) + (i + 1 < Lines ? t[i + 1] : 0));
            to[i] = unchecked(to[i] + (2 * (pair >> 2)));
        }
    }

    // last is the highest line that the middle step's own terms reach; the antisymmetric filter's results are kept in all lines.
    private void Middle(ReadOnlySpan<int> x, int previous, int last)
    {
        ReadOnlySpan<short> diagonal = Tables.MD;
        ReadOnlySpan<short> below = Tables.ML;
        ReadOnlySpan<short> above = Tables.MU;
        for (int i = 0; i <= last; i++)
        {
            int sum = Mul(diagonal[i], x[i]) >> 1;
            if (i > 0)
            {
                sum = unchecked(sum + (Mul(below[i - 1], x[i - 1]) >> 1));
            }

            if (i + 1 < Lines)
            {
                sum = unchecked(sum + (Mul(above[i], x[i + 1]) >> 1));
            }

            _q0[i] = unchecked(_q0[i] + x[i] + (2 * sum));
        }

        if (previous == 0)
        {
            return;
        }

        Span<int> t = stackalloc int[Lines];
        Scale(Tables.WC, x, t);
        ReadOnlySpan<short> h = Tables.H15;
        Span<int> coefficients = stackalloc int[8];
        coefficients.Clear();
        int center = 0;
        for (int d = 1; d <= 7; d++)
        {
            coefficients[d] = previous switch
            {
                1 => h[7 - d],
                3 => ((7 - d) & 1) != 0 ? -h[7 - d] : h[7 - d],
                _ => (d & 1) != 0 ? 2 * h[7 - d] : 0,
            };
        }

        center = previous switch
        {
            1 => h[7],
            3 => -h[7],
            _ => 0,
        };

        for (int i = 0; i < Lines; i++)
        {
            int sum = unchecked(2 * Mul(center, t[i]));
            for (int d = 1; d <= 7; d++)
            {
                int c = coefficients[d];
                if (c == 0)
                {
                    continue;
                }

                // At the edges only one side is there: below d nothing is subtracted, above 576-d the sign follows the floor.
                int term = i < d ? Mul(c, t[i + d])
                    : i >= Lines - d ? unchecked(-Mul(c, t[i - d]))
                    : Mul(c, unchecked(t[i + d] - t[i - d]));
                sum = unchecked(sum + (2 * term));
            }

            _q0[i] = unchecked(_q0[i] + sum);
        }
    }

    private void Last(ReadOnlySpan<int> x, int previous, Span<int> t)
    {
        switch (previous)
        {
            case 0:
                Half(t, _q1);
                Fir(Tables.H57, false, true, t, _q1, -1);
                break;
            case 2:
                Fir(Tables.H28, false, false, t, _q1, 1);
                Fir(Tables.H29, false, true, t, _q1, -1);
                break;
            case 1:
                Scale(Tables.WB, x, t);
                Fir(Tables.H29, true, true, t, _q1, 1);
                Fir(Tables.H28, false, false, t, _q1, 1);
                break;
            default:
                Scale(Tables.WA, x, t);
                Fir(Tables.H57, true, true, t, _q1, 1);
                Half(t, _q1);
                break;
        }
    }

    // TRI: the line itself and its two neighbors, each times its own list; diagonal may be empty.
    private static void Tri(ReadOnlySpan<short> diagonal, ReadOnlySpan<short> below, ReadOnlySpan<short> above, ReadOnlySpan<int> y, int[] to)
    {
        for (int i = 0; i < Lines; i++)
        {
            int sum = diagonal.IsEmpty ? 0 : Mul(diagonal[i], y[i]);
            if (i > 0)
            {
                sum = unchecked(sum + Mul(below[i - 1], y[i - 1]));
            }

            if (i + 1 < Lines)
            {
                sum = unchecked(sum + Mul(above[i], y[i + 1]));
            }

            to[i] = unchecked(to[i] + (2 * sum));
        }
    }

    private void Direct(ReadOnlySpan<int> y, int type)
    {
        switch (type)
        {
            case 0:
            case 1:
                Tri(Tables.C0D, Tables.C0L, Tables.C0U, y, _q0);
                Low(Tables.C0Low01, 10, 0, y, _q0);
                break;
            case 2:
                Low(Tables.C0Low2, 10, 0, y, _q0);
                break;
            default:
                Low(Tables.C0Low3, 10, 0, y, _q0);
                break;
        }

        switch (type)
        {
            case 0:
                Tri(default, Tables.C1L, Tables.C1U, y, _q1);
                Low(Tables.C1Low0, 6, 0, y, _q1);
                break;
            case 1:
                Low(Tables.C1Low1, 8, 0, y, _q1);
                break;
            case 2:
                Low(Tables.C1Low2, 8, 0, y, _q1);
                break;
            default:
                Low(Tables.C1Low3, 8, 0, y, _q1);
                break;
        }

        switch (type)
        {
            case 0:
            case 3:
                Tri(Tables.C2D, Tables.C2L, Tables.C2U, y, _q2);
                Low(Tables.C2Low03, 10, 0, y, _q2);
                break;
            case 1:
                Low(Tables.C2Low1, 10, 0, y, _q2);
                break;
            default:
                Low(Tables.C2Low2, 10, 0, y, _q2);
                break;
        }

        if (type == 0)
        {
            Low(Tables.C3Low0, 8, 0, y, _q3);
        }
    }
}
