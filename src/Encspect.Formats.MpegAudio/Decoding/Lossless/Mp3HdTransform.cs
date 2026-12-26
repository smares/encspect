using System.Numerics;
using System.Runtime.CompilerServices;
using Tables = Encspect.Formats.MpegAudio.Decoding.Lossless.Mp3HdTransformTables;

namespace Encspect.Formats.MpegAudio.Decoding.Lossless;

// The inverse integer MDCT of 576 lines of one channel, a chain of lifting steps around a DCT-IV of 288 points (the clean-room description). Its overlap is 288
// values; one instance holds them. Every rounding is normative, sums wrap at 32 bits and products are 64-bit.
internal sealed class Mp3HdTransform
{
    private const int Half = 288;
    private const int SqrtHalf = 0x5A82797F;
    private const int SqrtEightNinths = 0x78ADF777;
    private const int MinusSqrtThreeQuarters = -0x6ED9EB7F;

    private readonly int[] _overlap = new int[Half];
    private readonly int[] _p = new int[Half];
    private readonly int[] _q = new int[Half];
    private readonly int[] _z = new int[2 * Half];
    private readonly int[] _a = new int[2 * Half];
    private readonly Dct _dct = new();

    // lines: the MDCT lines. output receives the 576 samples. shortSlope: the block type two granules before is short or stop. noisy and previousNoisy are the noise flags
    // of this granule and of the one before that had a residual, which round with an error feedback.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Inverse(ReadOnlySpan<int> lines, bool shortSlope, bool noisy, bool previousNoisy, Span<int> output)
    {
        Span<int> p = _p;
        Span<int> q = _q;
        lines[..Half].CopyTo(p);
        for (int i = 0; i < Half; i++)
        {
            q[i] = unchecked(-lines[Half + i]);
        }

        for (int i = 0; i < Half; i++)
        {
            p[i] = unchecked(p[i] - Half1(MulHigh(Tables.T576[i], 4 * q[Half - 1 - i])));
        }

        for (int i = 0; i < Half; i++)
        {
            q[Half - 1 - i] = unchecked(q[Half - 1 - i] - Half1(MulHigh(Tables.S576[i], 4 * p[i])));
        }

        (int[] d, int r) = _dct.Run(q);
        for (int i = 0; i < Half; i++)
        {
            p[i] = unchecked(p[i] - (((d[i] >> r) + MulHigh(Tables.T576[i], 4 * q[Half - 1 - i]) + 1) >> 1));
        }

        (d, r) = _dct.Run(p);
        for (int i = 0; i < Half; i++)
        {
            q[i] = unchecked(q[i] + Round(d[i], r));
        }

        (d, r) = _dct.Run(q);
        int s = r <= 5 ? r + 1 : 6;
        int carry = 0;
        for (int i = 0; i < Half; i++)
        {
            int t = r <= 5 ? unchecked(d[i] - (q[i] << r)) : unchecked((d[i] >> (r - 5)) - (32 * q[i]));
            if (noisy)
            {
                int v = unchecked(t + carry);
                int e = Round(v, s);
                p[i] = unchecked(p[i] - e);
                carry = unchecked((e << s) - v);
            }
            else
            {
                p[i] = unchecked(p[i] - Round(t, s));
            }
        }

        Span<int> z = _z;
        for (int i = 0; i < Half; i++)
        {
            q[i] = unchecked(q[i] - p[i]);
            z[2 * i] = p[i];
            z[(2 * i) + 1] = q[i];
        }

        for (int i = 0; i < z.Length; i += 4)
        {
            (z[i + 2], z[i + 3]) = (z[i + 3], z[i + 2]);
        }

        z.Reverse();
        for (int i = 0; i < z.Length; i++)
        {
            z[i] = unchecked(-z[i]);
        }

        Span<int> a = _a;
        _overlap.CopyTo(a);
        z[..Half].CopyTo(a[Half..]);
        z[Half..].CopyTo(_overlap);
        if (shortSlope)
        {
            Window(a.Slice(192, 192), Tables.T192, Tables.S192, previousNoisy);
        }
        else
        {
            Window(a, Tables.T576, Tables.S576, previousNoisy);
        }

        a.CopyTo(output);
    }

