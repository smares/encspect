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

    // Generator x^12 + x^11 + x^3 + x^2 + x + 1 (0x80F), initial value 0xFFF, no final inversion, most significant bit first.
    public static int Crc(ReadOnlySpan<byte> data)
    {
        int crc = 0xFFF;
        foreach (byte b in data)
        {
            for (int bit = 7; bit >= 0; bit--)
            {
                bool top = (crc & 0x800) != 0;
                crc = (crc << 1) & 0xFFF;
                if (top ^ (((b >> bit) & 1) != 0))
                {
                    crc ^= 0x80F;
                }
            }
        }

        return crc;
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

    public void Add(SurroundRecord record, IReadOnlyList<ByteRange> ranges)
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
                ElementBytes += record.Bytes;
                break;
            case SurroundStatus.CrcFailed:
                Failed++;
                ElementBytes += record.Bytes;
                break;
            default:
                BadLength++;
                break;
        }
    }

    // The record of a frame, or -1; the records are in frame order.
    public int Find(int frame)
    {
        int low = 0;
        int high = Records.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) >> 1;
            int at = Records[middle].Frame;
            if (at == frame)
            {
                return middle;
            }

            (low, high) = at < frame ? (middle + 1, high) : (low, middle - 1);
        }

        return -1;
    }
}
