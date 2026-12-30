namespace Encspect.Formats.Wma;

// The parts that WMA Professional's 32 kbit/s mode (codec data word C6 20) keeps in the extended header: the superframe header, the stereo part, the coding-domain extension and the
// upper band of the reconstruction domain (docs/design/wma-pro-decoding.md, "The 32 kbit/s mode"; the syntax follows Microsoft's patent US 7,885,819 B2, the values were found against
// Microsoft's decoder as a black box). Only what Microsoft's encoder was seen to write is read; anything else is refused, never guessed. Integers only, so the walk computes the same
// on every platform.

internal enum LowRateStatus
{
    // The frame's parts are read.
    Read,

    // Not read because media objects are missing before it: what it says depends on frames that are not there, until the next superframe header.
    AfterLoss,

    // Not read because a header holds a form that is not read, here or since the last superframe header, or because the stream began without one.
    Refused,

    // Read but for the upper band, whose syntax needs the tiles of frames that are not there: the first frame with a superframe header after a loss.
    Incomplete,
}

// Why a header was not read; the value of the node and the finding name it.
internal enum LowRateRefusal
{
    None,
    SuperframeHeader,
    SecondChannel,
    Stereo,
    Coding,
    UpperBand,
    BitsLeft,
    Truncated,
}

internal enum LowRateKind
{
    Noise,
    Copy,
    CopyWithNoise,

    // A band of a level of 0 to 2 in the coding-domain extension: the noise table from its start, with no further bits.
    Quiet,
}

// One band of the coding-domain extension: its lines [From, To), its level in dB (the scale of the dequantized lines), kind, exponent (0, 1 and 2 for 0.5, 1 and 2), sign,
// the vector, and for a copy with noise the noise vector and the noise level.
internal struct LowRateBand
{
    public int From;
    public int To;
    public int Level;
    public LowRateKind Kind;
    public int Exponent;
    public bool IsInverted;
    public int Vector;
    public int NoiseVector;
    public int NoiseLevel;
}

// The coding-domain extension of one subframe.
internal sealed class LowRateCoding
{
    public const int MaxBands = 16;

    public int Count;
    public int Start;
    public readonly LowRateBand[] Bands = new LowRateBand[MaxBands];
}

// The upper band part of one frame: the tiles of the frame's region that it covers, the line where the band starts, per covered tile how its levels are coded and their values, and the
// one set of six vectors.
internal sealed class LowRateUpper
{
    public const int MaxTiles = 40;
    public const int Bands = 6;
    public const int NoValue = int.MinValue;

    public const int Own = 0;
    public const int Before = 1;
    public const int Interpolated = 2;

    public int Count;
    public int Start;
    public int RegionTiles;
    public readonly int[] Tiles = new int[MaxTiles];
    public readonly int[] Kinds = new int[MaxTiles];
    public readonly int[] Firsts = new int[MaxTiles];
    public readonly int[] Values = new int[MaxTiles * Bands];
    public readonly bool[] IsNoise = new bool[Bands];
    public readonly int[] Exponent = new int[Bands];
    public readonly bool[] IsInverted = new bool[Bands];
    public readonly int[] Vector = new int[Bands];
}

// The stereo part of one frame: the one set of parameters and where it holds (twice the tile, so that a tile's center is odd). Levels are the ratio left to right in steps of 2 dB,
// correlations the index 0 to 10, phases steps of 45 degrees.
internal sealed class LowRateStereo
{
    public const int Bands = 20;

    public bool IsPresent;
    public int AtTwice;
    public readonly int[] Levels = new int[Bands];
    public readonly int[] Correlations = new int[Bands];
    public readonly int[] Phases = new int[Bands];
}

// The tables of the reconstruction domain that parser and decoder share.
internal static class ProLowRate
{
    public const int TileLength = 256;
    public const int FrameLength = 2048;
    public const int CodingEnd = 1984;
    public const int UpperEnd = 248;
    public const int SampleRate = 32000;

    public static readonly int[] StereoEdges = [0, 1, 2, 3, 4, 6, 8, 10, 12, 16, 20, 24, 28, 32, 36, 44, 56, 72, 92, 140, 256];
    private static readonly int[] Weights = [1, 1, 2, 2, 4, 4, 4, 4, 8, 8, 8, 8, 8, 8, 8, 8];