    private static int MulHigh(int a, int b) => (int)(((long)a * b) >> 32);

    // Rounded to the nearest of v / 2^s, halves up.
    private static int Round(int v, int s) => unchecked((v >> (s - 1)) + 1) >> 1;

    // floor((v + 1) / 2)
    private static int Half1(int v) => unchecked(v + 1) >> 1;

    private static void Window(Span<int> a, ReadOnlySpan<int> tangents, ReadOnlySpan<int> sines, bool noisy)
    {
        int half = a.Length / 2;
        Lift(a, tangents, half, toLow: true, noisy);
        Lift(a, sines, half, toLow: false, noisy);
        Lift(a, tangents, half, toLow: true, noisy);
    }

    // lo[i] is a[i], hi[i] is a[N-1-i]: one of them gains the rounded product of the table with the other.
    private static void Lift(Span<int> a, ReadOnlySpan<int> table, int half, bool toLow, bool noisy)
    {
        int carry = 0;
        for (int i = 0; i < half; i++)
        {
            int low = i;
            int high = a.Length - 1 - i;
            int product = MulHigh(table[i], unchecked(128 * a[toLow ? high : low]));
            int e;
            if (noisy)
            {
                int v = unchecked(product + carry);
                e = Round(v, 6);
                carry = unchecked((64 * e) - v);
            }
            else
            {
                e = Round(product, 6);
            }

            ref int to = ref a[toLow ? low : high];
            to = unchecked(to + e);
        }
    }

    // DCT-IV of 288 integers as a result d and a shift r with d / 2^r the transform.
    private sealed class Dct
    {
        private readonly int[] _u = new int[Half];
        private readonly int[] _w = new int[Half];
        private readonly int[] _y = new int[Half];
        private readonly int[] _d = new int[Half];
        private readonly Complex2[] _x = new Complex2[9 * 16];

        private readonly record struct Complex2(int Re, int Im);

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public (int[] Result, int Shift) Run(ReadOnlySpan<int> input)
        {
            if (!input.ContainsAnyExcept(0))
            {
                Array.Clear(_d);
                return (_d, 8);
            }

            // Lines of only 0 and -1 have no magnitude bit and are not shifted at all, before the transform or after its FFT.
            int any = Magnitude(input);
            int z = any == 0 ? 0 : Math.Clamp(BitOperations.LeadingZeroCount((uint)any) - 2, 0, 15);
            Span<int> u = _u;
            for (int i = 0; i < Half; i++)
            {
                u[i] = input[i] << z;
            }

            PreRotate(u, _w);
            Fft(_w, _y);
            int after = Magnitude(_y);
            int z2 = after == 0 ? 0 : Math.Min(BitOperations.LeadingZeroCount((uint)after) - 1, 15);

            // A block scale below 1 makes the shifts that follow take their counts mod 32, as C# does. For lines of only 0 and -1, which quiet audio has, that is
            // the lossless way; reached by large values it gives no meaningful audio, and the granule is refused.
            int r = z + z2 - 6;
            if (r < 1 && any != 0)
            {
                throw new InvalidDataException("A granule's values are larger than the transform takes.");
            }

            for (int i = 0; i < Half; i++)
            {
                _y[i] = MulHigh(_y[i] << z2, SqrtEightNinths);
            }

            PostRotate(_y, _d);
            return (_d, r);
        }

        private static int Magnitude(ReadOnlySpan<int> values)
        {
            int any = 0;
            foreach (int v in values)
            {
                any |= v ^ (v >> 31);
            }

            return any;
        }

        private static int G(int a, int b) => unchecked(2 * MulHigh(a, b));

