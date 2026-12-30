using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Encspect.Core;
using Encspect.Formats.Wma;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The forms of the 32 kbit/s mode's extended header that are refused (docs/design/wma-pro-decoding.md, "What Encspect refuses"), on hand-written bits: a frame of 8 tiles of 256 lines
// in one subframe.
public class ProLowRateTests
{
    // The superframe bit and the 74 constant bits, a start line of 96 with no offset, and the 8 bits that end the header.
    private const string Constant = "101000000001100001000101110111000000000000001110010001000000011000000101011";
    private const string Header = Constant + "0" + "0" + "10100000";

    [Fact]
    public void AHeaderWithNoFurtherPartsIsRead()
    {
        (LowRateRefusal refusal, ProLowRateReader reader) = Read(Header + "0");
        Assert.Equal(LowRateRefusal.None, refusal);
        Assert.Equal(LowRateStatus.Read, reader.Status);
        Assert.Equal(96, reader.StartLine);
    }

    [Fact]
    public void BeforeTheFirstSuperframeHeaderNothingIsRead()
    {
        (LowRateRefusal refusal, ProLowRateReader reader) = Read("0" + "1111");
        Assert.Equal(LowRateRefusal.None, refusal);
        Assert.Equal(LowRateStatus.AfterLoss, reader.Status);
    }

    [Theory]
    // A constant bit of the superframe header inverted.
    [InlineData("111000000001100001000101110111000000000000001110010001000000011000000101011" + "00" + "10100000" + "0", nameof(LowRateRefusal.SuperframeHeader))]
    // A start line of 240 or more.
    [InlineData(Constant + "1" + "111111111111111111" + "0" + "10100000" + "0", nameof(LowRateRefusal.SuperframeHeader))]
    // Stereo: the first bit 1 and no tile with parameters.
    [InlineData(Header + "1" + "00000000", nameof(LowRateRefusal.Stereo))]
    // Parameters in another tile than the middle one.
    [InlineData(Header + "1" + "11" + "0000000000000000000000000000000000000000", nameof(LowRateRefusal.Stereo))]
    // The middle tile's set predicted from a frame that is not there.
    [InlineData(Header + "1" + "0000" + "11" + "000" + "000000000000000000000000000000", nameof(LowRateRefusal.Stereo))]
    // Upper band: no tile covered.
    [InlineData(Header + "0" + "111" + "00000000" + "1", nameof(LowRateRefusal.UpperBand))]
    // A parameter update.
    [InlineData(Header + "0" + "10" + "1" + "1", nameof(LowRateRefusal.UpperBand))]
    // A first-level bit of 0.
    [InlineData(Header + "0" + "10" + "0" + "0" + "0" + "1", nameof(LowRateRefusal.UpperBand))]
    public void AFormNotSeenIsRefused(string bits, string expected)
    {
        (LowRateRefusal refusal, ProLowRateReader reader) = Read(bits);
        Assert.Equal(expected, refusal.ToString());
        Assert.Equal(LowRateStatus.AfterLoss, reader.Status);
    }

    [Theory]
    // A parameter update.
    [InlineData("1" + "1", 0)]
    // Pairs of bands: 4 bands (v = 0) joined into 2.
    [InlineData("1" + "0" + "000" + "00000" + "1", 0)]
    // A first-level bit of 0.
    [InlineData("1" + "0" + "000" + "00001" + "0", 0)]
    // A start at the end of the extension's range.
    [InlineData("1" + "0" + "000" + "00001" + "1" + "0000000000000000000000000000000000", 1984)]
    public void ACodingExtensionInAFormNotSeenIsRefused(string bits, int ends)
    {
        // No stereo parameters, and the flag of the extension, which the subframe has since it sends coefficients.
        (LowRateRefusal refusal, _) = Read(Header + "0" + bits, sends: true, ends: ends);
        Assert.Equal(LowRateRefusal.Coding, refusal);
    }

    // A set of parameters that needs no earlier one: levels alone, correlations and phases from the band below, 20 bands of level 0, correlation step 0 and phase step 0.
    private static readonly string Parameters = "11" + "1" + "10" + string.Concat(Enumerable.Repeat("100", 20));

    // A second set, in the tile after the middle one.
    [Fact]
    public void TwoSetsOfStereoParametersAreRefused()
    {
        string one = Header + "1" + "0000" + "11" + Parameters;
        Assert.Equal(LowRateRefusal.None, Read(one + "000" + "0").Item1);
        Assert.Equal(LowRateRefusal.Stereo, Read(one + "11" + "00" + "0").Item1);
    }

