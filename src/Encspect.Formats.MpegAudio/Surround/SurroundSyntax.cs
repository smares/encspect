using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Surround;

// The bits of an MP3 Surround element behind its CRC: the configuration, the layers, the parameter block, the refinement of the levels and the coherence
// block, most significant bit first, as the clean-room description states them and docs/formats/mpeg-audio.md sets them out. Positions count bits from the
// element's start. An element has at most 255 bytes and 9 layers, which bounds what a read does.

internal enum SurroundError : byte
{
    None,
    DataEnds,
    LevelOutOfRange,
    FillingBits,
}

internal readonly record struct SurroundLayer(int Type, int SizeBits);

internal sealed record SurroundConfig(bool IsShortForm, int Version, bool IsSupportedBit, int? GainCode, SurroundLayer[] Layers)
{
    public const int DefaultGainCode = 13;

    // Versions 1 and 2 with the bit that must be 1.
    public bool IsAccepted => IsSupportedBit && Version is 1 or 2;

    // Whether the synthesis restarts where this configuration follows the other.
    public bool Restarts(SurroundConfig other) => IsShortForm != other.IsShortForm || Version != other.Version;

    public bool Matches(SurroundConfig other) =>
        IsShortForm == other.IsShortForm && Version == other.Version && IsSupportedBit == other.IsSupportedBit && GainCode == other.GainCode && Layers.AsSpan().SequenceEqual(other.Layers);

    // The downmix gain: 0.63 in version 1, from the 7-bit code in version 2.
    public double Gain
    {
        get
        {
            int g = GainCode ?? DefaultGainCode;
            return Version != 2 || g == 8 ? 0.63 : DetMath.Pow(2.0, (g <= 92 ? g - 12 : (2 * g) - 104) / 6.0);
        }
    }
}

// The values that differences over time refer to: the coarse levels and the coherence of the last set of the element before, and which of the
// parameters are known (bits 0 to 4 the level parameters, bit 5 the coherence).
internal sealed class SurroundBase
{
    public const int LevelsKnown = 0x1F;
    public const int CoherenceKnown = 0x20;

    public short[] Levels { get; } = new short[SurroundSyntax.LevelParameters * SurroundSyntax.Bands];

    public short[] Coherence { get; } = new short[SurroundSyntax.Bands];

    public int Known { get; set; }

    public SurroundBase() => Reset();

    // As before the first element: levels in the middle, channels fully alike.
    public void Reset()
    {
        Levels.AsSpan().Fill(SurroundSyntax.MiddleLevel);
        Coherence.AsSpan().Fill(SurroundSyntax.FullCoherence);
        Known = LevelsKnown | CoherenceKnown;
    }

    public void CopyFrom(SurroundBase other)
    {
        other.Levels.CopyTo(Levels, 0);
        other.Coherence.CopyTo(Coherence, 0);
        Known = other.Known;
    }
}

// How one parameter (a channel's levels, or the coherence) is coded.
internal struct SurroundCoding
{
    public bool IsPlain;
    public bool TimeDifferenceFirst;
    public bool TimeDifferenceSecond;
    public int From;
    public int To;
}

// What one element holds. An instance is reused from element to element.
internal sealed class SurroundData
{
    public SurroundError Error;

    // The configuration in force: the element's own, or the last one where it repeats it; null before any.
    public SurroundConfig? Config;
    public bool IsRepeated;
    public int ConfigurationFrom;
    public int ConfigurationTo;

    public bool HasBlock;
    public int BlockFrom;
    public int BlockTo;
    public readonly int[] Active = new int[2];
    public bool IsIndependentStart;
    public bool IsBackward;
    public int IndependentAt;
    public int BackwardAt;
    public readonly SurroundCoding[] Levels = new SurroundCoding[SurroundSyntax.LevelParameters];

    // Level indices 0 to 16 after the refinement: set, parameter, band.
    public readonly short[] Indices = new short[2 * SurroundSyntax.LevelParameters * SurroundSyntax.Bands];
    public readonly bool[] IsRefined = new bool[2];
    public readonly int[] RefinementFrom = new int[2];
    public readonly int[] RefinementTo = new int[2];
    public bool HasLevels;

    // A level builds on an element that is missing: the number of refinement bits, and so where everything behind them lies, is unknown.
    public bool IsBaseMissing;

