using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// When a PVC frame (which codes no envelope) ends the wait for the SBR values after a loss. No committed fixture codes PVC, so the rule is tested on the record.
public class AacPvcSettleTests
{
    [Theory]
    [InlineData(true, 5, 0, true)]
    [InlineData(false, 5, 0, false)] // The stream was not in PVC mode before the loss.
    [InlineData(true, -1, 0, false)] // The prediction filter id is that of the frame before.
    [InlineData(true, 5, 1, false)] // The noise floor adds to that of the frame before.
    public void APvcFrameEndsTheWaitWhereItStatesAllItUses(bool wasPvc, int firstId, int noiseTime, bool expected)
    {
        int[] slot = new int[SbrRecord.FirstChannel + SbrRecord.ChannelStride];
        slot[SbrRecord.Valid] = 1;
        Span<int> frame = slot.AsSpan(SbrRecord.FirstChannel);
        frame[SbrRecord.IsPvc] = 1;
        frame[SbrRecord.PvcIds] = firstId;
        frame[SbrRecord.NoiseCount] = 1;
        frame[SbrRecord.NoiseTime] = noiseTime;

        Assert.Equal(expected, SbrElement.CodesAcrossFrequency(true, slot, 0, true, wasPvc));
    }
}