    // The edges of count bands from start to end, by the rule of the upper band layer of low-bitrate files: weights 1, 1, 2, 2, 4..., the unit in 16 fractional bits rounded down.
    public static void Edges(int start, int end, int count, Span<int> edges)
    {
        int weights = 0;
        for (int b = 0; b < count; b++)
        {
            weights += Weights[b];
        }

        long unit = ((long)(end - start) << 16) / weights;
        int at = 0;
        edges[0] = start;
        for (int b = 0; b < count; b++)
        {
            at += Weights[b];
            edges[b + 1] = start + (int)((at * unit) >> 16);
        }

        edges[count] = end;
    }

    // The number of tiles of the reconstruction domain of a subframe of length samples.
    public static int TilesOf(int length) => Math.Max(1, length / TileLength);

    // Whether the input of a tile of size samples that starts at sample a of its frame is complete once the frame's lines are known; else the next frame's.
    public static bool IsOfFrame(int a, int size) => a + size + (size / 2) - (FrameLength / 2) <= 0;

    public static int VectorBits(bool isNoise, int starts) => isNoise ? 6 : starts <= 1 ? 0 : Math.Min(6, 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(starts - 1)));
}

// What one stream's reading of these parts keeps across frames: the superframe's start line, the last stereo parameters and the tiles that wait for the next frame's upper band.
internal sealed class ProLowRateReader
{
    private const int HeaderBits = 75;
    private const int LargestStart = 239;
    private const int LargestLevel = 1000;
    private const string Header = "101000000001100001000101110111000000000000001110010001000000011000000101011";
    private const string HeaderEnd = "10100000";

    private static readonly Vlc Own = new(ProLowRateTables.OwnCodes, ProLowRateTables.OwnLengths);
    private static readonly Vlc Before = new(ProLowRateTables.BeforeCodes, ProLowRateTables.BeforeLengths);
    private static readonly Vlc Interpolated = new(ProLowRateTables.InterpolatedCodes, ProLowRateTables.InterpolatedLengths);
    private static readonly Vlc Difference = new(ProLowRateTables.DifferenceCodes, ProLowRateTables.DifferenceLengths);
    private static readonly Vlc NoiseLevel = new(ProLowRateTables.NoiseLevelCodes, ProLowRateTables.NoiseLevelLengths);
    private static readonly int[] EntriesPerValue = CountEntries();

    private readonly List<(bool Coded, int Size)> _waiting = [];
    private readonly List<(bool Coded, int Size)> _region = [];
    private readonly int[] _levels = new int[LowRateStereo.Bands];
    private readonly int[] _correlations = new int[LowRateStereo.Bands];
    private readonly int[] _phases = new int[LowRateStereo.Bands];
    private readonly int[] _edges = new int[LowRateCoding.MaxBands + 1];
    private readonly char[] _signs = new char[LowRateUpper.MaxTiles * LowRateUpper.Bands * 3];
    private readonly int[] _signed = new int[LowRateUpper.MaxTiles * LowRateUpper.Bands];
    private bool _hasHeader;
    private bool _hasLast;
    private int _start;

    // Whether the waiting tiles and their coding flags are those of the stream: not after a loss until a frame's parts have been read, and true at the start of a stream.
    private bool _isRegionKnown = true;

    private Bits _bits = null!;
    private int _end;

    public LowRateStereo Stereo { get; } = new();

    public LowRateUpper Upper { get; } = new();

    public LowRateRefusal Refusal { get; private set; }

    // AfterLoss: no superframe header yet, at the start of the stream as after a lost or refused frame.
    public LowRateStatus Status => _hasHeader ? LowRateStatus.Read : LowRateStatus.AfterLoss;

    // Whether the frame has bits after its upper band, which Microsoft's decoder ignores.
    public bool HasBitsAfterUpper { get; private set; }

    public bool HasUpper { get; private set; }

    public bool HasSuperframeHeader => _hasHeader;

    // Whether, when the frame starts, its upper band's region is not that of the stream (after a loss, a refusal or a cut start): the frames from here on differ from an undamaged
    // decode until the decoder's filters have run in.
    public bool IsRegionUnknownAtStart { get; private set; }

    // Whether the frame's upper band was left unread because its region is not known.
    public bool IsIncomplete { get; private set; }