    // The start line is 236 after the superframe header (112, three more steps and an offset of 12), and a change of +16 takes it to 252.
    [Fact]
    public void AStartLineThatAChangeTakesOutOfRangeIsRefused()
    {
        string header = Constant + "1" + "111101" + "110" + "10100000";
        (LowRateRefusal refusal, ProLowRateReader reader) = Read(header + "0");
        Assert.Equal((LowRateRefusal.None, 236), (refusal, reader.StartLine));
        Assert.Equal(LowRateRefusal.UpperBand, Read(header + "0" + "0" + "0" + "1" + "11" + "0").Item1);
    }

    [Fact]
    public void TheShortFormOfTheTileListIsRefusedInARegionOfThreeTiles()
    {
        Assert.Equal(LowRateRefusal.UpperBand, Read(Header + "0" + "110" + "0000000000000000000000000000000000000000").Item1);
    }

    // Three tiles with values of their own, all 0 (the code "01"), up to the sets of vectors.
    private static readonly string Levels = Header + "0" + "0" + "0" + "0" + "1" + "00000" + "1000000" + "1000000" + string.Concat(Enumerable.Repeat("01", 15));

    [Fact]
    public void MoreThanOneSetOfVectorsIsRefused()
    {
        Assert.Equal(LowRateRefusal.UpperBand, Read(Levels + "1" + new string('0', 80)).Item1);
    }

    // The last band is 44 lines wide, so a copy has 97 - 44 = 53 places to start: the vector 63 is past them.
    [Fact]
    public void ACopyVectorPastTheStartsIsRefusedInTheUpperBand()
    {
        string five = string.Concat(Enumerable.Repeat("000000000", 5));
        Assert.Equal(LowRateRefusal.None, Read(Levels + "0" + five + "000000000").Item1);
        Assert.Equal(LowRateRefusal.UpperBand, Read(Levels + "0" + five + "000111111").Item1);
    }

    [Fact]
    public void ACopyVectorPastTheStartsIsRefusedInTheCodingExtension()
    {
        // Four bands from line 320 to 1,984, the first 277 lines wide (44 places to start): a level of 100 and three differences of 0, then a copy with the vector 63.
        string bits = Header + "0" + "1" + "0" + "000" + "00001" + "1" + "1100100" + "101101101" + "0" + "111111" + new string('0', 40);
        Assert.Equal(LowRateRefusal.Coding, Read(bits, sends: true, ends: 320).Item1);
    }

    [Fact]
    public void ALevelFarOutOfRangeIsRefused()
    {
        // 15 bands (the value 31): a level of 127 and differences of +96.
        string bits = Header + "0" + "1" + "0" + "000" + "11111" + "1" + "1111111" + string.Concat(Enumerable.Repeat("00110001111110", 14)) + new string('0', 40);
        Assert.Equal(LowRateRefusal.Coding, Read(bits, sends: true, ends: 320).Item1);
    }

    [Fact]
    public void ASecondChannelThatSendsIsRefused()
    {
        (LowRateRefusal refusal, _) = Read(Header + "0", secondChannel: true);
        Assert.Equal(LowRateRefusal.SecondChannel, refusal);
    }

    [Fact]
    public void AHeaderThatEndsInsideAPartIsRefused()
    {
        (LowRateRefusal refusal, _) = Read(Header + "1" + "0000" + "11" + "11");
        Assert.NotEqual(LowRateRefusal.None, refusal);
    }

    [Fact]
    public void BitsLeftAfterAPartThatIsNotTheUpperBandAreRefused()
    {
        (LowRateRefusal refusal, _) = Read(Header + "1" + "0000000" + "1", final: false, sends: true);
        Assert.NotEqual(LowRateRefusal.None, refusal);
    }

    private static readonly string[] Files = ["mbands", "iclicks", "sangle"];