    public bool HasCoherence;
    public bool IsCoherenceValid;
    public bool IsCoherenceIndependent;
    public SurroundCoding CoherenceCoding;
    public readonly short[] Coherence = new short[2 * SurroundSyntax.Bands];

    public int ConverterFlag;
    public int ConverterFrom;
    public int ConverterTo;

    public readonly List<(int Type, int From, int To)> Skipped = [];
    public int PaddingFrom;
    public int PaddingTo;

    public void Reset()
    {
        Error = SurroundError.None;
        Config = null;
        IsRepeated = false;
        ConfigurationFrom = ConfigurationTo = BlockFrom = BlockTo = 0;
        HasBlock = HasLevels = IsBaseMissing = HasCoherence = IsCoherenceValid = false;
        ConverterFlag = -1;
        Array.Clear(IsRefined);
        Skipped.Clear();
        PaddingFrom = PaddingTo = 0;
    }
}

internal static class SurroundSyntax
{
    public const int LevelParameters = 5;
    public const int Bands = 20;
    public const int LfeParameter = 2;
    public const int MiddleLevel = 4;
    public const int LevelSteps = 17;
    public const int FullCoherence = 7;

    private const int ParameterLayer = 1;
    private const int ConverterLayer = 2;
    private const int CoherenceLayer = 3;

    // Where the coarse values a crafted stream of differences drifts to are held: far outside every valid value.
    private const int Drift = 1000;

    public static int BandsOf(int parameter) => parameter == LfeParameter ? 1 : Bands;

    // Reads the element, whose CRC the caller has checked. last is the last configuration received, and basis holds what differences over time refer to,
    // which the element replaces: a parameter is known afterwards where it needs nothing unknown.
    public static void Read(ReadOnlySpan<byte> element, SurroundConfig? last, SurroundBase basis, SurroundData data)
    {
        ReadElement(element, last, basis, data);

        // An element has a coherence layer that was not read, behind an error or a layer that ends it: the values kept are older ones, which the next element
        // does not refer to.
        if (!data.HasCoherence && data.Config is { IsAccepted: true } own && Array.Exists(own.Layers, l => l.Type == CoherenceLayer))
        {
            basis.Known &= ~SurroundBase.CoherenceKnown;
        }
    }

    private static void ReadElement(ReadOnlySpan<byte> element, SurroundConfig? last, SurroundBase basis, SurroundData data)
    {
        data.Reset();
        var bits = new Reader(element[SurroundElement.HeaderBytes..]);
        data.ConfigurationFrom = bits.Position;
        data.IsRepeated = bits.Flag();
        SurroundConfig? config = last;
        if (!data.IsRepeated)
        {
            config = ReadConfig(ref bits);
            if (last is not null && !bits.IsOverrun && config.Restarts(last))
            {
                basis.Reset();
            }
        }

        data.ConfigurationTo = bits.Position;
        if (bits.IsOverrun)
        {
            data.Error = SurroundError.DataEnds;
            basis.Known = 0;
            return;
        }

        data.Config = config;
        if (config is null || !config.IsAccepted)
        {
            basis.Known = 0;
            return;
        }

        bool hasParameters = false;
        bool isEnded = false;
        for (int i = 0; i < config.Layers.Length; i++)
        {
            SurroundLayer layer = config.Layers[i];
            int size = -1;
            if (layer.SizeBits > 0)
            {
                size = (int)bits.Read(layer.SizeBits);
                if (bits.IsOverrun || size > bits.Left)
                {
                    data.Error = data.HasLevels ? data.Error : SurroundError.DataEnds;
                    break;
                }
            }

            int from = bits.Position;
            if (layer.Type == ParameterLayer && !hasParameters)
            {
                hasParameters = true;
                Reader block = size < 0 ? bits : bits.Confined(size);
                ReadBlock(ref block, basis, data);
                bits.Position = size < 0 ? block.Position : from + size;
                if (data.Error != SurroundError.None)
                {
                    break;
                }

                if (size < 0 && data.IsBaseMissing)
                {
                    basis.Known &= SurroundBase.LevelsKnown;
                    return;
                }
            }
            else if (layer.Type == ConverterLayer)
            {
                int length = size < 0 ? 8 : size;
                if (length > 0)
                {
                    data.ConverterFlag = bits.Flag() ? 1 : 0;
                    data.ConverterFrom = from;
                    data.ConverterTo = from + length;
                    bits.Position = from + length;
                    if (bits.IsOverrun)
                    {
                        data.Error = SurroundError.DataEnds;
                        break;
                    }
                }
            }
            else if (layer.Type == CoherenceLayer)
            {
                Reader block = size < 0 ? bits : bits.Confined(size);
                ReadCoherence(ref block, basis, data);
                if (size < 0)
                {
                    // Fraunhofer's decoder does not know this layer, so without a size it ends the element: nothing behind it counts. Where it is the last
                    // one, the filling bits belong to what is shown only.
                    bits.Position = block.Position;
                    if (i == config.Layers.Length - 1)
                    {
                        data.IsCoherenceValid &= ReadFilling(ref bits, data);
                    }

                    isEnded = true;
                    break;
                }

                bits.Position = from + size;
            }
            else if (size >= 0)
            {
                data.Skipped.Add((layer.Type, from, from + size));
                bits.Position = from + size;
            }
            else
            {
                // A layer of an unknown type, or a second parameter block, without a size: its end, and the element's, is unknown.
                data.Skipped.Add((layer.Type, from, bits.End));
                return;
            }
        }

        if (data.Error == SurroundError.None && !isEnded && !ReadFilling(ref bits, data))
        {
            data.Error = SurroundError.FillingBits;
        }

        if (!data.HasLevels)
        {
            basis.Known &= SurroundBase.CoherenceKnown;
        }
    }

