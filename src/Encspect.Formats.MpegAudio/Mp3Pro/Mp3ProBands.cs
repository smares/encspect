using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Pro;

// The frequency tables of an mp3PRO header, built at the output rate by ISO/IEC 14496-3, 4.6.18.3, with the start offsets,
// range limits, table check and patch rule that mp3PRO has of its own. Fields are QMF band numbers of a 64-band bank.
internal sealed class Mp3ProBands
{
    // bs_start_freq to the offset added to startMin: the row of 4.6.18.3.2.1 for output rates above 64 kHz without its first two entries, 28 and 33 appended.
    private static readonly int[] StartOffsets = [0, 1, 2, 3, 4, 5, 6, 7, 9, 11, 13, 16, 20, 24, 28, 33];

    // The crossover band and the low resolution band count that the table check allows.
    public const int MaxCrossover = 32;

    public const int MaxLowBands = 24;

    public const int MaxPatches = 6;

    private Mp3ProBands(int[] master, int[] high, int[] low, int k0, int kx, int k2, int noiseBands, (int Source, int Count)[] patches, int[] noiseBorders, int[] limiterBorders)
    {
        NoiseBorders = noiseBorders;
        LimiterBorders = limiterBorders;
        Master = master;
        High = high;
        Low = low;
        K0 = k0;
        Kx = kx;
        K2 = k2;
        NoiseBands = noiseBands;
        Patches = patches;
    }

    public int[] Master { get; }

    // The band borders of the high and low resolution envelopes, from kx up.
    public int[] High { get; }

    public int[] Low { get; }

    public int K0 { get; }

    public int Kx { get; }

    public int K2 { get; }

    public int HighBands => High.Length - 1;

    public int LowBands => Low.Length - 1;

    public int NoiseBands { get; }

    // The QMF band borders of the noise floor bands and of the limiter bands, taken from the low resolution table (docs/design/mp3pro.md; the limiter count is that of the header the tables were built for).
    public int[] NoiseBorders { get; }

    public int[] LimiterBorders { get; }

    // Per patch the first source band and the band count.
    public (int Source, int Count)[] Patches { get; }

    // Whether both build the same tables: the same range, patches and band borders.
    public bool Equivalent(Mp3ProBands other) =>
        ReferenceEquals(this, other) || (K0 == other.K0 && Kx == other.Kx && K2 == other.K2 && NoiseBands == other.NoiseBands && Patches.AsSpan().SequenceEqual(other.Patches)
            && High.AsSpan().SequenceEqual(other.High) && Low.AsSpan().SequenceEqual(other.Low) && NoiseBorders.AsSpan().SequenceEqual(other.NoiseBorders) && LimiterBorders.AsSpan().SequenceEqual(other.LimiterBorders));

    // The tables of the header, or null with the reason (as a clause of the finding's message) in error.
    public static Mp3ProBands? Build(SbrHeader header, int outputRate, int field3, out string? error)
    {
        error = null;
        int @base = outputRate < 32000 ? 3000 : outputRate < 64000 ? 4000 : 5000;
        int startMin = Nearest(@base * 128.0 / outputRate);
        int stopMin = Nearest(@base * 256.0 / outputRate);
        int k0 = startMin + StartOffsets[header.StartFrequency];
        int stop = header.StopFrequency;
        int k2;
        if (stop <= 13)
        {
            int[] widths = Widths(stopMin, 64, 13);
            Array.Sort(widths);
            k2 = stopMin;
            for (int i = 0; i < stop; i++)
            {
                k2 += widths[i];
            }
        }
        else
        {
            k2 = stop == 14 ? 2 * k0 : 3 * k0;
        }

        k2 = Math.Min(k2, 64);
        int limit = outputRate <= 32000 ? 48 : outputRate == 44100 ? 36 : 33;
        if (k2 - k0 < 1 || k2 - k0 > limit)
        {
            error = $"the replicated range of {Counts.Number(k2 - k0)} bands (from band {k0} to band {k2}) is outside 1 to {limit}";
            return null;
        }

        int[]? master = header.FrequencyScale == 0 ? LinearMaster(k0, k2, header.AlterScale != 0) : LogMaster(k0, k2, header.FrequencyScale, header.AlterScale != 0);
        if (master is null)
        {
            error = "the master frequency table has a region without bands";
            return null;
        }

        int crossover = header.CrossoverBand;
        if (crossover >= master.Length - 1)
        {
            error = $"the crossover band {crossover} is at or past the top of the master table, which has {Counts.Number(master.Length - 1)} bands";
            return null;
        }

        int kx = master[crossover];
        if (kx > MaxCrossover)
        {
            error = $"the crossover is at band {kx}, above band {MaxCrossover}";
            return null;
        }

        int[] high = master[crossover..];
        int highBands = high.Length - 1;
        int lowBands = (highBands + 1) / 2;
        if (lowBands < 1 || lowBands > MaxLowBands)
        {
            error = $"the low resolution table has {Counts.Number(lowBands)} bands, outside 1 to {MaxLowBands}";
            return null;
        }

        var low = new int[lowBands + 1];
        low[0] = high[0];
        for (int k = 1; k <= lowBands; k++)
        {
            low[k] = high[(highBands & 1) != 0 ? (2 * k) - 1 : 2 * k];
        }

        int noise = Math.Max(1, Nearest(header.NoiseBandsPerOctave * DetMath.Log2((double)master[^1] / kx)));
        (int, int)[]? patches = BuildPatches(master, k0, kx, k2, outputRate, field3 == 1);
        if (patches is null)
        {
            error = "no valid patch layout (none, or more than 6 patches)";
            return null;
        }

        int limiters = Math.Clamp(Nearest(DetMath.Log2((double)master[^1] / kx) * (header.LimiterBands switch { 0 => 1.0, 1 => 1.2, 2 => 2.0, _ => 3.0 })), 1, 12);
        return new Mp3ProBands(master, high, low, k0, kx, master[^1], noise, patches, Divide(low, noise), Divide(low, limiters));
    }

