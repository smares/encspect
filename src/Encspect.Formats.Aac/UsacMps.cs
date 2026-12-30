namespace Encspect.Formats.Aac;

// The MPEG Surround 2-1-2 frame of a channel pair element of USAC (Mps212Data, ISO/IEC 23003-3 Table 41; libxaac ixheaacd_mps_frame_parsing, Apache License 2.0) and, in its low-delay mode, of
// ER AAC ELD (LDSpatialFrame, ISO/IEC 23003-2 Annex B; libxaac ixheaacd_ld_mps_frame_parsing): the number of parameter
// sets and their time slots, then the entropy-coded level differences (CLD), correlations (ICC) and, with phase coding, phase differences (IPD) of each set, the smoothing data and the
// temporal shaping data. The walk decodes the codewords, which it needs to find where the data ends (the sign bits and escapes depend on the values), and stores what it decodes in
// the frame's slot of the record (MpsRecord) for the decoder.
internal static class UsacMps
{
    // The figures Read states of a frame.
    public const int Figures = 5;
    public const int FigureParameterSets = 0;
    public const int FigurePhase = 1;
    public const int FigureTemporalShaping = 2;
    public const int FigureSmoothing = 3;
    public const int FigureSmoothingMissing = 4;

    private static readonly int[] StrideTable = [1, 2, 5, 28];
    private static readonly int[] TsdLength32 = [5, 9, 13, 16, 18, 20, 22, 24, 25, 26, 27, 28, 29, 29, 30, 30];
    private static readonly int[] TsdLength64 = [6, 11, 16, 20, 23, 27, 30, 33, 35, 38, 40, 42, 44, 46, 48, 49, 51, 52, 53, 55, 56, 57, 58, 58, 59, 60, 60, 60, 61, 61, 61, 61];

    private const int Cld = MpsRecord.Cld;
    private const int Icc = MpsRecord.Icc;
    private const int Ipd = MpsRecord.Ipd;

    // The fields of Mps212Config that the frame's syntax depends on.
    public readonly record struct Config(int ParameterBands, int PhaseBands, bool HasHighRateMode, bool HasPhaseCoding, int TemporalShaping, int TimeSlots, bool IsLowDelay = false, bool HasArbitraryDownmix = false);