    // The bits up to the next byte boundary, which are there and 0.
    private static bool ReadFilling(ref Reader bits, SurroundData data)
    {
        int count = (8 - (bits.Position % 8)) % 8;
        data.PaddingFrom = bits.Position;
        data.PaddingTo = Math.Min(bits.Position + count, bits.End);
        return count == 0 || (bits.Read(count) == 0 && !bits.IsOverrun);
    }

    private static SurroundConfig ReadConfig(ref Reader bits)
    {
        bool isShort = bits.Flag();
        int version = 1;
        bool isSupported = true;
        if (!isShort)
        {
            version = (int)bits.Read(3);
            isSupported = bits.Flag();
        }

        // What follows is known for the two versions only.
        if (version is not (1 or 2) || !isSupported)
        {
            return new SurroundConfig(isShort, version, isSupported, null, []);
        }

        int? gain = version == 2 && bits.Flag() ? (int)bits.Read(7) : null;
        var layers = new SurroundLayer[bits.Flag() ? (int)bits.Read(3) + 2 : 1];
        layers[0] = new SurroundLayer(ParameterLayer, 0);
        for (int i = 1; i < layers.Length; i++)
        {
            int type = (int)bits.Read(6);
            int sizeBits = i < layers.Length - 1 && bits.Flag() ? (int)bits.Read(4) + 1 : 0;
            layers[i] = new SurroundLayer(type, sizeBits);
        }

        return new SurroundConfig(isShort, version, isSupported, gain, layers);
    }

