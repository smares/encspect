using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// Which allocation table a free-format Layer II stream takes: ISO/IEC 11172-3's for free format (B.2a at 48 kHz, B.2b below, as TwoLAME writes), or the one of the bitrate
// its frame length gives, where only that reads its first frames.
public class MpegFreeFormatTableTests
{
    public static TheoryData<string, string> TwoLame => new()
    {
        { "external-twolame-free-format-32k.mp2", "Table B.2b" },
        { "external-twolame-free-format-32k-crc.mp2", "Table B.2b" },
        { "external-twolame-free-format-44k.mp2", "Table B.2b" },
        { "external-twolame-free-format-44k-crc.mp2", "Table B.2b" },
        { "external-twolame-free-format-48k.mp2", "Table B.2a" },
        { "external-twolame-free-format-48k-crc.mp2", "Table B.2a" },
    };

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));

    private static Report Analyze(byte[] data)
    {
        using var stream = new MemoryStream(data);
        return Analyzer.CreateDefault().Analyze("file.mp2", stream, new AnalysisOptions());
    }

    private static IEnumerable<Node> Walk(Node node) => node.Children.SelectMany(Walk).Prepend(node);

    private static string[] Tables(Report report) => [.. Walk(report.Root).Where(n => n.Name == "Bit Allocation").Select(n => n.Value!.ToString()!)];

    // The standard's table throughout, also with the first frame's audio data damaged and with the file cut at its start.
    [Theory]
    [MemberData(nameof(TwoLame))]
    public void TwoLameKeepsTheStandardsTable(string name, string table)
    {
        byte[] whole = Read(name);
        byte[] damaged = [.. whole];
        damaged.AsSpan(6, 40).Fill(0xA5);

        foreach (byte[] data in (byte[][])[whole, damaged, whole[100..]])
        {
            Report report = Analyze(data);

            string[] tables = Tables(report);
            Assert.NotEmpty(tables);
            Assert.All(tables, t => Assert.Equal(table, t));
        }
    }

    // A stream that reads only with the tables of its real bitrate (96 kbps at 48 kHz, stereo and joint stereo in turn: B.2c), damaged at its start and cut there.
    [Fact]
    public void AStreamThatTakesItsRealBitratesTableKeepsItAfterDamageAtItsStart()
    {
        byte[] whole = Read("layer2/free-format-mode-switching.mp2");
        byte[] damaged = [.. whole];
        damaged.AsSpan(4, 40).Fill(0xA5);

        foreach (byte[] data in (byte[][])[whole, damaged, whole[100..]])
        {
            string[] tables = Tables(Analyze(data));

            Assert.True(tables.Count(t => t == "Table B.2c") >= tables.Length - 1);
        }
    }

    // Each free-format stream of a joined file is read its own way, also beside a stream with a bitrate of its own.
    [Fact]
    public void EachStreamOfAJoinedFileIsDecidedByItself()
    {
        byte[] plain = Read("external-twolame-music.mp2");
        byte[] standard = Read("external-twolame-free-format-48k.mp2");
        byte[] real = Read("layer2/free-format-mode-switching.mp2");

        foreach (byte[][] parts in (byte[][][])[[standard, plain, real], [real, plain, standard]])
        {
            Report report = Analyze([.. parts.SelectMany(p => p)]);

            Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.audio-data-overflow");
        }
    }

    // Two free-format streams of one sample rate back to back are one stream with a changed frame length: the parser and the decoder both keep the first one's table.
    [Theory]
    [InlineData("external-twolame-free-format-48k.mp2", "layer2/free-format-mode-switching.mp2", "Table B.2a")]
    [InlineData("layer2/free-format-mode-switching.mp2", "external-twolame-free-format-48k.mp2", "Table B.2c")]
    public void AJoinedFileKeepsTheTableItsDecoderWasGiven(string first, string second, string table)
    {
        Report report = Analyze([.. Read(first), .. Read(second)]);

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.free-format-length-changed");
        Assert.All(Tables(report), t => Assert.Equal(table, t));
    }
}