    // Where the last subframe read left off, for the nodes: the lengths in bits of its superframe part, stereo part, coding-domain extension and upper band.
    public int SuperframeBits { get; private set; }

    public int StereoBits { get; private set; }

    public int CodingBits { get; private set; }

    public int UpperBits { get; private set; }

    public int StartLine => _start;

    // Whether the frame being read had a superframe header.
    public bool IsSuperframeStart { get; private set; }

    public void StartFrame()
    {
        Refusal = LowRateRefusal.None;
        Stereo.IsPresent = false;
        HasUpper = false;
        IsSuperframeStart = false;
        HasBitsAfterUpper = false;
        IsIncomplete = false;
        IsRegionUnknownAtStart = !_isRegionKnown;
    }

    // A frame was lost or could not be read: what follows depends on it until the next superframe header.
    public void Lose()
    {
        _hasHeader = false;
        _hasLast = false;
        _isRegionKnown = false;
        _waiting.Clear();
    }

    // Closes the frame: the tiles whose input it does not complete wait for the next one. tiles: per tile of the frame in order its first sample, size and whether it has a
    // coding-domain extension.
    public void EndFrame(ReadOnlySpan<(int At, int Size, bool Coded)> tiles)
    {
        _isRegionKnown = _hasHeader;
        _waiting.Clear();
        foreach ((int at, int size, bool coded) in tiles)
        {
            if (!ProLowRate.IsOfFrame(at, size))
            {
                _waiting.Add((coded, size));
            }
        }
    }

    // Reads one subframe's extended header. first: the frame's first subframe; final: its last; sends: whether the last subframe sends coefficients; ends: the line after the first
    // channel's last coded nonzero line; secondChannel: whether the second channel sends; tiles: the frame's tiles, with the coded flags of the subframes read so far.
    public void Read(Bits bits, int end, int length, bool first, bool final, bool sends, int ends, bool secondChannel, bool codingSeen, ReadOnlySpan<(int At, int Size, bool Coded)> tiles,
        LowRateCoding coding, out bool isCoded)
    {
        _bits = bits;
        _end = end;
        SuperframeBits = 0;
        StereoBits = 0;
        CodingBits = 0;
        UpperBits = 0;
        coding.Count = 0;
        isCoded = false;
        if (Refusal != LowRateRefusal.None)
        {
            return;
        }

        LowRateRefusal refusal = ReadParts(length, first, final, sends, ends, secondChannel, codingSeen, tiles, coding, ref isCoded);
        if (bits.Position > end)
        {
            refusal = LowRateRefusal.Truncated;
        }

        if (refusal != LowRateRefusal.None)
        {
            Fail(refusal);
            isCoded = false;
            coding.Count = 0;
        }
    }

    // A second channel that sends, or a transform that is not the pair's in every band, in any subframe: one without an extended header too, which Read never sees.
    public void RefuseSecondChannel()
    {
        if (_hasHeader && Refusal == LowRateRefusal.None)
        {
            Fail(LowRateRefusal.SecondChannel);
        }
    }

    private void Fail(LowRateRefusal refusal)
    {
        Refusal = refusal;
        Stereo.IsPresent = false;
        HasUpper = false;
        Lose();
    }

