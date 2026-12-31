using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.Wma;

namespace Encspect.Tests.Support;

// A Windows Media Audio Professional or Lossless stream of a fixture, handed to its codec parser as an ASF file would hand it: the media objects
// (which a test may change), the WAVEFORMATEX and the codec data. The result is the parser's node, stream, and findings.
internal sealed class WmaStream(List<byte[]> objects, AudioFormat format, byte[] data)
{
    public const string Pro = "asf/external-windows-wma10pro-cbr-stereo-44k-128.wma";
    public const string ProFive = "asf/external-windows-wma10pro-cbr-5.1-48k-384.wma";
    public const string ProVbr = "asf/external-windows-wma10pro-vbr-stereo-44k-q50.wma";
    public const string Lossless = "asf/external-windows-wma92lossless-stereo-44k-16.wma";
    public const string LosslessFive = "asf/external-windows-wma92lossless-5.1-48k-24.wma";

    public List<byte[]> Objects { get; set; } = objects;

    public AudioFormat Format { get; set; } = format;

    public byte[] Data { get; set; } = data;

    public static WmaStream Load(string fixture, int tag)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        int at = file.AsSpan().IndexOf(new Guid("B7DC0791-A9B7-11CF-8EE6-00C00C205365").ToByteArray());
        ReadOnlySpan<byte> p = file.AsSpan(at);
        int typeLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(p[64..]);
        var format = new AudioFormat(tag, BinaryPrimitives.ReadUInt16LittleEndian(p[80..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(p[82..]),
            (int)BinaryPrimitives.ReadUInt32LittleEndian(p[86..]), BinaryPrimitives.ReadUInt16LittleEndian(p[90..]), BinaryPrimitives.ReadUInt16LittleEndian(p[92..]));
        return new WmaStream(AsfBuilder.Objects(fixture, tag), format, p.Slice(78 + 18, typeLength - 18).ToArray());
    }

    public static WmaStream LoadPro(string fixture = Pro) => Load(fixture, 0x0162);

    public static WmaStream LoadLossless(string fixture = Lossless) => Load(fixture, 0x0163);

    public CodecContext Run(ICodecParser parser)
    {
        var parent = new Node("Stream", 0, 1_000_000);
        var packets = Objects.Select((o, i) => new MappedBytes(o, 200 + (i * 20_000L))).ToList();
        var context = new CodecContext(parent, packets, CancellationToken.None, null, null, new CodecConfiguration(new MappedBytes(Data, 100), parent) { Format = Format });
        parser.Parse(context);
        return context;
    }

    // The same Professional stream written without the length prefix: its frames are found by their prefixes, which are removed (the skipped
    // bit before the trailer bit ends a frame), joined one after another with the trailer bits of Microsoft's files (0 on the last frame that starts in a packet, 1 on the others), and cut again into
    // packets of the block alignment, each with its sequence number, the two bits and the count of bits that finish the frame before. The
    // last packet is padded with zero bits (isLastTrailerSet: the last frame's trailer bit says another frame follows). The frames that start in the last packet are whole in its payload
    // (docs/design/wma-pro-format.md, "Frames without the length prefix").
    public WmaStream WithoutLengthPrefix(bool isLastTrailerSet = false)
    {
        int width = CountWidth;
        int headerBits = 6 + width;
        List<List<bool>> frames = Frames();

        var stripped = new List<bool>();
        var starts = new List<int>();
        foreach (List<bool> frame in frames)
        {
            starts.Add(stripped.Count);
            stripped.AddRange(frame.GetRange(width, frame.Count - width));
        }

        int size = (Format.BlockAlign * 8) - headerBits;

        // Microsoft's convention in the public files without the prefix: the trailer bit is 0 on the last frame that starts in a packet (the
        // frame that crosses out of it, or ends inside it and leaves its remaining bits unused) and 1 on the others. isLastTrailerSet: the last frame's says another follows.
        for (int k = 0; k < starts.Count; k++)
        {
            bool isLast = k + 1 == starts.Count || starts[k + 1] / size != starts[k] / size;
            int end = (k + 1 == starts.Count ? stripped.Count : starts[k + 1]) - 1;
            stripped[end] = !isLast || (k + 1 == starts.Count && isLastTrailerSet);
        }

        var objects = new List<byte[]>();
        for (int k = 0; (long)k * size < stripped.Count; k++)
        {
            var packet = new byte[Format.BlockAlign];
            SetBits(packet, 0, 4, (uint)(k & 15));
            SetBits(packet, 4, 2, 2);
            int next = starts.FirstOrDefault(s => s >= k * size, stripped.Count);
            SetBits(packet, 6, width, (uint)Math.Min(next - (k * size), size));
            for (int i = 0; i < size && (k * size) + i < stripped.Count; i++)
            {
                if (stripped[(k * size) + i])
                {
                    SetBits(packet, headerBits + i, 1, 1);
                }
            }

            objects.Add(packet);
        }

        byte[] data = (byte[])Data.Clone();
        data[14] &= 0xBF;
        return new WmaStream(objects, Format, data);
    }

    private int CountWidth => 31 - int.LeadingZeroCount(Format.BlockAlign) + 4;

    private static int Number(List<bool> bits) => bits.Aggregate(0, (value, bit) => (value << 1) | (bit ? 1 : 0));

    // The frames of a Professional stream with the length prefix, each with its prefix and trailer bit.
    private List<List<bool>> Frames()
    {
        int width = CountWidth;
        int headerBits = 6 + width;
        var frames = new List<List<bool>>();
        List<bool>? open = null;
        int openLength = 0;
        foreach (byte[] packet in Objects)
        {
            Assert.Equal(Format.BlockAlign, packet.Length);
            var payload = new List<bool>();
            for (int bit = headerBits; bit < packet.Length * 8; bit++)
            {
                payload.Add(GetBits(packet, bit, 1) != 0);
            }

            // The walk of make_wma_pro_variants.py (ProFile.walk): a frame that crosses into the packet ends where its length prefix says, whatever
            // the count states (it may cover the payload); frames follow until a prefix of 0, one the packet cannot hold, or a trailer bit of 0.
            int count = (int)GetBits(packet, 6, width);
            int position = count;
            bool isCovered = false;
            if (open is not null)
            {
                // A length prefix can itself cross into the packet (frame_bits of wma_pro_stream.py).
                if (openLength == 0)
                {
                    openLength = Number([.. open, .. payload.Take(width - open.Count)]);
                }

                if (openLength > 0)
                {
                    int remaining = openLength - open.Count;
                    open.AddRange(payload.GetRange(0, remaining));
                    frames.Add(open);
                    position = remaining;
                    isCovered = count >= payload.Count;
                }

                open = null;
            }

            while (!isCovered && position < payload.Count)
            {
                int length = payload.Count - position < width ? 0 : Number(payload.GetRange(position, width));
                if (length == 0 && payload.Count - position >= width)
                {
                    break;
                }

                if (length == 0 || length > payload.Count - position)
                {
                    open = payload.GetRange(position, payload.Count - position);
                    openLength = length;
                    break;
                }

                frames.Add(payload.GetRange(position, length));
                bool isTrailerSet = payload[position + length - 1];
                position += length;
                if (!isTrailerSet)
                {
                    break;
                }
            }
        }

        return frames;
    }

    // The same frames cut into packets again, but frame `lost` ends where its packet does, and the next packet states that none of its bits finish it
    // (make_wma_pro_variants.py packs the same way). Null where the frame fits in the rest of its packet, or there is no such frame (-1: nothing is dropped).
    public WmaStream? WithFrameDroppedByACountOfZero(int lost)
    {
        int width = CountWidth;
        int size = (Format.BlockAlign * 8) - 6 - width;
        List<List<bool>> frames = Frames();
        if (lost >= frames.Count)
        {
            return null;
        }

        var packets = new List<(int Count, List<bool> Payload)>();
        var payload = new List<bool>();
        int carry = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            if (size - payload.Count <= width)
            {
                packets.Add((carry, payload));
                (payload, carry) = ([], 0);
            }

            int left = size - payload.Count;
            int after = left - frames[i].Count;
            List<bool> frame = [.. frames[i].Take(frames[i].Count - 1), after > width && i + 1 < frames.Count];
            if (i == lost)
            {
                if (after >= 0)
                {
                    return null;
                }

                packets.Add((carry, [.. payload, .. frame.Take(left)]));
                (payload, carry) = ([], 0);
            }
            else if (after >= 0)
            {
                payload.AddRange(frame);
            }
            else
            {
                packets.Add((carry, [.. payload, .. frame.Take(left)]));
                (payload, carry) = (frame[left..], -after);
            }
        }

        packets.Add((carry, payload));
        return new WmaStream([.. packets.Select((packet, k) => Packet(k, Math.Min(packet.Count, size), packet.Payload))], Format, Data);
    }

