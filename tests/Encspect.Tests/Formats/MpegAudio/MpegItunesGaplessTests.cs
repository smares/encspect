using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The iTunSMPB comment of an ID3v2 tag reaches the MPEG audio parser as a gapless claim through the host, and is shown as the LAME tag's figures are.
public class MpegItunesGaplessTests
{
    [Fact]
    public void CommentOfTheTagIsReportedAsGaplessFigures()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/layer3/itunsmpb-no-lame-tag.mp3");

        Node region = Assert.Single(report.Root.Children, c => c.Name == "MPEG Audio");
        Node gapless = Assert.Single(Assert.Single(region.Children, c => c.Name == "Statistics").Children, c => c.Name == "Gapless");
        Assert.Equal("576 samples", Fixtures.Plain(gapless.Children.Single(c => c.Name == "Encoder Delay (iTunSMPB)").Value?.ToString()));
        Assert.Equal("448 samples", Fixtures.Plain(gapless.Children.Single(c => c.Name == "Encoder Padding (iTunSMPB)").Value?.ToString()));
        Assert.Equal("12800 samples", Fixtures.Plain(gapless.Children.Single(c => c.Name == "Samples (iTunSMPB)").Value?.ToString()));
    }

    [Fact]
    public void FiguresThatAddUpToTheFramesRaiseNoWarning()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/layer3/itunsmpb-no-lame-tag.mp3");

        Assert.DoesNotContain(report.Findings, f => f.Code is "mpeg-audio.itunsmpb-total" or "mpeg-audio.gapless-disagree");
    }

    [Fact]
    public void FiguresThatDoNotAddUpToTheFramesAreAWarning()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/layer3/itunsmpb-total-mismatch.mp3");

        Assert.Single(report.Findings, f => f.Code == "mpeg-audio.itunsmpb-total");
    }

    [Fact]
    public void AMalformedCommentGivesNoFiguresAndTheTagParsersWarning()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/layer3/itunsmpb-malformed.mp3");

        Assert.Single(report.Findings, f => f.Code == "id3v2.itunsmpb-invalid");
        Node region = Assert.Single(report.Root.Children, c => c.Name == "MPEG Audio");
        Assert.DoesNotContain(Assert.Single(region.Children, c => c.Name == "Statistics").Children, c => c.Name == "Gapless");
    }

    [Fact]
    public void ALameTagAndACommentThatDifferAreBothShownWithAWarning()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/vbr/lame-itunsmpb-disagree.mp3");

        Node region = Assert.Single(report.Root.Children, c => c.Name == "MPEG Audio");
        Node gapless = Assert.Single(Assert.Single(region.Children, c => c.Name == "Statistics").Children, c => c.Name == "Gapless");
        Assert.Equal("576 samples", Fixtures.Plain(gapless.Children.Single(c => c.Name == "Encoder Delay").Value?.ToString()));
        Assert.Equal("528 samples", Fixtures.Plain(gapless.Children.Single(c => c.Name == "Encoder Delay (iTunSMPB)").Value?.ToString()));
        Assert.Single(report.Findings, f => f.Code == "mpeg-audio.gapless-disagree");
    }
}