    private static void ReadBlock(ref Reader bits, SurroundBase basis, SurroundData data)
    {
        data.HasBlock = true;
        data.BlockFrom = bits.Position;
        for (int set = 0; set < 2; set++)
        {
            data.Active[set] = (int)bits.Read(6);
        }

        data.IndependentAt = bits.Position;
        data.IsIndependentStart = bits.Flag();
        int plain = (int)bits.Read(LevelParameters);
        data.BackwardAt = bits.Position;
        data.IsBackward = plain != 0x1F && bits.Flag();

        Span<short> coarse = data.Indices;
        coarse.Clear();
        Span<int> differences = stackalloc int[2 * Bands];
        int known = basis.Known & SurroundBase.LevelsKnown;
        for (int p = 0; p < LevelParameters; p++)
        {
            int count = BandsOf(p);
            ref SurroundCoding coding = ref data.Levels[p];
            coding = default;
            coding.From = bits.Position;
            coding.IsPlain = (plain & (0x10 >> p)) != 0;
            differences.Clear();
            if (coding.IsPlain)
            {
                ReadGrouped(ref bits, 9, count * 2, differences);
                for (int b = 0; b < count; b++)
                {
                    coarse[Index(0, p, b)] = (short)differences[2 * b];
                    coarse[Index(1, p, b)] = (short)differences[(2 * b) + 1];
                }

                known |= 1 << p;
            }
            else
            {
                coding.TimeDifferenceFirst = (data.IsBackward || !data.IsIndependentStart) && bits.Flag();
                coding.TimeDifferenceSecond = !data.IsBackward && bits.Flag();
                ReadDifferences(ref bits, count, coding, SurroundTables.LevelBooks, 2, differences);
                Undo(differences, count, coding, data.IsBackward, MiddleLevel, basis.Levels.AsSpan(p * Bands, Bands),
                    coarse.Slice(Index(0, p, 0), Bands), coarse.Slice(Index(1, p, 0), Bands));
                // Only the first set over time, forwards, refers to the element before; the second set over time builds on the first.
                if (data.IsBackward || !coding.TimeDifferenceFirst)
                {
                    known |= 1 << p;
                }
            }

            coding.To = bits.Position;
        }

        if (bits.IsOverrun)
        {
            data.Error = SurroundError.DataEnds;
            basis.Known &= SurroundBase.CoherenceKnown;
            data.BlockTo = bits.End;
            return;
        }

        for (int p = 0; p < LevelParameters; p++)
        {
            coarse.Slice(Index(1, p, 0), BandsOf(p)).CopyTo(basis.Levels.AsSpan(p * Bands));
        }

        basis.Known = (basis.Known & SurroundBase.CoherenceKnown) | known;
        data.HasLevels = true;
        data.IsBaseMissing = known != SurroundBase.LevelsKnown;

        // Which levels have a refinement bit depends on the coarse values, so with a base missing the refinement cannot be read.
        if (!data.IsBaseMissing)
        {
            Refine(ref bits, data);
            if (bits.IsOverrun)
            {
                data.Error = SurroundError.DataEnds;
            }
        }

        data.BlockTo = bits.Position;
    }

    public static int Index(int set, int parameter, int band) => (((set * LevelParameters) + parameter) * Bands) + band;

    private static void Refine(ref Reader bits, SurroundData data)
    {
        Span<short> values = data.Indices;
        for (int set = 0; set < 2; set++)
        {
            int count = 0;
            for (int p = 0; p < LevelParameters; p++)
            {
                for (int b = 0; b < BandsOf(p); b++)
                {
                    count += values[Index(set, p, b)] != MiddleLevel ? 1 : 0;
                }
            }

            data.RefinementFrom[set] = bits.Position;
            data.IsRefined[set] = count > 0 && bits.Flag();
            for (int p = 0; p < LevelParameters; p++)
            {
                for (int b = 0; b < BandsOf(p); b++)
                {
                    ref short value = ref values[Index(set, p, b)];
                    int bit = data.IsRefined[set] && value != MiddleLevel ? (int)bits.Read(1) : 0;
                    int q = (2 * value) + (value < MiddleLevel ? bit : -bit);
                    value = (short)q;
                    if (q is < 0 or >= LevelSteps)
                    {
                        data.Error = SurroundError.LevelOutOfRange;
                    }
                }
            }

            data.RefinementTo[set] = bits.Position;
        }
    }

    private static void ReadCoherence(ref Reader bits, SurroundBase basis, SurroundData data)
    {
        data.HasCoherence = true;
        ref SurroundCoding coding = ref data.CoherenceCoding;
        coding = default;
        coding.From = bits.Position;
        data.IsCoherenceIndependent = bits.Flag();
        coding.IsPlain = bits.Flag();
        Span<int> differences = stackalloc int[2 * Bands];
        differences.Clear();
        bool isKnown = true;
        Span<short> first = data.Coherence.AsSpan(0, Bands);
        Span<short> second = data.Coherence.AsSpan(Bands, Bands);
        if (coding.IsPlain)
        {
            ReadGrouped(ref bits, 8, Bands * 2, differences);
            for (int b = 0; b < Bands; b++)
            {
                first[b] = (short)differences[2 * b];
                second[b] = (short)differences[(2 * b) + 1];
            }
        }
        else
        {
            bool isBackward = bits.Flag();
            coding.TimeDifferenceFirst = (isBackward || !data.IsCoherenceIndependent) && bits.Flag();
            coding.TimeDifferenceSecond = !isBackward && bits.Flag();
            ReadDifferences(ref bits, Bands, coding, SurroundTables.CoherenceBooks, 1, differences);
            Undo(differences, Bands, coding, isBackward, FullCoherence, basis.Coherence, first, second);
            isKnown = isBackward || !coding.TimeDifferenceFirst || (basis.Known & SurroundBase.CoherenceKnown) != 0;
        }

        coding.To = bits.Position;
        bool isWhole = !bits.IsOverrun;
        if (isWhole)
        {
            second.CopyTo(basis.Coherence);
        }

        basis.Known = (basis.Known & SurroundBase.LevelsKnown) | (isWhole && isKnown ? SurroundBase.CoherenceKnown : 0);
        data.IsCoherenceValid = isWhole;
        foreach (short value in data.Coherence)
        {
            data.IsCoherenceValid &= !isKnown || value is >= 0 and <= FullCoherence;
        }
    }

