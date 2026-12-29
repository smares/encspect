using System.Reflection;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// The smoothed phases of the MPEG Surround 2-1-2 upmix (ISO/IEC 23003-3 7.11.2.3): the threshold that switches their smoothing off, and how long a loss stays in them.
public class UsacMpsPhaseTests
{
    private const int Ipd = 2;

    private static UsacMpsDecoder Decoder() => new(new UsacMpsConfig(3, false, true, null, 0, 0, 0, 0, 0, false), false, 32);

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    private static void Set(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);

    private static void Call(object target, string name, params object[] arguments) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, arguments);

    // The threshold follows the resolution of the data each parameter set's values come from, not a data set of the same number: a kept or interpolated set has the earlier data's,
    // and the set added at the frame's end has the last one's. Each frame codes one data set (number 0) in coarse steps; data set 1 is never written.
    [Theory]
    [InlineData(new[] { 1, 3 }, false)]
    [InlineData(new[] { 3, 1 }, false)]
    [InlineData(new[] { 3, 2 }, false)]
    [InlineData(new[] { 1, 3 }, true)]
    [InlineData(new[] { 3 }, true)]
    public void TheThresholdFollowsTheDataOfEachParameterSet(int[] modes, bool extended)
    {
        UsacMpsDecoder decoder = Decoder();
        Set(decoder, "_sets", modes.Length);
        int[] slots = Field<int[]>(decoder, "_paramSlots");
        for (int i = 0; i < modes.Length; i++)
        {
            Field<int[][]>(decoder, "_modes")[Ipd][i] = modes[i];
            slots[i] = (8 * (i + 1)) - 1;
        }

        Field<int[][]>(decoder, "_setCoarse")[Ipd][0] = 1;
        Field<int[]>(decoder, "_coarsePrevious")[Ipd] = 1;
        Call(decoder, "MapKind", Ipd, extended);
        Assert.All(Field<bool[]>(decoder, "_isIpdCoarse").Take(modes.Length + (extended ? 1 : 0)), Assert.True);
    }

    // After a loss the smoothed phases hold what was lost, and each set that smooths leaves 1 - slots/128 of it: the output stays untrusted until less than 1/32,768 is left.
    [Fact]
    public void TheLostSmoothedPhasesKeepTheSpanUntilTheyHaveDecayed()
    {
        UsacMpsDecoder decoder = Decoder();
        Set(decoder, "_phaseCoding", 1);
        object trust = default(MpsTrust);
        typeof(MpsTrust).GetMethod("Lose")!.Invoke(trust, [decoder]);
        Set(trust, "_isParameterLost", false);
        Set(trust, "_slots", 0);
        Set(trust, "_after", 0);
        Set(decoder, "_isSmoothingUnknown", false);
        Array.Clear(Field<float[]>(decoder, "_smoothingResidue"));
        Set(decoder, "_opdSmoothing", 1);
        Set(decoder, "_sets", 1);
        Field<int[]>(decoder, "_slotDiff")[0] = 32;

        int frames = 0;
        do
        {
            Call(decoder, "SmoothPhases");
            frames++;
        }
        while ((bool)typeof(MpsTrust).GetMethod("Step")!.Invoke(trust, [32, decoder, false])! && frames < 100);

        // 0.75 to the 36th power is the first below 1/32,768.
        Assert.Equal(37, frames);
    }
}
