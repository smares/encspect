using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Opus;

// Streams that no committed fixture has: headers without audio, a granule position that does not follow the packets, and Opus handed over as one payload.
public class OpusDamageTests
{
    private static readonly byte[] Head = [.. "OpusHead"u8, 1, 1, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];

    private static readonly byte[] Tags = [.. "OpusTags"u8, .. OggBuilder.VorbisComment("test")];

    private static readonly byte[] Packet = [0xF8, 0, 0, 0];

    private static Finding Raised(byte[] data, string code)
    {
        Report report = Analyzer.CreateDefault().Analyze("damage.opus", new MemoryStream(data));
        Finding finding = Assert.Single(report.Findings, f => f.Code == code);
        Assert.NotNull(finding.Path);
        Node node = Assert.IsType<Node>(finding.Node);
        Assert.True(node.Offset >= 0 && node.Length > 0 && node.Offset + node.Length <= data.Length, $"{code} is on 0x{node.Offset:X}+{node.Length}, outside the {data.Length} bytes.");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        return finding;
    }

    [Fact]
    public void AStreamOfHeadersOnlyHasNoAudio() =>
        Raised(new OggBuilder().Page(5, 0, 2, Head).Page(5, 0, 4, Tags).Bytes, "opus.no-audio");

    // The second page ends at 2,000 where the two packets before it give 1,920, and it is not the last page.
    [Fact]
    public void AGranulePositionThatIsLargerThanThePacketsGiveIsReported() =>
        Raised(new OggBuilder().Page(5, 0, 2, Head).Page(5, 0, 0, Tags).Page(5, 960, 0, Packet).Page(5, 2000, 0, Packet).Page(5, 2960, 4, Packet).Bytes, "opus.granule-inconsistent");

    [Fact]
    public void OpusHandedOverAsOnePayloadIsNotAnalyzed()
    {
        byte[] file = ChunkedContainer.Build("RIFF", "TEST", ("OPUS", new byte[64]));
        Report report = TestFiles.Analyze(file, new ChunkedContainer(codecs: new Dictionary<string, string> { ["OPUS"] = "opus" }));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "opus.payload-not-analyzed");
        Assert.NotNull(finding.Path);
    }
}