    private LowRateRefusal ReadParts(int length, bool first, bool final, bool sends, int ends, bool secondChannel, bool codingSeen,
        ReadOnlySpan<(int At, int Size, bool Coded)> tiles, LowRateCoding coding, ref bool isCoded)
    {
        Bits bits = _bits;
        int at = bits.Position;
        if (first && bits.ReadBit() != 0)
        {
            if (!ReadHeader(at))
            {
                return LowRateRefusal.SuperframeHeader;
            }

            _hasHeader = true;
            IsSuperframeStart = true;
        }

        SuperframeBits = bits.Position - at;
        if (!_hasHeader || bits.Position >= _end)
        {
            return LowRateRefusal.None;
        }

        if (secondChannel)
        {
            return LowRateRefusal.SecondChannel;
        }

        // The extension adds bands above a subframe's coded lines, so a subframe in which nothing is sent has none (only the last states whether it follows).
        if (!final && !sends && bits.Position < _end)
        {
            return LowRateRefusal.Coding;
        }

        at = bits.Position;
        if (final && !ReadStereo(tiles.Length))
        {
            return LowRateRefusal.Stereo;
        }

        StereoBits = bits.Position - at;
        at = bits.Position;
        if (bits.Position < _end && (!final || (sends && bits.ReadBit() != 0)))
        {
            if (!ReadCoding(ends, length, codingSeen, coding))
            {
                return LowRateRefusal.Coding;
            }

            isCoded = true;
        }

        CodingBits = bits.Position - at;
        at = bits.Position;
        if (final && HasOne(at) && !_isRegionKnown)
        {
            IsIncomplete = true;
            return SkipUpper() ? LowRateRefusal.None : LowRateRefusal.UpperBand;
        }

        if (final && HasOne(at))
        {
            _region.Clear();
            _region.AddRange(_waiting);
            foreach ((int start, int size, bool coded) in tiles)
            {
                if (ProLowRate.IsOfFrame(start, size))
                {
                    _region.Add((coded || (isCoded && start >= ProLowRate.FrameLength - length), size));
                }
            }

            if (!ReadUpper())
            {
                return LowRateRefusal.UpperBand;
            }

            HasUpper = true;
        }

        UpperBits = bits.Position - at;
        if (!HasOne(bits.Position))
        {
            return LowRateRefusal.None;
        }

        HasBitsAfterUpper = HasUpper;
        return HasUpper ? LowRateRefusal.None : LowRateRefusal.BitsLeft;
    }

    private bool HasOne(int from)
    {
        int saved = _bits.Position;
        _bits.Position = from;
        bool isOne = false;
        while (_bits.Position < _end && !isOne)
        {
            isOne = _bits.ReadBit() != 0;
        }

        _bits.Position = saved;
        return isOne;
    }

    private bool ReadHeader(int at)
    {
        Bits bits = _bits;
        bits.Position = at;
        if (_end - at < HeaderBits)
        {
            return false;
        }

        foreach (char expected in Header)
        {
            if (bits.ReadBit() != expected - '0')
            {
                return false;
            }
        }

        int start = 96;
        if (bits.ReadBit() != 0)
        {
            start = 112;
            int more = 3;
            while (more == 3 && bits.Position < _end)
            {
                more = (int)bits.Read(2);
                start += 16 * more;
                if (start > LargestStart)
                {
                    return false;
                }
            }
        }

        if (bits.ReadBit() != 0)
        {
            int step = (int)bits.Read(2);
            start += step < 3 ? (4 * step) + 4 : 2 + (4 * (int)bits.Read(2));
        }

        foreach (char expected in HeaderEnd)
        {
            if (bits.ReadBit() != expected - '0')
            {
                return false;
            }
        }

        _start = start;
        return start <= LargestStart && bits.Position <= _end;
    }

    private bool ReadStereo(int tiles)
    {
        Bits bits = _bits;
        if (bits.ReadBit() == 0)
        {
            return true;
        }

        // The encoder writes exactly one set, in the middle tile: at its start where the number of tiles is even, else at its center.
        int sets = 0;
        for (int i = 0; i < tiles; i++)
        {
            if (bits.ReadBit() == 0)
            {
                continue;
            }

            bool atStart = bits.ReadBit() != 0;
            if (sets++ > 0 || i != tiles / 2 || atStart != ((tiles & 1) == 0) || !ReadStereoParameters())
            {
                return false;
            }

            Stereo.AtTwice = (2 * i) + (atStart ? 0 : 1);
        }

        Stereo.IsPresent = sets == 1;
        return sets == 1;
    }

