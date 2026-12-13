using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// The rule that ends the withheld span after a gap (docs/design/lossy-decoders.md): a frame whose first envelope and first noise floor are coded across frequency no longer depends on the frame before.
public class SbrEnvelopeRuleTests
{
    private static int[] Slot(int envelopes = 2, int noises = 2, int envelopeTime = 0, int noiseTime = 0, int pvc = 0, int valid = 1)
    {
        int[] slot = new int[SbrRecord.FirstChannel + SbrRecord.ChannelStride];
        slot[SbrRecord.Valid] = valid;
        slot[SbrRecord.FirstChannel + SbrRecord.EnvelopeCount] = envelopes;
        slot[SbrRecord.FirstChannel + SbrRecord.NoiseCount] = noises;
        slot[SbrRecord.FirstChannel + SbrRecord.EnvelopeTime] = envelopeTime;
        slot[SbrRecord.FirstChannel + SbrRecord.NoiseTime] = noiseTime;
        slot[SbrRecord.FirstChannel + SbrRecord.IsPvc] = pvc;
        return slot;
    }

    [Fact]
    public void ACodedAcrossFrequencyFrameClears() => Assert.True(SbrElement.CodesAcrossFrequency(true, Slot(), 0, true));

    [Fact]
    public void ATimeCodedEnvelopeDoesNotClear() => Assert.False(SbrElement.CodesAcrossFrequency(true, Slot(envelopeTime: 1), 0, true));

    [Fact]
    public void ATimeCodedNoiseFloorDoesNotClear() => Assert.False(SbrElement.CodesAcrossFrequency(true, Slot(noiseTime: 1), 0, true));

    [Fact]
    public void APvcFrameCodesNoEnvelopeAndDoesNotClear()
    {
        Assert.False(SbrElement.CodesAcrossFrequency(true, Slot(pvc: 1), 0, true));
        Assert.True(SbrElement.CodesAcrossFrequency(true, Slot(pvc: 1), 0, false));
    }

    [Fact]
    public void AFrameWithoutUsableDataDoesNotClear()
    {
        Assert.False(SbrElement.CodesAcrossFrequency(true, Slot(valid: 0), 0, true));
        Assert.False(SbrElement.CodesAcrossFrequency(false, Slot(), 0, true));
        Assert.False(SbrElement.CodesAcrossFrequency(true, default, 0, true));
        Assert.False(SbrElement.CodesAcrossFrequency(true, Slot(envelopes: 0), 0, true));
        Assert.False(SbrElement.CodesAcrossFrequency(true, Slot(noises: 0), 0, true));
    }
}
