using Encspect.Core;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Formats.MpegAudio;

// The frame around MP3 Surround's data, which no specification describes: the layout is the one Encspect's test files (Fraunhofer's MP3 Surround
// encoder 1.5) show, docs/design/mp3-surround.md, "What the files show". Bits 0 to 11 are 0xCF3, bits 12 to 19 the element's length in bytes
// (these four bytes included), bits 20 to 31 a CRC-12 over the bytes from bit 32 to the element's end. What lies behind the CRC is read by SurroundSyntax.
internal static class SurroundElement
{
    public const int HeaderBytes = 4;
    public const int SyncPattern = 0xCF3;

    // The length has 8 bits.
    public const int MaximumBytes = 255;

    public static bool HasSync(ReadOnlySpan<byte> data) => data.Length >= 2 && data[0] == 0xCF && (data[1] & 0xF0) == 0x30;

    public static int Length(ReadOnlySpan<byte> data) => ((data[1] & 0x0F) << 4) | (data[2] >> 4);

    public static int StoredCrc(ReadOnlySpan<byte> data) => ((data[2] & 0x0F) << 8) | data[3];

    // The 12 bits behind the CRC, which Fraunhofer's encoder 1.5 writes as 0x603 in every element (-1 where the element is too short).
    public const int Fraunhofer15Configuration = 0x603;

    public static int Configuration(ReadOnlySpan<byte> element) => element.Length >= 6 ? (element[4] << 4) | (element[5] >> 4) : -1;

    // Generator x^12 + x^11 + x^3 + x^2 + x + 1 (0x80F), initial value 0xFFF, no final inversion, most significant bit first. Table driven: the search tries
    // it at every place that has the sync pattern.
    public static int Crc(ReadOnlySpan<byte> data)
    {
        int crc = 0xFFF;
        foreach (byte b in data)
        {
            crc = ((crc << 8) & 0xFFF) ^ CrcTable[((crc >> 4) ^ b) & 0xFF];
        }

        return crc;
    }

    private static readonly ushort[] CrcTable = BuildCrcTable();

    private static ushort[] BuildCrcTable()
    {
        var table = new ushort[256];
        for (int i = 0; i < table.Length; i++)
        {
            int crc = i << 4;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x800) != 0 ? ((crc << 1) ^ 0x80F) & 0xFFF : (crc << 1) & 0xFFF;
            }

            table[i] = (ushort)crc;
        }

        return table;
    }

    // Whether an element with a right CRC starts the data.
    public static bool IsVerified(ReadOnlySpan<byte> data)
    {
        if (!HasSync(data) || data.Length < HeaderBytes)
        {
            return false;
        }

        int length = Length(data);
        return length >= HeaderBytes && length <= data.Length && Crc(data[HeaderBytes..length]) == StoredCrc(data);
    }

    // Whether the sync pattern and a length that fits the data appear anywhere in it.
    public static bool HasCandidate(ReadOnlySpan<byte> data)
    {
        for (int from = 0; from + HeaderBytes <= data.Length; from++)
        {
            if (HasSync(data[from..]) && Length(data[from..]) is var length && length >= HeaderBytes && from + length <= data.Length)
            {
                return true;
            }
        }

        return false;
    }

    // The first place in the data where an element with a right CRC starts, -1 where none does.
    public static int Find(ReadOnlySpan<byte> data)
    {
        for (int from = 0; ;)
        {
            int at = data[from..].IndexOf((byte)0xCF);
            if (at < 0)
            {
                return -1;
            }

            from += at;
            if (IsVerified(data[from..]))
            {
                return from;
            }

            from++;
        }
    }
}

internal enum SurroundStatus : byte
{
    Verified,
    CrcFailed,

    // The length runs past the frame's ancillary data, or is below the four bytes of its own header.
    BadLength,
}

