using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The chirp factors after a damaged unit are unknown for every noise band, also for those the header in force does not have: a later header that has more of them reads their memory.
public class AacSbrChirpBandsTests
{
    private static SbrLayout Layout(int noiseBands)
    {
        var header = new SbrHeader { StartFrequency = 5, StopFrequency = 7, FrequencyScale = 2, AlterScale = 1, NoiseBands = noiseBands };
        return new SbrLayout(Sbr.Tables(header, 48000).Tables!, 48000);
    }

    // The frames until the channel no longer says that the factors may differ: one envelope over the frame, no inverse filtering.
    private static int FramesToSettle(SbrChannel channel, SbrLayout layout)
    {
        int[] frame = new int[SbrRecord.ChannelStride];
        frame[SbrRecord.EnvelopeCount] = 1;
        frame[SbrRecord.Borders + 1] = 16;
        float[] chirp = new float[5];
        for (int n = 1; n <= 100; n++)
        {
            channel.Generate(layout, frame, chirp);
            if (!channel.IsChirpUnsettled)
            {
                return n;
            }
        }

        return int.MaxValue;
    }

    [Fact]
    public void ABandThatAHeaderBringsBackIsStillUnknown()
    {
        SbrLayout few = Layout(1);
        SbrLayout more = Layout(3);
        Assert.True(more.Noise > few.Noise);
        var channel = new SbrChannel();
        channel.ForgetChirp(true);
        int first = FramesToSettle(channel, few);

        int again = FramesToSettle(channel, more);

        Assert.InRange(first, 2, 99);
        Assert.InRange(again, 2, 99);
        Assert.Equal(1, FramesToSettle(channel, more));
    }
}
