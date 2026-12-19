using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// A unit of the linear prediction domain core whose previous core is LPD carries no lpc0: the filter its first frame starts from is the one the unit before left, which the start of a stream, a
// gap or a withheld unit lost. The samples that depend on such a frame are withheld, which includes the half frame and the overlap tail that lag into the next unit.
public class UsacLpdWithheldTests
{
    private const int Lines = 1024;

    [Theory]
    [InlineData(new[] { 3, 3, 3, 3 }, new[] { 1024, 0, 0, 0 }, 0, true, true, false)]
    [InlineData(new[] { 2, 2, 2, 2 }, new[] { 512, 0, 512, 0 }, 0, true, true, false)]
    [InlineData(new[] { 1, 1, 1, 1 }, new[] { 256, 256, 256, 256 }, 0, true, false, false)]
    [InlineData(new[] { 1, 1, 1, 1 }, new[] { 256, 256, 256, 256 }, 1, true, true, false)]
    public void TheUnitsAfterAMissingLpc0AreTaintedWhereTheirSamplesDependOnIt(int[] parts, int[] lines, int setOneMode, bool first, bool second, bool third)
    {
        var lpd = new UsacLpd(Lines, 48000);
        uint seed = 0x3039;
        var output = new float[Lines];
        var tail = new float[Lines];
        int[] slot = Slot(parts, lines, setOneMode, isFirst: false);

        lpd.Decode(slot, ref seed, false, tail, false, output);
        Assert.Equal(first, lpd.IsTainted);
        lpd.Decode(slot, ref seed, false, tail, false, output);
        Assert.Equal(second, lpd.IsTainted);
        lpd.Decode(slot, ref seed, false, tail, false, output);
        Assert.Equal(third, lpd.IsTainted);
    }

    [Fact]
    public void AUnitWithItsOwnLpc0IsNotTaintedAndAResetTaintsTheNextOneThatLacksIt()
    {
        var lpd = new UsacLpd(Lines, 48000);
        uint seed = 0x3039;
        var output = new float[Lines];
        var tail = new float[Lines];
        int[] own = Slot([3, 3, 3, 3], [1024, 0, 0, 0], 0, isFirst: true);
        int[] without = Slot([3, 3, 3, 3], [1024, 0, 0, 0], 0, isFirst: false);

        lpd.Decode(own, ref seed, false, tail, false, output);
        Assert.False(lpd.IsTainted);
        lpd.Decode(without, ref seed, false, tail, false, output);
        Assert.False(lpd.IsTainted);
        lpd.Reset();
        lpd.Decode(without, ref seed, false, tail, false, output);
        Assert.True(lpd.IsTainted);
        lpd.Reset();
        lpd.Decode(own, ref seed, false, tail, false, output);
        Assert.False(lpd.IsTainted);
    }

    // usac-lpd-tcx.m4a with the bits of every unit that say "the previous core is LPD, no forward aliasing cancellation data": a stream that starts mid-way. The first unit has no lpc0 and is
    // withheld, the second holds the first's half frame and tail and is withheld, the third decodes: 2,048 samples withheld as after a gap, none as anything else.
    [Fact]
    public void AStreamThatStartsWithoutLpc0WithholdsTheFirstTwoUnits()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "usac-lpd-tcx.m4a"));
        Assert.Equal(0, Withheld(data));
        foreach (int at in new[] { 617, 629, 641 })
        {
            Assert.Equal(0, data[at] & 0x18);
            data[at] |= 0x10;
        }

        Assert.Equal(2048, Withheld(data));
    }

    // A frame of the frequency domain core goes by between the tainted frame and a unit with its own lpc0: the taint ends with the frame (23003-3 7.16: the first frame of such a unit
    // starts from its own filter, and the overlap it takes from the frequency domain core is not the linear prediction domain's), so the unit is not withheld for it (the pack's xHE-AAC files
    // that held a stretch of 2,048 samples at 63,488 positions after a frame of the other core).
    [Fact]
    public void AFrameOfTheOtherCoreEndsTheTaintOfTheFrameBeforeIt()
    {
        var lpd = new UsacLpd(Lines, 48000);
        uint seed = 0x3039;
        var output = new float[Lines];
        var tail = new float[Lines];
        int[] own = Slot([3, 3, 3, 3], [1024, 0, 0, 0], 0, isFirst: true);
        int[] without = Slot([3, 3, 3, 3], [1024, 0, 0, 0], 0, isFirst: false);

        lpd.Decode(without, ref seed, false, tail, false, output);
        Assert.True(lpd.IsTainted);
        lpd.Decode(own, ref seed, false, tail, false, output);
        Assert.True(lpd.IsTainted);

        lpd.Reset();
        lpd.Decode(without, ref seed, false, tail, false, output);
        lpd.Skip(Lines);
        lpd.Decode(own, ref seed, false, tail, false, output);
        Assert.False(lpd.IsTainted);
    }

    // xaac-lpd-preroll-dependent.m4a: the first access unit's audio pre-roll holds two dependent units, the first of which starts from a filter that is not in the file. The pre-roll units' samples
    // are discarded, so what depends on that filter is not the first unit's: nothing is withheld (libxaac's test decoder writes the same samples, crosscheck_usac_pcm.py).
    [Fact]
    public void ThePrerollUnitsThatStartFromAnUnknownFilterWithholdNothingOfTheFirstUnit()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-lpd-preroll-dependent.m4a"));
        Assert.Equal(0, Withheld(data, "xaac-lpd-preroll-dependent.m4a"));
    }

    private static long Withheld(byte[] data, string name = "usac-lpd-tcx.m4a")
    {
        using var stream = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze(name, stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink(), Measure = new MeasureOptions() } });
        StreamInfo info = report.Streams.Single();
        Assert.Equal(info.Measurements!.WithheldSamples, info.Measurements.WithheldByReason.AfterGap);
        return info.Measurements.WithheldSamples;
    }

    private static int[] Slot(int[] parts, int[] lines, int setOneMode, bool isFirst)
    {
        var slot = new int[BlockRecord.Stride];
        for (int i = 0; i < 4; i++)
        {
            slot[BlockRecord.LpdParts + i] = parts[i];
            slot[BlockRecord.LpdLines + i] = lines[i];
        }

        slot[BlockRecord.LpdIsFirst] = isFirst ? 1 : 0;
        for (int set = 0; set < 5; set++)
        {
            slot[BlockRecord.LpcSets + (set * BlockRecord.LpcSet)] = 1;
        }

        slot[BlockRecord.LpcSets + BlockRecord.LpcSet + 1] = setOneMode;
        return slot;
    }
}