// What becomes of a frame (docs/design/mp3-surround.md, "Decisions per frame").
internal enum SurroundDecision : byte
{
    Decoded,
    NoElement,
    CrcFailed,
    BadLength,
    DataInvalid,
    NoConfiguration,
    Unsupported,
    Waits,
    OneChannel,
    Lost,
}

// What an element's figures say, in one number: whether its levels were read, whether it starts on its own, the refinement of each set, the active
// channels of each set and how many of its ten parameter sets are coded over time.
internal static class SurroundFigures
{
    public static uint Of(SurroundData data)
    {
        if (!data.HasLevels)
        {
            return 0;
        }

        int overTime = 0;
        foreach (SurroundCoding coding in data.Levels)
        {
            overTime += (coding.TimeDifferenceFirst ? 1 : 0) + (coding.TimeDifferenceSecond ? 1 : 0);
        }

        return 1u | (data.IsBaseMissing ? 0 : RefinementKnown) | (data.IsIndependentStart ? 2u : 0) | (data.IsRefined[0] ? 4u : 0) | (data.IsRefined[1] ? 8u : 0)
            | ((uint)data.Active[0] << 4) | ((uint)data.Active[1] << 10) | ((uint)overTime << 16);
    }

    private const uint RefinementKnown = 1u << 20;

    public static bool HasLevels(uint figures) => (figures & 1) != 0;

    public static bool HasRefinement(uint figures) => (figures & RefinementKnown) != 0;

    public static bool IsIndependent(uint figures) => (figures & 2) != 0;

    public static bool IsRefined(uint figures, int set) => (figures & (4u << set)) != 0;

    // Channel 0 is the first bit of its set's six.
    public static bool IsActive(uint figures, int set, int channel) => (figures >> (4 + (6 * set) + (5 - channel)) & 1) != 0;

    public static int OverTime(uint figures) => (int)(figures >> 16) & 0xF;

    public const int ParameterSets = 2 * SurroundSyntax.LevelParameters;
}

// One element: the frame it follows, the bytes of the file that hold it (those the frame has of it where the length is wrong), their place in the
// byte store, the length it states (0 where even that is cut off) and the CRC it stores and the one computed.
internal record struct SurroundRecord(int Frame, long Offset, int Bytes, uint Data, int StatedLength, int StoredCrc, int ComputedCrc, SurroundStatus Status)
{
    public SurroundDecision Decision;
    public SurroundError Error;
    public bool IsCoherenceInvalid;
    public uint Figures;

    // The configuration received before the element and, where it has differences over time to the element before, the values they refer to; -1 for none.
    public int Configuration = -1;
    public int Base = -1;
}

// The elements of one stream of an MPEG-1 Layer III stream.
internal sealed class SurroundScan
{
    public ChunkedList<SurroundRecord> Records { get; } = new();

    // The pieces of an element that is not contiguous in the file (it spans frames of the bit reservoir), by record.
    public Dictionary<int, ByteRange[]> Ranges { get; } = [];

    public int Verified { get; private set; }

    public int Failed { get; private set; }

    public int BadLength { get; private set; }

    public long ElementBytes { get; private set; }

    // The elements at the two places where the encoder writes them (the segment's start, or behind the first frame's Original File Length block) whose
    // marker is followed by a length that fits, whether or not the CRC holds.
    public int Marked => _verifiedInPlace + Failed;

    // Whether the elements carry what Fraunhofer's encoder 1.5 writes behind the CRC: the verified ones decide, the failed ones where none verifies.
    public bool IsFraunhofer => Verified > 0 ? _otherConfigurations == 0 : Failed > 0 && _otherFailedConfigurations == 0;

    private int _verifiedInPlace;
    private int _otherConfigurations;
    private int _otherFailedConfigurations;

    // The frames whose segment has no element, and the record of the first of them.
    public int Missing { get; private set; }

    public int FirstMissing { get; private set; }

    // A verified element in a VBR header frame, which has no audio: a converter writes one behind the header's own bytes. It counts in the checksum
    // tally only.
    public List<(SurroundRecord Record, ByteRange[] Ranges)> Headers { get; } = [];

