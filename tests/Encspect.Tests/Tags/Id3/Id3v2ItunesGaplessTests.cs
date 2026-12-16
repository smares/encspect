using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Tags.Id3;

// The iTunSMPB comment of an ID3v2 tag: a comment of three hexadecimal words is a gapless claim, anything else is reported.
public class Id3v2ItunesGaplessTests
{
    private static byte[] Syncsafe(int value) => [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];

    private static Report Analyze(string text)
    {
        byte[] content = [.. Encoding.Latin1.GetBytes("\0eng"), .. Encoding.Latin1.GetBytes("iTunSMPB"), 0, .. Encoding.Latin1.GetBytes(text)];
        byte[] frame = [.. "COMM"u8.ToArray(), .. Syncsafe(content.Length), 0, 0, .. content];
        byte[] tag = [.. "ID3"u8.ToArray(), 4, 0, 0, .. Syncsafe(frame.Length), .. frame];
        byte[] audio = [.. Enumerable.Repeat<byte[]>([0xFF, 0xFB, 0x10, 0x00, 0x00, 0x00, 0x01, 0x90, .. new byte[96]], 8).SelectMany(b => b)];
        return Analyzer.CreateDefault().Analyze("test.mp3", new MemoryStream([.. tag, .. audio]));
    }

    private static Node Gapless(Report report)
    {
        Node region = Assert.Single(report.Root.Children, c => c.Name == "MPEG Audio");
        return Assert.Single(Assert.Single(region.Children, c => c.Name == "Statistics").Children, c => c.Name == "Gapless");
    }

    [Fact]
    public void ThreeHexadecimalWordsAreTheClaim()
    {
        Report report = Analyze(" 00000000 00000240 000001C0 0000000000003200 00000000");

        Node gapless = Gapless(report);
        Assert.Equal("576 samples", gapless.Children.Single(c => c.Name == "Encoder Delay (iTunSMPB)").Value?.ToString());
        Assert.Equal("448 samples", gapless.Children.Single(c => c.Name == "Encoder Padding (iTunSMPB)").Value?.ToString());
        Assert.DoesNotContain(report.Findings, f => f.Code == "id3v2.itunsmpb-invalid");
    }

    [Theory]
    [InlineData(" 00000000 zzzzzzzz 000001C0 0000000000003200")]
    [InlineData(" 00000000 00000240 000001C0")]
    [InlineData(" 00000000 00000240 000001C0 FFFFFFFFFFFFFFFF")]
    [InlineData(" 00000000 00000240 000001C0 7FFFFFFFFFFFFFFF")]
    [InlineData(" 00000000 00000240 000001C0 00000000000000003200")]
    public void AnythingElseIsNoClaimAndIsReported(string text)
    {
        Report report = Analyze(text);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "id3v2.itunsmpb-invalid");
        Assert.NotNull(finding.Path);
        Node region = Assert.Single(report.Root.Children, c => c.Name == "MPEG Audio");
        Assert.DoesNotContain(Assert.Single(region.Children, c => c.Name == "Statistics").Children, c => c.Name == "Gapless");
    }
}