    // Bytes of the data packets overwritten or flipped, and files cut short: findings, never a decoder or parser that throws.
    [Fact]
    public void DamagedAndCutFilesAreReportedNotThrown()
    {
        foreach (string name in Files)
        {
            byte[] original = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", $"external-windows-wma10pro-cbr-32k-{name}.wma"));
            var random = new Random(name.Sum(c => c));
            for (int round = 0; round < 120; round++)
            {
                byte[] data = [.. original];
                int from = random.Next(1700, data.Length - 64);
                switch (round % 4)
                {
                    case 0:
                        data[from] ^= (byte)(1 << random.Next(8));
                        break;
                    case 1:
                        random.NextBytes(data.AsSpan(from, 64));
                        break;
                    case 2:
                        data.AsSpan(from, 64).Clear();
                        break;
                    default:
                        data = data[..from];
                        break;
                }

                Report report = Decode(data, out _);
                Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "measure.failed");
            }
        }
    }

    // Packet lost, compared sample by sample with the undamaged decode: every sample written before the gap is the undamaged one (what needs the lost frame is withheld), and from
    // eight frames after the restart on the output is that of the undamaged stream again (the positions after a gap are a whole number of frames off).
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AroundALostPacketTheSamplesAreThoseOfTheUndamagedStream(int lost)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", "external-windows-wma10pro-cbr-32k-sangle.wma"));
        Decode(original, out Counting whole);
        (int first, int size) = Packets(original);
        byte[] damaged = [.. original.AsSpan(0, first + (lost * size)), .. original.AsSpan(first + ((lost + 1) * size))];

        Report report = Decode(damaged, out Counting rest);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.extended-header-not-decoded");
        long gap = Enumerable.Range(1, rest.Positions.Count - 1).Where(i => rest.Positions[i] != rest.Positions[i - 1] + 1).Select(i => (long)i).First();
        for (int i = 0; i < gap; i++)
        {
            long at = rest.Positions[i];
            Assert.Equal(whole.Written[at], rest.Written[at]);
        }

        long restart = rest.Positions[(int)gap];
        long[] compared = [.. rest.Positions.Where(at => at >= restart + (8 * 2048))];
        Assert.True(compared.Length > 4096, $"{compared.Length} samples to compare");
        float Difference(long shift) => compared.Max(at => whole.Written.TryGetValue(at + shift, out (float L, float R) w)
            ? Math.Max(Math.Abs(w.L - rest.Written[at].L), Math.Abs(w.R - rest.Written[at].R)) : 1);
        Assert.InRange(Enumerable.Range(-20, 41).Min(frames => Difference(frames * 2048)), 0, 1e-4f);
    }

    // One bit of a frame with a superframe header that makes the second channel's transform not the pair's in every band.
    [Fact]
    public void AChannelTransformThatIsNotThePairsIsRefused()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", "external-windows-wma10pro-cbr-32k-sangle.wma"));
        data[15918] ^= 0x80;

        Report report = Decode(data, out _);

        Assert.Contains(report.Findings, f => f.Code == "decode.extended-header-not-decoded");
    }

    // The extension adds bands to coded lines: a subframe that sends none, and is not the last, which would state that no extension follows, has none.
    [Fact]
    public void ACodingExtensionOfASubframeThatSendsNothingIsRefused()
    {
        // A coding extension of four bands, which is read where the subframe sends: not seen before, three bits of its parameters, the value 1 for the count of bands,
        // the bit that must be 1, the first level and the differences.
        string coded = Header + "0" + "000" + "00001" + "1" + "0000000" + new string('0', 40);
        Assert.Equal(LowRateRefusal.None, Read(coded, final: false, sends: true).Item1);
        Assert.Equal(LowRateRefusal.Coding, Read(coded, final: false, sends: false).Item1);
    }

    // Two bits of a subframe without an extended header, which the check of the header's parts never sees: its transform turned off, or the second channel sending in place of the first.
    [Theory]
    [InlineData("Channel Transform", 1)]
    [InlineData("Coefficients Sent", 0)]
    public void ASecondSignalInASubframeWithoutAnExtendedHeaderIsRefused(string field, int from)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", "external-windows-wma10pro-cbr-32k-iclicks.wma"));
        List<Node> frames = [.. WmaStandardStreams.FindAll(Decode(data, out _).Root, "Frame")];
        Node target = frames.Skip(12).SelectMany(f => WmaStandardStreams.FindAll(f, "Subframe").SkipLast(1))
            .Where(s => s.Children.Any(c => c.Name == "Extended Header" && c.Value!.ToString() == "none"))
            .SelectMany(s => s.Children)
            .First(c => c.Name == field && c.Ranges is null && c.BitLength == (from == 1 ? 3 : 2));
        for (int bit = from; bit < from + 2; bit++)
        {
            int at = target.BitOffset!.Value + bit;
            data[target.Offset + (at / 8)] ^= (byte)(0x80 >> (at % 8));
        }

        Report report = Decode(data, out _);

        Assert.Contains(report.Findings, f => f.Code == "decode.extended-header-not-decoded");
        Assert.DoesNotContain(report.Findings, f => f.Code == "wma.frame-invalid");
    }

    private static (int First, int Size) Packets(byte[] data)
    {
        int at = data.AsSpan().IndexOf(new byte[] { 0x36, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9 });
        long length = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at + 16));
        long packets = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at + 40));
        return (at + 50, (int)((length - 50) / packets));
    }

    private static Report Decode(byte[] data, out Counting written)
    {
        var sink = new Counting();
        using var stream = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("probe.wma", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
        written = sink;
        return report;
    }

    private sealed class Counting : IPcmSink
    {
        public List<long> Positions { get; } = [];

        public Dictionary<long, (float L, float R)> Written { get; } = [];

        public void Write(PcmBlock block)
        {
            for (int i = 0; i < block.Length; i++)
            {
                Positions.Add(block.Position + i);
                Written[block.Position + i] = (block.Floats[i], block.Floats[block.Stride + i]);
            }
        }

        public void End(long samples)
        {
        }
    }

    [Fact]
    public void TheTablesAreTheMeasuredOnes()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures.FixtureDirectory, "..", "..", "scripts", "fixtures", "windows", "wma_pro_32k_tables.json")));
        JsonElement tables = document.RootElement;
        AssertRuns(tables.GetProperty("intra"), ProLowRateTables.OwnRuns, ProLowRateTables.OwnValues, ProLowRateTables.OwnCodes, ProLowRateTables.OwnLengths);
        AssertRuns(tables.GetProperty("inter"), ProLowRateTables.BeforeRuns, ProLowRateTables.BeforeValues, ProLowRateTables.BeforeCodes, ProLowRateTables.BeforeLengths);
        AssertRuns(tables.GetProperty("between"), ProLowRateTables.InterpolatedRuns, ProLowRateTables.InterpolatedValues, ProLowRateTables.InterpolatedCodes, ProLowRateTables.InterpolatedLengths);
        AssertValues(tables.GetProperty("coding difference"), ProLowRateTables.DifferenceValues, ProLowRateTables.DifferenceCodes, ProLowRateTables.DifferenceLengths);
        AssertValues(tables.GetProperty("coding noise level"), ProLowRateTables.NoiseLevelValues, ProLowRateTables.NoiseLevelCodes, ProLowRateTables.NoiseLevelLengths);
    }

    private static void AssertRuns(JsonElement table, ReadOnlySpan<byte> runs, ReadOnlySpan<byte> values, ReadOnlySpan<uint> codes, ReadOnlySpan<byte> lengths)
    {
        var expected = table.EnumerateObject().Select(e => $"{e.Name} {e.Value.GetString()}").ToHashSet();
        var actual = new HashSet<string>();
        for (int i = 0; i < codes.Length; i++)
        {
            actual.Add($"{runs[i]},{values[i]} {Bitstring(codes[i], lengths[i])}");
        }

        // The escape and the code for the rest of a group are not entries of the runs' tables.
        Assert.Subset(actual, expected);
        Assert.Equal(expected.Count, actual.Count(expected.Contains));
    }

    private static void AssertValues(JsonElement table, ReadOnlySpan<sbyte> values, ReadOnlySpan<uint> codes, ReadOnlySpan<byte> lengths)
    {
        var expected = table.EnumerateObject().Select(e => $"{int.Parse(e.Name, CultureInfo.InvariantCulture)} {e.Value.GetString()}").ToHashSet();
        var actual = new HashSet<string>();
        for (int i = 0; i < codes.Length; i++)
        {
            actual.Add($"{values[i]} {Bitstring(codes[i], lengths[i])}");
        }

        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    private static string Bitstring(uint code, int length) => Convert.ToString(code, 2).PadLeft(length, '0');

    private static (LowRateRefusal, ProLowRateReader) Read(string text, bool final = true, bool sends = false, int ends = 0, bool secondChannel = false)
    {
        var data = new byte[((text.Length + 7) / 8) + 8];
        for (int i = 0; i < text.Length; i++)
        {
            data[i / 8] |= (byte)((text[i] - '0') << (7 - (i % 8)));
        }

        var tiles = new (int At, int Size, bool Coded)[8];
        for (int i = 0; i < tiles.Length; i++)
        {
            tiles[i] = (i * 256, 256, false);
        }

        var reader = new ProLowRateReader();
        reader.StartFrame();
        reader.Read(new Bits(data), text.Length, 2048, first: true, final, sends, ends, secondChannel, codingSeen: false, tiles, new LowRateCoding(), out _);
        return (reader.Refusal, reader);
    }
}
