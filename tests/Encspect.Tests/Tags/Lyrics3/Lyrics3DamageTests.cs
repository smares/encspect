using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Tags.Lyrics3;

// Damage inside a Lyrics3 v2.00 tag no committed fixture has.
public class Lyrics3DamageTests
{
    private static byte[] Audio() => [.. Enumerable.Repeat<byte[]>([0xFF, 0xFB, 0x10, 0x00, 0x00, 0x00, 0x01, 0x90, .. new byte[96]], 8).SelectMany(b => b)];

    private static byte[] V2(string fields)
    {
        string inner = "LYRICSBEGIN" + fields;
        return [.. Audio(), .. Encoding.Latin1.GetBytes(inner + inner.Length.ToString("D6") + "LYRICS200")];
    }

    private static Finding Raised(byte[] data, string code)
    {
        Report report = Analyzer.CreateDefault().Analyze("test.mp3", new MemoryStream(data));
        Finding finding = Assert.Single(report.Findings, f => f.Code == code);
        Assert.NotNull(finding.Path);
        return finding;
    }

    // The bytes after LYRICSBEGIN are not a field ID and a size.
    [Fact]
    public void BytesThatAreNotAFieldAreReported() => Raised(V2("not a field at all"), "lyrics3.fields-invalid");

    // A field that claims more bytes than the tag holds.
    [Fact]
    public void AFieldThatRunsPastTheTagIsReported() => Raised(V2("INF00500abc"), "lyrics3.fields-invalid");

    // An IMG line with an empty filename.
    [Fact]
    public void AnImageLineWithoutAFilenameIsReported() => Raised(V2("IMG00014||description\r\n"), "lyrics3.image-invalid");
}
