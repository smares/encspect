using System.Numerics;
using Encspect.Formats.Aac;

namespace Encspect.Tests.Formats.Aac;

// The walk's reading of the MPEG Surround 2-1-2 frame (UsacMps.Read) and the values it stores in the record (MpsRecord): frames written here from the syntax of ISO/IEC 23003-3 Table 41 with the
// codewords of the trees, so that each coding of the values (PCM, differences across frequency and time, one and two dimensions, pairs, signs and swaps) is read back as it was written.
// The conformance streams the walk is held to are in scripts/fixtures/usac_conformance.py; the stored values equal libxaac's, which a traced build prints, in all 23 of its MPEG Surround streams.
public class UsacMpsTests
{
    private sealed class Writer
    {
        private readonly List<bool> _bits = [];

        public int Length => _bits.Count;

        public Writer Put(long value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                _bits.Add(((value >> i) & 1) != 0);
            }

            return this;
        }

        // The codeword of a leaf of a tree: the bits from the first node to the entry.
        public Writer Code(short[] tree, int entry)
        {
            List<bool>? path = Find(tree, 0, entry, 0);
            Assert.NotNull(path);
            _bits.AddRange(path!);
            return this;
        }

        public Writer Symbol(short[] tree, int symbol) => Code(tree, -(symbol + 1));

        private static List<bool>? Find(short[] tree, int node, int entry, int depth)
        {
            if (depth > 64)
            {
                return null;
            }

            for (int bit = 0; bit < 2; bit++)
            {
                int next = tree[(node * 2) + bit];
                if (next == entry && next <= 0)
                {
                    return [bit == 1];
                }

                if (next > 0 && Find(tree, next, entry, depth + 1) is { } rest)
                {
                    rest.Insert(0, bit == 1);
                    return rest;
                }
            }

            return null;
        }