        private static void PreRotate(ReadOnlySpan<int> u, Span<int> w)
        {
            unchecked
            {
                for (int j = 0; j < 144; j += 2)
                {
                    int a = u[j];
                    int b = u[Half - 1 - j];
                    int h = b + G(-Tables.PreT[j], a);
                    int re = a + G(Tables.PreS[j], h);
                    w[j] = re;
                    w[j + 1] = h + G(-Tables.PreT[j], re);
                    a = u[j + 1];
                    b = -u[Half - 2 - j];
                    h = a + G(-Tables.PreT[j + 1], b);
                    int im = b + G(Tables.PreS[j + 1], h);
                    w[Half - 2 - j] = h + G(-Tables.PreT[j + 1], im);
                    w[Half - 1 - j] = im;
                }
            }
        }

        private static Complex2 Add(Complex2 a, Complex2 b) => unchecked(new Complex2(a.Re + b.Re, a.Im + b.Im));

        private static Complex2 Subtract(Complex2 a, Complex2 b) => unchecked(new Complex2(a.Re - b.Re, a.Im - b.Im));

        private static Complex2 Shift(Complex2 a, int bits) => new(a.Re >> bits, a.Im >> bits);

        // A turn by the angle of (c, s), downward, with a factor of one half.
        private static Complex2 Rotate(Complex2 v, int c, int s) => unchecked(new Complex2(MulHigh(v.Re, c) + MulHigh(v.Im, s), MulHigh(v.Im, c) - MulHigh(v.Re, s)));

        private static (Complex2 R0, Complex2 R1, Complex2 R2) Butterfly3(Complex2 u, Complex2 v, Complex2 w, Complex2 vh, Complex2 wh)
        {
            unchecked
            {
                Complex2 t = Add(v, w);
                Complex2 p = Subtract(u, Shift(t, 1));
                int er = (MulHigh(vh.Im, MinusSqrtThreeQuarters) - MulHigh(wh.Im, MinusSqrtThreeQuarters)) >> 1;
                int ei = (MulHigh(vh.Re, MinusSqrtThreeQuarters) - MulHigh(wh.Re, MinusSqrtThreeQuarters)) >> 1;
                return (Add(u, t), new Complex2(p.Re - er, p.Im + ei), new Complex2(p.Re + er, p.Im - ei));
            }
        }

