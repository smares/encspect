using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Support;

// mp3HD data as the clean-room description lays them out, in an ID3v2.4 XHD3 frame before the MP3 stream of a committed encode (mp3hdEncoder 1.5.0,
// 44.1 kHz stereo: 41 MPEG-1 Layer III frames of 417 bytes, the first the information frame, 17,097 bytes together).
internal sealed class Mp3HdBuilder
{
    public const long TagLimit = (1L << 28) - 1;
    public const int Mp3Bytes = 17097;

    // The sizes of that encode's lossless frames; the last holds one granule.
    public static readonly long[] FixtureFrameSizes =
    [
        2149, 2935, 2927, 2922, 2875, 2874, 2861, 2869, 2836, 2851, 2844, 2843, 2846, 2830, 2829, 2834, 2833, 2820, 2839, 2866,
        2852, 2880, 2856, 2862, 2850, 2856, 2846, 2834, 2854, 2836, 2821, 2836, 2837, 2823, 2819, 2829, 2831, 2807, 2782, 980,
    ];

    public byte Version { get; set; }

    public byte UnknownByte { get; set; }

    public byte[] UnknownBytes { get; set; } = [0x00, 0xFF, 0x00];

    public byte Flags1 { get; set; } = 0x80;

    public byte Flags2 { get; set; } = 0x08;

    public byte[] UnknownInteger { get; set; } = new byte[4];

    public int Width { get; set; } = 5;

    public long Samples { get; set; } = 44100;

    public long Mp3Size { get; set; } = Mp3Bytes;

    // The lossless layer's size; null states what it has.
    public long? LayerSize { get; set; }

    public List<long> ExtraSizes { get; } = [];

    public byte[] Extra { get; set; } = [];

    public byte[] Check { get; set; } = [];

    public byte[] StartOffset { get; set; } = [];

    public byte LayerFlags { get; set; } = 0x58;

    public byte[] Extension { get; set; } = [];

    public int LosslessWidth { get; set; } = 2;

    public int Mp3Width { get; set; } = 2;

    public long FramesPerEntry { get; set; } = 1;

    public List<long> Mp3Entries { get; set; } = [.. Enumerable.Repeat(417L, 38)];

    public List<long> LosslessEntries { get; set; } = [0, .. FixtureFrameSizes.Take(37)];

    // The lossless frames of the encode whose MP3 stream follows, so that their checks hold.
    public byte[] FrameData { get; set; } = FixtureFrames;

    // The encode's lossless frames start at byte 212 of the file.
    public static byte[] FixtureFrames => Encode[212..(212 + FixtureFrameSizes.Sum(s => (int)s))];

    public static byte[] Audio => Encode[^Mp3Bytes..];

    private static byte[] Encode => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd/external-mp3hd-st44-cbr128.mp3"));

    // The encode's audio frames and lossless frames, copies times over, for a long stream whose checks hold but once in each copy (timing tests).
    // shift turns the lossless frames of each copy by that many, so that no check holds beside the MP3 frame it lies with.
    public static byte[] Repeated(int copies, int shift = 0)
    {
        byte[] audio = Audio[417..];

        // The frame of one granule that ends the encode gives way to its first frame, so that both lists have 40 frames.
        byte[] frames = FixtureFrames;
        byte[][] each = Enumerable.Range(0, 40).Select(i => i % 39).Select(i => frames[(int)FixtureFrameSizes.Take(i).Sum()..(int)FixtureFrameSizes.Take(i + 1).Sum()]).ToArray();
        byte[] one = [.. Enumerable.Range(shift, 40).SelectMany(i => each[i % 40])];
        byte[] mp3 = [.. Audio[..417], .. Enumerable.Repeat(audio, copies).SelectMany(a => a)];
        var builder = new Mp3HdBuilder
        {
            LayerFlags = 0x48,
            Samples = (40 * 1152 * copies) - 2000,
            Mp3Size = mp3.Length,
            FrameData = [.. Enumerable.Repeat(one, copies).SelectMany(o => o)],
        };
        return [.. Tag(Frame(builder.Payload())), .. mp3];
    }

