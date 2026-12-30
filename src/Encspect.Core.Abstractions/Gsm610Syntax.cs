namespace Encspect.Core;

// The coded syntax of a GSM 6.10 frame (ETSI GSM 06.10, section 1.7 and Table 1.1), read by the decoder gsm610 and by the parsers' walk of the frames, which share this code: the 260 bits
// of a frame in the order of the table, as 76 values. The standard frame (AIFF-C, raw files) holds them most significant bit first after the magic nibble 0xD; the WAVE block holds two
// frames of 260 bits back to back with the least significant bit of each byte first (Microsoft's packing).
public static class Gsm610Syntax
{
    // The values of a frame: the eight log-area ratios, then four subframes of 17 (lag, gain, grid position, coded maximum and 13 pulses).
    public const int Values = 76;

    public const int SubframeStart = 8;

    public const int SubframeValues = 17;

    public const int Subframes = 4;

    // The magic of a standard frame: its first nibble.
    public const int Magic = 0xD;

    public const int FrameBytes = 33;

    public const int WaveBlockBytes = 65;

    public const int FrameSamples = 160;

    private static readonly int[] LogAreaRatioBits = [6, 6, 5, 5, 4, 4, 3, 3];

    // Reads the frame whose first bit is bit start of data; bits past the end of data read as 0.
    public static void Unpack(ReadOnlySpan<byte> data, int start, bool leastSignificantFirst, Span<int> values)
    {
        if (values.Length < Values)
        {
            throw new ArgumentException($"A frame has {Counts.Number(Values)} values.", nameof(values));
        }

        int bit = start;
        int k = 0;
        for (int i = 0; i < 8; i++)
        {
            values[k++] = Read(data, ref bit, LogAreaRatioBits[i], leastSignificantFirst);
        }

        for (int j = 0; j < Subframes; j++)
        {
            values[k++] = Read(data, ref bit, 7, leastSignificantFirst);
            values[k++] = Read(data, ref bit, 2, leastSignificantFirst);
            values[k++] = Read(data, ref bit, 2, leastSignificantFirst);
            values[k++] = Read(data, ref bit, 6, leastSignificantFirst);
            for (int i = 0; i < 13; i++)
            {
                values[k++] = Read(data, ref bit, 3, leastSignificantFirst);
            }
        }
    }

    private static int Read(ReadOnlySpan<byte> data, ref int bit, int width, bool leastSignificantFirst)
    {
        int value = 0;
        for (int i = 0; i < width; i++, bit++)
        {
            int index = bit >> 3;
            int b = index < data.Length ? (leastSignificantFirst ? (data[index] >> (bit & 7)) & 1 : (data[index] >> (7 - (bit & 7))) & 1) : 0;
            if (leastSignificantFirst)
            {
                value |= b << i;
            }
            else
            {
                value = (value << 1) | b;
            }
        }

        return value;
    }
}
