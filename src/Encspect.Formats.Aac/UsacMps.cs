namespace Encspect.Formats.Aac;

// The MPEG Surround 2-1-2 frame of a channel pair element of USAC (Mps212Data, ISO/IEC 23003-3 Table 41; libxaac ixheaacd_mps_frame_parsing, Apache License 2.0): the number of parameter
// sets and their time slots, then the entropy-coded level differences (CLD), correlations (ICC) and, with phase coding, phase differences (IPD) of each set, the smoothing data and the
// temporal shaping data. The walk decodes the codewords to find where the data ends: the sign bits and escapes depend on the values.
internal static class UsacMps
{
    // The figures Read states of a frame.
    public const int Figures = 4;
    public const int FigureParameterSets = 0;
    public const int FigurePhase = 1;
    public const int FigureTemporalShaping = 2;
    public const int FigureSmoothing = 3;

    private static readonly int[] StrideTable = [1, 2, 5, 28];
    private static readonly int[] TsdLength32 = [5, 9, 13, 16, 18, 20, 22, 24, 25, 26, 27, 28, 29, 29, 30, 30];
    private static readonly int[] TsdLength64 = [6, 11, 16, 20, 23, 27, 30, 33, 35, 38, 40, 42, 44, 46, 48, 49, 51, 52, 53, 55, 56, 57, 58, 58, 59, 60, 60, 60, 61, 61, 61, 61];

    internal static Action<string>? Trace;

    private const int Cld = 0;
    private const int Icc = 1;
    private const int Ipd = 2;

    // The fields of Mps212Config that the frame's syntax depends on.
    public readonly record struct Config(int ParameterBands, int PhaseBands, bool HasHighRateMode, bool HasPhaseCoding, int TemporalShaping, int TimeSlots);

    public static string? Read(ref AacBits bits, in Config config, bool independent, scoped Span<int> figures)
    {
        int sets = 1;
        bool framed = false;
        if (config.HasHighRateMode)
        {
            framed = bits.ReadBit();
            sets = (int)bits.Read(3) + 1;
        }

        figures[FigureParameterSets] = sets;
        figures[FigurePhase] = 0;
        figures[FigureTemporalShaping] = 0;
        figures[FigureSmoothing] = 0;
        int slotBits = config.TimeSlots == 32 ? 5 : config.TimeSlots == 64 ? 6 : 0;
        if (framed)
        {
            int previous = -1;
            for (int i = 0; i < sets; i++)
            {
                int slot = (int)bits.Read(slotBits);
                if (previous >= slot || slot >= config.TimeSlots)
                {
                    return "a parameter set whose time slot does not follow the one before it";
                }

                previous = slot;
            }
        }

        Trace?.Invoke($"M sets {sets} framed {framed} start {bits.Original}");
        bool frameIndependent = independent || bits.ReadBit();
        string? error = Data(ref bits, Cld, config.ParameterBands, sets, frameIndependent);
        if (error is not null)
        {
            return error;
        }

        Trace?.Invoke($"M after-cld {bits.Original}");
        if ((error = Data(ref bits, Icc, config.ParameterBands, sets, frameIndependent)) is not null)
        {
            return error;
        }

        Trace?.Invoke($"M after-icc {bits.Original}");
        if (config.HasPhaseCoding && bits.ReadBit())
        {
            figures[FigurePhase] = 1;
            bits.Skip(1);
            if ((error = Data(ref bits, Ipd, config.PhaseBands, sets, frameIndependent)) is not null)
            {
                return error;
            }
        }

        if (config.HasHighRateMode)
        {
            for (int set = 0; set < sets; set++)
            {
                int mode = (int)bits.Read(2);
                if (mode >= 2)
                {
                    bits.Skip(2);
                }

                if (mode == 3)
                {
                    int stride = (int)bits.Read(2);
                    bits.Skip(((config.ParameterBands - 1) / StrideTable[stride]) + 1);
                }

                figures[FigureSmoothing] += mode != 0 ? 1 : 0;
            }
        }

        bool tsd = false;
        if (config.TemporalShaping == 3)
        {
            tsd = bits.ReadBit();
        }
        else if (config.TemporalShaping != 0 && bits.ReadBit())
        {
            if (config.TemporalShaping == 1)
            {
                bits.Skip(2);
            }
            else if (config.TemporalShaping == 2)
            {
                bool first = bits.ReadBit();
                bool second = bits.ReadBit();
                for (int channel = 0; channel < 2; channel++)
                {
                    if (channel == 0 ? first : second)
                    {
                        EnvelopeShape(ref bits, config.TimeSlots);
                    }
                }
            }
            else
            {
                return "a temporal shaping configuration that has no syntax";
            }

            figures[FigureTemporalShaping] = 1;
        }

        if (tsd)
        {
            figures[FigureTemporalShaping] = 2;
            int count = (int)bits.Read(config.TimeSlots == 32 ? 4 : 5) + 1;
            int[] lengths = config.TimeSlots == 32 ? TsdLength32 : TsdLength64;
            if (count > lengths.Length)
            {
                return "a transient slot count beyond the slots of the frame";
            }

            bits.Skip(lengths[count - 1]);
            bits.Skip(3 * count);
        }

        return null;
    }

