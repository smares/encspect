namespace Encspect.Formats.Aac;

// The algebraic vector quantizer of USAC's linear prediction domain core (the rotated Gosset lattice RE8): the integer decoding of a vector of 8 values from a quantizer number, a codebook
// index and the extension values of the Voronoi refinement (ISO/IEC 23003-3 clause on the algebraic vector quantizer). The arithmetic follows libxaac's decoder (decoder/ixheaacd_avq_dec.c,
// Apache License 2.0, Copyright (C) The Android Open Source Project; the notice is in THIRD-PARTY-NOTICES.md), including its saturation, and is exact on every platform.
internal static class UsacAvq
{
    private static int Sat(long value) => value > int.MaxValue ? int.MaxValue : value < int.MinValue ? int.MinValue : (int)value;

    private static int Shl(int value, int count) => Sat((long)value << count);

    // Decodes one vector into b: qn is the quantizer number (0 for the zero vector), index the codebook index of 4 * n bits, kv the 8 extension values of the refinement of qn above 4.
    public static void Decode(int qn, int index, ReadOnlySpan<int> kv, Span<int> b)
    {
        if (qn <= 4)
        {
            BaseIndex(qn, (uint)index, b);
            return;
        }

        int count = 0;
        while (qn > 4)
        {
            count++;
            qn -= 2;
        }

        int m = count >= 31 ? int.MaxValue : 1 << count;
        BaseIndex(qn, (uint)index, b);
        Span<int> c = stackalloc int[8];
        Voronoi(kv, m, c, count);
        for (int i = 0; i < 8; i++)
        {
            b[i] = Sat((long)Sat((long)m * b[i]) + c[i]);
        }
    }

    private static void BaseIndex(int n, uint index, Span<int> ya)
    {
        if (n < 2)
        {
            ya.Clear();
            return;
        }

        int idx;
        if (n <= 3)
        {
            idx = UsacLpdTableData.LeadersA3[AbsLeader(UsacLpdTableData.CardinalityOffsetsA3, index, UsacLpdTableData.CardinalityOffsetsA3.Length, 0)];
        }
        else
        {
            idx = UsacLpdTableData.LeadersA4[AbsLeader(UsacLpdTableData.CardinalityOffsetsA4, index, UsacLpdTableData.CardinalityOffsetsA4.Length, 0)];
        }

        for (int i = 0; i < 8; i++)
        {
            ya[i] = UsacLpdTableData.AbsoluteLeaders[(idx * 8) + i];
        }

        int t = UsacLpdTableData.IsoCodeIndex[idx];
        int im = UsacLpdTableData.IsoCodeCount[idx];
        int ks = AbsLeader(UsacLpdTableData.SignedLeaderOffsets, index, im, t);
        int signCode = 2 * UsacLpdTableData.SignCodes[t + ks];
        for (int i = 7; i >= 0; i--)
        {
            ya[i] *= 1 - (signCode & 2);
            signCode >>= 1;
        }

        int rank = (int)(index - UsacLpdTableData.SignedLeaderOffsets[t + ks]);
        Permute(rank, ya);
    }

    // get_abs_leader_tbl over table[from ..]: the largest entry whose first index is at most index.
    private static int AbsLeader(uint[] table, uint index, int size, int from)
    {
        int i;
        for (i = 4; i < size; i += 4)
        {
            if (index < table[from + i])
            {
                break;
            }
        }

        if (i > size)
        {
            i = size;
        }

        if (index < table[from + i - 2])
        {
            i -= 2;
        }

        if (index < table[from + i - 1])
        {
            i--;
        }

        return i - 1;
    }

    private static void Permute(int rank, Span<int> xs)
    {
        Span<int> a = stackalloc int[8];
        Span<int> w = stackalloc int[8];
        int j = 0;
        w[0] = 1;
        a[0] = xs[0];
        int bas = 1;
        for (int i = 1; i < 8; i++)
        {
            if (xs[i] != xs[i - 1])
            {
                j++;
                w[j] = 1;
                a[j] = xs[i];
            }
            else
            {
                w[j]++;
                bas *= w[j];
            }
        }

        if (w[0] == 8)
        {
            for (int i = 0; i < 8; i++)
            {
                xs[i] = a[0];
            }

            return;
        }

        int target = rank * bas;
        int facB = 1;
        for (int i = 0; i < 8; i++)
        {
            int fac = facB * UsacLpdTableData.Factorial7[i];
            j = -1;
            do
            {
                target -= w[++j] * fac;
            }
            while (target >= 0);
            xs[i] = a[j];
            target += w[j] * fac;
            facB *= w[j];
            w[j]--;
        }
    }