    public byte[] Layer()
    {
        var layer = new List<byte>([.. "cd"u8, LayerFlags]);
        if ((LayerFlags & 0x20) != 0)
        {
            layer.Add((byte)Extension.Length);
            layer.AddRange(Extension);
        }

        if ((LayerFlags & 0x10) != 0)
        {
            layer.Add((byte)((LosslessWidth - 1) | ((Mp3Width - 1) << 2)));
            layer.AddRange(Integer(LosslessEntries.Count, 2));
            layer.AddRange([(byte)(FramesPerEntry >> 23), (byte)(FramesPerEntry >> 15), (byte)((FramesPerEntry >> 8) & 0x7F), (byte)FramesPerEntry]);
            if (Mp3Width > 1)
            {
                layer.AddRange(Mp3Entries.SelectMany(e => Integer(e, Mp3Width)));
            }

            layer.AddRange(LosslessEntries.SelectMany(e => Integer(e, LosslessWidth)));
        }

        layer.AddRange(FrameData);
        return [.. layer];
    }

    // The payload of the frame; layerBytes says how many bytes the layer has where the rest of them is made elsewhere (BigTag).
    public byte[] Payload(long? layerBytes = null)
    {
        byte[] layer = Layer();
        var data = new List<byte>([.. "hd3"u8, Version, UnknownByte, .. UnknownBytes, Flags1, Flags2]);
        if ((Flags1 & 0x08) != 0 && (Flags2 & 0x08) == 0)
        {
            data.Add(0);
        }

        data.AddRange(UnknownInteger);
        data.Add((byte)Width);
        data.AddRange(Integer(Samples, Width));
        data.AddRange(Integer(Mp3Size, Width));
        data.AddRange(Integer(LayerSize ?? layerBytes ?? layer.Length, Width));
        data.AddRange(ExtraSizes.SelectMany(s => Integer(s, Width)));
        data.AddRange(Check);
        data.AddRange(StartOffset);
        data.AddRange(layer);
        data.AddRange(Extra);
        return [.. data];
    }

    // Big endian in groups of 15 bits, after a byte of 7 bits where the width is odd.
    public static byte[] Integer(long value, int width)
    {
        var bytes = new byte[width];
        for (int i = width; i >= 2; i -= 2)
        {
            bytes[i - 1] = (byte)value;
            bytes[i - 2] = (byte)((value >> 8) & 0x7F);
            value >>= 15;
        }

        if (width % 2 != 0)
        {
            bytes[0] = (byte)(value & 0x7F);
        }

        return bytes;
    }

    public static byte[] Frame(byte[] data, byte flags = 0) => [.. "XHD3"u8, .. Syncsafe(data.Length), 0, flags, .. data];

    public static byte[] Tag(byte[] frames, byte version = 4, byte flags = 0) => [.. "ID3"u8, version, 0, flags, .. Syncsafe(frames.Length), .. frames];

    public static byte[] Syncsafe(long value) => [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];

    public Report Analyze() => Analyze([.. Tag(Frame(Payload())), .. Audio]);

    public static Report Analyze(byte[] file) => Analyzer.CreateDefault().Analyze("built.mp3", new MemoryStream(file));

    // A file whose tag has tagSize bytes after its header, the data's lossless layer filling the frame with zeros: nothing that large is held in memory.
    public Report AnalyzeBigTag(long tagSize)
    {
        long payload = tagSize - 10;
        long layer = payload - (Payload().Length - Layer().Length);
        byte[] head = [.. "ID3"u8, 4, 0, 0, .. Syncsafe(tagSize), .. "XHD3"u8, .. Syncsafe(payload), 0, 0, .. Payload(layer)];
        using var stream = new SparseStream(head, 10 + tagSize, Audio);
        return Analyzer.CreateDefault().Analyze("built.mp3", stream);
    }

    // head, then zeros up to gapEnd, then tail.
    private sealed class SparseStream(byte[] head, long gapEnd, byte[] tail) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => gapEnd + tail.Length;

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Clamp(Length - Position, 0, buffer.Length);
            buffer[..count].Clear();
            Copy(head, 0, buffer[..count]);
            Copy(tail, gapEnd, buffer[..count]);
            Position += count;
            return count;
        }

        private void Copy(byte[] part, long at, Span<byte> buffer)
        {
            long from = Math.Max(Position, at);
            long to = Math.Min(Position + buffer.Length, at + part.Length);
            if (to > from)
            {
                part.AsSpan((int)(from - at), (int)(to - from)).CopyTo(buffer[(int)(from - Position)..]);
            }
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => Length + offset,
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
