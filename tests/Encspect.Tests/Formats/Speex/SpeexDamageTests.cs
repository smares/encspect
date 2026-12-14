using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Speex;

// Header and comment packets and granule positions that no committed fixture has, built from the packets of a narrowband file.
public class SpeexDamageTests
{
    private static readonly List<byte[]> Packets = VorbisStreams.Packets("ogg/external-speexenc-nb.spx");

    private static Finding Raised(byte[] data, string code)
    {
        Report report = Analyzer.CreateDefault().Analyze("damage.spx", new MemoryStream(data));
        Finding finding = Assert.Single(report.Findings, f => f.Code == code);
        Assert.NotNull(finding.Path);
        Node node = Assert.IsType<Node>(finding.Node);
        Assert.True(node.Offset >= 0 && node.Length > 0 && node.Offset + node.Length <= data.Length, $"{code} is on 0x{node.Offset:X}+{node.Length}, outside the {data.Length} bytes.");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        return finding;
    }

    // The header and the comment on pages of their own, then the audio packets with the granule positions the test gives (null for a page that ends no packet), the last page ending the stream.
    private static byte[] File(byte[] header, byte[] comment, int audio, Func<int, long> granule)
    {
        var builder = new OggBuilder().Page(1, 0, 2, header).Page(1, 0, 0, comment);
        for (int i = 0; i < audio; i++)
        {
            builder.Page(1, granule(i), i == audio - 1 ? (byte)4 : (byte)0, Packets[2 + i]);
        }

        return builder.Bytes;
    }

    private static byte[] Header(Action<byte[]>? change = null)
    {
        byte[] header = [.. Packets[0]];
        change?.Invoke(header);
        return header;
    }

    [Fact]
    public void BytesAfterTheHeaderAreReported() =>
        Raised(File([.. Packets[0], 0], Packets[1], 8, i => ((i + 1) * 160L) - 40), "speex.header-extra-data");

    [Fact]
    public void ASampleRateOfZeroIsReported() =>
        Raised(File(Header(h => h.AsSpan(36, 4).Clear()), Packets[1], 8, i => ((i + 1) * 160L) - 40), "speex.rate-invalid");

    [Fact]
    public void BytesAfterTheCommentAreReported() =>
        Raised(File(Packets[0], [.. Packets[1], 0], 8, i => ((i + 1) * 160L) - 40), "speex.comment-trailing-data");

    // A last granule position 1,000 samples short of the packets: more than the last packet holds.
    [Fact]
    public void AnEndTrimmingLargerThanThePacketIsReported() =>
        Raised(File(Packets[0], Packets[1], 8, i => i == 7 ? (8 * 160L) - 40 - 1000 : ((i + 1) * 160L) - 40), "speex.end-trimming-large");

    [Fact]
    public void AStreamOfTheHeaderAloneHasNoCommentAndNoAudio()
    {
        byte[] data = new OggBuilder().Page(1, 0, 6, Packets[0]).Bytes;

        Raised(data, "speex.comment-missing");
        Raised(data, "speex.no-audio");
    }

    // The header announces two extra headers, and the stream ends after the comment.
    [Fact]
    public void ExtraHeadersThatAreNotThereAreReported() =>
        Raised(new OggBuilder().Page(1, 0, 2, Header(h => h[68] = 2)).Page(1, 0, 4, Packets[1]).Bytes, "speex.extra-headers-missing");

    [Fact]
    public void SpeexHandedOverAsOnePayloadIsNotAnalyzed()
    {
        byte[] file = ChunkedContainer.Build("RIFF", "TEST", ("SPX ", new byte[64]));
        Report report = TestFiles.Analyze(file, new ChunkedContainer(codecs: new Dictionary<string, string> { ["SPX "] = "speex" }));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "speex.payload-not-analyzed");
        Assert.NotNull(finding.Path);
    }
}
