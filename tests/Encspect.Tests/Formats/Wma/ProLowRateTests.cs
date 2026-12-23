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
        (LowRateRefusal refusal, _) = Read(Header + "1" + "0000000" + "1", final: false);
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

    // A lost packet takes the frames up to the next superframe header, at most 12 frames of 2,048 samples beyond what the packet held, and no more.
    [Fact]
    public void AfterALostPacketOutputResumesAtTheNextSuperframeHeader()
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", "external-windows-wma10pro-cbr-32k-sangle.wma"));
        Decode(original, out long whole);
        byte[] damaged = [.. original];
        // The data of the fourth packet of 1,536 bytes.
        new Random(3).NextBytes(damaged.AsSpan(original.Length - (7 * 1536) + 100, 1200));
        Report report = Decode(damaged, out long rest);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.InRange(rest, 1, whole - 2048);
    }

    private static Report Decode(byte[] data, out long samples)
    {
        var counting = new Counting();
        using var stream = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("probe.wma", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => counting } });
        samples = counting.Samples;
        return report;
    }

    private sealed class Counting : IPcmSink
    {
        public long Samples { get; private set; }

        public void Write(PcmBlock block)
        {
            Samples += block.Length;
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
