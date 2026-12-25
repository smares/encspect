using Encspect.Core;

namespace Encspect.Formats.MpegAudio;

// The frame around MP3 Surround's data, which no specification describes: the layout is the one Encspect's test files (Fraunhofer's MP3 Surround
// encoder 1.5) show, docs/design/mp3-surround.md, "What the files show". Bits 0 to 11 are 0xCF3, bits 12 to 19 the element's length in bytes
// (these four bytes included), bits 20 to 31 a CRC-12 over the bytes from bit 32 to the element's end. Nothing behind the CRC is read.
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

// One element: the frame it follows, the bytes of the file that hold it (those the frame has of it where the length is wrong), their place in the
// byte store, the length it states (0 where even that is cut off) and the CRC it stores and the one computed.
internal record struct SurroundRecord(int Frame, long Offset, int Bytes, uint Data, int StatedLength, int StoredCrc, int ComputedCrc, SurroundStatus Status);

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

    // The frames without an element whose data are MP3+V's, which a finding of their own reports, and the first of the other ones.
    public int MissingWithPlusV { get; private set; }

    public int FirstMissingAlone { get; private set; }

    public void AddMissing(int frame, bool hasPlusV)
    {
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

    public void Add(SurroundRecord record, IReadOnlyList<ByteRange> ranges, bool isInPlace, int configuration)
    {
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
