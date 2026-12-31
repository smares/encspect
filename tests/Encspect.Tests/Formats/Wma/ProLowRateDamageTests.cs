using System.Buffers.Binary;
using System.Reflection;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The 32 kbit/s mode of WMA Professional on damaged files: every sample that reaches the measurements is that of the undamaged decode (to 1 LSB of 16 bits, at a whole number
// of frames' distance, which is what the positions after lost packets are off by).
public class ProLowRateDamageTests
{
    private const int Frame = 2048;
    private const float Lsb = 1f / 32768;

    [Theory]
    [InlineData("sangle")]
    [InlineData("mbands")]
    [InlineData("iclicks")]
    public void WhatIsMeasuredAfterALostPacketOrACutIsTheUndamagedDecode(string name)
    {
        byte[] original = Read(name);
        (Dictionary<long, (float L, float R)> whole, _) = Decode(original);
        (int first, int size, int count) = Packets(original);
        for (int k = 0; k < count; k++)
        {
            byte[] dropped = [.. original.AsSpan(0, first + (k * size)), .. original.AsSpan(first + ((k + 1) * size))];
            byte[] zeroed = [.. original];
            zeroed.AsSpan(first + (k * size) + 100, size - 100).Clear();
            Check(whole, dropped, $"packet {k} dropped");
            Check(whole, zeroed, $"packet {k} zeroed");
            if (k > 0)
            {
                Check(whole, [.. original.AsSpan(0, first), .. original.AsSpan(first + (k * size))], $"the first {k} packets cut off");
                Check(whole, [.. original.AsSpan(0, first + (k * size))], $"cut off after {k} packets");
            }
        }
    }

    // A refused frame (one flipped bit) takes with it the frame before and the end of the one before that.
    [Fact]
    public void ARefusedFrameTakesWithItTheEndOfTheFrameTwoBefore()
    {
        byte[] original = Read("sangle");
        (Dictionary<long, (float L, float R)> whole, _) = Decode(original);
        byte[] data = [.. original];
        data[15918] ^= 0x80;

        Check(whole, data, "a refused frame");

        (_, List<(long First, long Length)> held) = Decode(data);
        (long first, long length) = held.MinBy(h => h.First);
        Assert.InRange(length, 100, Frame - 1);
        Assert.Equal(0, (first + length) % Frame);
    }

    // A frame cut at its packet's end, whose rest the next packet's count of 0 leaves out: the packets are all there, in order.
    [Theory]
    [InlineData("sangle")]
    [InlineData("iclicks")]
    public void WhatIsMeasuredAroundAFrameDroppedByACountOfZeroIsTheUndamagedDecode(string name)
    {
        WmaStream stream = WmaStream.LoadPro($"asf/external-windows-wma10pro-cbr-32k-{name}.wma");
        // Packed anew with nothing dropped: without the start of a frame that ends the file, so it writes that far.
        byte[] repacked = stream.WithFrameDroppedByACountOfZero(-1)!.ToAsf();
        (Dictionary<long, (float L, float R)> whole, _) = Decode(repacked);
        long samples = Samples(repacked);
        int tried = 0;
        for (int lost = 1; lost < 60; lost++)
        {
            if (stream.WithFrameDroppedByACountOfZero(lost) is not { } damaged)
            {
                continue;
            }

            tried++;
            byte[] file = damaged.ToAsf();
            Assert.Contains(Analyzer.CreateDefault().Analyze("damaged.wma", new MemoryStream(file)).Findings, f => f.Code == "wma.frame-dropped");
            // The positions of the dropped frame are lost ones, so the stream is as long as before.
            Assert.Equal(samples, Samples(file));
            Check(whole, file, $"frame {lost} dropped");
        }

        Assert.True(tried > 2, $"{tried} frames cross a packet's end");
    }

    // A frame that begins right behind the end of the frame before and goes on past its packet: no frame of that packet is read, whose trailer bit would announce it (the crossing
    // frame's decides nothing). A count of 0 in the next packet drops it, and it is counted and reported.
    [Fact]
    public void AFrameThatBeginsBehindTheCrossingFrameAndIsDroppedIsCountedAndReported()
    {
        WmaStream stream = WmaStream.LoadPro("asf/external-windows-wma10pro-cbr-32k-vdrums.wma");
        WmaStream damaged = stream.WithFrameDroppedByACountOfZero(stream.FirstFrameBegunBehindTheCrossingOne())!;

        Report report = Analyzer.CreateDefault().Analyze("damaged.wma", new MemoryStream(damaged.ToAsf()));

        Assert.Contains(report.Findings, f => f.Code == "wma.frame-dropped");
        Assert.Equal(2048, Assert.Single(report.Streams).LostSamples);
        Assert.Equal(Samples(stream.WithFrameDroppedByACountOfZero(-1)!.ToAsf()), report.Streams[0].Samples);
    }

    // A packet whose checksum fails and of which nothing else gives a sign: the stream is packed with whole frames only, and the damage makes the packet's first length prefix 0,
    // so that no frame of it is read, nothing is saved and the next packet's count is 0.
    [Fact]
    public void WhatIsMeasuredAfterAFailedPacketThatOnlyItsChecksumShowsIsTheUndamagedDecode()
    {
        WmaStream stream = WmaStream.LoadPro("asf/external-windows-wma10pro-cbr-32k-mbands.wma").InWholeFrames();
        int width = 31 - int.LeadingZeroCount(stream.Format.BlockAlign) + 4;
        long[] prefix = [.. Enumerable.Range(6 + width, width).Where(b => WmaStream.GetBits(stream.Objects[1], b, 1) != 0).Select(b => (long)b)];

        DamageOutcome outcome = new DamageBench("whole.wma", stream.ToAsf(), "wma-pro") { Bits = prefix }.Apply(new Damage(DamageKind.FailedPacket, 1, 0));

        Assert.True(outcome.LargestInStep <= 4, $"off by {outcome.LargestInStep} LSB");
    }

    private static long Samples(byte[] file) => Assert.Single(Analyzer.CreateDefault().Analyze("whole.wma", new MemoryStream(file)).Streams).Samples;

    private static void Check(Dictionary<long, (float L, float R)> whole, byte[] data, string what)
    {
        (Dictionary<long, (float L, float R)> written, List<(long First, long Length)> held) = Decode(data);
        long[] measured = [.. written.Keys.Where(at => !held.Any(h => at >= h.First && at < h.First + h.Length)).Order()];
        List<(int From, int To)> runs = [];
        for (int i = 0, from = 0; i < measured.Length; i++)
        {
            if (i + 1 == measured.Length || measured[i + 1] != measured[i] + 1)
            {
                runs.Add((from, i + 1));
                from = i + 1;
            }
        }

        foreach ((int from, int to) in runs)
        {
            float Difference(long shift)
            {
                float largest = 0;
                for (int i = from; i < to && largest <= Lsb; i++)
                {
                    (float l, float r) = written[measured[i]];
                    largest = whole.TryGetValue(measured[i] + shift, out (float L, float R) w) ? Math.Max(largest, Math.Max(Math.Abs(w.L - l), Math.Abs(w.R - r))) : 1;
                }

                return largest;
            }

            Assert.True(Enumerable.Range(-8, 100).Any(frames => Difference(frames * Frame) <= Lsb), $"{what}: {to - from} samples from {measured[from]} are not those of the undamaged decode");
        }
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", $"external-windows-wma10pro-cbr-32k-{name}.wma"));

    private static (int First, int Size, int Count) Packets(byte[] data)
    {
        int at = data.AsSpan().IndexOf(new byte[] { 0x36, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9 });
        long length = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at + 16));
        long packets = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at + 40));
        return (at + 50, (int)((length - 50) / packets), (int)packets);
    }

    // The samples written, and the spans the decoder leaves out of the measurements (written or not).
    private static (Dictionary<long, (float L, float R)> Written, List<(long First, long Length)> Held) Decode(byte[] data)
    {
        var sink = new Sink();
        var held = new List<(long, long)>();
        var decoders = DefaultParsers.Decoders.Select(d => (IDecoder)new Recording(d, held)).ToList();
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        using var stream = new MemoryStream(data);
        analyzer.Analyze("damaged.wma", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
        return (sink.Samples, held);
    }

    private sealed class Recording(IDecoder decoder, List<(long, long)> held) : IDecoder
    {
        public string Id => decoder.Id;

        public long WorkPerInputByte => decoder.WorkPerInputByte;

        public bool DeclaresChecksums => decoder.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context)
        {
            foreach (string name in new[] { "_withhold", "_withholdFromMeasurements" })
            {
                FieldInfo field = typeof(DecodeContext).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
                var inner = (Action<long, long, WithholdReason>?)field.GetValue(context);
                field.SetValue(context, (Action<long, long, WithholdReason>)((first, length, reason) =>
                {
                    held.Add((first, length));
                    inner?.Invoke(first, length, reason);
                }));
            }

            return decoder.Open(context);
        }
    }

    private sealed class Sink : IPcmSink
    {
        public Dictionary<long, (float L, float R)> Samples { get; } = [];

        public void Write(PcmBlock block)
        {
            for (int i = 0; i < block.Length; i++)
            {
                Samples[block.Position + i] = (block.Floats[i], block.Floats[block.Stride + i]);
            }
        }

        public void End(long samples)
        {
        }
    }
}
