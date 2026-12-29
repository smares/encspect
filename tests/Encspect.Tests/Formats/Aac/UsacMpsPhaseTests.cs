using System.Globalization;
using System.Reflection;
using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;
using Encspect.Tests.Decoding;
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

    // After a loss the resolution the added set takes is not known to be the stream's until a coded set has been read: a frame without phase data takes it from before the loss.
    [Fact]
    public void TheSetAddedAfterALossWithoutACodedSetHasAnUnknownResolution()
    {
        UsacMpsDecoder decoder = Decoder();
        decoder.Distrust();
        Set(decoder, "_sets", 1);
        Field<int[]>(decoder, "_paramSlots")[0] = 15;

        Call(decoder, "MapKind", Ipd, true);

        Assert.True(Field<bool[]>(decoder, "_isCoarseUnknown")[1]);
    }

    // One frame of one set of 32 slots, smoothing on, with the given inter-channel phase difference in degrees.
    private static void Smoothed(UsacMpsDecoder decoder, float degrees)
    {
        Set(decoder, "_phaseCoding", 1);
        Set(decoder, "_opdSmoothing", 1);
        Set(decoder, "_sets", 1);
        Field<int[]>(decoder, "_slotDiff")[0] = 32;
        Array.Fill(Field<float[]>(decoder, "_phaseLeft"), degrees * MathF.PI / 180);
        Array.Clear(Field<float[]>(decoder, "_phaseRight"));
        Call(decoder, "SmoothPhases");
    }

    // Without a loss nothing is followed.
    [Fact]
    public void WithoutALossNothingIsFollowed()
    {
        UsacMpsDecoder decoder = Decoder();
        Smoothed(decoder, 48);
        Assert.Null(Field<object?>(decoder, "_trials"));
        Assert.False(decoder.PhasesDiffer);
    }

    // A decoder that has lost a unit and then holds its input, until no decode of the stream could differ.
    private static (UsacMpsDecoder Decoder, int Frames) Held(int coarse, bool unknown)
    {
        UsacMpsDecoder decoder = Decoder();
        decoder.Distrust();
        Field<bool[]>(decoder, "_isCoarseUnknown")[0] = unknown;
        Field<int[][]>(decoder, "_setCoarse")[Ipd][0] = coarse;
        int frames = 0;
        do
        {
            Smoothed(decoder, 0);
            frames++;
        }
        while (decoder.PhasesDiffer && frames < 200);

        return (decoder, frames);
    }

    [Fact]
    public void TheLostPhasesLastUntilTheyHaveDecayed()
    {
        // 0.75 to the 36th power is the first below 1/32,768, after the first frame's restarts.
        Assert.InRange(Held(1, false).Frames, 30, 60);
    }

    // Once the stream's smoothed phases are the decoder's, a step under the threshold keeps them so, and one over it restarts both; a step between the two thresholds does where the
    // resolution is known and not where it is not.
    [Theory]
    [InlineData(1, false, 45, false)]
    [InlineData(1, true, 45, true)]
    [InlineData(0, false, 45, false)]
    [InlineData(1, false, 120, false)]
    public void AStepAfterTheSpanShowsWhereTheThresholdCouldGoEitherWay(int coarse, bool unknown, float step, bool differs)
    {
        (UsacMpsDecoder decoder, _) = Held(coarse, false);
        Field<bool[]>(decoder, "_isCoarseUnknown")[0] = unknown;

        Smoothed(decoder, step);

        Assert.Equal(differs, decoder.PhasesDiffer);
    }

    // A loss in a stream long enough to be measured again after the span, whose phases are smoothed wrongly far past the lost phases' own decay. The units are the fixture's, units
    // 43 to 64 repeated eight times, their MPEG Surround data replaced by one set at the frame's end: default level differences and correlations, smoothing on, and one coarse
    // inter-channel phase difference for all bands (PCM), in steps of 45 degrees as PhaseSteps lists per unit. A model of the smoothing picked the steps so that the decoder's
    // smoothed phases after losing unit 64 restart at other units than the undamaged decode's.
    [Fact]
    public void WhatIsMeasuredAfterALostUnitIsTheUndamagedDecodeWhereTheSmoothingRestartsDiffer()
    {
        var bench = new DamageBench("phases.m4a", PhaseStream(), "usac");

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.LostPacket, 64, 1));

        Assert.True(outcome.LargestInStep <= DamageRule.MaximumFor("usac"), string.Create(CultureInfo.InvariantCulture, $"{outcome.LargestInStep:F1} LSB off"));
        Assert.InRange(outcome.Uncompared, 0, MeasuredBoundTests.MaximumUncompared);
        // Measured again after the span.
        Assert.InRange(outcome.LeftOut, 1, bench.Samples / 2);
    }

    private const string PhaseSteps =
        "00000000777677777700011111110111100766666665555445544334565555567001112222111110" +
        "00701122332210012333444555544443333345444445566667707770100000077667667777777777" +
        "77655433333444333455445554455555544333333222222222210777007766777776666666665544" +
        "4";

    private static byte[] PhaseStream()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xhe-fdk-lead-24k.m4a"));
        var fields = new List<Node>();
        void Walk(Node node)
        {
            if (node.BitOffset is not null)
            {
                fields.Add(node);
            }

            foreach (Node child in node.Children)
            {
                Walk(child);
            }
        }

        Walk(Analyzer.CreateDefault().Analyze("x.m4a", new MemoryStream(file)).Root);
        (byte[] entry, List<byte[]> units) = DecoderWorkTests.AacCases.Mp4Units(file);
        byte[][] first = [.. units];
        for (int k = 0; k < 8; k++)
        {
            units.AddRange(first[43..]);
        }

        for (int i = 1; i < units.Count; i++)
        {
            long start = file.AsSpan().IndexOf(units[i]) * 8L;
            var inUnit = fields.Where(n => n.Offset * 8 >= start && n.Offset * 8 < start + (units[i].Length * 8L)).ToList();
            Node data = inUnit.Single(n => n.Name == "MPEG Surround Data");
            int from = (int)((data.Offset * 8) + data.BitOffset!.Value - start);
            int to = (int)(inUnit.Max(n => (n.Offset * 8) + n.BitOffset!.Value + n.BitLength!.Value) - start);
            string bits = string.Concat(units[i].Select(b => Convert.ToString(b, 2).PadLeft(8, '0')));

            // One set at the frame's end; where the unit is not independent, the frame says so for itself; CLD and ICC default; phase coding, smoothing on, one coded value.
            string frame = "0000" + (bits[0] == '0' ? "0" : "") + "00001" + "1" + "11" + "01111" + Convert.ToString(PhaseSteps[i] - '0', 2).PadLeft(3, '0') + "000";

            string unitBits = bits[..from] + frame + bits[(from + data.BitLength!.Value)..to];
            unitBits = unitBits.PadRight((unitBits.Length + 7) / 8 * 8, '0');
            units[i] = [.. Enumerable.Range(0, unitBits.Length / 8).Select(k => Convert.ToByte(unitBits.Substring(8 * k, 8), 2))];
        }

        return LdMpsWithheldTests.MovieOf(entry, units, 2048);
    }
}