    private bool ReadStereoParameters()
    {
        Bits bits = _bits;
        int levelType = Kind();
        int correlationType = bits.ReadBit();
        int phaseType = Kind();
        if (!_hasLast && (levelType == 0 || correlationType == 0 || phaseType == 0))
        {
            return false;
        }

        for (int b = 0; b < LowRateStereo.Bands; b++)
        {
            int level = levelType == 2 ? LevelAlone() : LevelStep() + (levelType == 0 ? _levels[b] : b > 0 ? Stereo.Levels[b - 1] : 0);
            if (Math.Abs(level) > LargestLevel)
            {
                return false;
            }

            Stereo.Levels[b] = level;
            int at = correlationType != 0 ? b > 0 ? Stereo.Correlations[b - 1] : 0 : _correlations[b];
            Stereo.Correlations[b] = at + CorrelationStep(at);
            if (Stereo.Correlations[b] is < 0 or > 10)
            {
                return false;
            }

            if (Stereo.Correlations[b] == 10)
            {
                Stereo.Phases[b] = 0;
            }
            else
            {
                Stereo.Phases[b] = (Phase() + (phaseType == 0 ? _phases[b] : phaseType == 1 && b > 0 ? Stereo.Phases[b - 1] : 0)) & 7;
            }

            if (bits.Position > _end)
            {
                return false;
            }
        }

        Stereo.Levels.CopyTo(_levels, 0);
        Stereo.Correlations.CopyTo(_correlations, 0);
        Stereo.Phases.CopyTo(_phases, 0);
        _hasLast = true;
        return true;
    }

    private int Kind() => _bits.ReadBit() != 0 ? 1 + _bits.ReadBit() : 0;

    private int LevelStep()
    {
        Bits bits = _bits;
        if (bits.ReadBit() == 0)
        {
            return 0;
        }

        int m = 1;
        while (m < 8 && bits.ReadBit() == 0)
        {
            m++;
        }

        if (m == 8)
        {
            while (m < 13 && bits.ReadBit() != 0)
            {
                m++;
            }

            if (m == 13)
            {
                m += (int)bits.Read(6);
            }
        }

        return bits.ReadBit() != 0 ? m : -m;
    }

    private int LevelAlone()
    {
        Bits bits = _bits;
        if (bits.ReadBit() != 0)
        {
            return 0;
        }

        int m = 1;
        while (m < 6 && bits.ReadBit() != 0)
        {
            m++;
        }

        if (m == 6)
        {
            // 1 is 6, 00 is 7, 011 is 9, 0100 is 8, 01010 is 10, 010110 is 11 and 010111 is 12 with 5 more bits.
            if (bits.ReadBit() != 0)
            {
                m = 6;
            }
            else if (bits.ReadBit() == 0)
            {
                m = 7;
            }
            else if (bits.ReadBit() != 0)
            {
                m = 9;
            }
            else if (bits.ReadBit() == 0)
            {
                m = 8;
            }
            else if (bits.ReadBit() == 0)
            {
                m = 10;
            }
            else
            {
                m = bits.ReadBit() == 0 ? 11 : 12 + (int)bits.Read(5);
            }
        }

        return bits.ReadBit() != 0 ? m : -m;
    }

    private int CorrelationStep(int at)
    {
        Bits bits = _bits;
        int largest = Math.Max(at, 10 - at);
        int m = 0;
        while (m < largest && bits.ReadBit() != 0)
        {
            m++;
        }

        if (m == 0)
        {
            return 0;
        }

        if (m > at)
        {
            return m;
        }

        if (m > 10 - at)
        {
            return -m;
        }

        return bits.ReadBit() != 0 ? -m : m;
    }

    private int Phase()
    {
        Bits bits = _bits;
        if (bits.ReadBit() == 0)
        {
            return 0;
        }

        // 100 is 1, 1011 is 2, 1101 is 3, 1111 is 4, 1110 is 5, 1100 is 6, 1010 is 7.
        int second = bits.ReadBit();
        int third = bits.ReadBit();
        if (second == 0 && third == 0)
        {
            return 1;
        }

        int fourth = bits.ReadBit();
        return (second, third, fourth) switch
        {
            (0, 1, 1) => 2,
            (1, 0, 1) => 3,
            (1, 1, 1) => 4,
            (1, 1, 0) => 5,
            (1, 0, 0) => 6,
            _ => 7,
        };
    }