    // The element of an Info frame before the stream's first audio frame, which Fraunhofer's decoder applies to that frame's silence; a Xing or VBRI frame's it drops
    // with the frame.
    public SurroundRecord? InfoElement { get; set; }

    // The Info frame that holds an element's sync pattern and a fitting length but no element with a right CRC-12, -1 where there is none.
    public int FailedInfoFrame { get; set; } = -1;

    public bool IsInfoElementFailed => FailedInfoFrame >= 0;

    // The frames without an element whose data are MP3+V's, which a finding of their own reports, and the first of the other ones.
    public int MissingWithPlusV { get; private set; }

    public int FirstMissingAlone { get; private set; }

    // The configurations received, each once, in the order they came.
    public List<SurroundConfig> Configurations { get; } = [];

    private readonly Dictionary<string, int> _configurationIndex = [];

    // The values before the elements that refer to them, which the nodes need to read such an element again.
    public List<SurroundBase> Bases { get; } = [];

    // The audio frames whose ancillary data cannot be located: their main data are missing or the frame is cut.
    public List<int> Lost { get; } = [];

    public int[] Decisions { get; } = new int[Enum.GetValues<SurroundDecision>().Length];

    public int[] ActiveSets { get; } = new int[6];

    public int LevelElements { get; private set; }

    public int Independent { get; private set; }

    public long OverTime { get; private set; }

    public int RefinedSets { get; private set; }

    // The elements whose refinement was read.
    public int RefinementElements { get; private set; }

    public int CoherenceInvalid { get; private set; }

    private readonly SurroundBase _basis = new();
    private readonly SurroundBase _before = new();
    private readonly SurroundData _data = new();
    private int _last = -1;

    // The stream's first and last audio frame, -1 before any.
    public int FirstFrame { get; private set; } = -1;

    public int LastFrame { get; private set; } = -1;

    // The record of the frame, -1 where it has none; the records are in frame order.
    public int FindRecord(int frame)
    {
        int low = 0;
        int high = Records.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            (low, high) = Records[middle].Frame < frame ? (middle + 1, high) : (low, middle);
        }

