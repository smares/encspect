using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Tags.Id3;

// Damage in ID3v2 tags no committed fixture has: each test crafts one tag and asserts the finding it raises, on a node.
public class Id3v2DamageTests
{
    private static byte[] Syncsafe(int value) => [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];

    private static byte[] Frame24(string id, byte flags2, byte[] content) => [.. Encoding.ASCII.GetBytes(id), .. Syncsafe(content.Length), 0, flags2, .. content];

    private static byte[] Tag(int major, int revision, byte flags, byte[] body, int? declared = null) =>
        [.. "ID3"u8.ToArray(), (byte)major, (byte)revision, flags, .. Syncsafe(declared ?? body.Length), .. body];

    private static Report Analyze(byte[] data) => Analyzer.CreateDefault().Analyze("test.mp3", new MemoryStream(data));

    private static byte[] Audio() => [.. Enumerable.Repeat<byte[]>([0xFF, 0xFB, 0x10, 0x00, 0x00, 0x00, 0x01, 0x90, .. new byte[96]], 8).SelectMany(b => b)];

    private static void AssertFinding(byte[] data, string code)
    {
        Report report = Analyze(data);
        Finding finding = Assert.Single(report.Findings, f => f.Code == code);
        Assert.NotNull(finding.Path);
    }

    private static readonly byte[] Text = [0, (byte)'a', (byte)'b', (byte)'c'];

    [Fact]
    public void ARevisionOfFFIsReported() =>
        AssertFinding([.. Tag(4, 0xFF, 0, Frame24("TIT2", 0, Text)), .. Audio()], "id3v2.revision-invalid");

    // A tag cut by the end of the file cannot be checked against the CRC its extended header stores (ID3v2.3: size 10, CRC flag, padding size, CRC).
    [Fact]
    public void ATruncatedTagWithACrcIsNotVerified()
    {
        byte[] extended = [0, 0, 0, 10, 0x80, 0, 0, 0, 0, 0, 1, 2, 3, 4];
        byte[] frame = [.. "TIT2"u8.ToArray(), 0, 0, 0, 4, 0, 0, .. Text];
        byte[] body = [.. extended, .. frame];
        AssertFinding(Tag(3, 0, 0x40, body, declared: body.Length + 100), "id3v2.crc-not-verified");
    }

    [Fact]
    public void AFooterThatDoesNotRepeatTheHeaderIsReported()
    {
        byte[] body = Frame24("TIT2", 0, Text);
        byte[] footer = [.. "3DI"u8.ToArray(), 4, 0, 0, .. Syncsafe(body.Length + 1)];
        AssertFinding([.. Tag(4, 0, 0x10, body), .. footer, .. Audio()], "id3v2.footer-mismatch");
    }

    // The frame has a data length indicator flag but only two bytes.
    [Fact]
    public void AFrameThatEndsBeforeItsDataLengthIsReported() =>
        AssertFinding([.. Tag(4, 0, 0, Frame24("TIT2", 0x01, [0, 1])), .. Audio()], "id3v2.frame-content-truncated");

    [Fact]
    public void AnEncryptedFrameIsReported() =>
        AssertFinding([.. Tag(4, 0, 0, Frame24("TIT2", 0x04, [1, 2, 3])), .. Audio()], "id3v2.frame-encrypted");

    // Four bytes are left where a frame header of ten bytes belongs.
    [Fact]
    public void ABodyThatEndsInsideAFrameHeaderIsReported() =>
        AssertFinding([.. Tag(4, 0, 0, [.. Frame24("TIT2", 0, Text), .. "TPE1"u8.ToArray()]), .. Audio()], "id3v2.frame-header-truncated");

    [Fact]
    public void ASeekFrameThatIsNotFourBytesIsReported() =>
        AssertFinding([.. Tag(4, 0, 0, Frame24("SEEK", 0, [0, 0, 1])), .. Audio()], "id3v2.seek-invalid");
}