    private bool ReadCoding(int ends, int length, bool seen, LowRateCoding coding)
    {
        Bits bits = _bits;
        if (!seen && bits.ReadBit() != 0)
        {
            return false;
        }

        int floor = bits.ReadBit();
        int exponent = bits.ReadBit();
        int sign = bits.ReadBit();
        int v = (int)bits.Read(5);
        int count = v < 8 ? (v / 2) + 4 : ((v - 8) / 3) + 8;
        int pairs = v < 8 ? 2 * (1 - (v % 2)) : 2 - ((v - 8) % 3);
        int joined = pairs == 0 ? 0 : pairs == 1 ? ((count / 2) + 1) / 2 : count / 2;

        // The encoder writes only one vector per level.
        if (joined > 0 || bits.ReadBit() == 0)
        {
            return false;
        }

        int end = ProLowRate.CodingEnd * length / ProLowRate.FrameLength;
        if (ends >= end)
        {
            return false;
        }

        Span<int> levels = stackalloc int[LowRateCoding.MaxBands];
        levels[0] = (int)bits.Read(7);
        for (int i = 1; i < count; i++)
        {
            int symbol = Difference.Read(bits);
            if (symbol < 0)
            {
                return false;
            }

            levels[i] = levels[i - 1] + ProLowRateTables.DifferenceValues[symbol];
            if (Math.Abs(levels[i]) > LargestLevel)
            {
                return false;
            }
        }

        ProLowRate.Edges(ends, end, count, _edges);
        coding.Start = ends;
        for (int i = 0; i < count; i++)
        {
            ref LowRateBand band = ref coding.Bands[i];
            band = default;
            band.From = _edges[i];
            band.To = _edges[i + 1];
            band.Level = levels[i];
            band.Exponent = 1;
            if (levels[i] <= 2)
            {
                band.Kind = LowRateKind.Quiet;
                continue;
            }

            band.Kind = bits.ReadBit() != 0 ? LowRateKind.Noise : LowRateKind.Copy;
            if (floor != 0 && band.Kind == LowRateKind.Copy && bits.ReadBit() != 0)
            {
                band.Kind = LowRateKind.CopyWithNoise;
            }

            if (exponent != 0 && band.Kind != LowRateKind.CopyWithNoise)
            {
                band.Exponent = bits.ReadBit() == 0 ? 0 : bits.ReadBit() == 0 ? 1 : 2;
            }

            if (sign != 0)
            {
                band.IsInverted = bits.ReadBit() != 0;
            }

            int starts = ends - (band.To - band.From) + 1;
            band.Vector = (int)bits.Read(ProLowRate.VectorBits(band.Kind == LowRateKind.Noise, starts));
            if (band.Kind != LowRateKind.Noise && starts <= 64 && band.Vector >= starts)
            {
                return false;
            }
            if (band.Kind == LowRateKind.CopyWithNoise)
            {
                band.NoiseVector = (int)bits.Read(6);
                int symbol = NoiseLevel.Read(bits);
                if (symbol < 0)
                {
                    return false;
                }

                band.NoiseLevel = levels[i] + ProLowRateTables.NoiseLevelValues[symbol];
            }

            if (bits.Position > _end)
            {
                return false;
            }
        }

        coding.Count = count;
        return true;
    }