    // The entropy-coded data of one kind (ixheaacd_mps_ecdata_decoding): a mode for each parameter set and, for each set that sends data, a pair flag, the quantizer, the stride and the
    // codewords of one or two sets.
    private static string? Data(ref AacBits bits, int type, int bands, int sets, bool frameIndependent)
    {
        Span<int> modes = stackalloc int[8];
        for (int i = 0; i < sets; i++)
        {
            modes[i] = (int)bits.Read(2);
        }

        int setIndex = 0;
        bool pair = false;
        for (int i = 0; i < sets; i++)
        {
            if (modes[i] != 3)
            {
                continue;
            }

            if (pair)
            {
                pair = false;
                continue;
            }

            pair = bits.ReadBit();
            bool coarse = bits.ReadBit();
            int stride = (int)bits.Read(2);
            int dataBands = ((bands - 1) / StrideTable[stride]) + 1;
            if (dataBands <= 0)
            {
                return "a parameter set without bands";
            }

            string? error = PairData(ref bits, type, dataBands, pair, coarse, (!(frameIndependent && i == 0)) || setIndex > 0);
            if (error is not null)
            {
                return error;
            }

            setIndex += pair ? 2 : 1;
        }

        return null;
    }

    // ixheaacd_mps_ecdatapairdec: PCM coded data, or Huffman coded differences across frequency or time of one set or a pair of sets.
    private static string? PairData(ref AacBits bits, int type, int bands, bool pair, bool coarse, bool diffTimeBack)
    {
        (int levels, bool attach) = type switch
        {
            Cld => (coarse ? 15 : 31, false),
            Icc => (coarse ? 4 : 8, false),
            _ => (coarse ? 8 : 16, !coarse),
        };
        if (bits.ReadBit())
        {
            return PcmValues(ref bits, pair ? 2 * bands : bands, levels);
        }

        int diff0 = 0;
        int diff1 = 0;
        if (pair || diffTimeBack)
        {
            diff0 = bits.ReadBit() ? 1 : 0;
        }

        if (pair && (diff0 == 0 || diffTimeBack))
        {
            diff1 = bits.ReadBit() ? 1 : 0;
        }

        string? error = Huffman(ref bits, type, diff0, diff1, bands, pair);
        if (error is not null)
        {
            return error;
        }

        // The direction of a pair coded across time is sent where the two sets leave it open.
        if (pair && diff0 == 1 && diffTimeBack && diff1 != 1)
        {
            bits.Skip(1);
        }

        if (attach)
        {
            bits.Skip(pair ? 2 * bands : bands);
        }

        return null;
    }

    // ixheaacd_huff_decode: the coding scheme (one or two dimensions, and for two a pair of frequency or time), then the codewords.
    private static string? Huffman(ref AacBits bits, int type, int diff0, int diff1, int bands, bool pair)
    {
        bool twoDimensions = bits.ReadBit();
        int pairType = 0;
        if (twoDimensions)
        {
            pairType = pair ? (bits.ReadBit() ? 1 : 0) : 0;
        }

        if (!twoDimensions)
        {
            OneDimension(ref bits, type, diff0, bands, diff0 == 0);
            if (pair)
            {
                OneDimension(ref bits, type, diff1, bands, diff1 == 0);
            }

            return null;
        }

        if (pairType == 0)
        {
            for (int channel = 0; channel < (pair ? 2 : 1); channel++)
            {
                int diff = channel == 0 ? diff0 : diff1;
                int values = bands;
                bool firstBand = diff == 0;
                if (firstBand)
                {
                    values--;
                }

                bool rest = values % 2 != 0;
                if (rest)
                {
                    values--;
                }

                string? error = TwoDimensions(ref bits, type, diff, 0, values, 2, firstBand ? (channel == 0 ? 1 : 2) : 0);
                if (error is not null)
                {
                    return error;
                }

                if (rest)
                {
                    OneDimension(ref bits, type, diff, 1, false);
                }
            }

            return null;
        }

        int count = bands;
        bool needsFirst = diff0 == 0 || diff1 == 0;
        if (needsFirst)
        {
            count--;
        }

        int shared = diff0 == 1 || diff1 == 1 ? 1 : 0;
        return TwoDimensions(ref bits, type, shared, 1, count, 1, needsFirst ? 3 : 0);
    }

