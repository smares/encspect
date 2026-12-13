using Encspect.Formats.Aac.Decoding;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// A failed checksum leaves the unit and the dependent ones after it out of the measurements up to the next independent unit; with MPEG Surround the after-gap span follows it.
public class UsacFailSpanTests
{
    private static string Run(int afterGap, params string[] units)
    {
        var span = new UsacFrameDecoder.FailSpan();
        return string.Concat(units.Select(u => span.Next(u[0] == 'F', u[1] == 'i', afterGap) ? "W" : "."));
    }

    [Fact]
    public void WithoutMpsTheSpanEndsWithTheNextIndependentUnit() =>
        Assert.Equal("..WWW..", Run(1, "-d", "-d", "Fd", "-d", "-i", "-d", "-d"));

    [Fact]
    public void WithHarmonicSbrTheUnitAfterTheIndependentOneIsLeftOutToo() =>
        Assert.Equal("..WWWW..", Run(2, "-d", "-d", "Fd", "-d", "-i", "-d", "-d", "-d"));

    [Fact]
    public void WithMpsTheAfterGapSpanFollowsTheIndependentUnit() =>
        Assert.Equal("..WWWWWW..", Run(UsacFrameDecoder.MpsUntrusted, "-d", "-d", "Fd", "-d", "-i", "-d", "-d", "-d", "-d", "-d"));

    [Fact]
    public void TheSpanIsTheLeadsFourFrames() => Assert.Equal(4, UsacFrameDecoder.MpsUntrusted);
}
