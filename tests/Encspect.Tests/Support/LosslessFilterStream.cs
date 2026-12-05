namespace Encspect.Tests.Support;

// An ASF file of Windows Media Audio Lossless packets built in memory (docs/design/wma-lossless-format.md): one frame of 2,048 samples of 16-bit
// audio in each packet, which is one seekable subframe of every channel, coded with a pseudo-random residual of about 4 bits a sample and the filters the caller names.
// The filters sit at their initial coefficients (none are sent), so what is built is a stream the walk and the decoder accept and whose cost is the filters' alone.
internal static class LosslessFilterStream
{
    private const int FrameLength = 2048;
    private const int Bits = 16;
    private const int MeanScaling = 3;

    // The shape of the filters: filterCount cascaded filters of the given order in every channel (1 to 8 of order 8 to 256, a multiple of 8) and, where multichannelOrder is not 0, the
    // multichannel filter of that order (2 to 32, even).
    public sealed record Filters(int FilterCount, int FilterOrder, int MultichannelOrder = 0);

    public static byte[] File(int channels, Filters filters, int packets)
    {
        int blockAlign = channels > 2 ? 8192 : 4096;
        int width = 31 - int.LeadingZeroCount(blockAlign) + 4;
        byte[] frame = Frame(channels, filters);
        int mask = channels == 2 ? 3 : (1 << channels) - 1;
        byte[] codec = new byte[18];
        codec[0] = Bits;
        BitConverter.GetBytes(mask).CopyTo(codec, 2);
        codec[14] = 0x21;
        byte[] properties = AsfBuilder.StreamProperties(1, 0x0163, channels, 44100, 16000, blockAlign, Bits, codec);

        var list = new List<byte[]>(packets);
        for (int i = 0; i < packets; i++)
        {
            var w = new Writer();
            w.Write(i & 15, 4);
            w.Write(1, 1);
            w.Write(0, 1);
            w.Write(0, width);
            w.Append(frame);
            byte[] media = w.ToArray(blockAlign);
            byte[] packet = AsfBuilder.Packet(23 + blockAlign, 1, i & 0xFF, 0, (uint)media.Length, (uint)(i * 46));
            media.CopyTo(packet, 23);
            list.Add(packet);
        }

        return AsfBuilder.Assemble(properties, 23 + blockAlign, list);
    }

    // The frame's bits, with the trailer bit 0 (the last frame that starts in its packet), as a list of bits in a writer.
    private static byte[] Frame(int channels, Filters filters)
    {
        var w = new Writer();

        // The tile header: aligned subframes 0, every channel takes part, and the code of the longest subframe (16 of 128 samples).
        w.Write(0, 1);
        for (int c = 0; c < channels; c++)
        {
            w.Write(1, 1);
        }

        w.Write(15, 4);

        // No trim.
        w.Write(0, 1);

        // The subframe: seekable, no arithmetic coding, no AC filter, no mid/side, the multichannel filter if asked.
        w.Write(1, 1);
        w.Write(0, 1);
        w.Write(0, 1);
        w.Write(0, 1);
        w.Write(filters.MultichannelOrder > 0 ? 1 : 0, 1);
        if (filters.MultichannelOrder > 0)
        {
            w.Write((filters.MultichannelOrder / 2) - 1, 4);
            w.Write(8, 4);
            w.Write(0, 1);
        }

        // The cascaded filters: no coefficients, each channel with the same count, orders and scalings.
        w.Write(0, 1);
        for (int c = 0; c < channels; c++)
        {
            w.Write(filters.FilterCount - 1, 3);
            for (int f = 0; f < filters.FilterCount; f++)
            {
                w.Write((filters.FilterOrder / 8) - 1, 7);
            }

            for (int f = 0; f < filters.FilterCount; f++)
            {
                w.Write(8, 4);
            }
        }

        w.Write(MeanScaling, 3);
        w.Write(0, 8);

        // Not raw PCM, every channel coded, no zero low bits.
        w.Write(0, 1);
        for (int c = 0; c < channels; c++)
        {
            w.Write(1, 1);
        }

        w.Write(0, 1);

        var random = new Random(7);
        for (int c = 0; c < channels; c++)
        {
            w.Write(0, 1);
            w.Write(0, Bits);
            w.Write(0, Bits);
            uint sum = 0;
            for (int i = 1; i < FrameLength; i++)
            {
                uint u = (uint)random.Next(16);
                uint mean = (sum + (1u << MeanScaling)) >> (MeanScaling + 1);
                int k = mean <= 1 ? 0 : 32 - (int)uint.LeadingZeroCount(mean - 1);
                uint q = u >> k;
                for (uint j = 0; j < q; j++)
                {
                    w.Write(1, 1);
                }

                w.Write(0, 1);
                w.Write(u & ((1u << k) - 1), k);
                sum = sum + u - (sum >> MeanScaling);
            }
        }

        w.Write(0, 1);
        return w.ToBits();
    }

    private sealed class Writer
    {
        private readonly List<bool> _bits = [];

        public void Write(long value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                _bits.Add(((value >> i) & 1) != 0);
            }
        }

        public void Append(byte[] bits)
        {
            foreach (byte b in bits)
            {
                _bits.Add(b != 0);
            }
        }

        // One byte per bit, for Append.
        public byte[] ToBits() => [.. _bits.Select(b => (byte)(b ? 1 : 0))];

        public byte[] ToArray(int length)
        {
            byte[] bytes = new byte[length];
            for (int i = 0; i < _bits.Count; i++)
            {
                if (_bits[i])
                {
                    bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
                }
            }

            return bytes;
        }
    }
}