        // 144 complex points: 16 of 9, twiddles, 9 of 16.
        private void Fft(ReadOnlySpan<int> z, Span<int> y)
        {
            Span<Complex2> v = stackalloc Complex2[9];
            Span<Complex2> g = stackalloc Complex2[9];
            Span<Complex2> x = stackalloc Complex2[9];
            Span<Complex2> half = stackalloc Complex2[16];
            for (int m = 0; m < 16; m++)
            {
                for (int a = 0; a < 9; a++)
                {
                    int at = (16 * a) + m;
                    v[a] = new Complex2(z[2 * at], z[(2 * at) + 1]);
                }

                for (int q = 0; q < 3; q++)
                {
                    (g[3 * q], g[(3 * q) + 1], g[(3 * q) + 2]) = Butterfly3(Shift(v[q], 2), Shift(v[q + 3], 2), Shift(v[q + 6], 2), v[q + 3], v[q + 6]);
                }

                for (int i = 0; i < 3; i++)
                {
                    g[i] = Shift(g[i], 3);
                }

                (x[0], x[3], x[6]) = Butterfly3(g[0], Shift(g[3], 3), Shift(g[6], 3), Shift(g[3], 1), Shift(g[6], 1));
                Complex2 b = Rotate(g[4], 0x620DBE8A, 0x5246DD48);
                Complex2 c = Rotate(g[7], 0x163A1A7E, 0x7E0E2E31);
                (x[1], x[4], x[7]) = Butterfly3(g[1], Shift(b, 2), Shift(c, 2), b, c);
                b = Rotate(g[5], 0x163A1A7E, 0x7E0E2E31);
                c = Rotate(g[8], unchecked((int)0x87B826F8), 0x2BC750E9);
                (x[2], x[5], x[8]) = Butterfly3(g[2], Shift(b, 2), Shift(c, 2), b, c);
                for (int k = 0; k < 9; k++)
                {
                    _x[(16 * k) + m] = k == 0 || m == 0 ? Shift(x[k], 1) : Rotate(x[k], Tables.Twiddles[(16 * (m - 1)) + (2 * (k - 1))], Tables.Twiddles[(16 * (m - 1)) + (2 * (k - 1)) + 1]);
                }
            }

            Span<Complex2> w = stackalloc Complex2[16];
            for (int k = 0; k < 9; k++)
            {
                ReadOnlySpan<Complex2> from = _x.AsSpan(16 * k, 16);
                for (int group = 0; group < 4; group++)
                {
                    int m0 = group switch { 0 => 0, 1 => 2, 2 => 1, _ => 3 };
                    Complex2 first = Add(from[m0], from[m0 + 8]);
                    Complex2 b = Subtract(from[m0], from[m0 + 8]);
                    Complex2 second = Add(from[m0 + 4], from[m0 + 12]);
                    Complex2 f = Subtract(from[m0 + 4], from[m0 + 12]);
                    unchecked
                    {
                        w[4 * group] = Add(first, second);
                        w[(4 * group) + 1] = new Complex2(b.Re + f.Im, b.Im - f.Re);
                        w[(4 * group) + 2] = Subtract(first, second);
                        w[(4 * group) + 3] = new Complex2(b.Re - f.Im, b.Im + f.Re);
                    }
                }

                for (int size = 8; size <= 16; size *= 2)
                {
                    int h = size / 2;
                    for (int block = 0; block < 16; block += size)
                    {
                        for (int j = 0; j < size / 4; j++)
                        {
                            int s = Tables.Sin16[32 * j / size];
                            int c = Tables.Sin16[8 - (32 * j / size)];
                            int at = block + j;
                            Complex2 t = Rotate(w[at + h], c, s);
                            Complex2 u = Shift(w[at], 1);
                            w[at] = Add(u, t);
                            w[at + h] = Subtract(u, t);
                            at += h / 2;
                            t = Rotate(w[at + h], c, s);
                            u = Shift(w[at], 1);
                            unchecked
                            {
                                w[at] = new Complex2(u.Re + t.Im, u.Im - t.Re);
                                w[at + h] = new Complex2(u.Re - t.Im, u.Im + t.Re);
                            }
                        }
                    }
                }

                for (int m = 0; m < 16; m++)
                {
                    int n = (9 * m) + k;
                    y[2 * n] = w[m].Re;
                    y[(2 * n) + 1] = w[m].Im;
                }
            }
        }

        private static void PostRotate(ReadOnlySpan<int> y, Span<int> d)
        {
            unchecked
            {
                d[0] = y[0];
                d[Half - 1] = -y[1];
                for (int i = 1; i < 72; i++)
                {
                    int a = y[2 * i];
                    int b = -y[(2 * i) + 1];
                    int t = a + G(-Tables.PostT[i], b);
                    int u = b + G(Tables.PostS[i], t);
                    d[2 * i] = t + G(-Tables.PostT[i], u);
                    d[Half - 1 - (2 * i)] = u;
                    a = y[Half - (2 * i)];
                    b = y[Half + 1 - (2 * i)];
                    t = a + G(-Tables.PostT[i], b);
                    u = b + G(Tables.PostS[i], t);
                    d[Half - (2 * i)] = u;
                    d[(2 * i) - 1] = t + G(-Tables.PostT[i], u);
                }

                d[143] = G(SqrtHalf, y[144] - y[145]);
                d[144] = G(SqrtHalf, y[144] + y[145]);
            }
        }
    }
}