    private static void Voronoi(ReadOnlySpan<int> kv, int m, Span<int> y, int count)
    {
        Span<int> z = stackalloc int[8];
        Span<int> rem1 = stackalloc int[8];
        Span<int> rem2 = stackalloc int[8];
        Span<int> v = stackalloc int[8];
        for (int i = 0; i < 8; i++)
        {
            y[i] = kv[7];
        }

        z[7] = y[7] >> count;
        rem1[7] = y[7] & (m - 1);
        int sum = 0;
        for (int i = 6; i >= 1; i--)
        {
            int tmp = Shl(kv[i], 1);
            sum = Sat((long)sum + tmp);
            y[i] = Sat((long)y[i] + tmp);
            z[i] = y[i] >> count;
            rem1[i] = y[i] & (m - 1);
        }

        y[0] = Sat((long)y[0] + Sat((long)Sat(4L * kv[0]) + sum));
        int shifted = Sat((long)y[0] - 2);
        z[0] = shifted >> count;
        rem1[0] = m != 0 ? shifted % m : shifted;
        rem1.CopyTo(rem2);
        Search(z, v, count, rem1, rem2);
        for (int i = 0; i < 8; i++)
        {
            y[i] = Sat((long)y[i] - Sat((long)m * v[i]));
        }
    }

    private static void Search(ReadOnlySpan<int> x, Span<int> y, int count, Span<int> rem1, Span<int> rem2)
    {
        Span<int> y0 = stackalloc int[8];
        Span<int> y1 = stackalloc int[8];
        Span<int> x1 = stackalloc int[8];
        Nearest(x, y0, count, rem1);
        for (int i = 0; i < 8; i++)
        {
            if (x[i] == 0)
            {
                if (rem2[i] == 0)
                {
                    x1[i] = x[i] - 1;
                }
                else
                {
                    x1[i] = 0;
                    rem2[i] = Sat((long)rem2[i] - (1 << count));
                }
            }
            else
            {
                x1[i] = Sat((long)x[i] - 1);
            }
        }

        Nearest(x1, y1, count, rem2);
        for (int i = 0; i < 8; i++)
        {
            y1[i] = Sat((long)y1[i] + 1);
        }

        int e0 = 0;
        int e1 = 0;
        for (int i = 0; i < 8; i++)
        {
            e0 = Sat((long)Sat((long)rem1[i] * rem1[i]) + e0);
            e1 = Sat((long)Sat((long)rem2[i] * rem2[i]) + e1);
        }

        (e0 < e1 ? y0 : y1).CopyTo(y);
    }

    private static void Nearest(ReadOnlySpan<int> x, Span<int> y, int count, Span<int> rem)
    {
        Span<int> r = stackalloc int[8];
        rem.CopyTo(r);
        int sum = 0;
        for (int i = 0; i < 8; i++)
        {
            if (x[i] < 0)
            {
                y[i] = Sat(-(long)Shl(Sat(1L - x[i]) >> 1, 1));
            }
            else
            {
                y[i] = Shl(Sat(1L + x[i]) >> 1, 1);
            }

            sum = Sat((long)sum + y[i]);
            if (x[i] % 2 != 0)
            {
                r[i] = x[i] < 0 ? Sat(-(long)Sat((long)r[i] - (1 << count))) : Sat((long)r[i] - (1 << count));
            }
        }

        if (sum % 4 != 0)
        {
            int em = 0;
            int j = 0;
            for (int i = 0; i < 8; i++)
            {
                int s = Math.Abs(r[i]);
                if (em < s)
                {
                    em = s;
                    j = i;
                }
            }

            if (r[j] < 0)
            {
                y[j] -= 2;
                r[j] = Sat((long)r[j] + (2 << count));
            }
            else
            {
                y[j] = Sat((long)y[j] + 2);
                r[j] = Sat((long)r[j] - (2 << count));
            }
        }

        r.CopyTo(rem);
    }
}