    private bool ReadUpper()
    {
        Bits bits = _bits;
        LowRateUpper upper = Upper;
        int region = _region.Count;
        if (region is 0 or > LowRateUpper.MaxTiles)
        {
            return false;
        }

        upper.RegionTiles = region;
        upper.Count = 0;
        if (bits.ReadBit() == 0)
        {
            for (int i = 0; i < region; i++)
            {
                if (!_region[i].Coded)
                {
                    upper.Tiles[upper.Count++] = i;
                }
            }
        }
        else if (bits.ReadBit() == 0)
        {
            for (int i = 0; i < region; i++)
            {
                upper.Tiles[upper.Count++] = i;
            }
        }
        else if (bits.ReadBit() != 0)
        {
            for (int i = 0; i < region; i++)
            {
                if (bits.ReadBit() != 0)
                {
                    upper.Tiles[upper.Count++] = i;
                }
            }
        }
        else
        {
            // The 3 bits of this form have been seen with regions of 8 to 10 tiles only.
            if (region is < 8 or > 10)
            {
                return false;
            }

            bool ends = bits.ReadBit() != 0;
            int at = (int)bits.Read(3) + 1;
            for (int i = ends ? 0 : at; i < (ends ? Math.Min(at, region) : region); i++)
            {
                upper.Tiles[upper.Count++] = i;
            }
        }

        if (upper.Count == 0 || !ReadStartLine())
        {
            return false;
        }

        upper.Start = _start;
        if (bits.ReadBit() == 0)
        {
            return false;
        }

        upper.Kinds[0] = LowRateUpper.Own;
        upper.Firsts[0] = FirstLevel();
        for (int t = 1; t < upper.Count; t++)
        {
            upper.Kinds[t] = Kind() switch { 0 => LowRateUpper.Before, 1 => LowRateUpper.Own, _ => LowRateUpper.Interpolated };
            upper.Firsts[t] = upper.Kinds[t] == LowRateUpper.Own ? FirstLevel() : 0;
        }

        if (!ReadLevels(upper))
        {
            return false;
        }

        // Sets of vectors: a 0 and one set for all covered tiles that are left; more than one set is not read.
        if (bits.ReadBit() != 0)
        {
            return false;
        }

        int size = _region[upper.Tiles[0]].Size;
        int start = upper.Start * size / ProLowRate.TileLength;
        Span<int> edges = stackalloc int[LowRateUpper.Bands + 1];
        ProLowRate.Edges(start, ProLowRate.UpperEnd * size / ProLowRate.TileLength, LowRateUpper.Bands, edges);
        for (int b = 0; b < LowRateUpper.Bands; b++)
        {
            bool isNoise = bits.ReadBit() != 0;
            upper.IsNoise[b] = isNoise;
            upper.Exponent[b] = isNoise ? 1 : Kind() switch { 0 => 0, 1 => 1, _ => 2 };
            upper.IsInverted[b] = bits.ReadBit() != 0;
            int starts = start + 1 - (edges[b + 1] - edges[b]);
            upper.Vector[b] = (int)bits.Read(ProLowRate.VectorBits(isNoise, starts));
            if (!isNoise && starts <= 64 && upper.Vector[b] >= starts)
            {
                return false;
            }
        }

        return bits.Position <= _end;
    }

    // A parameter update is not read; a change of the start line is kept, as it holds for the frames that follow.
    private bool ReadStartLine()
    {
        Bits bits = _bits;
        if (bits.ReadBit() != 0)
        {
            return false;
        }

        if (bits.ReadBit() != 0)
        {
            int step = 2 << (int)bits.Read(2);
            _start += bits.ReadBit() != 0 ? -step : step;
        }

        return _start is >= 0 and <= LargestStart;
    }

    // Where the region is not known, what can still be read of the upper band: its tile list and start line. The list of one bit per tile has no known length, so the start line is
    // lost with it and the parts wait for the next superframe header.
    private bool SkipUpper()
    {
        Bits bits = _bits;
        if (bits.ReadBit() != 0 && bits.ReadBit() != 0)
        {
            if (bits.ReadBit() != 0)
            {
                _hasHeader = false;
                _hasLast = false;
                return true;
            }

            bits.Read(4);
        }

        return ReadStartLine();
    }

    private int FirstLevel()
    {
        int level = (int)_bits.Read(5);
        return level == 31 ? level + (int)_bits.Read(3) : level;
    }

