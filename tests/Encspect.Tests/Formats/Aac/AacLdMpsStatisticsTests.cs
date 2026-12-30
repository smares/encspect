using Encspect.Core;
using Encspect.Formats.Aac;

namespace Encspect.Tests.Formats.Aac;

// The statistics of low delay MPEG Surround where a damaged stream has frames but no access unit that ends with one.
public class AacLdMpsStatisticsTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void StereoCodingIsShownWhereAnAccessUnitHasAFrame(long accessUnits, bool expected)
    {
        var log = new BlockLog(new StreamSetup(new AacConfig { ObjectType = 2, CoreSampleRate = 44100, ChannelConfiguration = 2, CoreFrameLength = 1024 }), new FindingCollector());
        log.Tally.Blocks = 1;
        log.Tally.LdMpsBlocks = accessUnits;
        log.Tally.LdMpsFrame(new int[UsacMps.Figures], false);
        var statistics = new Node("Coding Statistics", 0, 1);

        CodingStatistics.Add(statistics, log, null, 0, static (name, value, _, _) => new Node(name, 0, 1, value));

        Assert.Equal(expected, statistics.Children.Any(static child => child.Name == "Stereo Coding"));
    }
}
