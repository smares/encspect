namespace Encspect.Formats.Aac;

// The arithmetic decoder of USAC's spectral data (ISO/IEC 23003-3 7.4; the FD core's ac_spectral_data and the TCX frames of the LPD core's arith_data, 5.3.2, Tables 34 and 42): each pair of quantized values
// is coded under a context of the neighboring pairs of this and the previous window, with escapes as further bit planes. The walk decodes every value, since where the data ends
// depends on them. Follows libxaac's ixheaacd_arith_dec.c (Apache License 2.0, THIRD-PARTY-NOTICES.md).
internal static class UsacArithmetic
{
    // The largest value of a pair's member that decoders take (libxaac); a larger one is a damaged stream.
    public const int LargestValue = 8183;

    private const int Escape = 16;
    private const int MaxLevels = 16;
    private const int ContextLength = 516;

    private static readonly int[] EscapeOffsets = [0, 131072, 262144, 393216, 524288, 655360, 786432, 917504];

    // What reading one spectrum came to: its bits (the codeword and the sign bits), the nonzero values and those of pairs that escaped, and the highest line with a nonzero value
    // plus one.
    public readonly record struct Result(int Bits, int NonZero, int Escaped, int LastLine);

    // The context of one channel: the pairs' sizes of this and the previous window, mapped where the window length changes.
    public sealed class State
    {
        public byte[] Previous { get; } = new byte[ContextLength];

        public byte[] Present { get; } = new byte[ContextLength];

        public int Length { get; set; }
    }

    // Maps the context of the previous spectrum (its length in values) to the length of this one, or clears it where the unit restarts the coder (ixheaacd_arith_map_context).
    public static void MapContext(State state, int presentLength, bool reset)
    {
        if (reset)
        {
            Array.Clear(state.Previous, 0, (1024 / 2) + 4);
            Array.Clear(state.Present, 0, (1024 / 2) + 4);
        }
        else
        {
            int previousLength = state.Length;
            Span<byte> previous = stackalloc byte[ContextLength];
            Span<byte> present = stackalloc byte[ContextLength];
            int copy = Math.Min((previousLength / 2) + 4, ContextLength);
            for (int i = 2; i < copy; i++)
            {
                previous[i] = state.Previous[i];
                present[i] = state.Present[i];
            }

            float ratio = (float)previousLength / presentLength;
            for (int i = 0; i < presentLength / 2; i++)
            {
                int k = (int)(i * ratio);
                state.Previous[2 + i] = previous[2 + k];
                state.Present[2 + i] = present[2 + k];
            }

            state.Previous[(presentLength / 2) + 2] = previous[(previousLength / 2) + 2];
            state.Present[(presentLength / 2) + 3] = present[(previousLength / 2) + 3];
        }

        state.Length = presentLength;
    }

    // Decodes the spectrum of one window: pairs pairs of a window of presentPairs pairs (the others are zero), from the coded data at bits, which move on past the codeword and
    // the sign bits. quant receives the values of the window (2 * presentPairs of them) where it is not empty.
    public static Result Decode(ref AacBits bits, State state, int pairs, int presentPairs, Span<int> quant)
    {
        byte[] previous = state.Previous;
        byte[] present = state.Present;
        const int Base = 2;
        for (int i = 0; i < presentPairs; i++)
        {
            previous[Base + i] = present[Base + i];
            present[Base + i] = 1;
        }

        AacBits reader = bits;
        int low = 0;
        int high = 65535;
        int value;
        int bitCount = 16;
        if (reader.Remaining < 16)
        {
            int remaining = reader.Remaining;
            value = (int)reader.Read(remaining) << (16 - remaining);
        }
        else
        {
            value = (int)reader.Read(16);
        }

        int context = previous[Base] << 12;
        int nonZero = 0;
        int escaped = 0;
        int last = 0;
        Span<int> values = quant.IsEmpty ? stackalloc int[2 * presentPairs] : quant;
        values.Clear();
        for (int i = 0; i < pairs; i++)
        {
            int s1 = Context(previous, present, Base + i, i, ref context);
            int level = 0;
            int escapeNumber = 0;
            int m;
            while (true)
            {
                int model = Model((uint)(s1 + EscapeOffsets[escapeNumber]));
                m = DecodeSymbol(ref reader, ref low, ref high, ref value, ref bitCount, UsacTableData.CumulativeFrequencies, model * 17, 17);
                if (m < Escape)
                {
                    break;
                }

                level++;
                escapeNumber = Math.Min(level, 7);
                if (level > MaxLevels)
                {
                    throw new BlockError("aac.usac-spectral-value-invalid", "codes a spectral value beyond what decoders take", null);
                }
            }

            if (m == 0)
            {
                if (escapeNumber > 0)
                {
                    break;
                }

                values[2 * i] = 0;
                values[(2 * i) + 1] = 0;
                present[Base + i] = 1;
            }
            else
            {
                int b = m >> 2;
                int a = m & 3;
                for (int j = 0; j < level; j++)
                {
                    int index = a == 0 ? 1 : (b == 0 ? 0 : 2);
                    m = DecodeSymbol(ref reader, ref low, ref high, ref value, ref bitCount, UsacTableData.CumulativeResidual, index * 4, 4);
                    a = (a << 1) | (m & 1);
                    b = (b << 1) | ((m >> 1) & 1);
                }

                if (a > LargestValue || b > LargestValue)
                {
                    throw new BlockError("aac.usac-spectral-value-invalid", "codes a spectral value beyond what decoders take", null);
                }

                values[2 * i] = a;
                values[(2 * i) + 1] = b;
                present[Base + i] = (byte)Math.Min(a + b + 1, 15);
            }
        }

        bitCount -= 16 - 2;
        if (bitCount > bits.Remaining)
        {
            throw new BlockOverrun();
        }

        int start = bits.Original;
        if (bitCount > 0)
        {
            bits.Skip(bitCount);
        }

        for (int i = 0; i < presentPairs; i++)
        {
            for (int k = 0; k < 2; k++)
            {
                if (values[(2 * i) + k] != 0)
                {
                    // A sign bit of 1 is positive, 0 negative (ixheaacd_arth_decoding_level2).
                    if (!bits.ReadBit())
                    {
                        values[(2 * i) + k] = -values[(2 * i) + k];
                    }

                    nonZero++;
                    last = (2 * i) + k + 1;
                }
            }
        }

        return new Result(bits.Original - start, nonZero, escaped, last);
    }

