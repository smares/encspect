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

        Finding notRead = Assert.Single(report.Findings, f => f.Code == "decode.lossless-subframe-not-decoded");
        Assert.Contains("form that is not decoded", notRead.Message);
        Assert.DoesNotContain(report.Findings, f => f.Code == "wma.frame-invalid");
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.True(Assert.Single(report.Streams).LostSamples > 0);
    }
}