    // Reads the frame and stores its values in record (MpsRecord.End ints, cleared): the parameter sets and their slots, the data of each kind, the smoothing and the temporal shaping.
    public static string? Read(ref AacBits bits, in Config config, bool independent, scoped Span<int> figures, Span<int> record, Span<int> gains = default)
    {
        if (config.ParameterBands is < 1 or > MpsRecord.MaxBands)
        {
            return "a frequency resolution that is reserved";
        }

        if (config.HasPhaseCoding && config.PhaseBands > MpsRecord.MaxBands)
        {
            return "more bands with phase differences than the syntax allows";
        }

        int sets = 1;
        bool framed = false;
        if (config.IsLowDelay)
        {
            framed = bits.ReadBit();
            sets = (int)bits.Read(1) + 1;
        }
        else if (config.HasHighRateMode)
        {
            framed = bits.ReadBit();
            sets = (int)bits.Read(3) + 1;
        }

        figures[FigureParameterSets] = sets;
        figures[FigurePhase] = 0;
        figures[FigureTemporalShaping] = 0;
        figures[FigureSmoothing] = 0;
        figures[FigureSmoothingMissing] = 0;
        record[MpsRecord.Sets] = sets;
        record[MpsRecord.Framed] = framed ? 1 : 0;
        // Low delay: ceil(log2(numSlots)) bits (ISO/IEC 23003-2 Table B.3).
        int slotBits = config.IsLowDelay ? 32 - int.LeadingZeroCount(config.TimeSlots - 1) : config.TimeSlots switch { 32 => 5, 64 => 6, _ => 0 };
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
                record[MpsRecord.ParameterSlots + i] = slot;
            }
        }
        else
        {
            for (int i = 0; i < sets; i++)
            {
                record[MpsRecord.ParameterSlots + i] = (((config.TimeSlots * (i + 1)) + sets - 1) / sets) - 1;
            }
        }

        bool frameIndependent = independent || bits.ReadBit();
        record[MpsRecord.Independent] = frameIndependent ? 1 : 0;
        string? error = Data(ref bits, MpsRecord.Cld, config.ParameterBands, sets, frameIndependent, config.IsLowDelay, record);
        if (error is not null)
        {
            return error;
        }
        if ((error = Data(ref bits, MpsRecord.Icc, config.ParameterBands, sets, frameIndependent, config.IsLowDelay, record)) is not null)
        {
            return error;
        }
        if (config.HasPhaseCoding && bits.ReadBit())
        {
            figures[FigurePhase] = 1;
            record[MpsRecord.PhaseMode] = 1;
            record[MpsRecord.OpdSmoothing] = bits.ReadBit() ? 1 : 0;
            if ((error = Data(ref bits, MpsRecord.Ipd, config.PhaseBands, sets, frameIndependent, false, record)) is not null)
            {
                return error;
            }
        }

        if (config.HasHighRateMode || config.IsLowDelay)
        {
            for (int set = 0; set < sets; set++)
            {
                // Apple's AudioToolbox ends a low-delay frame before its smoothing data where that would need another byte (seen in Encspect's test files), so no room for it is no smoothing.
                if (config.IsLowDelay && bits.Remaining < 2)
                {
                    figures[FigureSmoothingMissing] = 1;
                    break;
                }

                int mode = (int)bits.Read(2);
                record[MpsRecord.SmoothMode + set] = mode;
                if (mode >= 2)
                {
                    record[MpsRecord.SmoothTime + set] = (int)bits.Read(2);
                }

                if (mode == 3)
                {
                    int stride = (int)bits.Read(2);
                    record[MpsRecord.SmoothStride + set] = stride;
                    int groups = ((config.ParameterBands - 1) / StrideTable[stride]) + 1;
                    int flags = 0;
                    for (int group = 0; group < groups; group++)
                    {
                        flags |= (bits.ReadBit() ? 1 : 0) << group;
                    }

                    record[MpsRecord.SmoothData + set] = flags;
                }

                figures[FigureSmoothing] += mode != 0 ? 1 : 0;
            }
        }

        bool tsd = false;
        if (config.TemporalShaping == 3 && !config.IsLowDelay)
        {
            tsd = bits.ReadBit();
        }
        else if (config.TemporalShaping != 0 && bits.ReadBit())
        {
            if (config.TemporalShaping == 1)
            {
                record[MpsRecord.StpEnable] = bits.ReadBit() ? 1 : 0;
                record[MpsRecord.StpEnable + 1] = bits.ReadBit() ? 1 : 0;
            }
            else if (config.TemporalShaping == 2)
            {
                record[MpsRecord.GesEnable] = bits.ReadBit() ? 1 : 0;
                record[MpsRecord.GesEnable + 1] = bits.ReadBit() ? 1 : 0;
                for (int channel = 0; channel < 2; channel++)
                {
                    if (record[MpsRecord.GesEnable + channel] != 0)
                    {
                        EnvelopeShape(ref bits, config.TimeSlots, record.Slice(MpsRecord.EnvelopeShape + (channel * MpsRecord.MaxSlots), MpsRecord.MaxSlots));
                    }
                }
            }
            else
            {
                return "a temporal shaping configuration that has no syntax";
            }

            figures[FigureTemporalShaping] = 1;
        }

        // The arbitrary downmix gains, which are read for their length and not kept: one more set of level differences in the same coding.
        if (config.HasArbitraryDownmix)
        {
            if (gains.IsEmpty)
            {
                gains = new int[MpsRecord.End];
            }

            if ((error = Data(ref bits, MpsRecord.Cld, config.ParameterBands, sets, frameIndependent, config.IsLowDelay, gains)) is not null)
            {
                return error;
            }
        }

        if (tsd)
        {
            figures[FigureTemporalShaping] = 2;
            record[MpsRecord.TsdEnable] = 1;
            if (config.TimeSlots is not (32 or 64))
            {
                return "transient slots in a frame of a length the syntax does not define";
            }

            int count = (int)bits.Read(config.TimeSlots == 32 ? 4 : 5) + 1;
            int[] lengths = config.TimeSlots == 32 ? TsdLength32 : TsdLength64;
            if (count > lengths.Length)
            {
                return "a transient slot count beyond the slots of the frame";
            }

            int length = lengths[count - 1];
            ulong codeword = length > 32 ? ((ulong)bits.Read(length - 32) << 32) | bits.Read(32) : bits.Read(length);
            record[MpsRecord.TsdSlots] = count;
            Span<int> mask = record.Slice(MpsRecord.TsdMask, 2);
            SeparateSlots(config.TimeSlots, count, codeword, mask);
            for (int slot = 0; slot < config.TimeSlots; slot++)
            {
                if (((mask[slot >> 5] >> (slot & 31)) & 1) != 0)
                {
                    record[MpsRecord.TsdPhase + slot] = (int)bits.Read(3);
                }
            }
        }

        return null;
    }

    // The transient slots of the codeword of count slots out of slots (the combinatorial number system of ISO/IEC 23003-3 7.11, as libxaac unpacks it): from the last slot back, a slot
    // is transient where the codeword is at least the number of ways to place the transient slots still to come below it.
    private static void SeparateSlots(int slots, int count, ulong codeword, Span<int> mask)
    {
        int remaining = count;
        for (int k = slots - 1; k >= 0; k--)
        {
            if (remaining > k)
            {
                for (; k >= 0; k--)
                {
                    mask[k >> 5] |= 1 << (k & 31);
                }

                break;
            }

            UInt128 ways = (uint)(k - remaining + 1);
            for (int h = 2; h <= remaining; h++)
            {
                ways = ways * (uint)(k - remaining + h) / (uint)h;
            }

            if (codeword >= ways)
            {
                codeword -= (ulong)ways;
                mask[k >> 5] |= 1 << (k & 31);
                if (--remaining == 0)
                {
                    break;
                }
            }
        }
    }

    // The entropy-coded data of one kind (ixheaacd_mps_ecdata_decoding): a mode for each parameter set and, for each set that sends data, a pair flag, the quantizer, the stride and the
    // codewords of one or two sets. The data sets are stored in the order they are coded in.
    private static string? Data(ref AacBits bits, int type, int bands, int sets, bool frameIndependent, bool lowDelay, Span<int> record)
    {
        int kindAt = MpsRecord.KindAt(type);
        Span<int> modes = record.Slice(kindAt + MpsRecord.Modes, MpsRecord.MaxSets);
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
            Span<int> first = record.Slice(MpsRecord.SetAt(type, setIndex), MpsRecord.SetStride);
            Span<int> second = pair ? record.Slice(MpsRecord.SetAt(type, setIndex + 1), MpsRecord.SetStride) : default;
            first[MpsRecord.Coarse] = coarse ? 1 : 0;
            first[MpsRecord.Stride] = stride;
            first[MpsRecord.Pair] = pair ? 1 : 0;
            first[MpsRecord.Bands] = dataBands;
            if (pair)
            {
                second[MpsRecord.Coarse] = coarse ? 1 : 0;
                second[MpsRecord.Stride] = stride;
                second[MpsRecord.Pair] = 2;
                second[MpsRecord.Bands] = dataBands;
            }

            // A difference across time is allowed by the index of the coded data set, not of the parameter set (ISO/IEC 23003-2 Table B.4, ISO/IEC 23003-3 Table 63).
            string? error = PairData(ref bits, type, dataBands, coarse, !frameIndependent || setIndex > 0, lowDelay, first, second);
            if (error is not null)
            {
                return error;
            }

            setIndex += pair ? 2 : 1;
        }

        record[kindAt + MpsRecord.DataSets] = setIndex;
        return null;
    }

    // ixheaacd_mps_ecdatapairdec: PCM coded data, or Huffman coded differences across frequency or time of one set or a pair of sets (second is empty for one set).
    private static string? PairData(ref AacBits bits, int type, int bands, bool coarse, bool diffTimeBack, bool lowDelay, Span<int> first, Span<int> second)
    {
        bool pair = !second.IsEmpty;
        (int levels, int offset) = type switch
        {
            Cld => coarse ? (15, 7) : (31, 15),
            Icc => coarse ? (4, 0) : (8, 0),
            _ => coarse ? (8, 0) : (16, 0),
        };
        bool attach = type == Ipd && !coarse;
        Span<int> v0 = first.Slice(MpsRecord.Values, MpsRecord.MaxBands);
        Span<int> v1 = pair ? second.Slice(MpsRecord.Values, MpsRecord.MaxBands) : default;
        if (bits.ReadBit())
        {
            Span<int> raw = stackalloc int[2 * MpsRecord.MaxBands];
            string? error = PcmValues(ref bits, pair ? 2 * bands : bands, levels, raw);
            if (error is not null)
            {
                return error;
            }

            for (int i = 0; i < bands; i++)
            {
                v0[i] = raw[pair ? 2 * i : i] - offset;
                if (pair)
                {
                    v1[i] = raw[(2 * i) + 1] - offset;
                }
            }

            return null;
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

        string? failure = Huffman(ref bits, type, diff0, diff1, bands, pair, lowDelay, v0, v1, out bool timePair);
        if (failure is not null)
        {
            return failure;
        }

        first[MpsRecord.Coding] = diff0 == 1 ? MpsRecord.CodingTime : MpsRecord.CodingFrequency;
        if (pair)
        {
            second[MpsRecord.Coding] = diff1 == 1 ? MpsRecord.CodingTime : MpsRecord.CodingFrequency;
            int direction = 0;
            // Low delay reads no direction: the differences across time are taken backwards (ISO/IEC 23003-2 Table B.5); libxaac reads one. No file at hand decides it.
            if ((diff0 == 1 || diff1 == 1) && !lowDelay)
            {
                // The direction of a pair coded across time is sent where the two sets leave it open.
                if (diff0 == 1 && !diffTimeBack)
                {
                    direction = 1;
                }
                else if (diff1 != 1)
                {
                    direction = bits.ReadBit() ? 1 : 0;
                }
            }

            int mixed = diff0 != diff1 && timePair ? 1 : 0;
            first[MpsRecord.Direction] = second[MpsRecord.Direction] = direction;
            first[MpsRecord.MixedTime] = second[MpsRecord.MixedTime] = mixed;
        }

        if (attach)
        {
            for (int i = 0; i < bands; i++)
            {
                first[MpsRecord.Lsb] |= (bits.ReadBit() ? 1 : 0) << i;
            }

            if (pair)
            {
                for (int i = 0; i < bands; i++)
                {
                    second[MpsRecord.Lsb] |= (bits.ReadBit() ? 1 : 0) << i;
                }
            }
        }

        return null;
    }

    // ixheaacd_huff_decode: the coding scheme (one or two dimensions, and for two a pair of frequency or time), then the codewords. The values of each set land in v0 and v1 as libxaac's
    // out_data_1 and out_data_2 hold them; timePair says whether two-dimensional codewords pair the sets across time.
    private static string? Huffman(ref AacBits bits, int type, int diff0, int diff1, int bands, bool pair, bool lowDelay, Span<int> v0, Span<int> v1, out bool timePair)
    {
        timePair = false;
        bool twoDimensions = bits.ReadBit();
        if (twoDimensions && bands == 0)
        {
            return "two-dimensional codewords for a data set without bands";
        }

        int pairType = 0;
        if (twoDimensions)
        {
            // Low delay pairs a set of two-dimensional codewords across frequency only, so no bit chooses the direction (libxaac ixheaacd_huff_decode).
            pairType = pair && !lowDelay ? (bits.ReadBit() ? 1 : 0) : 0;
        }

        if (!twoDimensions)
        {
            OneDimension(ref bits, type, diff0, bands, diff0 == 0, v0);
            if (pair)
            {
                OneDimension(ref bits, type, diff1, bands, diff1 == 0, v1);
            }

            return null;
        }

        Span<int> firstValues = stackalloc int[2];
        if (pairType == 0)
        {
            for (int channel = 0; channel < (pair ? 2 : 1); channel++)
            {
                int diff = channel == 0 ? diff0 : diff1;
                Span<int> output = channel == 0 ? v0 : v1;
                int values = bands;
                int skip = 0;
                bool firstBand = diff == 0;
                if (firstBand)
                {
                    values--;
                    skip = 1;
                }

                bool rest = values % 2 != 0;
                if (rest)
                {
                    values--;
                }

                string? error = TwoDimensions(ref bits, type, diff, 0, values, 2, firstBand ? 1 : 0, firstValues, output.Slice(skip), default);
                if (error is not null)
                {
                    return error;
                }

                if (firstBand)
                {
                    output[0] = firstValues[0];
                }

                if (rest)
                {
                    OneDimension(ref bits, type, diff, 1, false, output.Slice(skip + values));
                }
            }

            return null;
        }

        timePair = true;
        int count = bands;
        bool needsFirst = diff0 == 0 || diff1 == 0;
        int offset = 0;
        if (needsFirst)
        {
            count--;
            offset = 1;
        }

        int shared = diff0 == 1 || diff1 == 1 ? 1 : 0;
        string? timeError = TwoDimensions(ref bits, type, shared, 1, count, 1, needsFirst ? 3 : 0, firstValues, v0.Slice(offset), v1.Slice(offset));
        if (timeError is null && needsFirst)
        {
            v0[0] = firstValues[0];
            v1[0] = firstValues[1];
        }

        return timeError;
    }

    // A one-dimensional codeword for each value: the first value of a set coded across frequency uses a tree of its own, and a CLD or ICC value that is not zero has a sign bit.
    private static void OneDimension(ref AacBits bits, int type, int diff, int count, bool firstBand, Span<int> output)
    {
        short[] tree = type switch { Cld => UsacMpsTableData.CldOneDimensional[diff], Icc => UsacMpsTableData.IccOneDimensional[diff], _ => UsacMpsTableData.IpdOneDimensional[diff] };
        int start = 0;
        if (firstBand)
        {
            short[] first = type switch { Cld => UsacMpsTableData.CldFirstBand, Icc => UsacMpsTableData.IccFirstBand, _ => UsacMpsTableData.IpdFirstBand };
            output[0] = -(Leaf(ref bits, first) + 1);
            start = 1;
        }

        for (int i = start; i < count; i++)
        {
            int value = -(Leaf(ref bits, tree) + 1);
            if (type != Ipd && value != 0 && bits.ReadBit())
            {
                value = -value;
            }

            output[i] = value;
        }
    }

    // ixheaacd_mps_huff_dec_{cld,icc,ipd}_2d: the largest absolute value, the first values of the sets that are coded across frequency, then a codeword for every pair of values (or for
    // every value of a time pair) with its sign and swap bits, and the pairs that escaped as PCM. first is a bitmask of the first values to read, into firstValues: 1 for the first value of
    // a frequency pair's channel, 3 for those of both sets of a time pair. A step of 2 stores the two values of each pair next to one another in a; a step of 1 stores the first of each
    // pair in a and the second in b.
    private static string? TwoDimensions(ref AacBits bits, int type, int diff, int pairType, int count, int step, int first, scoped Span<int> firstValues, Span<int> a, Span<int> b)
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
            firstValues[0] = -(Leaf(ref bits, firstTree) + 1);
        }

        if ((first & 2) != 0)
        {
            firstValues[1] = -(Leaf(ref bits, firstTree) + 1);
        }

        short[] tree = (type switch
        {
            Cld => UsacMpsTableData.CldTwoDimensional[((diff * 2) + pairType) * 4 + table],
            Icc => UsacMpsTableData.IccTwoDimensional[((diff * 2) + pairType) * 4 + table],
            _ => UsacMpsTableData.IpdTwoDimensional[((diff * 2) + pairType) * 4 + table],
        });
        Span<int> escapeAt = stackalloc int[MpsRecord.MaxBands];
        int escapes = 0;
        for (int i = 0; i < count; i += step)
        {
            int leaf = Leaf(ref bits, tree);
            if (leaf == 0)
            {
                escapeAt[escapes++] = i;
                continue;
            }

            int value = -(leaf + 1);
            int x = value >> 4;
            int y = value & 0xF;
            int sum = x + y;
            int difference = x - y;
            if (sum > lav)
            {
                x = -sum + ((2 * lav) + 1);
                y = -difference;
            }
            else
            {
                x = sum;
                y = difference;
            }

            if (type != Ipd && x + y != 0 && bits.ReadBit())
            {
                x = -x;
                y = -y;
            }

            if (x - y != 0 && bits.ReadBit())
            {
                (x, y) = (y, x);
            }

            Store(a, b, step, i, x, y);
        }

        if (escapes > 0)
        {
            Span<int> raw = stackalloc int[2 * MpsRecord.MaxBands];
            string? error = PcmValues(ref bits, 2 * escapes, (2 * lav) + 1, raw);
            if (error is not null)
            {
                return error;
            }

            for (int e = 0; e < escapes; e++)
            {
                Store(a, b, step, escapeAt[e], raw[2 * e] - lav, raw[(2 * e) + 1] - lav);
            }
        }

        return null;
    }

    private static void Store(Span<int> a, Span<int> b, int step, int at, int x, int y)
    {
        a[at] = x;
        if (step == 2)
        {
            a[at + 1] = y;
        }
        else
        {
            b[at] = y;
        }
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

    // ixheaacd_mps_pcm_decode: values of levels levels packed in groups of as many values as fit a chunk of whole bits, the first value of a group the most significant. Stores the values
    // in order, without the quantization offset.
    private static string? PcmValues(ref AacBits bits, int count, int levels, scoped Span<int> values)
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

            uint packed = bits.Read(chunk);
            for (int j = length - 1; j >= 0; j--)
            {
                values[i + j] = (int)(packed % (uint)levels);
                packed /= (uint)levels;
            }
        }

        return null;
    }

    // bs_env_shape_data: runs of a value, each a codeword of the reshape tree, until time slots are covered. Stores the value of each time slot (an escape is a run of two zeros).
    private static void EnvelopeShape(ref AacBits bits, int slots, Span<int> values)
    {
        int received = 0;
        while (received < slots)
        {
            int leaf = Leaf(ref bits, UsacMpsTableData.EnvelopeShape);
            int value = leaf == 0 ? 0 : -(leaf + 1) >> 4;
            int length = leaf == 0 ? 2 : (-(leaf + 1) & 0xF) + 1;
            for (int i = received; i < received + length && i < values.Length; i++)
            {
                values[i] = value;
            }

            received += length;
        }
    }
}
