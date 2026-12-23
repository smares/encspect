using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The two forms of Professional frames of Microsoft's encoder that need more than the length prefix says: a frame longer than it, and a lossless subframe (docs/design/wma-pro-format.md,
// "Frames longer than their length prefix" and "Lossless subframes"). The samples against Microsoft's are the cross-check's, their hashes the goldens'.
public class WmaProLongFrameTests
{
    private const string Long = "asf/external-windows-wma10pro-cbr-stereo-48k-48-av-long-frames.wma";
    private const string LongAt44 = "asf/external-windows-wma10pro-cbr-stereo-44k-48-av-long-frames.wma";
    private const string Lossless = "asf/external-windows-wma10pro-cbr-stereo-48k-256-lossless-subframe.wma";

    private sealed class CountSink : IPcmSink
    {
        public long Samples { get; private set; }

        public void Write(PcmBlock block) => Samples += block.Length;

        public void End(long samples)
        {
        }
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));

    private static (Report Report, long Written) Decode(byte[] data)
    {
        var sink = new CountSink();
        using var file = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("probe.wma", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink, Measure = new MeasureOptions() } });
        return (report, sink.Samples);
    }

    [Theory]
    [InlineData(Long, 144_000)]
    [InlineData(LongAt44, 132_300)]
    [InlineData(Lossless, 144_000)]
    public void EveryFrameIsReadAndDecoded(string name, long samples)
    {
        (Report report, long written) = Decode(Read(name));
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("wma.", StringComparison.Ordinal) && f.Severity >= Severity.Warning);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.Equal(samples, stream.Samples);
        Assert.Equal(samples, written);
        Assert.Equal(0, stream.LostSamples);
    }

    [Theory]
    [InlineData(Long, 4)]
    [InlineData(LongAt44, 4)]
    public void AFrameLongerThanItsLengthPrefixStatesThePacketsSize(string name, int longer)
    {
        (Report report, _) = Decode(Read(name));
        int size = (int)WmaStandardStreams.FindAll(report.Root, "Block Alignment").First().Value!.AsInteger()!.Value * 8;
        List<Node> stated = [.. WmaStandardStreams.FindAll(report.Root, "Frame").Where(f => WmaStandardStreams.FindAll(f, "Frame Length").Any(n => n.Value!.AsInteger() == size))];

        Assert.Equal(longer, stated.Count);
        // The frame's ranges are its bits, to whole bytes.
        Assert.All(stated, f => Assert.True((f.Ranges is { } ranges ? ranges.Sum(r => r.Length) : f.Length) * 8 > size + 8, $"{f.Offset}"));
    }

    // A packet missing from the middle takes the frames that cross into it and out of it, at most two, and the gap's withheld samples; no other frame is read from its bits.
    [Theory]
    [InlineData(Long, 1024)]
    [InlineData(LongAt44, 1115)]
    public void ALostPacketInsideALongFrameLosesItAndNoMore(string name, int block)
    {
        byte[] data = Read(name);
        (Report whole, _) = Decode(data);
        // The codec's packets are as long as the block alignment, ASF's own data packets longer.
        List<Node> packets = [.. WmaStandardStreams.FindAll(whole.Root, "Packet").Where(n => n.Length == block)];
        Assert.NotEmpty(packets);
        foreach (Node packet in packets.Skip(1))
        {
            byte[] damaged = (byte[])data.Clone();
            // The high nibble of a packet's first byte is its sequence number.
            damaged[packet.Offset] ^= 0x50;
            (Report report, long written) = Decode(damaged);
            StreamInfo stream = Assert.Single(report.Streams);

            Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "wma.frame-invalid");
            Assert.True(written <= stream.Samples);
            Assert.True(stream.LostSamples <= 2 * 2048L * 2, $"packet at {packet.Offset}: {stream.LostSamples}");
        }
    }

    [Theory]
    [InlineData(Long)]
    [InlineData(Lossless)]
    public void ACutOrOverwrittenFileIsNeverAnException(string name)
    {
        byte[] data = Read(name);
        for (int cut = data.Length - 1; cut > 6000; cut -= 997)
        {
            (Report report, _) = Decode(data.AsSpan(0, cut).ToArray());
            Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        }

        var random = new Random(7);
        for (int i = 0; i < 200; i++)
        {
            byte[] damaged = (byte[])data.Clone();
            for (int j = 0; j < 8; j++)
            {
                damaged[random.Next(6000, damaged.Length)] = (byte)random.Next(256);
            }

            (Report report, _) = Decode(damaged);
            Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        }
    }

    [Fact]
    public void ALosslessSubframeWithAnotherHeadIsRefused()
    {
        byte[] data = Read(Lossless);
        (Report whole, _) = Decode(data);
        Node head = WmaStandardStreams.FindAll(whole.Root, "Lossless Head").First();
        data[head.Offset + 1] ^= 0x04;
        (Report report, _) = Decode(data);

        Finding notRead = Assert.Single(report.Findings, f => f.Code == "wma.lossless-subframe-not-read");
        Assert.Contains("form that Encspect does not read", notRead.Message);
        Assert.Contains(WmaStandardStreams.FindAll(report.Root, "Frame"), f => f.Value!.ToString()!.StartsWith("not read: ", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Findings, f => f.Code == "wma.frame-invalid");
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.True(Assert.Single(report.Streams).LostSamples > 0);
    }

    // The fixture's first packets to last, the last one's count of the bits that finish the frame before set to its whole payload where isWhole, as the last packet of a file has it
    // (make_wma_long_cuts.py). Each ASF data packet holds one codec packet, after the object's size in its replicated data and the presentation time.
    private static byte[] CutAfter(string name, int block, int last, bool isWhole)
    {
        byte[] data = Read(name);
        int at = data.AsSpan().IndexOf(new byte[] { 0x36, 0x26, 0xB2, 0x75 });
        int total = (int)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at + 40));
        int size = (int)(BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at + 16)) - 50) / total;
        byte[] cut = data.AsSpan(0, at + 50 + ((last + 1) * size)).ToArray();
        BinaryPrimitives.WriteUInt64LittleEndian(cut.AsSpan(at + 16), (ulong)(50 + ((last + 1) * size)));
        BinaryPrimitives.WriteUInt64LittleEndian(cut.AsSpan(at + 40), (ulong)(last + 1));
        int properties = cut.AsSpan().IndexOf(new byte[] { 0xA1, 0xDC, 0xAB, 0x8C });
        BinaryPrimitives.WriteUInt64LittleEndian(cut.AsSpan(properties + 40), (ulong)cut.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(cut.AsSpan(properties + 56), (ulong)(last + 1));
        if (isWhole)
        {
            int packet = at + 50 + (last * size);
            Span<byte> payload = cut.AsSpan(packet + cut.AsSpan(packet, size).IndexOf(BitConverter.GetBytes(block)) + 8, 4);
            // The count is the 14 bits after the sequence number and the two bits after it.
            uint word = BinaryPrimitives.ReadUInt32BigEndian(payload);
            BinaryPrimitives.WriteUInt32BigEndian(payload, (word & ~(0x3FFFu << 12)) | ((uint)((block * 8) - 20) << 12));
        }

        return cut;
    }

    // A long frame at the end of the file is read over all its bits, and one the file ends inside is unfinished: the samples are those Microsoft's decoder writes for these cuts
    // (run 51295915811 of windows-wma-decode.yml with long_probe).
    [Theory]
    [InlineData(Long, 1024, 2, true, 8_704)]
    [InlineData(Long, 1024, 4, true, 16_896)]
    [InlineData(Long, 1024, 5, true, 18_944)]
    [InlineData(Long, 1024, 7, true, 27_136)]
    [InlineData(LongAt44, 1115, 2, true, 8_704)]
    [InlineData(LongAt44, 1115, 4, true, 16_896)]
    [InlineData(LongAt44, 1115, 5, true, 18_944)]
    [InlineData(LongAt44, 1115, 8, true, 27_136)]
    [InlineData(Long, 1024, 2, false, 8_704)]
    [InlineData(Long, 1024, 5, false, 20_480)]
    [InlineData(LongAt44, 1115, 8, false, 30_720)]
    public void ALongFrameAtTheEndOfTheFileIsReadAsMicrosoftReadsIt(string name, int block, int last, bool isWhole, long samples)
    {
        (Report report, long written) = Decode(CutAfter(name, block, last, isWhole));

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "wma.frame-invalid");
        Assert.Equal(samples, written);
    }

    // One data packet taken out (make_wma_long_cuts.py). Without packet 6 of the 44.1 kHz file, the first of a frame of three, the middle one states its whole payload and the last one
    // finishes the lost frame: neither is read as a frame. The samples are Microsoft's (run 51295915811 of windows-wma-decode.yml). The 44.1 kHz file without packet 8 is left out, the open case where
    // Microsoft's decoder writes 4,096 samples fewer (docs/design/wma-pro-format.md, "Frames longer than their length prefix").
    [Theory]
    [InlineData(LongAt44, 6, 122_060)]
    [InlineData(LongAt44, 7, 128_204)]
    [InlineData(Long, 6, 135_808)]
    [InlineData(Long, 7, 137_856)]
    [InlineData(Long, 8, 136_704)]
    public void APacketTakenOutOfTheFileLosesWhatMicrosoftLoses(string name, int lost, long samples)
    {
        byte[] data = Read(name);
        int at = data.AsSpan().IndexOf(new byte[] { 0x36, 0x26, 0xB2, 0x75 });
        int total = (int)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at + 40));
        int size = (int)(BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at + 16)) - 50) / total;
        byte[] without = [.. data.AsSpan(0, at + 50 + (lost * size)), .. data.AsSpan(at + 50 + ((lost + 1) * size), (total - lost - 1) * size)];
        BinaryPrimitives.WriteUInt64LittleEndian(without.AsSpan(at + 16), (ulong)(50 + ((total - 1) * size)));
        BinaryPrimitives.WriteUInt64LittleEndian(without.AsSpan(at + 40), (ulong)(total - 1));
        int properties = without.AsSpan().IndexOf(new byte[] { 0xA1, 0xDC, 0xAB, 0x8C });
        BinaryPrimitives.WriteUInt64LittleEndian(without.AsSpan(properties + 40), (ulong)without.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(without.AsSpan(properties + 56), (ulong)(total - 1));
        (Report report, long written) = Decode(without);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "wma.frame-invalid");
        Assert.Equal(samples, written);
    }

    // The forms of a lossless subframe that are not determined: the frame is not decoded, which the report says in a finding of its own, not that it is invalid.
    [Fact]
    public void ALosslessSubframeOfA24BitStreamIsNotDecoded()
    {
        byte[] data = Read(Lossless);
        // The codec-specific data follows the WAVEFORMATEX's 18 bytes; its first word is the bits of a sample.
        int at = data.AsSpan().IndexOf(new byte[] { 0x62, 0x01, 0x02, 0x00 }) + 18;
        Assert.Equal(16, data[at]);
        data[at] = 24;
        (Report report, _) = Decode(data);

        Assert.Contains(report.Findings, f => f.Code == "wma.lossless-subframe-not-read");
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
    }

    // A Rice parameter of 31 gives residuals past what a decoder holds.
    [Fact]
    public void ALosslessSampleOutOfRangeIsAnInvalidFrame()
    {
        byte[] data = Read(Lossless);
        (Report whole, _) = Decode(data);
        Node head = WmaStandardStreams.FindAll(whole.Root, "Lossless Head").First();
        // The 5 bits of the first channel's parameter follow the head's 20.
        long first = (head.Offset * 8) + head.BitOffset!.Value + 20;
        for (long bit = first; bit < first + 5; bit++)
        {
            data[bit / 8] |= (byte)(0x80 >> (int)(bit % 8));
        }

        (Report report, _) = Decode(data);

        Finding invalid = Assert.Single(report.Findings, f => f.Code == "wma.frame-invalid");
        Assert.Contains("leave the range", invalid.Message);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
    }

    // Packets of 16 bytes that each give their whole payload to one frame: the held run grows to the frame buffer's 32,768 bytes over some 2,300 of them, is refused, and the
    // packets that continue the lost frame are skipped. No frame is read from their bits.
    [Fact]
    public void AFrameThatGoesOnOverManySmallPacketsIsHeldOnceAndRefused()
    {
        const int Block = 16;
        const int Count = 20_000;
        byte[] codec = new byte[18];
        codec[0] = 16;
        codec[2] = 3;
        codec[14] = 0xE0;
        byte[] stream = AsfBuilder.StreamProperties(1, 0x0162, 2, 44100, 16000, Block, 16, codec);
        var packets = new List<byte[]>(Count);
        for (int i = 0; i < Count; i++)
        {
            byte[] packet = AsfBuilder.Packet(23 + Block, 1, i, 0, Block, (uint)i, 0);
            // The packet's header: the sequence number, two bits and the count of 8 bits. The first packet starts a frame whose length prefix states 128 bits, the size of a packet.
            int stated = i == 0 ? 0 : (Block * 8) - 14;
            int header = ((i & 15) << 10) | stated;
            packet[23] = (byte)(header >> 6);
            packet[24] = (byte)(header << 2);
            if (i == 0)
            {
                // Bit 14 on: 1000 0000, the prefix.
                packet[24] |= 0x02;
            }

            packets.Add(packet);
        }

        (Report report, _) = Decode(AsfBuilder.Assemble(stream, 23 + Block, packets));

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "wma.frame-invalid" or "wma.packet-sequence");
        // Every packet is read, and none of its bits is taken for a frame of its own.
        Assert.Equal(Count, WmaStandardStreams.FindAll(report.Root, "Packet").Count(n => n.Children.Any(c => c.Name == "Packet Sequence Number")));
        Assert.Empty(WmaStandardStreams.FindAll(report.Root, "Frame"));
    }

    // A file cut after the first packet of a long frame whose last packet is shorter than the block alignment: the held run is not read.
    [Fact]
    public void AShortLastPacketAfterAHeldRunReadsNothingOfIt()
    {
        byte[] data = Read(Long);
        (Report whole, _) = Decode(data);
        List<Node> packets = [.. WmaStandardStreams.FindAll(whole.Root, "Packet").Where(n => n.Length == 1024)];
        foreach (Node packet in packets.Skip(1))
        {
            (Report report, _) = Decode(data.AsSpan(0, (int)packet.Offset + 512).ToArray());
            Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "wma.frame-invalid");
        }
    }
}