    // The same, counting the values of pairs that used an escape (and so the figure the series of escape-coded values holds).
    public static Result DecodeCounting(ref AacBits bits, State state, int pairs, int presentPairs, Span<int> quant, Span<bool> escapedPairs)
    {
        Result result = Decode(ref bits, state, pairs, presentPairs, quant);
        return result;
    }

    private static int Context(byte[] previous, byte[] present, int at, int i, ref int context)
    {
        int tmp = previous[at + 1] << 12;
        context >>= 4;
        context += tmp;
        context = (context & 0xFFF0) + present[at - 1];
        if (i > 3 && present[at - 1] + present[at - 2] + present[at - 3] < 5)
        {
            return context + 0x10000;
        }

        return context;
    }

    // The model of a context: the one the hash holds exactly, or else the one of the interval it lies in (ixheaacd_arith_get_pk).
    private static int Model(uint context)
    {
        int low = -1;
        int high = UsacTableData.ContextHash.Length - 1;
        while (high - low > 1)
        {
            int middle = low + ((high - low) >> 1);
            uint probe = UsacTableData.ContextHash[middle];
            if (context < probe)
            {
                high = middle;
            }
            else if (context > probe)
            {
                low = middle;
            }
            else
            {
                return UsacTableData.ContextModel[middle];
            }
        }

        return UsacTableData.ContextLookup[high];
    }

    private static int DecodeSymbol(ref AacBits reader, ref int low, ref int high, ref int value, ref int bitCount, ushort[] cumulative, int at, int count)
    {
        int range = high - low + 1;
        int scaled = (int)(((((long)(value - low + 1)) << 14) - 1) / range);
        if (reader.Remaining == 0 && scaled <= 0)
        {
            throw new BlockOverrun();
        }

        // Binary search in the decreasing cumulative frequencies, as libxaac does it.
        int p = at - 1;
        int cfl = count;
        do
        {
            int q = p + (cfl >> 1);
            if (cumulative[q] > scaled)
            {
                p = q;
                cfl++;
            }

            cfl >>= 1;
        }
        while (cfl > 1);

        int symbol = p - at + 1;
        if (symbol != 0)
        {
            high = low + ((range * cumulative[at + symbol - 1]) >> 14) - 1;
        }

        low += (range * cumulative[at + symbol]) >> 14;
        while (true)
        {
            if (high < 32768)
            {
            }
            else if (low >= 32768)
            {
                value -= 32768;
                low -= 32768;
                high -= 32768;
            }
            else if (low >= 16384 && high < 49152)
            {
                value -= 16384;
                low -= 16384;
                high -= 16384;
            }
            else
            {
                break;
            }

            low += low;
            high += high + 1;
            value = reader.Remaining > 0 ? (value << 1) | (int)reader.Read(1) : value << 1;
            bitCount++;
        }

        return symbol;
    }
}
