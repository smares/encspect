using Encspect.Formats.Aac.Decoding;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// A channel pair of stereoConfigIndex 1 codes one core channel and makes two output channels: the output offsets of the elements after it differ from their core offsets.
public class UsacOutputLayoutTests
{
    [Fact]
    public void TheOutputOffsetsFollowTheOutputChannelsAndNotTheCoreChannels()
    {
        (string, int)[] elements = [("SCE", 0), ("CPE", 1), ("CPE", 1), ("LFE", 0)];
        int[] core = new int[4];
        int[] width = new int[4];
        int[] output = new int[4];
        int channels = UsacFrameDecoder.ChannelLayout(elements, core, width, output);
        Assert.Equal([0, 1, 2, 3], core);
        Assert.Equal([1, 1, 1, 1], width);
        Assert.Equal([0, 1, 3, 5], output);
        Assert.Equal(6, channels);
    }

    [Fact]
    public void AResidualPairCodesTwoCoreChannels()
    {
        int[] core = new int[2];
        int[] width = new int[2];
        int[] output = new int[2];
        Assert.Equal(4, UsacFrameDecoder.ChannelLayout([("CPE", 2), ("CPE", 0)], core, width, output));
        Assert.Equal([0, 2], core);
        Assert.Equal([0, 2], output);
    }
}

// A failed checksum leaves the unit and the dependent ones after it out of the measurements up to the next independent unit; with MPEG Surround the after-gap span follows it.
public class UsacFailSpanTests
{
    private static string Run(bool hasMps, params string[] units)
    {
        var span = new UsacFrameDecoder.FailSpan();
        return string.Concat(units.Select(u => span.Next(u[0] == 'F', u[1] == 'i', hasMps) ? "W" : "."));
    }

    [Fact]
    public void WithoutMpsTheSpanEndsWithTheNextIndependentUnit() =>
        Assert.Equal("..WWW..", Run(false, "-d", "-d", "Fd", "-d", "-i", "-d", "-d"));

    [Fact]
    public void WithMpsTheAfterGapSpanFollowsTheIndependentUnit() =>
        Assert.Equal("..WWWWWW..", Run(true, "-d", "-d", "Fd", "-d", "-i", "-d", "-d", "-d", "-d", "-d"));

    [Fact]
    public void TheSpanIsTheLeadsFourFrames() => Assert.Equal(4, UsacFrameDecoder.MpsUntrusted);
}
