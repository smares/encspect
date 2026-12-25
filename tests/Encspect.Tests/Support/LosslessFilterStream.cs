namespace Encspect.Tests.Support;

// An ASF file of Windows Media Audio Lossless packets built in memory (docs/design/wma-lossless-format.md): frames of 2,048 samples of 16-bit
// audio, each one seekable subframe of every channel, coded with a pseudo-random residual of about 4 bits a sample and the filters the caller names, packed into packets
// as a real file packs them (LosslessBuilder.Pack). The filters sit at their initial coefficients (none are sent), so what is built is a stream the walk and the decoder accept
// and whose cost is the filters' alone.
internal static class LosslessFilterStream
{
    private const int FrameLength = 2048;
    private const int Bits = 16;
    private const int MeanScaling = 3;

    // The shape of the filters: filterCount cascaded filters of the given order in every channel (1 to 8 of order 8 to 256, a multiple of 8) and, where multichannelOrder is not 0, the
    // multichannel filter of that order (2 to 32, even).
    public sealed record Filters(int FilterCount, int FilterOrder, int MultichannelOrder = 0);

    public static byte[] File(int channels, Filters filters, int frames)
    {
        int blockAlign = channels > 2 ? 8192 : 4096;
        LosslessBits frame = Frame(channels, filters);
        int mask = (1 << channels) - 1;
        byte[] codec = new byte[18];
        codec[0] = Bits;
        BitConverter.GetBytes(mask).CopyTo(codec, 2);
        codec[14] = 0x21;
        List<byte[]> media = LosslessBuilder.Pack(blockAlign, frames, _ => frame.Count + 1, (w, _) =>
        {
            for (long b = 0; b < frame.Count; b++)
            {
                w.PutBit(frame.Bit(b));
            }
        });
        // The byte rate of the stream the packets make, so that its bytes and its samples agree.
        int bytesPerSecond = (int)(media.Sum(m => (long)m.Length) * 44100 / (frames * (long)FrameLength));
        byte[] properties = AsfBuilder.StreamProperties(1, 0x0163, channels, 44100, bytesPerSecond, blockAlign, Bits, codec);
        var list = new List<byte[]>(media.Count);
        for (int i = 0; i < media.Count; i++)
        {
            byte[] packet = AsfBuilder.Packet(23 + blockAlign, 1, i & 0xFF, 0, (uint)media[i].Length, (uint)(i * 46));
            media[i].CopyTo(packet, 23);
            list.Add(packet);
        }

        return AsfBuilder.Assemble(properties, 23 + blockAlign, list);
    }

    // The frame's bits without the trailer bit.
    private static LosslessBits Frame(int channels, Filters filters)
    {
        var w = new LosslessBits();

        // The tile header: aligned subframes 0, every channel takes part, and the code of the longest subframe (16 of 128 samples).
        w.Put(1, 0);
        for (int c = 0; c < channels; c++)
        {
            w.Put(1, 1);
        }

        w.Put(4, 15);

        // No trim.
        w.Put(1, 0);

        // The subframe: seekable, no arithmetic coding, no AC filter, no mid/side, the multichannel filter if asked.
        w.Put(1, 1);
        w.Put(1, 0);
        w.Put(1, 0);
        w.Put(1, 0);
        w.Put(1, (ulong)(filters.MultichannelOrder > 0 ? 1 : 0));
        if (filters.MultichannelOrder > 0)
        {
            w.Put(4, (ulong)((filters.MultichannelOrder / 2) - 1));
            w.Put(4, 8);
            w.Put(1, 0);
        }

        // The cascaded filters: no coefficients, each channel with the same count, orders and scalings.
        w.Put(1, 0);
        for (int c = 0; c < channels; c++)
        {
            w.Put(3, (ulong)(filters.FilterCount - 1));
            for (int f = 0; f < filters.FilterCount; f++)
            {
                w.Put(7, (ulong)((filters.FilterOrder / 8) - 1));
            }

            for (int f = 0; f < filters.FilterCount; f++)
            {
                w.Put(4, 8);
            }
        }

        w.Put(3, MeanScaling);
        w.Put(8, 0);

        // Not raw PCM, every channel coded, no zero low bits.
        w.Put(1, 0);
        for (int c = 0; c < channels; c++)
        {
            w.Put(1, 1);
        }

        w.Put(1, 0);

        var random = new Random(7);
        for (int c = 0; c < channels; c++)
        {
            w.Put(1, 0);
            w.Put(Bits, 0);
            w.Put(Bits, 0);
            uint sum = 0;
            for (int i = 1; i < FrameLength; i++)
            {
                uint u = (uint)random.Next(16);
                uint mean = (sum + (1u << MeanScaling)) >> (MeanScaling + 1);
                int k = mean <= 1 ? 0 : 32 - (int)uint.LeadingZeroCount(mean - 1);
                uint q = u >> k;
                for (uint j = 0; j < q; j++)
                {
                    w.Put(1, 1);
                }

                w.Put(1, 0);
                w.Put(k, (ulong)(u & ((1u << k) - 1)));
                sum = sum + u - (sum >> MeanScaling);
            }
        }

        return w;
    }
}