        public byte[] Bytes()
        {
            byte[] data = new byte[((_bits.Count + 7) / 8) + 16];
            for (int i = 0; i < _bits.Count; i++)
            {
                if (_bits[i])
                {
                    data[i / 8] |= (byte)(0x80 >> (i % 8));
                }
            }

            return data;
        }
    }

    private static UsacMps.Config Config(int bands = 5, int phaseBands = 2, bool highRate = false, bool phase = false, int shaping = 0, int slots = 32) =>
        new(bands, phaseBands, highRate, phase, shaping, slots);

    private static (string? Error, int[] Record, int[] Figures, int Bits) Run(Writer writer, UsacMps.Config config, bool independent)
    {
        byte[] data = writer.Bytes();
        var bits = new AacBits(data, 0, writer.Length);
        int[] record = new int[MpsRecord.End];
        int[] figures = new int[UsacMps.Figures];
        string? error = UsacMps.Read(ref bits, config, independent, figures, record);
        return (error, record, figures, bits.Position);
    }

    private static int[] Values(int[] record, int kind, int set) =>
        record.AsSpan(MpsRecord.SetAt(kind, set) + MpsRecord.Values, record[MpsRecord.SetAt(kind, set) + MpsRecord.Bands]).ToArray();

    private static int Field(int[] record, int kind, int set, int field) => record[MpsRecord.SetAt(kind, set) + field];

    [Fact]
    public void AFrameWithoutDataHasOneSetAtTheLastSlot()
    {
        var writer = new Writer().Put(0, 2).Put(0, 2);

        (string? error, int[] record, int[] figures, int bits) = Run(writer, Config(), independent: true);

        Assert.Null(error);
        Assert.Equal(writer.Length, bits);
        Assert.Equal(1, record[MpsRecord.Sets]);
        Assert.Equal(31, record[MpsRecord.ParameterSlots]);
        Assert.Equal(1, record[MpsRecord.Independent]);
        Assert.Equal(0, record[MpsRecord.KindAt(MpsRecord.Cld) + MpsRecord.DataSets]);
        Assert.Equal(1, figures[UsacMps.FigureParameterSets]);
    }

    [Fact]
    public void MoreResidualBandsThanTheSyntaxAllowsOnlyMatterWithPhaseCoding()
    {
        var writer = new Writer().Put(0, 2).Put(0, 2);
        Assert.Null(Run(writer, Config(phaseBands: MpsRecord.MaxBands + 1), independent: true).Error);
        Assert.NotNull(Run(new Writer().Put(0, 2).Put(0, 2), Config(phaseBands: MpsRecord.MaxBands + 1, phase: true), independent: true).Error);
    }

    // A configuration without phase bands (bsOttBandsPhase 0), which a damaged unit can still give phase data: two-dimensional codewords have no values to pair.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TwoDimensionalPhaseCodewordsWithoutBandsAreAnError(int pair)
    {
        var writer = new Writer().Put(0, 2).Put(0, 2);
        writer.Put(1, 1).Put(0, 1).Put(3, 2); // phase data, coded
        writer.Put(pair, 1).Put(0, 1).Put(0, 2).Put(0, 1); // pair, coarse, stride, not PCM
        writer.Put(1, 1).Put(1, 1).Put(0, 32); // two dimensions

        (string? error, _, _, _) = Run(writer, Config(phaseBands: 0, phase: true), independent: true);

        Assert.Equal("two-dimensional codewords for a data set without bands", error);
    }

    // ISO/IEC 23003-3 Table 63: allowDiffTimeBack follows the index of the coded data set. A frame coded on its own whose first parameter set sends nothing has no bsDiffType bit (frequency or time) in the data of its
    // second one, which is the first coded set.
    [Fact]
    public void TheFirstCodedDataSetOfAnIndependentFrameHasNoDifferenceAcrossTime()
    {
        var writer = new Writer().Put(0, 1).Put(1, 3);
        writer.Put(0, 2).Put(3, 2);
        writer.Put(0, 1).Put(0, 1).Put(0, 2);
        writer.Put(0, 1).Put(0, 1);
        int[] symbols = [1, 0, 2, 0, 1];
        writer.Symbol(UsacMpsTableData.CldFirstBand, symbols[0]);
        for (int i = 1; i < symbols.Length; i++)
        {
            writer.Symbol(UsacMpsTableData.CldOneDimensional[0], symbols[i]);
            if (symbols[i] != 0)
            {
                writer.Put(0, 1);
            }
        }

        writer.Put(0, 2).Put(0, 2);
        writer.Put(0, 2).Put(0, 2);

        (string? error, int[] record, _, int bits) = Run(writer, Config(highRate: true), independent: true);

        Assert.Null(error);
        Assert.Equal(writer.Length, bits);
        Assert.Equal(1, record[MpsRecord.KindAt(MpsRecord.Cld) + MpsRecord.DataSets]);
        Assert.Equal(MpsRecord.CodingFrequency, Field(record, MpsRecord.Cld, 0, MpsRecord.Coding));
        Assert.Equal(symbols, Values(record, MpsRecord.Cld, 0));
    }

    [Fact]
    public void PcmValuesAreStoredWithTheirQuantizationOffsetTakenOff()
    {
        // CLD, coarse (15 levels, offset 7), five bands: a four bit value each; ICC, coarse (4 levels), stride 1 (three data bands): two bits each.
        var frame = new Writer().Put(3, 2);
        frame.Put(0, 1).Put(1, 1).Put(0, 2).Put(1, 1);
        foreach (int value in new[] { 0, 7, 14, 3, 9 })
        {
            frame.Put(value, 4);
        }

        frame.Put(3, 2).Put(0, 1).Put(1, 1).Put(1, 2).Put(1, 1);
        foreach (int value in new[] { 1, 3, 0 })
        {
            frame.Put(value, 2);
        }

        (string? error, int[] record, _, int bits) = Run(frame, Config(), independent: true);

        Assert.Null(error);
        Assert.Equal(frame.Length, bits);
        Assert.Equal(1, record[MpsRecord.KindAt(MpsRecord.Cld) + MpsRecord.DataSets]);
        Assert.Equal(new[] { -7, 0, 7, -4, 2 }, Values(record, MpsRecord.Cld, 0));
        Assert.Equal(MpsRecord.CodingPcm, Field(record, MpsRecord.Cld, 0, MpsRecord.Coding));
        Assert.Equal(1, Field(record, MpsRecord.Cld, 0, MpsRecord.Coarse));
        Assert.Equal(new[] { 1, 3, 0 }, Values(record, MpsRecord.Icc, 0));
        Assert.Equal(1, Field(record, MpsRecord.Icc, 0, MpsRecord.Stride));
        Assert.Equal(3, Field(record, MpsRecord.Icc, 0, MpsRecord.Bands));
    }

    [Fact]
    public void FrequencyDifferencesInOneDimensionHaveTheirSignsAndAFirstValue()
    {
        // Fine CLD, one set, independent: the first set has no frame before, so no direction is sent; one dimension, the first value of its own tree, then four values with signs.
        var writer = new Writer().Put(3, 2).Put(0, 1).Put(0, 1).Put(0, 2).Put(0, 1).Put(0, 1);
        writer.Symbol(UsacMpsTableData.CldFirstBand, 7);
        int[] symbols = [0, 2, 1, 3];
        int[] signs = [0, 1, 0, 1];
        for (int i = 0; i < 4; i++)
        {
            writer.Symbol(UsacMpsTableData.CldOneDimensional[0], symbols[i]);
            if (symbols[i] != 0)
            {
                writer.Put(signs[i], 1);
            }
        }

        writer.Put(0, 2);

        (string? error, int[] record, _, int bits) = Run(writer, Config(), independent: true);

        Assert.Null(error);
        Assert.Equal(writer.Length, bits);
        Assert.Equal(new[] { 7, 0, -2, 1, -3 }, Values(record, MpsRecord.Cld, 0));
        Assert.Equal(MpsRecord.CodingFrequency, Field(record, MpsRecord.Cld, 0, MpsRecord.Coding));
        Assert.Equal(0, Field(record, MpsRecord.Cld, 0, MpsRecord.Pair));
    }

    [Theory]
    [InlineData(1, 1, false, 0)]
    [InlineData(1, 0, true, 0)]
    [InlineData(1, 0, true, 1)]
    public void APairOfSetsAcrossTimeStoresItsCodingsAndDirection(int diff0, int diff1, bool sendsDirection, int direction)
    {
        // Two parameter sets of a frame that is not independent, both coded as one pair of fine CLD data in one dimension.
        var writer = new Writer().Put(0, 1).Put(1, 3).Put(0, 1);
        writer.Put(3, 2).Put(3, 2);
        writer.Put(1, 1).Put(0, 1).Put(0, 2).Put(0, 1).Put(diff0, 1).Put(diff1, 1).Put(0, 1);
        int[][] symbols = [[1, 0, 2, 0, 1], [0, 1, 0, 3, 2]];
        for (int set = 0; set < 2; set++)
        {
            int diff = set == 0 ? diff0 : diff1;
            for (int i = 0; i < 5; i++)
            {
                if (diff == 0 && i == 0)
                {
                    writer.Symbol(UsacMpsTableData.CldFirstBand, symbols[set][i]);
                    continue;
                }

                writer.Symbol(UsacMpsTableData.CldOneDimensional[diff], symbols[set][i]);
                if (symbols[set][i] != 0)
                {
                    writer.Put(1, 1);
                }
            }
        }

        if (sendsDirection)
        {
            writer.Put(direction, 1);
        }

        // The ICC data modes of the two sets, then their smoothing modes.
        writer.Put(0, 2).Put(0, 2);
        writer.Put(0, 2).Put(0, 2);

        (string? error, int[] record, _, int bits) = Run(writer, Config(highRate: true), independent: false);

        Assert.Null(error);
        Assert.Equal(writer.Length, bits);
        Assert.Equal(2, record[MpsRecord.Sets]);
        Assert.Equal(new[] { 15, 31 }, record.AsSpan(MpsRecord.ParameterSlots, 2).ToArray());
        Assert.Equal(0, record[MpsRecord.Independent]);
        Assert.Equal(2, record[MpsRecord.KindAt(MpsRecord.Cld) + MpsRecord.DataSets]);
        Assert.Equal(1, Field(record, MpsRecord.Cld, 0, MpsRecord.Pair));
        Assert.Equal(2, Field(record, MpsRecord.Cld, 1, MpsRecord.Pair));
        Assert.Equal(diff0 == 1 ? MpsRecord.CodingTime : MpsRecord.CodingFrequency, Field(record, MpsRecord.Cld, 0, MpsRecord.Coding));
        Assert.Equal(diff1 == 1 ? MpsRecord.CodingTime : MpsRecord.CodingFrequency, Field(record, MpsRecord.Cld, 1, MpsRecord.Coding));
        Assert.Equal(sendsDirection ? direction : 0, Field(record, MpsRecord.Cld, 0, MpsRecord.Direction));
        Assert.Equal(0, Field(record, MpsRecord.Cld, 0, MpsRecord.MixedTime));
        Assert.Equal(new[] { diff0 == 0 ? 1 : -1, 0, -2, 0, -1 }, Values(record, MpsRecord.Cld, 0));
        Assert.Equal(new[] { 0, -1, 0, -3, -2 }, Values(record, MpsRecord.Cld, 1));
    }

    [Fact]
    public void ATimePairOfTwoDimensionalCodewordsHasItsSignsSwapsAndFirstValues()
    {
        // Fine CLD in two dimensions, a time pair of a time set and a frequency set (libxaac's mixed time pair): both sets' first values after the largest absolute value, then a codeword for
        // each of the four values of both sets with a sign bit and a swap bit where the values need them.
        var writer = new Writer().Put(0, 1).Put(1, 3).Put(0, 1);
        writer.Put(3, 2).Put(3, 2);
        writer.Put(1, 1).Put(0, 1).Put(0, 2).Put(0, 1).Put(1, 1).Put(0, 1);
        writer.Put(1, 1).Put(1, 1);
        writer.Symbol(UsacMpsTableData.LargestAbsoluteValue, 0);
        writer.Symbol(UsacMpsTableData.CldFirstBand, 4).Symbol(UsacMpsTableData.CldFirstBand, 9);
        short[] tree = UsacMpsTableData.CldTwoDimensional[((1 * 2) + 1) * 4 + 0];
        // (1, 0) is the pair (1, 1) with a sign bit 0; (2, 1) folds to (3, 1): sign 1 makes it (-3, -1), swap 1 makes it (-1, -3).
        writer.Symbol(tree, (1 << 4) | 0).Put(0, 1);
        writer.Symbol(tree, (2 << 4) | 1).Put(1, 1).Put(1, 1);
        writer.Symbol(tree, (1 << 4) | 0).Put(1, 1);
        writer.Symbol(tree, (2 << 4) | 1).Put(0, 1).Put(0, 1);
        writer.Put(1, 1);
        writer.Put(0, 2).Put(0, 2);
        writer.Put(0, 2).Put(0, 2);

        (string? error, int[] record, _, int bits) = Run(writer, Config(highRate: true), independent: false);

        Assert.Null(error);
        Assert.Equal(writer.Length, bits);
        Assert.Equal(MpsRecord.CodingTime, Field(record, MpsRecord.Cld, 0, MpsRecord.Coding));
        Assert.Equal(MpsRecord.CodingFrequency, Field(record, MpsRecord.Cld, 1, MpsRecord.Coding));
        Assert.Equal(1, Field(record, MpsRecord.Cld, 0, MpsRecord.MixedTime));
        Assert.Equal(1, Field(record, MpsRecord.Cld, 1, MpsRecord.Direction));
        Assert.Equal(new[] { 4, 1, -1, -1, 3 }, Values(record, MpsRecord.Cld, 0));
        Assert.Equal(new[] { 9, 1, -3, -1, 1 }, Values(record, MpsRecord.Cld, 1));
    }

    [Fact]
    public void AReservedFrequencyResolutionIsAnError()
    {
        (string? error, _, _, _) = Run(new Writer().Put(0, 8), Config(bands: 0), independent: true);

        Assert.Contains("reserved", error);
    }

    [Theory]
    [InlineData(32, new[] { 0, 5, 31 })]
    [InlineData(32, new[] { 31 })]
    [InlineData(32, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 })]
    [InlineData(32, new[] { 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31 })]
    [InlineData(64, new[] { 3, 40, 41, 63 })]
    [InlineData(64, new[] { 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63 })]
    public void TransientSlotsAreUnpackedFromTheirCombinatorialCodeword(int slots, int[] transient)
    {
        // The codeword of a set of p slots c1 < ... < cp is the sum of C(cj, j); it is as long as the bits C(slots, p) takes (ISO/IEC 23003-3 7.11).
        int count = transient.Length;
        BigInteger codeword = 0;
        for (int j = 1; j <= count; j++)
        {
            codeword += Binomial(transient[j - 1], j);
        }

        int length = (int)Math.Ceiling(BigInteger.Log(Binomial(slots, count), 2) - 1e-9);
        var writer = new Writer().Put(0, 2).Put(0, 2).Put(1, 1).Put(count - 1, slots == 32 ? 4 : 5);
        for (int i = length - 1; i >= 0; i--)
        {
            writer.Put((long)((codeword >> i) & 1), 1);
        }

        for (int i = 0; i < count; i++)
        {
            writer.Put(i % 8, 3);
        }

        (string? error, int[] record, int[] figures, int bits) = Run(writer, Config(shaping: 3, slots: slots), independent: true);

        Assert.Null(error);
        Assert.Equal(writer.Length, bits);
        Assert.Equal(1, record[MpsRecord.TsdEnable]);
        Assert.Equal(count, record[MpsRecord.TsdSlots]);
        Assert.Equal(2, figures[UsacMps.FigureTemporalShaping]);
        for (int slot = 0; slot < slots; slot++)
        {
            bool marked = ((record[MpsRecord.TsdMask + (slot >> 5)] >> (slot & 31)) & 1) != 0;
            Assert.Equal(Array.IndexOf(transient, slot) >= 0, marked);
            if (marked)
            {
                Assert.Equal(Array.IndexOf(transient, slot) % 8, record[MpsRecord.TsdPhase + slot]);
            }
        }
    }

    private static BigInteger Binomial(int n, int k)
    {
        BigInteger result = 1;
        for (int i = 1; i <= k; i++)
        {
            result = result * (n - k + i) / i;
        }

        return k > n ? 0 : result;
    }

    [Fact]
    public void TheSealedRecordHoldsTheChannelSlotsThenTheSbrSlotsThenTheMpsSlots()
    {
        var store = new RecordStore();
        store.Begin(BlockRecord.KindMps, 0);
        store.BeginSbr(1)[MpsRecord.ChannelSlot] = 11;
        store.BeginMps(2)[MpsRecord.Element] = 22;
        store.BeginMps(3)[MpsRecord.Element] = 33;

        ReadOnlySpan<int> record = store.Seal();

        Assert.Equal(4 * BlockRecord.Stride, record.Length);
        Assert.Equal(1, record[BlockRecord.SbrSlots]);
        Assert.Equal(2, record[BlockRecord.MpsSlots]);
        Assert.Equal(BlockRecord.KindSbr, record[BlockRecord.Stride + BlockRecord.Kind]);
        Assert.Equal(BlockRecord.KindMps, record[(2 * BlockRecord.Stride) + BlockRecord.Kind]);
        Assert.Equal(22, record[(2 * BlockRecord.Stride) + MpsRecord.Element]);
        Assert.Equal(33, record[(3 * BlockRecord.Stride) + MpsRecord.Element]);
        store.Reset();
        Assert.Equal(0, store.MpsCount);
    }

    [Fact]
    public void TheEnvelopeShapeOfAChannelIsStoredForEachTimeSlot()
    {
        // bsTempShapeConfig 2: the frame's flag, the two channels' flags (the first only), then the first channel's runs: (value, length) 2 x 8, a run of two zeros, 1 x 8 twice and 3 x 6.
        var writer = new Writer().Put(0, 2).Put(0, 2).Put(1, 1).Put(1, 1).Put(0, 1);
        writer.Symbol(UsacMpsTableData.EnvelopeShape, (2 << 4) | 7);
        writer.Symbol(UsacMpsTableData.EnvelopeShape, (0 << 4) | 1);
        writer.Symbol(UsacMpsTableData.EnvelopeShape, (1 << 4) | 7).Symbol(UsacMpsTableData.EnvelopeShape, (1 << 4) | 7);
        writer.Symbol(UsacMpsTableData.EnvelopeShape, (3 << 4) | 5);

        (string? error, int[] record, _, int bits) = Run(writer, Config(shaping: 2), independent: true);

        Assert.Null(error);
        Assert.Equal(writer.Length, bits);
        Assert.Equal(1, record[MpsRecord.GesEnable]);
        Assert.Equal(0, record[MpsRecord.GesEnable + 1]);
        int[] expected = [.. Enumerable.Repeat(2, 8), 0, 0, .. Enumerable.Repeat(1, 16), .. Enumerable.Repeat(3, 6)];
        Assert.Equal(expected, record.AsSpan(MpsRecord.EnvelopeShape, 32).ToArray());
    }

    [Fact]
    public void ThePhaseDataAndTheSmoothingOfASetAreStored()
    {
        // Phase coding with the opd smoothing flag and IPD data in PCM (coarse, 8 levels, two bands); a smoothing mode 3 with a stride of 5, which makes one group of the five bands.
        var writer = new Writer().Put(0, 1).Put(0, 3);
        writer.Put(0, 2).Put(0, 2);
        writer.Put(1, 1).Put(1, 1);
        writer.Put(3, 2).Put(0, 1).Put(1, 1).Put(0, 2).Put(1, 1).Put(5, 3).Put(2, 3);
        writer.Put(3, 2).Put(1, 2).Put(2, 2).Put(0b1, 1);

        (string? error, int[] record, int[] figures, int bits) = Run(writer, Config(highRate: true, phase: true), independent: true);

        Assert.Null(error);
        Assert.Equal(writer.Length, bits);
        Assert.Equal(1, record[MpsRecord.PhaseMode]);
        Assert.Equal(1, record[MpsRecord.OpdSmoothing]);
        Assert.Equal(new[] { 5, 2 }, Values(record, MpsRecord.Ipd, 0));
        Assert.Equal(3, record[MpsRecord.SmoothMode]);
        Assert.Equal(1, record[MpsRecord.SmoothTime]);
        Assert.Equal(2, record[MpsRecord.SmoothStride]);
        Assert.Equal(1, record[MpsRecord.SmoothData]);
        Assert.Equal(1, figures[UsacMps.FigurePhase]);
        Assert.Equal(1, figures[UsacMps.FigureSmoothing]);
    }
}
