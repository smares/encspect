using System.Buffers.Binary;
using System.Reflection;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Asf;

// A file that ends before its stated packet count, for every coding the ASF fixtures carry: each sample that reaches the measurements is that of the whole file.
public class AsfCutEndTests
{
    private const double Lsb = 1.0 / 32768;

    public static TheoryData<string> Files()
    {
        var files = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(Fixtures.FixtureDirectory, "asf")).Where(p => Path.GetExtension(p) is ".wma" or ".asf").Order(StringComparer.Ordinal))
        {
            files.Add(Path.GetFileName(path));
        }

        return files;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void WhatIsMeasuredAtTheEndOfACutFileIsTheWholeFilesDecode(string name)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", name));
        if (Packets(original) is not var (first, size, count) || count < 2)
        {
            return;
        }

        (Dictionary<(long, int), double> whole, _, int streams) = Decode(original);
        // A file whose own decode writes nothing has nothing to compare with.
        if (streams != 1 || whole.Count == 0)
        {
            return;
        }

        // At the end of the last but one and of the one before, a part of a packet further once, and after the third packet, where the Voice file that changes its flag for
        // residual LSPs has a superframe that goes on.
        foreach ((int left, int extra) in new[] { (count - 1, 0), (count - 1, size / 2), (count - 2, 0), (3, 0) }.Where(c => c.Item1 > 0 && c.Item1 < count).Distinct())
        {
            (Dictionary<(long, int), double> written, List<(long First, long Length)> held, _) = Decode(original[..(first + (left * size) + extra)]);
            foreach (((long at, int channel), double value) in written)
            {
                if (!held.Any(h => at >= h.First && at < h.First + h.Length))
                {
                    Assert.True(whole.TryGetValue((at, channel), out double expected) && Math.Abs(expected - value) <= Lsb,
                        $"{left} packets and {extra} bytes: sample {at} of channel {channel} is not that of the whole file");
                }
            }
        }
    }

    // The cut file holds no sign of its end but the headers' counts and sizes (no unfinished frame, no cut media object): the last frames of the 32 kbit/s mode need the next one.
    [Fact]
    public void ACutThatOnlyTheHeadersShowIsAGapAtTheEnd()
    {
        string folder = Path.Combine(Fixtures.FixtureDirectory, "asf");
        (Dictionary<(long, int), double> whole, _, _) = Decode(File.ReadAllBytes(Path.Combine(folder, "external-windows-wma10pro-cbr-32k-vdrums.wma")));
        (Dictionary<(long, int), double> written, List<(long First, long Length)> held, _) = Decode(File.ReadAllBytes(Path.Combine(folder, "derived-windows-wma10pro-32k-cut-end.asf")));

        (long, int)[] measured = [.. written.Keys.Where(k => !held.Any(h => k.Item1 >= h.First && k.Item1 < h.First + h.Length))];
        Assert.NotEmpty(measured);
        Assert.All(measured, k => Assert.InRange(written[k], whole[k] - Lsb, whole[k] + Lsb));
    }

    // Where the first packet starts, the packets' size and their count; null for a file whose packets do not fill the Data Object.
    private static (int First, int Size, int Count)? Packets(byte[] data)
    {
        int at = data.AsSpan().IndexOf(new byte[] { 0x36, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9 });
        if (at < 0)
        {
            return null;
        }

        long length = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at + 16));
        long packets = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at + 40));
        return packets < 1 || length <= 50 || (length - 50) % packets != 0 || at + length > data.Length ? null : (at + 50, (int)((length - 50) / packets), (int)packets);
    }

    // The samples written, by position and channel, the spans the decoder leaves out of the measurements (written or not), and the number of streams decoded.
    internal static (Dictionary<(long, int), double> Written, List<(long First, long Length)> Held, int Streams) Decode(byte[] data)
    {
        var sinks = new List<Sink>();
        var held = new List<(long, long)>();
        var decoders = DefaultParsers.Decoders.Select(d => (IDecoder)new Recording(d, held)).ToList();
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        using var stream = new MemoryStream(data);
        analyzer.Analyze("cut.wma", stream, new AnalysisOptions
        {
            Decoding = new DecodeOptions
            {
                Output = _ =>
                {
                    sinks.Add(new Sink());
                    return sinks[^1];
                },
            },
        });
        return (sinks.Count > 0 ? sinks[0].Samples : [], held, sinks.Count);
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
        public Dictionary<(long, int), double> Samples { get; } = [];

        public void Write(PcmBlock block)
        {
            for (int c = 0; c < block.Channels; c++)
            {
                for (int i = 0; i < block.Length; i++)
                {
                    int at = (c * block.Stride) + i;
                    Samples[(block.Position + i, c)] = !block.Floats.IsEmpty ? block.Floats[at] : !block.Doubles.IsEmpty ? block.Doubles[at] : block.Integers[at];
                }
            }
        }

        public void End(long samples)
        {
        }
    }
}
