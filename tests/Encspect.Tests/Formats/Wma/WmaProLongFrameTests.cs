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
        int count = WmaStandardStreams.FindAll(report.Root, "Frame Length").Count(n => n.Value!.AsInteger() == size);

        Assert.Equal(longer, count);
    }

    // A packet missing from the middle of a long frame takes the frame with it, as with any frame that crosses packets.
    [Fact]
    public void ALostPacketInsideALongFrameLosesItAndNoMore()
    {
        byte[] data = Read(Long);
        (Report whole, _) = Decode(data);
        // The codec's packets are as long as the block alignment, ASF's own data packets longer.
        List<Node> packets = [.. WmaStandardStreams.FindAll(whole.Root, "Packet").Where(n => n.Length == 1024)];
        Assert.NotEmpty(packets);
        foreach (Node packet in packets.Skip(1))
        {
            byte[] damaged = (byte[])data.Clone();
            // The high nibble of a packet's first byte is its sequence number.
            damaged[packet.Offset] ^= 0x50;
            (Report report, long written) = Decode(damaged);
            StreamInfo stream = Assert.Single(report.Streams);

            Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
            Assert.True(written <= stream.Samples);
            Assert.True(stream.LostSamples <= 3 * 2048L * 2);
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

        Finding invalid = Assert.Single(report.Findings, f => f.Code == "wma.frame-invalid");
        Assert.Contains("lossless block in a form Encspect does not read", invalid.Message);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.True(Assert.Single(report.Streams).LostSamples > 0);
    }
}