    // The values of both sets from their differences, over frequency from the start value, or over time: forwards from the last set before, backwards
    // the first set from the second.
    private static void Undo(ReadOnlySpan<int> d, int count, in SurroundCoding coding, bool isBackward, int start, ReadOnlySpan<short> previous, Span<short> first, Span<short> second)
    {
        static short Hold(int value) => (short)Math.Clamp(value, -Drift, Drift);

        if (isBackward)
        {
            for (int b = 0, v = start; b < count; b++)
            {
                v = Hold(v + d[Bands + b]);
                second[b] = (short)v;
            }

            for (int b = 0, v = start; b < count; b++)
            {
                v = coding.TimeDifferenceFirst ? Hold(second[b] - d[b]) : Hold(v + d[b]);
                first[b] = (short)v;
            }

            return;
        }

        for (int b = 0, v = start; b < count; b++)
        {
            v = coding.TimeDifferenceFirst ? Hold(previous[b] + d[b]) : Hold(v + d[b]);
            first[b] = (short)v;
        }

        for (int b = 0, v = start; b < count; b++)
        {
            v = coding.TimeDifferenceSecond ? Hold(first[b] + d[Bands + b]) : Hold(v + d[Bands + b]);
            second[b] = (short)v;
        }
    }

    // The differences of one parameter: of the first set in the first half of d, of the second in the second. step is 2 for the levels (the largest
    // absolute value is 2k + step: 2, 4, 6, 8) and 1 for the coherence (1, 3, 5, 7).
    private static void ReadDifferences(ref Reader bits, int count, in SurroundCoding coding, uint[][] books, int step, scoped Span<int> d)
    {
        bool isOverTimePairs = count % 2 != 0 || bits.Flag();
        int k = (int)bits.Read(2);
        int largest = (2 * k) + step;
        Span<int> escaped = stackalloc int[2 * Bands];
        Span<int> values = stackalloc int[2 * Bands];
        if (isOverTimePairs)
        {
            bool isTime = coding.TimeDifferenceFirst || coding.TimeDifferenceSecond;
            ReadList(ref bits, Book(isTime, true, k), largest, count, 0, Bands, d, escaped, values);
        }
        else
        {
            for (int set = 0; set < 2; set++)
            {
                bool isTime = set == 0 ? coding.TimeDifferenceFirst : coding.TimeDifferenceSecond;
                ReadList(ref bits, Book(isTime, false, k), largest, count / 2, set * Bands, 1, d, escaped, values);
            }
        }

        int Book(bool isTime, bool isTimePairs, int m) => (((isTime ? 2 : 0) + (isTimePairs ? 1 : 0)) * 4) + m;

        void ReadList(ref Reader bits, int book, int largest, int pairs, int start, int apart, scoped Span<int> d, scoped Span<int> escaped, scoped Span<int> values)
        {
            SurroundCodes codes = SurroundCodes.For(books, book);
            int escapes = 0;
            for (int i = 0; i < pairs && !bits.IsOverrun; i++)
            {
                // A pair over time is one band's two sets, a pair over frequency two bands of one set.
                int at = apart == 1 ? start + (2 * i) : start + i;
                uint code = codes.Read(ref bits);
                if ((code & SurroundTables.Escape) != 0)
                {
                    escaped[escapes++] = at;
                    continue;
                }

                int h = (int)(code >> 20) & 0x1F;
                int l = (int)(code >> 25) & 0x1F;
                int x = h + l;
                int y = h - l;
                if (x > largest)
                {
                    x = (2 * largest) + 1 - x;
                    y = -y;
                }

                if (x + y != 0 && bits.Flag())
                {
                    x = -x;
                    y = -y;
                }

                if (x != y && bits.Flag())
                {
                    (x, y) = (y, x);
                }

                d[at] = x;
                d[at + apart] = y;
            }

            ReadGrouped(ref bits, (2 * largest) + 1, 2 * escapes, values);
            for (int i = 0; i < escapes; i++)
            {
                d[escaped[i]] = values[2 * i] - largest;
                d[escaped[i] + apart] = values[(2 * i) + 1] - largest;
            }
        }
    }

