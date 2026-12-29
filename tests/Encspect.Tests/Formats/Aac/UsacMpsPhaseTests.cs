using System.Reflection;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// The smoothed phases of the MPEG Surround 2-1-2 upmix (ISO/IEC 23003-3 7.11.2.3): the resolution their smoothing's threshold is chosen by, and how a loss stays in them.
public class UsacMpsPhaseTests
{
    private const int Ipd = 2;
    private const int Q27 = 1 << 27;

    private static UsacMpsDecoder Decoder() => new(new UsacMpsConfig(3, false, true, null, 0, 0, 0, 0, 0, false), false, 32);

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    private static void Set(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);

    private static void Call(object target, string name, params object[] arguments) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, arguments);

    // The threshold is read by the parameter set's number. A set added at the frame's end writes the last one's resolution there (what FDK AAC's output shows); a frame whose last set
    // ends the frame adds none and leaves the entry.
    [Theory]
    [InlineData(1, true, 0, 1)]
    [InlineData(0, true, 1, 0)]
    [InlineData(1, false, 0, 0)]
    [InlineData(0, false, 1, 1)]
    public void TheSetAddedAtTheFramesEndTakesTheLastOnesResolution(int coarse, bool extended, int before, int after)
    {
        UsacMpsDecoder decoder = Decoder();
        Set(decoder, "_sets", 1);
        Field<int[]>(decoder, "_paramSlots")[0] = extended ? 15 : 31;
        Field<int[][]>(decoder, "_modes")[Ipd][0] = 3;
        Field<int[][]>(decoder, "_setCoarse")[Ipd][0] = coarse;
        Field<int[][]>(decoder, "_setCoarse")[Ipd][1] = before;

        Call(decoder, "MapKind", Ipd, extended);

        Assert.Equal(after, Field<int[][]>(decoder, "_setCoarse")[Ipd][1]);
    }

    // One set of 32 slots, smoothing on, whose phase difference leaves 36 degrees after the step: between the two thresholds.
    private static void Smoothed(UsacMpsDecoder decoder)
    {
        Set(decoder, "_phaseCoding", 1);
        Set(decoder, "_opdSmoothing", 1);
        Set(decoder, "_sets", 1);
        Field<int[]>(decoder, "_slotDiff")[0] = 32;
        Array.Fill(Field<float[]>(decoder, "_phaseLeft"), 48f * MathF.PI / 180);
        Array.Clear(Field<float[]>(decoder, "_phaseRight"));
        Array.Clear(Field<int[]>(decoder, "_smoothLeft"));
        Array.Clear(Field<int[]>(decoder, "_smoothRight"));
        Call(decoder, "SmoothPhases");
    }

    // Without a loss the phases are carried once, whatever the flags hold.
    [Fact]
    public void WithoutALossThereIsNoSecondPair()
    {
        UsacMpsDecoder decoder = Decoder();
        Smoothed(decoder);
        Assert.False(Field<bool>(decoder, "_hasTwin"));
        Assert.False(decoder.PhasesDiffer);
        Assert.All(Field<int[]>(decoder, "_twinLeft"), v => Assert.Equal(0, v));
    }

    // After a loss the resolution of a set that nothing has written since is unknown: where the two thresholds smooth differently, the output differs, also in the frame after (the upmix
    // interpolates from the set before); where the set has been written, or both thresholds give the same, it does not.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void AnUnknownResolutionShowsOnlyWhereItDecides(bool unknown, bool differs)
    {
        UsacMpsDecoder decoder = Decoder();
        decoder.Distrust();
        Field<bool[]>(decoder, "_isCoarseUnknown")[0] = unknown;
        Smoothed(decoder);
        Assert.Equal(differs, decoder.PhasesDiffer);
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
        Array.Clear(Field<bool[]>(decoder, "_isCoarseUnknown"));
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

        // 0.75 to the 37th power is the first below 1/32,768.
        Assert.Equal(37, frames);
    }
}
