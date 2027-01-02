using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// Access units that do not begin on a byte, as LATM carries them: MappedBytes.SliceBits copies them into aligned bytes, and everything read from them has to be what
// the aligned units give, with every field the shift further on in the file.
public class AacShiftedUnitsTests
{
    // One fixture for each way a unit is read: AAC LC, HE-AAC v2 with its SBR and PS, ER AAC LD and ELD, Extended HE-AAC with MPEG-D DRC.
    [Theory]
    [InlineData("aac/fdkaac-lc.m4a")]
    [InlineData("aac/fdkaac-he-v2.m4a")]
    [InlineData("aac/xaac-drc-stereo.m4a")]
    [InlineData("aac/xaac-eld-v2-48-512.m4a")]
    [InlineData("aac/xhe-fdk-loudness-10.m4a")]
    public void ShiftedUnitsReadAsAlignedOnes(string fixture)
    {
        (byte[] config, List<byte[]> units) = Read(fixture);
        (Report aligned, string alignedPcm) = Run(config, units, 0);
        var expected = Fields(aligned).ToList();
        for (int shift = 1; shift < 8; shift += 2)
        {
            (Report shifted, string pcm) = Run(config, units, shift);

            Assert.Equal(alignedPcm, pcm);
            Assert.Equal(aligned.Findings.Select(f => f.Code), shifted.Findings.Select(f => f.Code));
            var actual = Fields(shifted).ToList();
            Assert.Equal(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal((expected[i].Name, expected[i].Value, expected[i].Start + shift, expected[i].Bits), actual[i]);
            }
        }
    }

    // StreamMuxConfig of version 0 states no length for the AudioSpecificConfig, so the parser says how far it read, and looks for nothing behind it.
    [Theory]
    // AAC LC, 44.1 kHz, stereo.
    [InlineData("1210", 16)]
    // Hierarchical HE-AAC: SBR at 22.05 and 44.1 kHz over AAC LC.
    [InlineData("2B920800", 25)]
    public void AConfigurationWithoutAStatedLengthStatesItsEnd(string hex, int bits)
    {
        byte[] config = [.. Convert.FromHexString(hex), 0x56, 0xE5, 0x9F, 0xFF];
        var findings = new List<string>();

        AacConfig? read = AudioSpecificConfig.ParseUnsized(new MappedBytes(config, 0), new Node("config", 0, 0), (_, code, _, _) => findings.Add(code), out int? length);

        Assert.Equal(bits, length);
        Assert.NotNull(read);
        Assert.Empty(findings);
    }

    // The Extended HE-AAC and ELD configurations of the fixtures, each with other bytes behind it.
    [Theory]
    [InlineData("aac/xhe-fdk-loudness-10.m4a")]
    [InlineData("aac/xaac-eld-v2-48-512.m4a")]
    public void ALongConfigurationWithoutAStatedLengthReadsAsWithOne(string fixture)
    {
        (byte[] config, _) = Read(fixture);
        var node = new Node("config", 0, 0);
        AacConfig stated = AudioSpecificConfig.Parse(new MappedBytes(config, 0), node, (_, _, _, _) => { })!;
        byte[] followed = [.. config, 0xFF, 0x56, 0xE5, 0x9F];
        var unsized = new Node("config", 0, 0);

        AacConfig read = AudioSpecificConfig.ParseUnsized(new MappedBytes(followed, 0), unsized, (_, _, _, _) => { }, out int? length)!;

        Assert.InRange(length!.Value, (config.Length * 8) - 7, config.Length * 8);
        Assert.Equal((stated.Codec, stated.Channels, stated.CoreSampleRate, stated.CoreFrameLength), (read.Codec, read.Channels, read.CoreSampleRate, read.CoreFrameLength));
        Assert.Equal(node.Children.Select(c => (c.Name, c.Value?.ToString())), unsized.Children.Select(c => (c.Name, c.Value?.ToString())));
    }

    // Where the end cannot be known: an object type that is not analyzed (CELP, 8), and a configuration that breaks off.
    [Theory]
    [InlineData("4210FFFF")]
    [InlineData("12")]
    public void AnUnknownEndIsNoLength(string hex)
    {
        AudioSpecificConfig.ParseUnsized(new MappedBytes(Convert.FromHexString(hex), 0), new Node("config", 0, 0), (_, _, _, _) => { }, out int? length);

        Assert.Null(length);
    }