    // How many values of a plain number one field holds.
    public static int GroupSize(int levels) => levels switch
    {
        3 => 5,
        5 => 3,
        9 or 17 => 5,
        11 => 2,
        13 => 4,
        _ => 1,
    };

    // count plain values with that many levels, in groups that are one number each, the first value the most significant digit. A number too large for
    // its group leaves a first value past the levels. A range check finds that for plain numbers; an escaped difference can still come out in range, and is
    // accepted, since what the reference does there is not described.
    private static void ReadGrouped(ref Reader bits, int levels, int count, scoped Span<int> values)
    {
        int size = GroupSize(levels);
        for (int at = 0; at < count; at += size)
        {
            int group = Math.Min(size, count - at);
            int limit = 1;
            for (int i = 0; i < group; i++)
            {
                limit *= levels;
            }

            int number = (int)bits.Read(32 - int.LeadingZeroCount(limit - 1));
            for (int i = group - 1; i > 0; i--)
            {
                values[at + i] = number % levels;
                number /= levels;
            }

            values[at] = number;
        }
    }

    // The bits behind an element's CRC; positions count from the element's start, and reads past the end give zeros and set IsOverrun.
    internal ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _position;

        public Reader(ReadOnlySpan<byte> data)
        {
            _data = data;
            End = (SurroundElement.HeaderBytes + data.Length) * 8;
            _position = SurroundElement.HeaderBytes * 8;
        }

        public int End { get; private set; }

        public int Position
        {
            readonly get => _position;
            set => _position = value;
        }

        public readonly bool IsOverrun => _position > End;

        public readonly int Left => Math.Max(0, End - _position);

        // A copy that ends the given number of bits from here.
        public readonly Reader Confined(int bits)
        {
            Reader copy = this;
            copy.End = Math.Min(End, _position + bits);
            return copy;
        }

        public bool Flag() => Read(1) != 0;

        public uint Read(int count)
        {
            uint value = 0;
            for (int i = 0; i < count; i++, _position++)
            {
                int at = _position - (SurroundElement.HeaderBytes * 8);
                value = (value << 1) | (_position < End ? (uint)(_data[at >> 3] >> (7 - (at & 7))) & 1 : 0);
            }

            return value;
        }
    }
}

// A book of prefix codes as a binary tree. The books are complete, so every run of bits ends at a code.
internal sealed class SurroundCodes
{
    private static readonly SurroundCodes?[] Built = new SurroundCodes?[32];

    // A positive entry is the next node, a negative one the code's index.
    private readonly List<int[]> _nodes = [[0, 0]];
    private readonly uint[] _codes;

    private SurroundCodes(uint[] codes)
    {
        _codes = codes;
        for (int i = 0; i < codes.Length; i++)
        {
            int length = (int)(codes[i] >> 16) & 0xF;
            int node = 0;
            for (int bit = length - 1; bit >= 0; bit--)
            {
                int branch = (int)(codes[i] >> bit) & 1;
                if (bit == 0)
                {
                    _nodes[node][branch] = -1 - i;
                    break;
                }

                if (_nodes[node][branch] == 0)
                {
                    _nodes[node][branch] = _nodes.Count;
                    _nodes.Add([0, 0]);
                }

                node = _nodes[node][branch];
            }
        }
    }

    public static SurroundCodes For(uint[][] books, int book)
    {
        int slot = (ReferenceEquals(books, SurroundTables.LevelBooks) ? 0 : 16) + book;
        return Volatile.Read(ref Built[slot]) ?? Interlocked.CompareExchange(ref Built[slot], new SurroundCodes(books[book]), null) ?? Built[slot]!;
    }

    public uint Read(ref SurroundSyntax.Reader bits)
    {
        int node = 0;
        while (true)
        {
            int next = _nodes[node][bits.Read(1)];
            if (next < 0)
            {
                return _codes[-1 - next];
            }

            if (next == 0)
            {
                // No code starts like this, which the complete books leave to a damaged table only.
                return 0;
            }

            node = next;
        }
    }
}
