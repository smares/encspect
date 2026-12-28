using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Encspect.Tests.Decoding;

namespace Encspect.Tests.Formats.Aac;

// Envelope values after a damaged unit in streams that code predictive vector coding (PVC) frames, which hold no envelope.
public class AacPvcSettleTests
{
    [Theory]
    [InlineData(20, 0, true)]
    [InlineData(-1, 0, false)]
    [InlineData(20, 1, false)]
    public void APvcFrameEndsTheWaitWhereItStatesAllItUses(int firstId, int noiseTime, bool expected)
    {
        int[] slot = new int[SbrRecord.FirstChannel + SbrRecord.ChannelStride];
        slot[SbrRecord.Valid] = 1;
        slot[SbrRecord.FirstChannel + SbrRecord.IsPvc] = 1;
        slot[SbrRecord.FirstChannel + SbrRecord.PvcIds] = firstId;
        slot[SbrRecord.FirstChannel + SbrRecord.NoiseCount] = 1;
        slot[SbrRecord.FirstChannel + SbrRecord.NoiseTime] = noiseTime;

        Assert.Equal(expected, SbrElement.CodesAcrossFrequency(true, slot, 0, true));
    }

    // Envelopes coded along time, PVC frames, then envelopes coded along time again: these add to the values from before the PVC frames, which a gap among the PVC frames leaves unknown
    // although a PVC frame states all that it uses itself.
    [Fact]
    public void AnEnvelopeCodedAlongTimeAfterPvcFramesIsWaitedOut()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "usac-sbr-pvc-switch.m4a"));
        var bench = new DamageBench("pvc.mp4", file, "usac");

        for (int unit = 1; unit < bench.Packets; unit++)
        {
            foreach (DamageKind kind in new[] { DamageKind.LostPacket, DamageKind.FailedPacket })
            {
                DamageOutcome outcome = bench.Apply(new Damage(kind, unit, unit));

                if (outcome.LargestInStep > 4)
                {
                    Assert.Fail($"{kind} {unit}: {outcome.LargestInStep} LSB, need {outcome.Need}, left {outcome.LeftOut}");
                }
            }
        }
    }
}
