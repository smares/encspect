using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// Access units that do not begin on a byte, as LATM carries them: MappedBytes.SliceBits copies them into aligned bytes, and everything read from them has to be what
// the aligned units give, with every field the shift further on in the file.
public class AacShiftedUnitsTests
{
    // One fixture for each way a unit is read: AAC LC, HE-AAC v2 with its SBR and PS, ER AAC ELD, Extended HE-AAC with MPEG-D DRC.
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
            Assert.Equal(aligned.Findings.Select(f => (f.Code, f.Path)), shifted.Findings.Select(f => (f.Code, f.Path)));
            var actual = Fields(shifted).ToList();
            Assert.Equal(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal((expected[i].Name, expected[i].Value, expected[i].Start + shift, expected[i].Bits), actual[i]);
            }
        }
    }

    // MPEG-D DRC configuration in a fill element, which the reader copies out of the unit: the copy has to keep the bit shift.
    [Theory]
    [InlineData("aac/adts/drc-uni-drc.aac")]
    [InlineData("aac/adts/drc-uni-drc-sbr.aac")]
    public void AShiftedUnitWithItsDrcConfigurationReadsAsAnAlignedOne(string fixture)
    {
        (byte[] config, List<byte[]> units) = ReadAdts(fixture);
        (Report aligned, string alignedPcm) = Run(config, units, 0);
        var expected = Fields(aligned).ToList();
        Assert.Contains(expected, e => e.Name == "HasUniDrcConfig");

        (Report shifted, string pcm) = Run(config, units, 3);

        Assert.Equal(alignedPcm, pcm);
        Assert.Equal(expected.Select(e => (e.Name, e.Value, e.Start + 3, e.Bits)), Fields(shifted));
        Assert.Equal(aligned.Findings.Select(f => (f.Code, f.Path)), shifted.Findings.Select(f => (f.Code, f.Path)));
    }

    // Units whose bytes a container holds in two pieces with other bytes between them, as a transport stream does.
    [Theory]
    [InlineData("aac/fdkaac-he-v2.m4a")]
    [InlineData("aac/xaac-drc-stereo.m4a")]
    [InlineData("aac/xaac-eld-v2-48-512.m4a")]
    public void ShiftedUnitsInTwoPiecesReadAsAlignedOnes(string fixture)
    {
        (byte[] config, List<byte[]> units) = Read(fixture);
        (Report aligned, string alignedPcm) = Run(config, units, 0, gap: 7);

        (Report shifted, string pcm) = Run(config, units, 5, gap: 7);

        Assert.Equal(alignedPcm, pcm);
        Assert.Equal(aligned.Findings.Select(f => (f.Code, f.Path)), shifted.Findings.Select(f => (f.Code, f.Path)));
        Assert.Equal(Fields(aligned).Select(e => (e.Name, e.Value)), Fields(shifted).Select(e => (e.Name, e.Value)));
        Assert.All(All(shifted.Root).Where(n => n.Name == "Access Unit"), n => Assert.Equal(n.Ranges![^1].End - n.Ranges![0].Offset, n.Length));
    }

    // A node covers the bytes its bits touch: a shifted unit one more than its length, and a unit cut at the end of the file no byte past it.
    [Theory]
    [InlineData("aac/fdkaac-lc.m4a")]
    [InlineData("aac/xhe-fdk-loudness-10.m4a")]
    public void AShiftedUnitsNodeEndsWithItsLastByte(string fixture)
    {
        (byte[] config, List<byte[]> units) = Read(fixture);
        for (int shift = 1; shift < 8; shift++)
        {
            (Report whole, _) = Run(config, units, shift);
            Assert.All(All(whole.Root).Where(n => n.Name == "Access Unit"), n => Assert.Equal((n.BitOffset!.Value + n.BitLength!.Value + 7) / 8, n.Length));

            (Report cut, _) = Run(config, units, shift, isLastCut: true);

            long size = cut.Root.Length;
            Assert.All(All(cut.Root), n => Assert.InRange(n.Offset + n.Length, 0, size));
            Assert.All(cut.Findings, f => Assert.InRange(f.Node!.Offset + f.Node.Length, 0, size));
            Assert.Equal(size, All(cut.Root).Last(n => n.Name == "Access Unit").Offset + All(cut.Root).Last(n => n.Name == "Access Unit").Length);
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

    private static IEnumerable<Node> All(Node node) => node.Children.SelectMany(All).Prepend(node);

    // The AudioSpecificConfig an ADTS file's headers state, and its frames' raw data blocks.
    private static (byte[] Config, List<byte[]> Units) ReadAdts(string fixture)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        var units = new List<byte[]>();
        byte[] config = [];
        for (int at = 0; at + 7 <= file.Length;)
        {
            int length = ((file[at + 3] & 3) << 11) | (file[at + 4] << 3) | (file[at + 5] >> 5);
            int header = (file[at + 1] & 1) != 0 ? 7 : 9;
            int rate = (file[at + 2] >> 2) & 15;
            int channels = ((file[at + 2] & 1) << 2) | (file[at + 3] >> 6);
            config = [(byte)(0x10 | (rate >> 1)), (byte)((rate << 7) | (channels << 3))];
            units.Add(file[(at + header)..(at + length)]);
            at += length;
        }

        return (config, units);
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

    // A file of the units, each in its own length + 1 bytes: shift bits of ones, the unit, and ones to the byte's end, with gap bytes in the middle of those.
    // Where isLastCut, the file ends a byte early and the last unit is all its bits up to there.
    private static (Report Report, string Pcm) Run(byte[] config, List<byte[]> units, int shift, int gap = 0, bool isLastCut = false)
    {
        var file = new List<byte>(config);
        var placed = new List<(int Offset, int Length)>();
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

            placed.Add((file.Count, unit.Length));
            int half = bytes.Length / 2;
            file.AddRange(bytes[..half]);
            file.AddRange(new byte[gap]);
            file.AddRange(bytes[half..]);
        }

        if (isLastCut)
        {
            file.RemoveAt(file.Count - 1);
        }

        var sink = new PcmHashingSink();
        var parser = new Packets(config.Length, placed, shift, gap, isLastCut);
        var analyzer = new Analyzer([], [parser], DefaultParsers.Codecs, DefaultParsers.Decoders);
        Report report = analyzer.Analyze("units.bin", new MemoryStream([.. file]), new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare } });
        Assert.True(sink.Samples > 0);
        return (report, sink.Hash());
    }

    // A container that hands the units over as slices that begin shift bits into their first byte.
    private sealed class Packets(int configLength, List<(int Offset, int Length)> units, int shift, int gap, bool isLastCut) : IFormatParser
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
            context.ParsePackets("aac", container, units.Select((u, i) => Slice(reader, u, isLastCut && i == units.Count - 1)), new CodecConfiguration(new MappedBytes(configuration, 0), container));
        }

        private MappedBytes Slice(ByteReader reader, (int Offset, int Length) unit, bool isCut)
        {
            int half = (unit.Length + 1) / 2;
            ByteRange[] ranges = isCut ? [new ByteRange(unit.Offset, unit.Length)]
                : gap == 0 ? [new ByteRange(unit.Offset, unit.Length + 1)]
                : [new ByteRange(unit.Offset, half), new ByteRange(unit.Offset + half + gap, unit.Length + 1 - half)];
            MappedBytes all = MappedBytes.Read(reader, ranges);
            MappedBytes slice = all.SliceBits(shift, isCut ? (all.Length * 8L) - shift : unit.Length * 8L);
            return isCut ? slice.AsCut() : slice;
        }
    }
}
