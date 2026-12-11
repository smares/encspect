using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Ogg;

// Damage in the page structure that no committed fixture has.
public class OggDamageTests
{
    private static Report Analyze(byte[] data) => Analyzer.CreateDefault().Analyze("damage.ogg", new MemoryStream(data));

    // A packet of 64 MiB and a byte, spread over pages of full lacing: it is larger than the parser keeps and is not read.
    [Fact]
    public void APacketLargerThanTheParserReadsIsReported()
    {
        byte[] head = [.. "OpusHead"u8, 1, 1, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        byte[] data = new OggBuilder().Page(5, 0, 2, head).SpanningPacket(5, new byte[(1 << 26) + 1], 0).Page(5, 960, 4, [0xF8, 0, 0, 0]).Bytes;

        Report report = Analyze(data);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "ogg.packet-too-large");
        Assert.NotNull(finding.Path);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
    }

    // Stream 1 starts, stream 2 begins a second link before stream 1 ends, and then a page of stream 1 follows the new link's beginning-of-stream page.
    [Fact]
    public void APageOfAStreamAfterTheNextLinksBeginningIsReported()
    {
        byte[] data = new OggBuilder()
            .Page(1, 0, 2, [1, 2, 3])
            .Page(1, 100, 0, [4, 5, 6])
            .Page(2, 0, 2, [7, 8, 9])
            .Page(1, 200, 4, [10, 11, 12])
            .Page(2, 100, 4, [13, 14, 15]).Bytes;

        Report report = Analyze(data);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "ogg.pages-across-links");
        Assert.NotNull(finding.Path);
    }
}