    // Borders at the indexes of repeated division of the table's bands among the bands still to place.
    private static int[] Divide(int[] low, int count)
    {
        var borders = new int[count + 1];
        borders[0] = low[0];
        int index = 0;
        int remaining = low.Length - 1;
        for (int i = 1; i <= count; i++)
        {
            int step = remaining / (count - i + 1);
            index += step;
            remaining -= step;
            borders[i] = low[index];
        }

        return borders;
    }

    private static int Nearest(double x) => (int)Math.Floor(x + 0.5);

    // The bands' borders from a to b in n logarithmic steps, as differences.
    private static int[] Widths(int a, int b, int n)
    {
        var widths = new int[n];
        int previous = a;
        double ratio = (double)b / a;
        for (int j = 1; j <= n; j++)
        {
            int border = j == n ? b : Nearest(a * DetMath.Pow(ratio, (double)j / n));
            widths[j - 1] = border - previous;
            previous = border;
        }

        return widths;
    }

    private static int[] Boundaries(int start, params int[][] widths)
    {
        var table = new List<int> { start };
        foreach (int[] set in widths)
        {
            foreach (int width in set)
            {
                table.Add(table[^1] + width);
            }
        }

        return [.. table];
    }

    private static int[]? LinearMaster(int k0, int k2, bool alter)
    {
        int span = k2 - k0;
        int step = alter ? 2 : 1;
        int count = alter ? 2 * ((span + 2) / 4) : 2 * (span / 2);
        if (count == 0)
        {
            return null;
        }

        var widths = new int[count];
        Array.Fill(widths, step);
        int rest = span - (count * step);
        for (int i = 0; i < -rest; i++)
        {
            widths[i]--;
        }

        if (rest > 0)
        {
            widths[^1] += rest;
        }

        return Boundaries(k0, widths);
    }

    private static int[]? LogMaster(int k0, int k2, int scale, bool warped)
    {
        int bandsPerOctave = scale switch { 1 => 12, 2 => 10, _ => 8 };
        bool isTwoRegions = (double)k2 / k0 > 2.2449;
        int k1 = isTwoRegions ? 2 * k0 : k2;
        int count1 = 2 * Nearest(bandsPerOctave / 2.0 * DetMath.Log2((double)k1 / k0));
        if (count1 <= 0)
        {
            return null;
        }

        int[] first = Widths(k0, k1, count1);
        Array.Sort(first);
        if (first[0] <= 0)
        {
            return null;
        }

        int[] second = [];
        if (isTwoRegions)
        {
            double warp = warped ? 1.3 : 1.0;
            int count2 = 2 * Nearest(bandsPerOctave / 2.0 * DetMath.Log2((double)k2 / k1) / warp);
            if (count2 <= 0)
            {
                return null;
            }

            second = Widths(k1, k2, count2);
            Array.Sort(second);
            int largestFirst = first[^1];
            if (second[0] < largestFirst)
            {
                int shift = Math.Min(largestFirst - second[0], (second[^1] - second[0]) / 2);
                second[0] += shift;
                second[^1] -= shift;
                Array.Sort(second);
            }
        }

        return Boundaries(k0, first, second);
    }

    // 4.6.18.6.3 with the goal threshold of 3 and, for the 3-bit field 1, kx as the low edge.
    private static (int, int)[]? BuildPatches(int[] master, int k0, int kx, int k2, int outputRate, bool lowEdgeIsKx)
    {
        int top = master.Length - 1;
        int lowEdge = lowEdgeIsKx ? kx : k0;
        int span = k2 - kx;
        int goal = Nearest(2048000.0 / outputRate);
        if (k2 - goal <= 3)
        {
            goal = k2;
        }

        int k = top;
        if (goal < k2)
        {
            k = 0;
            while (master[k] < goal)
            {
                k++;
            }
        }

        int msb = lowEdge;
        int usb = kx;
        var patches = new List<(int, int)>();
        int sb;
        int guard = 0;
        do
        {
            int j = k + 1;
            int odd;
            do
            {
                j--;
                sb = master[j];
                odd = (sb - 2 + lowEdge) & 1;
            }
            while (sb > lowEdge - 1 + msb - odd && j > 0);

            int count = Math.Max(sb - usb, 0);
            if (count > 0)
            {
                patches.Add((lowEdge - odd - count, count));
                usb = sb;
                msb = sb;
            }
            else
            {
                msb = kx;
            }

            if (master[k] - sb < 3)
            {
                k = top;
            }

            if (++guard > 16)
            {
                return null;
            }
        }
        while (sb != kx + span);

        if (patches.Count > 1 && patches[^1].Item2 < 3)
        {
            patches.RemoveAt(patches.Count - 1);
        }

        return patches.Count is 0 or > MaxPatches ? null : [.. patches];
    }
}
