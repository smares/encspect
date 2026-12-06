using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// What a header's frequency tables imply for the reconstruction: the patches that copy low band QMF bands up (ISO/IEC 14496-3 4.6.18.6.3) (built as Figure 4.48 gives them, shared with the parser's check of 4.6.18.3.6) and the limiter
// bands (4.6.18.7.5), built the way libxaac does (ixheaacd_createlimiterbands; Apache License 2.0, Copyright (C) The Android Open Source Project; the notice is in THIRD-PARTY-NOTICES.md).
internal sealed class SbrLayout
{
    public const int MaxPatches = Sbr.FigureMaxPatches;
    private static readonly double[] LimiterBandsPerOctave = [0, 1.2, 2.0, 3.0];

    public SbrLayout(SbrTables tables, int rate, int analysisBands = 32)
    {
        AnalysisBands = analysisBands;
        bool fourToOne = analysisBands == 16;
        Tables = tables;
        Kx = tables.Kx;
        K2 = tables.K2;
        High = tables.High.Length - 1;
        Low = tables.Low.Length - 1;
        Noise = tables.Noise.Length - 1;
        Rate = rate;
        BuildPatches(tables.Master, tables.Kx, rate);
        Span<int> borders = stackalloc int[MaxPatches + 1];
        for (int i = 0; i < PatchCount; i++)
        {
            borders[i] = PatchStart[i];
        }

        BuildLimiter(tables.Low, borders, PatchCount, Limiter, LimiterCount);
        BuildCrossover(tables.Low, tables.High);
        int harmonic = 0;
        for (int i = 1; i < (fourToOne ? 6 : 4); i++)
        {
            harmonic += Crossover[i] != 0 ? 1 : 0;
        }

        for (int i = 0; i < harmonic; i++)
        {
            borders[i] = Crossover[i];
        }

        BuildLimiter(tables.Low, borders, harmonic, HarmonicLimiter, HarmonicLimiterCount);
    }

    public SbrTables Tables { get; }

    // The ratio 4:1: the transposer reaches up to six patches (MAX_NUM_PATCHES) and starts with a largest factor of 4.
    public bool FourToOne => AnalysisBands == 16;

    // The analysis bank's bands: 32, 24 at the ratio 8:3 and 16 at 4:1, which cap where the transposer's synthesis range may start.
    public int AnalysisBands { get; }

    public int Kx { get; }

    public int K2 { get; }

    public int High { get; }

    public int Low { get; }

    public int Noise { get; }

    public int Rate { get; }

    public int PatchCount { get; private set; }

    public int[] PatchStart { get; } = new int[MaxPatches + 1];

    public int[] PatchBands { get; } = new int[MaxPatches + 1];

    public int[] PatchStride { get; } = new int[MaxPatches + 1];

    // The limiter bands of limiter_bands 0 to 3: the edges relative to kx, and how many bands.
    public int[][] Limiter { get; } = [new int[14], new int[14], new int[14], new int[14]];

    public int[] LimiterCount { get; } = new int[4];

    // The same for the frames of sbrPatchingMode 0, whose patches end where the harmonic transposer's do (ixheaacd_createlimiterbands with x_over_qmf).
    public int[][] HarmonicLimiter { get; } = [new int[14], new int[14], new int[14], new int[14]];

    public int[] HarmonicLimiterCount { get; } = new int[4];

    // The band where each transposition factor's patch ends (libxaac's x_over_qmf, ixheaacd_qmf_hbe_data_reinit: [0] the start of the first patch, [1] to [3] the ends of the factors 2, 3
    // and 4), and the largest factor the transposer applies (zero where the patches reach the end of the range without a break, as libxaac leaves it).
    public int[] Crossover { get; } = new int[6];

    public int MaxStretch { get; private set; }

    private void BuildCrossover(int[] low, int[] high)
    {
        int start = low[0];
        int end = low[^1];
        int sfb = 0;
        if (FourToOne)
        {
            MaxStretch = 4;
        }

        for (int patch = 1; patch <= (FourToOne ? 6 : 4); patch++)
        {
            while (sfb <= low.Length - 1 && low[sfb] <= patch * start)
            {
                sfb++;
            }

            if (sfb <= low.Length - 1)
            {
                if ((patch * start) - low[sfb - 1] <= 3)
                {
                    Crossover[patch - 1] = low[sfb - 1];
                }
                else
                {
                    int h = 0;
                    while (h <= high.Length - 1 && high[h] <= patch * start)
                    {
                        h++;
                    }

                    Crossover[patch - 1] = high[h - 1];
                }
            }
            else
            {
                Crossover[patch - 1] = end;
                MaxStretch = Math.Min(patch, 4);
                break;
            }
        }
    }

    // The patches of Figure 4.48 (4.6.18.6.3), as the parser counts them: patch i fills the QMF bands from kx plus the widths before it, copying from the bands that start at its
    // patchStartSubband; PatchStride is the distance from a band to its source.
    private void BuildPatches(int[] master, int kx, int rate)
    {
        (int count, int[] widths, int[] sources) = Sbr.Patches(master, kx, rate);
        int at = kx;
        PatchCount = count;
        for (int patch = 0; patch < PatchCount; patch++)
        {
            PatchStart[patch] = at;
            PatchBands[patch] = widths[patch];
            PatchStride[patch] = at - sources[patch];
            at += widths[patch];
        }

        PatchStart[PatchCount] = master[^1];
    }

    private static void BuildLimiter(int[] low, Span<int> starts, int patchCount, int[][] limiter, int[] limiterCount)
    {
        int bandCount = low.Length - 1;
        int start = low[0];
        int end = low[bandCount];
        limiter[0][0] = 0;
        limiter[0][1] = end - start;
        limiterCount[0] = 1;
        Span<int> borders = stackalloc int[MaxPatches + 1];
        for (int i = 0; i < patchCount; i++)
        {
            borders[i] = starts[i] - start;
        }

        borders[patchCount] = end - start;
        Span<int> temp = stackalloc int[32 + MaxPatches + 1];
        for (int i = 1; i < 4; i++)
        {
            for (int k = 0; k <= bandCount; k++)
            {
                temp[k] = low[k] - start;
            }

            for (int k = 1; k < patchCount; k++)
            {
                temp[bandCount + k] = borders[k];
            }

            int gate = bandCount + patchCount - 1;
            temp[..(gate + 1)].Sort();
            for (int j = 1; j <= gate; j++)
            {
                double octaves = DetMath.Log2((double)(temp[j] + start) / (temp[j - 1] + start));
                if (octaves * LimiterBandsPerOctave[i] >= 0.49)
                {
                    continue;
                }

                if (temp[j] == temp[j - 1])
                {
                    temp[j] = end;
                    temp[..(gate + 1)].Sort();
                    gate--;
                    j--;
                    continue;
                }

                bool previousIsBorder = false;
                bool currentIsBorder = false;
                for (int k = 0; k <= patchCount; k++)
                {
                    previousIsBorder |= temp[j - 1] == borders[k];
                    currentIsBorder |= temp[j] == borders[k];
                }

                if (!currentIsBorder)
                {
                    temp[j] = end;
                    temp[..(gate + 1)].Sort();
                    gate--;
                    j--;
                }
                else if (!previousIsBorder)
                {
                    temp[j - 1] = end;
                    temp[..(gate + 1)].Sort();
                    gate--;
                    j--;
                }
            }

            gate = Math.Min(gate, 12);
            limiterCount[i] = gate;
            for (int k = 0; k <= gate; k++)
            {
                limiter[i][k] = temp[k];
            }
        }
    }
}
