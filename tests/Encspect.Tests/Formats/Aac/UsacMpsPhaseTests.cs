using System.Globalization;
using System.Reflection;
using System.Text;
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

    // Unit 7 is the only one that writes the resolution of the second entry (its one set ends in the middle of the frame, so a set is added), and from unit 30 on, long after the
    // loss's span, every frame reads that entry for its second, kept set, with a phase step between the two thresholds. The units are the fixture's, their MPEG Surround data replaced:
    // default level differences and correlations, and an inter-channel phase difference of 0 or 45 degrees.
    [Fact]
    public void WhatIsMeasuredAfterALostUnitIsTheUndamagedDecodeWhereItsPhaseResolutionIsReadLater()
    {
        var bench = new DamageBench("phases.m4a", PhaseStream(), "usac");

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.LostPacket, 7, 0));

        Assert.True(outcome.LargestInStep <= DamageRule.MaximumFor("usac"), string.Create(CultureInfo.InvariantCulture, $"{outcome.LargestInStep:F1} LSB off"));
        Assert.InRange(outcome.Uncompared, 0, MeasuredBoundTests.MaximumUncompared);
    }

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
        for (int i = 1; i < units.Count; i++)
        {
            long start = file.AsSpan().IndexOf(units[i]) * 8L;
            var inUnit = fields.Where(n => n.Offset * 8 >= start && n.Offset * 8 < start + (units[i].Length * 8L)).ToList();
            Node data = inUnit.Single(n => n.Name == "MPEG Surround Data");
            int from = (int)((data.Offset * 8) + data.BitOffset!.Value - start);
            int to = (int)(inUnit.Max(n => (n.Offset * 8) + n.BitOffset!.Value + n.BitLength!.Value) - start);
            string bits = string.Concat(units[i].Select(b => Convert.ToString(b, 2).PadLeft(8, '0')));

            // The framing: one set at the frame's end; in unit 7 one set at slot 15; from unit 30 on sets at slots 15 and 31. Then, each frame independent (stated where the unit is
            // not), CLD and ICC at their default, phase coding with smoothing, IPD coded as one coarse value for all bands (PCM) and kept in a second set, no smoothing of the
            // matrices, no transient steering.
            int sets = i >= 30 ? 2 : 1;
            var frame = new StringBuilder(i == 7 ? "100001111" : sets == 2 ? "10010111111111" : "0000");
            if (bits[0] == '0')
            {
                frame.Append('1');
            }

            frame.Append('0', 4 * sets).Append("11").Append(sets == 2 ? "1101" : "11").Append("01111").Append(i % 2 == 0 ? "000" : "001").Append('0', 2 * sets).Append('0');

            string unitBits = bits[..from] + frame + bits[(from + data.BitLength!.Value)..to];
            unitBits = unitBits.PadRight((unitBits.Length + 7) / 8 * 8, '0');
            units[i] = [.. Enumerable.Range(0, unitBits.Length / 8).Select(k => Convert.ToByte(unitBits.Substring(8 * k, 8), 2))];
        }

        return LdMpsWithheldTests.MovieOf(entry, units, 2048);
    }
}