    // A Professional packet: its sequence number, the count of bits that finish the frame before and the payload.
    private byte[] Packet(int number, int count, List<bool> payload)
    {
        int width = CountWidth;
        var bytes = new byte[Format.BlockAlign];
        SetBits(bytes, 0, 4, (uint)(number & 15));
        SetBits(bytes, 4, 2, 2);
        SetBits(bytes, 6, width, (uint)count);
        for (int i = 0; i < payload.Count; i++)
        {
            SetBits(bytes, 6 + width + i, 1, payload[i] ? 1u : 0);
        }

        return bytes;
    }

    // A stream with the frames of this one packed whole: a frame that does not fit the packet begins the next one, so every packet's count is 0. The trailer bit is set where
    // the next frame is in the same packet.
    public WmaStream InWholeFrames()
    {
        int width = CountWidth;
        int size = (Format.BlockAlign * 8) - 6 - width;
        List<List<bool>> frames = Frames();
        var packets = new List<List<bool>> { new() };
        for (int i = 0; i < frames.Count; i++)
        {
            if (packets[^1].Count + frames[i].Count > size)
            {
                packets.Add([]);
            }

            bool isFollowed = i + 1 < frames.Count && packets[^1].Count + frames[i].Count + frames[i + 1].Count <= size;
            packets[^1].AddRange([.. frames[i].Take(frames[i].Count - 1), isFollowed]);
        }

        return new WmaStream([.. packets.Select((payload, k) => Packet(k, 0, payload))], Format, Data);
    }

