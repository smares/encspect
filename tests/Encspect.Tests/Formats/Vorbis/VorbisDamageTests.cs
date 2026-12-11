using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Vorbis;

// Headers that no committed fixture has, built from the packets of a file: short, with data after them, on a page with a granule position, missing, or a codebook that no decoder accepts.
public class VorbisDamageTests
{
    private static readonly List<byte[]> Packets = VorbisStreams.Packets("ogg/external-aotuv-b6.03-q5.ogg");

    private static Finding Raised(byte[] data, string code)
    {
        Report report = Analyzer.CreateDefault().Analyze("damage.ogg", new MemoryStream(data));
        Finding finding = Assert.Single(report.Findings, f => f.Code == code);
        Assert.NotNull(finding.Path);
        Node node = Assert.IsType<Node>(finding.Node);
        Assert.True(node.Offset >= 0 && node.Length > 0 && node.Offset + node.Length <= data.Length, $"{code} is on 0x{node.Offset:X}+{node.Length}, outside the {data.Length} bytes.");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        return finding;
    }

    private static byte[] Headers(byte[] identification, byte[] setup, long identificationGranule = 0) =>
        new OggBuilder().Page(1, identificationGranule, 2, identification).Page(1, 0, 0, Packets[1], setup).Bytes;

    [Fact]
    public void AnIdentificationHeaderThatIsTooShortIsReported() =>
        Raised(Headers(Packets[0][..20], Packets[2]), "vorbis.header-short");

    [Fact]
    public void BytesAfterTheIdentificationHeaderAreReported() =>
        Raised(Headers([.. Packets[0], 0], Packets[2]), "vorbis.header-extra-data");

    [Fact]
    public void AGranulePositionOnTheIdentificationPageIsReported() =>
        Raised(Headers(Packets[0], Packets[2], 5), "vorbis.header-granule");

    [Fact]
    public void AStreamOfTheIdentificationHeaderAloneLacksTheOthersAndHasNoAudio()
    {
        byte[] data = new OggBuilder().Page(1, 0, 6, Packets[0]).Bytes;

        Raised(data, "vorbis.header-missing");
        Raised(data, "vorbis.no-audio");
    }

    [Fact]
    public void ASecondPacketThatIsNoCommentHeaderIsReported() =>
        Raised(new OggBuilder().Page(1, 0, 2, Packets[0]).Page(1, 0, 4, [9, 9, 9, 9]).Bytes, "vorbis.header-missing");

    // An ordered codebook of three entries whose codeword lengths run 32, 33 and 34 bits.
    [Fact]
    public void ACodebookWithCodewordsOver32BitsIsReported()
    {
        byte[] setup = [5, .. "vorbis"u8, .. new VorbisStreams.Bits().Put(0, 8).Put(0x564342, 24).Put(1, 16).Put(3, 24).Put(1, 1).Put(31, 5).Put(1, 2).Put(1, 2).Put(1, 1).Put(0, 4).Bytes()];
        Raised(Headers(Packets[0], setup), "vorbis.codebook-invalid");
    }

    [Fact]
    public void VorbisHandedOverAsOnePayloadIsNotAnalyzed()
    {
        byte[] file = ChunkedContainer.Build("RIFF", "TEST", ("VORB", new byte[64]));
        Report report = TestFiles.Analyze(file, new ChunkedContainer(codecs: new Dictionary<string, string> { ["VORB"] = "vorbis" }));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "vorbis.payload-not-analyzed");
        Assert.NotNull(finding.Path);
    }
}