        return low < Records.Count && Records[low].Frame == frame ? low : -1;
    }

    public bool HasDecodedRecord
    {
        get
        {
            for (int i = 0; i < Records.Count; i++)
            {
                if (Records[i].Decision == SurroundDecision.Decoded)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public void Cover(int frame)
    {
        FirstFrame = FirstFrame < 0 ? frame : FirstFrame;
        LastFrame = frame;
    }

    // What differences over time refer to is missing.
    public void Break() => _basis.Known = 0;

    public void AddLost(int frame)
    {
        Lost.Add(frame);
        Decisions[(int)SurroundDecision.Lost]++;
        Break();
    }

    // Reads the element behind a right CRC and decides what becomes of its frame.
    private void Decide(ref SurroundRecord record, ReadOnlySpan<byte> element, bool isMono)
    {
        record.Configuration = _last;
        if (isMono)
        {
            record.Decision = SurroundDecision.OneChannel;
            Break();
            return;
        }

        _before.CopyFrom(_basis);
        SurroundData data = _data;
        SurroundSyntax.Read(element, _last < 0 ? null : Configurations[_last], _basis, data);
        if (!data.IsRepeated && data.Config is { } own)
        {
            _last = IndexOf(own);
        }

        record.Error = data.Error;
        record.IsCoherenceInvalid = data.HasCoherence && !data.IsCoherenceValid;
        record.Figures = SurroundFigures.Of(data);
        record.Decision = data.Error == SurroundError.DataEnds && data.Config is null ? SurroundDecision.DataInvalid
            : data.Config is null ? SurroundDecision.NoConfiguration
            : !data.Config.IsAccepted ? SurroundDecision.Unsupported
            : data.Error != SurroundError.None ? SurroundDecision.DataInvalid
            : (_basis.Known & SurroundBase.LevelsKnown) != SurroundBase.LevelsKnown ? SurroundDecision.Waits
            : SurroundDecision.Decoded;
        if (RefersBack(data))
        {
            var kept = new SurroundBase();
            kept.CopyFrom(_before);
            record.Base = Bases.Count;
            Bases.Add(kept);
        }

        // Nothing of an invalid element is taken as a base: what it read may already rest on wrong values.
        if (record.Decision == SurroundDecision.DataInvalid)
        {
            Break();
        }

        CoherenceInvalid += record.IsCoherenceInvalid ? 1 : 0;
        uint figures = record.Figures;
        if (SurroundFigures.HasLevels(figures))
        {
            LevelElements++;
            Independent += SurroundFigures.IsIndependent(figures) ? 1 : 0;
            OverTime += SurroundFigures.OverTime(figures);
            RefinementElements += SurroundFigures.HasRefinement(figures) ? 1 : 0;
            for (int set = 0; set < 2; set++)
            {
                RefinedSets += SurroundFigures.IsRefined(figures, set) ? 1 : 0;
                for (int channel = 0; channel < ActiveSets.Length; channel++)
                {
                    ActiveSets[channel] += SurroundFigures.IsActive(figures, set, channel) ? 1 : 0;
                }
            }
        }
    }

    private static bool RefersBack(SurroundData data)
    {
        bool refers = data.HasCoherence && !data.CoherenceCoding.IsPlain && data.CoherenceCoding.TimeDifferenceFirst;
        if (data.HasBlock && !data.IsBackward)
        {
            foreach (SurroundCoding coding in data.Levels)
            {
                refers |= coding.TimeDifferenceFirst;
            }
        }

        return refers;
    }

    private int IndexOf(SurroundConfig config)
    {
        string key = $"{config.IsShortForm} {config.Version} {config.IsSupportedBit} {config.GainCode} {string.Join(',', config.Layers)}";
        if (!_configurationIndex.TryGetValue(key, out int index))
        {
            index = Configurations.Count;
            Configurations.Add(config);
            _configurationIndex.Add(key, index);
        }

        return index;
    }

    public void AddMissing(int frame, bool hasPlusV)
    {
        Decisions[(int)SurroundDecision.NoElement]++;
        Break();
        FirstMissing = Missing == 0 ? frame : FirstMissing;
        Missing++;
        if (hasPlusV)
        {
            MissingWithPlusV++;
        }
        else
        {
            FirstMissingAlone = Missing - MissingWithPlusV == 1 ? frame : FirstMissingAlone;
        }
    }

    // element holds the record's bytes; isMono is that of the record's frame.
    public void Add(SurroundRecord record, IReadOnlyList<ByteRange> ranges, bool isInPlace, ReadOnlySpan<byte> element, bool isMono)
    {
        int configuration = SurroundElement.Configuration(element);
        if (record.Status == SurroundStatus.Verified)
        {
            Decide(ref record, element, isMono);
        }
        else
        {
            record.Configuration = _last;
            record.Decision = record.Status == SurroundStatus.CrcFailed ? SurroundDecision.CrcFailed : SurroundDecision.BadLength;
            Break();
        }

        Decisions[(int)record.Decision]++;
        if (ranges.Count > 1)
        {
            Ranges[Records.Count] = [.. ranges];
        }

        Records.Add(record);
        switch (record.Status)
        {
            case SurroundStatus.Verified:
                Verified++;
                _verifiedInPlace += isInPlace ? 1 : 0;
                _otherConfigurations += configuration == SurroundElement.Fraunhofer15Configuration ? 0 : 1;
                ElementBytes += record.Bytes;
                break;
            case SurroundStatus.CrcFailed:
                Failed++;
                _otherFailedConfigurations += configuration == SurroundElement.Fraunhofer15Configuration ? 0 : 1;
                ElementBytes += record.Bytes;
                break;
            default:
                BadLength++;
                break;
        }
    }
}