    // The stream as an ASF file, one media object to a data packet.
    public byte[] ToAsf()
    {
        byte[] properties = AsfBuilder.StreamProperties(1, Format.FormatTag, Format.Channels, Format.SampleRate, Format.BytesPerSecond, Format.BlockAlign, Format.BitsPerSample, Data);
        List<byte[]> packets = [.. Objects.Select((o, i) =>
        {
            byte[] packet = AsfBuilder.Packet(23 + Format.BlockAlign, 1, i & 0xFF, 0, (uint)o.Length, (uint)i * 100);
            o.CopyTo(packet, 23);
            return packet;
        })];
        return AsfBuilder.Assemble(properties, 23 + Format.BlockAlign, packets);
    }

    // The first frame whose start is the only one in its packet, behind the end of the frame before, and which goes on into the next packet (in the packing of
    // WithFrameDroppedByACountOfZero).
    public int FirstFrameBegunBehindTheCrossingOne()
    {
        int width = CountWidth;
        int size = (Format.BlockAlign * 8) - 6 - width;
        List<List<bool>> frames = Frames();
        int at = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            if (size - (at % size) <= width)
            {
                at += size - (at % size);
            }

            int before = at - (at % size);
            if (i > 0 && at % size > 0 && at - frames[i - 1].Count < before && (at % size) + frames[i].Count > size)
            {
                return i;
            }

            at += frames[i].Count;
        }

        throw new InvalidOperationException("No frame begins behind a crossing one and goes on.");
    }

    public CodecContext RunPro() => Run(new WmaProParser());

    public CodecContext RunLossless() => Run(new WmaLosslessParser());

    // The bits of a media object as a number, for building changed objects.
    public static void SetBits(byte[] bytes, int start, int count, uint value)
    {
        for (int i = 0; i < count; i++)
        {
            int bit = start + i;
            byte mask = (byte)(0x80 >> (bit & 7));
            if (((value >> (count - 1 - i)) & 1) != 0)
            {
                bytes[bit >> 3] |= mask;
            }
            else
            {
                bytes[bit >> 3] &= (byte)~mask;
            }
        }
    }

    public static uint GetBits(byte[] bytes, int start, int count)
    {
        uint value = 0;
        for (int i = 0; i < count; i++)
        {
            int bit = start + i;
            value = (value << 1) | (uint)((bytes[bit >> 3] >> (7 - (bit & 7))) & 1);
        }

        return value;
    }

    public static Node Child(Node node, string name) => node.Children.Single(c => c.Name == name);

    public static Node StreamNode(CodecContext context) => context.Parent.Children.Single(c => c.Kind == NodeKind.Stream);

    // A statistic a stream does not have (the files written at complexity 0 and 50 have no "Bands Transformed", the one written with the compression flag cleared no "Frames with Dynamic Range Gain") is null.
    public static string? StatisticOrNull(Node stream, string name) => Child(stream, "Statistics").Children.SingleOrDefault(c => c.Name == name) is { } found ? Fixtures.Plain(found.Value!.ToString()) : null;

    public static string Statistic(Node stream, string name) => Fixtures.Plain(Child(Child(stream, "Statistics"), name).Value!.ToString()!);
}
