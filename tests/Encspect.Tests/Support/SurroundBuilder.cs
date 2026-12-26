namespace Encspect.Tests.Support;

// MPEG-1 Layer III frames of 32 kbit/s with no audio, whose ancillary data holds what a test gives them: an MP3 Surround element (marker 0xCF3, length,
// CRC-12 over the bytes behind the header, as Encspect's test files of Fraunhofer's MP3 Surround encoder 1.5 show it) or anything else.
public static class SurroundBuilder
{
    public const int Header = 36;

    // A mono frame's side information is shorter.
    private const int MonoHeader = 21;

    // configuration is what the 12 bits behind the CRC hold; Fraunhofer's encoder 1.5 writes 0x603.
    public static byte[] Element(int length = 30, bool hasRightCrc = true, int configuration = 0x603)
    {
        byte[] data = [(byte)(configuration >> 4), (byte)(configuration << 4), .. Enumerable.Range(2, length - 6).Select(i => (byte)i)];
        int crc = Crc(data) ^ (hasRightCrc ? 0 : 1);
        return [0xCF, (byte)(0x30 | (length >> 4)), (byte)(((length & 15) << 4) | (crc >> 8)), (byte)crc, .. data];
    }

    // Cuts the element that begins at the offset to the given length, with a right CRC-12: its data end early. What was behind stays as other ancillary data.
    public static void Cut(byte[] file, int at, int length = 8)
    {
        int crc = Crc(file.AsSpan(at + 4, length - 4));
        file[at + 1] = (byte)(0x30 | (length >> 4));
        file[at + 2] = (byte)(((length & 15) << 4) | (crc >> 8));
        file[at + 3] = (byte)crc;
    }

    private static int Crc(ReadOnlySpan<byte> data)
    {
        int crc = 0xFFF;
        foreach (byte b in data)
        {
            for (int bit = 7; bit >= 0; bit--)
            {
                bool top = (crc & 0x800) != 0;
                crc = (crc << 1) & 0xFFF;
                crc ^= top ^ (((b >> bit) & 1) != 0) ? 0x80F : 0;
            }
        }

        return crc;
    }

    // 104 bytes at 44,100 Hz, 96 at 48,000 Hz.
    public static byte[] Frame(byte[] ancillary, bool is48Khz = false, bool isMono = false)
    {
        byte[] frame = new byte[is48Khz ? 96 : 104];
        byte[] header = [0xFF, 0xFB, (byte)(is48Khz ? 0x14 : 0x10), (byte)(isMono ? 0xC0 : 0x40)];
        header.CopyTo(frame, 0);
        ancillary.CopyTo(frame, isMono ? MonoHeader : Header);
        return frame;
    }

    // Sized up front: a memory test builds its file on its own thread, where a growing list would rent from the shared array pool.
    public static byte[] Frames(int count, byte[] ancillary, bool is48Khz = false, bool isMono = false)
    {
        byte[] frame = Frame(ancillary, is48Khz, isMono);
        byte[] frames = new byte[frame.Length * count];
        for (int i = 0; i < count; i++)
        {
            frame.CopyTo(frames, i * frame.Length);
        }

        return frames;
    }
}