    // A one-dimensional codeword for each value: the first value of a set coded across frequency uses a tree of its own, and a CLD or ICC value that is not zero has a sign bit.
    private static void OneDimension(ref AacBits bits, int type, int diff, int count, bool firstBand)
    {
        short[] tree = type switch { Cld => UsacMpsTableData.CldOneDimensional[diff], Icc => UsacMpsTableData.IccOneDimensional[diff], _ => UsacMpsTableData.IpdOneDimensional[diff] };
        int start = 0;
        if (firstBand)
        {
            short[] first = type switch { Cld => UsacMpsTableData.CldFirstBand, Icc => UsacMpsTableData.IccFirstBand, _ => UsacMpsTableData.IpdFirstBand };
            Leaf(ref bits, first);
            start = 1;
        }

        for (int i = start; i < count; i++)
        {
            int value = -(Leaf(ref bits, tree) + 1);
            if (type != Ipd && value != 0)
            {
                bits.Skip(1);
            }
        }
    }

    // ixheaacd_mps_huff_dec_{cld,icc,ipd}_2d: the largest absolute value, the first values of the sets that are coded across frequency, then a codeword for every pair of values (or for
    // every value of a time pair) with its sign and swap bits, and the pairs that escaped as PCM. first is a bitmask of the first values to read: 1 and 2 for those of the
    // two channels of a frequency pair, 3 for both of a time pair.
    private static string? TwoDimensions(ref AacBits bits, int type, int diff, int pairType, int count, int step, int first)
    {
        int index = -(Leaf(ref bits, UsacMpsTableData.LargestAbsoluteValue) + 1);
        int lav;
        int table;
        if (type == Cld)
        {
            lav = (2 * index) + 3;
            table = index;
        }
        else if (type == Icc)
        {
            lav = (2 * index) + 1;
            table = index;
        }
        else
        {
            int data = index == 0 ? 3 : index - 1;
            lav = (2 * data) + 1;
            table = data;
        }

        short[] firstTree = type switch { Cld => UsacMpsTableData.CldFirstBand, Icc => UsacMpsTableData.IccFirstBand, _ => UsacMpsTableData.IpdFirstBand };
        if ((first & 1) != 0)
        {
            Leaf(ref bits, firstTree);
        }

        if ((first & 2) != 0)
        {
            Leaf(ref bits, firstTree);
        }

        short[] tree = (type switch
        {
            Cld => UsacMpsTableData.CldTwoDimensional[((diff * 2) + pairType) * 4 + table],
            Icc => UsacMpsTableData.IccTwoDimensional[((diff * 2) + pairType) * 4 + table],
            _ => UsacMpsTableData.IpdTwoDimensional[((diff * 2) + pairType) * 4 + table],
        });
        int escapes = 0;
        for (int i = 0; i < count; i += step)
        {
            int leaf = Leaf(ref bits, tree);
            if (leaf == 0)
            {
                escapes++;
                continue;
            }

            int value = -(leaf + 1);
            int a = value >> 4;
            int b = value & 0xF;
            int sum = a + b;
            int difference = a - b;
            if (sum > lav)
            {
                a = -sum + ((2 * lav) + 1);
                b = -difference;
            }
            else
            {
                a = sum;
                b = difference;
            }

            if (type != Ipd && a + b != 0)
            {
                bits.Skip(1);
            }

            if (a - b != 0)
            {
                bits.Skip(1);
            }
        }

        if (escapes > 0)
        {
            return PcmValues(ref bits, 2 * escapes, (2 * lav) + 1);
        }

        return null;
    }

    // ixheaacd_mps_huff_read: bits walk the tree from its first node until an entry that is not positive; returns it.
    private static int Leaf(ref AacBits bits, short[] tree)
    {
        int node = 0;
        do
        {
            node = tree[(node * 2) + (bits.ReadBit() ? 1 : 0)];
        }
        while (node > 0);
        return node;
    }

    // ixheaacd_mps_pcm_decode: values of levels levels packed in groups of as many values as fit a chunk of whole bits.
    private static string? PcmValues(ref AacBits bits, int count, int levels)
    {
        int group = levels switch
        {
            3 => 5,
            7 => 6,
            11 => 2,
            13 => 4,
            19 => 4,
            25 => 3,
            51 => 4,
            4 or 8 or 15 or 16 or 26 or 31 => 1,
            _ => 0,
        };
        if (group == 0)
        {
            return "PCM values of a number of levels the syntax does not define";
        }

        for (int i = 0; i < count; i += group)
        {
            int length = Math.Min(group, count - i);
            long span = 1;
            for (int k = 0; k < length; k++)
            {
                span *= levels;
            }

            int chunk = 0;
            while ((1L << chunk) < span)
            {
                chunk++;
            }

            bits.Skip(chunk);
        }

        return null;
    }

    // bs_env_shape_data: runs of a value, each a codeword of the reshape tree, until time slots are covered.
    private static void EnvelopeShape(ref AacBits bits, int slots)
    {
        int received = 0;
        while (received < slots)
        {
            int leaf = Leaf(ref bits, UsacMpsTableData.EnvelopeShape);
            int length = leaf == 0 ? 2 : (-(leaf + 1) & 0xF) + 1;
            received += length;
        }
    }
}
