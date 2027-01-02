using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Mp4;

public class Mp4ChannelLayoutBoxTests
{
    // ISO/IEC 14496-12 12.2.4: with a channel order other than 0 the configuration's list does not say which channel comes when.
    [Fact]
    public void ALayoutInTheCodecsOwnOrderIsNotGivenToPcm()
    {
        Report report = Analyzer.CreateDefault().Analyze("order.mp4", File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "mp4", "chnl-v1-codec-order-pcm.m4a")));

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(6, stream.Channels);
        Assert.Null(stream.ChannelLayout);
    }
}