    // The three groups of values, each with its own code table, then one sign bit for every value that is not 0; a code that runs past a group's end holds the start of the sign list.
    private bool ReadLevels(LowRateUpper upper)
    {
        Bits bits = _bits;
        Array.Fill(upper.Values, LowRateUpper.NoValue, 0, upper.Count * LowRateUpper.Bands);
        int signs = 0;
        int signed = 0;
        bool isUnsent = false;
        Span<int> cells = stackalloc int[LowRateUpper.MaxTiles * LowRateUpper.Bands];
        for (int group = LowRateUpper.Own; group <= LowRateUpper.Interpolated; group++)
        {
            int count = 0;
            for (int t = 0; t < upper.Count; t++)
            {
                if (upper.Kinds[t] != group)
                {
                    continue;
                }

                for (int b = group == LowRateUpper.Own ? 1 : 0; b < LowRateUpper.Bands; b++)
                {
                    cells[count++] = (t * LowRateUpper.Bands) + b;
                }
            }

            int done = 0;
            while (done < count)
            {
                if (!ReadUpperCode(group, count - done, out int run, out int value))
                {
                    return false;
                }

                int left = count - done;
                for (int i = 0; i < Math.Min(run, left); i++)
                {
                    int cell = cells[done + i];
                    upper.Values[cell] = group == LowRateUpper.Interpolated ? LowRateUpper.NoValue : 1;
                    if (group != LowRateUpper.Interpolated)
                    {
                        _signed[signed++] = cell;
                    }
                }

                if (run < left)
                {
                    int cell = cells[done + run];
                    upper.Values[cell] = value;
                    if (value is not (0 or LowRateUpper.NoValue))
                    {
                        _signed[signed++] = cell;
                    }
                }
                else
                {
                    // What passes the group's end goes on in the list of all signs.
                    int past = run - left;
                    if (group == LowRateUpper.Interpolated)
                    {
                        if (value == LowRateUpper.NoValue)
                        {
                            return false;
                        }

                        if (run == 24)
                        {
                            signs = Append(signs, '0', past);
                        }
                        else
                        {
                            // The value in binary, right aligned in past + 1 digits.
                            for (int bit = past; bit >= 0; bit--)
                            {
                                signs = Append(signs, bit < 31 && ((value >> bit) & 1) != 0 ? '1' : '0', 1);
                            }

                            isUnsent = value == 0;
                        }
                    }
                    else
                    {
                        signs = Append(signs, '1', past);
                        signs = Append(signs, (value & 1) != 0 ? '1' : '0', 1);
                    }
                }

                done += run + 1;
                if (bits.Position > _end || signs < 0)
                {
                    return false;
                }
            }
        }

        int missing = Math.Max(0, signed - signs - (isUnsent ? 1 : 0));
        for (int i = 0; i < missing; i++)
        {
            signs = Append(signs, bits.ReadBit() != 0 ? '1' : '0', 1);
        }

        for (int i = 0; i < Math.Min(signed, signs); i++)
        {
            if (_signs[i] == '1')
            {
                upper.Values[_signed[i]] = -upper.Values[_signed[i]];
            }
        }

        return signs >= 0 && bits.Position <= _end;
    }

    // Appends count signs; -1 where they pass what a part of at most LowRateUpper.MaxTiles tiles can hold.
    private int Append(int length, char sign, int count)
    {
        if (length < 0 || count < 0 || count > _signs.Length - length)
        {
            return -1;
        }

        _signs.AsSpan(length, count).Fill(sign);
        return length + count;
    }

    // run: the cells that the value of the code follows (ones in the first two tables, unset cells in the third); value: NoValue for the third table's rest code.
    private bool ReadUpperCode(int group, int left, out int run, out int value)
    {
        Bits bits = _bits;
        run = 0;
        value = 0;
        if (group == LowRateUpper.Own && bits.Peek(ProLowRateTables.EscapeLength) == ProLowRateTables.EscapeCode)
        {
            bits.Skip(ProLowRateTables.EscapeLength);
            int more = 15;
            while (more == 15 && run <= LowRateUpper.MaxTiles * LowRateUpper.Bands)
            {
                more = (int)bits.Read(4);
                run += more;
            }

            value = (int)bits.Read(3);
            if (value == 7)
            {
                value += (int)bits.Read(3);
                if (value == 14)
                {
                    value += (int)bits.Read(3);
                }
            }

            value = value != 0 ? value + 1 : 0;
            run += value < EntriesPerValue.Length ? EntriesPerValue[value] : 0;
            return true;
        }

        if (group == LowRateUpper.Interpolated && bits.Peek(ProLowRateTables.RestLength) == ProLowRateTables.RestCode)
        {
            bits.Skip(ProLowRateTables.RestLength);
            run = left - 1;
            value = LowRateUpper.NoValue;
            return true;
        }

        Vlc table = group == LowRateUpper.Own ? Own : group == LowRateUpper.Before ? Before : Interpolated;
        int symbol = table.Read(bits);
        if (symbol < 0)
        {
            return false;
        }

        run = group == LowRateUpper.Own ? ProLowRateTables.OwnRuns[symbol] : group == LowRateUpper.Before ? ProLowRateTables.BeforeRuns[symbol] : ProLowRateTables.InterpolatedRuns[symbol];
        value = group == LowRateUpper.Own ? ProLowRateTables.OwnValues[symbol] : group == LowRateUpper.Before ? ProLowRateTables.BeforeValues[symbol] : ProLowRateTables.InterpolatedValues[symbol];
        return true;
    }

    private static int[] CountEntries()
    {
        var counts = new int[24];
        foreach (byte value in ProLowRateTables.OwnValues)
        {
            counts[value]++;
        }

        return counts;
    }
}
