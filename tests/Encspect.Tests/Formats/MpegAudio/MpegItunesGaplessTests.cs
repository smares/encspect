using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The iTunSMPB comment of an ID3v2 tag reaches the MPEG audio parser as a gapless claim through the host, and is shown as the LAME tag's figures are.
public class MpegItunesGaplessTests
{
    [Fact]
    public void CommentOfTheTagIsReportedAsGaplessFigures()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/itunsmpb-no-lame-tag.mp3");

        Node region = Assert.Single(report.Root.Children, c => c.Name == "MPEG Audio");
        Node gapless = Assert.Single(Assert.Single(region.Children, c => c.Name == "Statistics").Children, c => c.Name == "Gapless (iTunSMPB)");
        Assert.Equal("576 samples", gapless.Children.Single(c => c.Name == "Encoder Delay").Value?.ToString());
        Assert.Equal("448 samples", gapless.Children.Single(c => c.Name == "Encoder Padding").Value?.ToString());
        Assert.Equal("12800", gapless.Children.Single(c => c.Name == "Sample Count").Value?.ToString());
    }

    [Fact]
    public void CommentWithoutThreeHexadecimalWordsIsNoClaim()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "itunsmpb-no-lame-tag.mp3"));
        byte[] needle = Encoding.Latin1.GetBytes(" 00000000 00000240");
        int at = file.AsSpan().IndexOf(needle);
        Assert.True(at > 0);
        Encoding.Latin1.GetBytes("xxxxxxxxx").CopyTo(file, at + 1);

        Report report = Analyzer.CreateDefault().Analyze("x.mp3", new MemoryStream(file));

        Node region = Assert.Single(report.Root.Children, c => c.Name == "MPEG Audio");
        Assert.DoesNotContain(Assert.Single(region.Children, c => c.Name == "Statistics").Children, c => c.Name == "Gapless (iTunSMPB)");
    }
}
