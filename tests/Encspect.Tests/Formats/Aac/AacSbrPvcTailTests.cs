using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// A PVC frame after a PVC frame with a variable border adjusts its first time slots from what the frame before generated with its crossover; where the crossover has fallen, the bands it
// uncovers hold what an earlier frame left there, which after a loss is not what an undamaged decode holds.
public class AacSbrPvcTailTests
{
    private const int High = 9;
    private const int Low = 7;

    private static int[] Slot(int startFrequency, int varLength)
    {
        int[] slot = new int[SbrRecord.Ps];
        slot[SbrRecord.HasHeader] = SbrRecord.FullHeader;
        slot[SbrRecord.StartFrequency] = startFrequency;
        slot[SbrRecord.StopFrequency] = 9;
        slot[SbrRecord.FrequencyScale] = 2;
        slot[SbrRecord.AlterScale] = 1;
        slot[SbrRecord.NoiseBands] = 2;
        slot[SbrRecord.LimiterBands] = 2;
        slot[SbrRecord.LimiterGains] = 2;
        slot[SbrRecord.InterpolatedFrequency] = 1;
        slot[SbrRecord.SmoothingMode] = 1;
        slot[SbrRecord.PvcMode] = 1;
        slot[SbrRecord.IsUsac] = 1;
        slot[SbrRecord.Valid] = 1;
        Span<int> channel = slot.AsSpan(SbrRecord.FirstChannel);
        channel[SbrRecord.IsPvc] = 1;
        channel[SbrRecord.PatchingMode] = 1;
        channel[SbrRecord.EnvelopeCount] = 1;
        channel[SbrRecord.NoiseCount] = 1;
        channel[SbrRecord.VarLength] = varLength;
        channel[SbrRecord.SinePosition] = 31;
        channel.Slice(SbrRecord.PvcIds, 16).Fill(20);
        return slot;
    }

    private static bool[] Doubts(bool isDamaged, int varLength, params int[] startFrequencies)
    {
        var element = new SbrElement(48000, 1024, false, false, true);
        element.Configure(1);
        float[] core = new float[1024];
        bool[] doubts = new bool[startFrequencies.Length];
        for (int i = 0; i < startFrequencies.Length; i++)
        {
            if (isDamaged && i == 2)
            {
                element.ForgetChirp(false);
            }

            element.Process(core, 0, 1024, Slot(startFrequencies[i], varLength));
            doubts[i] = element.IsTailDoubtful;
        }

        return doubts;
    }

    [Fact]
    public void BandsThatAFallingCrossoverUncoversAreDoubtfulAfterADamage()
    {
        Assert.Equal([false, false, true, true, false], Doubts(true, 3, High, High, High, Low, Low));
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 0)]
    public void NothingIsDoubtfulWithoutADamageOrAVariableBorder(bool isDamaged, int varLength)
    {
        Assert.DoesNotContain(true, Doubts(isDamaged, varLength, High, High, High, Low, Low));
    }
}
