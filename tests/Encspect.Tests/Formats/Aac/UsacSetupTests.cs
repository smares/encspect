using Encspect.Core;
using Encspect.Formats.Aac;

namespace Encspect.Tests.Formats.Aac;

public class UsacSetupTests
{
    // A core of 768 lines with SBR 8:3 takes the tables of half the output rate (ISO/IEC 14496-3 Table 4.87 gives the index): 55,426 Hz gives 27,713 Hz, the lowest
    // rate of the 32,000 Hz row, where rounding the core rate (20,784 Hz) down first gave 27,712 Hz and the 24,000 Hz row.
    [Theory]
    [InlineData(55_426, 5)]
    [InlineData(55_425, 6)]
    public void TheBandTablesOf768LinesFollowHalfTheOutputRate(int outputRate, int index)
    {
        var config = new AacConfig
        {
            ObjectType = 42,
            CoreSampleRate = outputRate,
            ChannelConfiguration = 1,
            CoreFrameLength = 768,
            UsacSampleRate = outputRate,
            UsacSbrRatio = 2,
        };
        var layout = new UsacLayout(new Node("UsacConfig", 0, 0), 2, [], []);

        Assert.Equal(index, new UsacSetup(config, layout).RateIndex);
    }
}
