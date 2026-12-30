namespace Encspect.Formats.Aac;

// The values of a waiting unit (SettingsAhead) in few bytes: most of a record's ints are 0 or small. Each is a zigzag number of seven bits a byte, lowest first, and a run of
// zeros is a 0 followed by its length.
internal static class RecordPacking
{
    public static byte[] Pack(ReadOnlySpan<int> values)
    {
        var packed = new List<byte>(values.Length / 4);
        Write(packed, (uint)values.Length);
        for (int i = 0; i < values.Length;)
        {
            int value = values[i];
            if (value == 0)
            {
                int run = values[i..].IndexOfAnyExcept(0);
                run = run < 0 ? values.Length - i : run;
                Write(packed, 0);
                Write(packed, (uint)run);
                i += run;
            }
            else
            {
                Write(packed, (uint)((value << 1) ^ (value >> 31)));
                i++;
            }
        }

        return [.. packed];
    }

    public static int[] Unpack(ReadOnlySpan<byte> packed)
    {
        int at = 0;
        var values = new int[Read(packed, ref at)];
        for (int i = 0; i < values.Length;)
        {
            uint number = Read(packed, ref at);
            if (number == 0)
            {
                i += (int)Read(packed, ref at);
            }
            else
            {
                values[i++] = (int)(number >> 1) ^ -(int)(number & 1);
            }
        }

        return values;
    }

    private static void Write(List<byte> packed, uint number)
    {
        for (; number >= 0x80; number >>= 7)
        {
            packed.Add((byte)(number | 0x80));
        }

        packed.Add((byte)number);
    }

    private static uint Read(ReadOnlySpan<byte> packed, ref int at)
    {
        uint number = 0;
        for (int shift = 0; ; shift += 7)
        {
            byte next = packed[at++];
            number |= (uint)(next & 0x7F) << shift;
            if (next < 0x80)
            {
                return number;
            }
        }
    }
}