    // The fields of the access units: name, value, first file bit and width in bits.
    private static IEnumerable<(string Name, string? Value, long Start, long Bits)> Fields(Report report)
    {
        var pending = new Stack<(Node Node, bool IsInUnit)>();
        pending.Push((report.Root, false));
        while (pending.Count > 0)
        {
            (Node node, bool isInUnit) = pending.Pop();
            isInUnit |= node.Name == "Access Unit";
            if (isInUnit)
            {
                yield return (node.Name, node.Value?.ToString(), (node.Offset * 8) + (node.BitOffset ?? 0), node.BitLength ?? (node.Length * 8));
            }

            foreach (Node child in node.Children.Reverse())
            {
                pending.Push((child, isInUnit));
            }
        }
    }

    // The AudioSpecificConfig and the access units of an MP4 fixture, as its report places them.
    private static (byte[] Config, List<byte[]> Units) Read(string fixture)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        Report report = Analyzer.CreateDefault().Analyze(fixture, new MemoryStream(file));
        byte[]? config = null;
        var units = new List<byte[]>();
        var pending = new Stack<Node>();
        pending.Push(report.Root);
        while (pending.Count > 0)
        {
            Node node = pending.Pop();
            if (node.Name == "AudioSpecificConfig")
            {
                config = file.AsSpan((int)node.Offset, (int)node.Length).ToArray();
            }
            else if (node.Name == "Access Unit")
            {
                units.Add(file.AsSpan((int)node.Offset, (int)node.Length).ToArray());
                continue;
            }

            foreach (Node child in node.Children.Reverse())
            {
                pending.Push(child);
            }
        }

        Assert.NotEmpty(units);
        return (config!, units);
    }

    // A file of the units, each in its own length + 1 bytes: shift bits of ones, the unit, and ones to the byte's end. Unit i begins at the same byte for every shift.
    private static (Report Report, string Pcm) Run(byte[] config, List<byte[]> units, int shift)
    {
        var file = new List<byte>(config);
        var ranges = new List<(int Offset, int Length)>();
        foreach (byte[] unit in units)
        {
            var bytes = new byte[unit.Length + 1];
            Array.Fill(bytes, (byte)0xFF);
            for (int bit = 0; bit < unit.Length * 8; bit++)
            {
                if ((unit[bit / 8] & (0x80 >> (bit % 8))) == 0)
                {
                    bytes[(bit + shift) / 8] &= (byte)~(0x80 >> ((bit + shift) % 8));
                }
            }

            ranges.Add((file.Count, unit.Length));
            file.AddRange(bytes);
        }

        var sink = new PcmHashingSink();
        var parser = new Packets(config.Length, ranges, shift);
        var analyzer = new Analyzer([], [parser], DefaultParsers.Codecs, DefaultParsers.Decoders);
        Report report = analyzer.Analyze("units.bin", new MemoryStream([.. file]), new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare } });
        Assert.True(sink.Samples > 0);
        return (report, sink.Hash());
    }

    // A container that hands the units over as slices that begin shift bits into their first byte.
    private sealed class Packets(int configLength, List<(int Offset, int Length)> units, int shift) : IFormatParser
    {
        public string Name => "Test units";

        public SniffResult Sniff(SniffContext context) => new(100, context.Reader.Start);

        public void Parse(ParseContext context)
        {
            ByteReader reader = context.Reader;
            Node container = context.Root.Add(new Node("Units", reader.Start, reader.Length));
            var configuration = new byte[configLength];
            reader.Position = 0;
            reader.Read(configuration);
            context.ParsePackets("aac", container, units.Select(u => Slice(reader, u)), new CodecConfiguration(new MappedBytes(configuration, 0), container));
        }

        private MappedBytes Slice(ByteReader reader, (int Offset, int Length) unit)
        {
            var data = new byte[unit.Length + 1];
            reader.Position = unit.Offset;
            reader.Read(data);
            return new MappedBytes(data, unit.Offset).SliceBits(shift, unit.Length * 8L);
        }
    }
}
