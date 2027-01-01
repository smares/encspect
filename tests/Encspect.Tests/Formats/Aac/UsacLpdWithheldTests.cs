using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;
using Encspect.Tests.Decoding;

namespace Encspect.Tests.Formats.Aac;

// A unit of the linear prediction domain core whose previous core is LPD carries no lpc0: the filter its first frame starts from is the one the unit before left, which the start of a stream, a
// gap or a withheld unit lost. The samples that depend on such a frame are withheld after a gap, which includes the half frame and the overlap tail that lag into the next unit. Where decoding
// starts with such a frame, ISO/IEC 23003-3 7.13.12's stand-in filter is used: the same samples are written and left out of the measurements.
public class UsacLpdWithheldTests
{
    private const int Lines = 1024;

    // Harmonic SBR's reach, the half frame the core lags and the transposer's ringing take the ACELP frame whose gain threshold a loss left unknown into the third unit after it (585 LSB
    // measured in the second without it).
    [Theory]
    [InlineData(DamageKind.LostPacket)]
    [InlineData(DamageKind.FailedPacket)]
    internal void TheGainsSpanReachesAsFarAsTheTransposerCarriesIt(DamageKind kind)
    {
        const string name = "usac-gain-span-harmonic-sbr.m4a";
        var bench = new DamageBench(name, File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", name)), "usac");

        DamageOutcome outcome = bench.Apply(new Damage(kind, 14, 1));

        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }

    // MPEG Surround behind SBR rings on after the upmix of the unit with the unknown threshold (stereoConfigIndex 1 and 2; up to 177 LSB measured in the third unit without it). The stream is
    // put together from units of xaac-mps212-lpd, with the last ACELP gain of unit 51 raised, and in the second case the gain of the first ACELP frame of the unit after the loss too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheGainsSpanReachesAsFarAsMpegSurroundsDecorrelatorRings(bool raisesFirstFrame)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-mps212-lpd.m4a"));
        (byte[] entry, List<byte[]> source) = DecoderWorkTests.AacCases.Mp4Units(file);
        byte[] raised = [.. source[51]];
        raised[131] = 0x72;
        byte[] after = [.. source[42]];
        if (raisesFirstFrame)
        {
            (after[20], after[21]) = (0xAC, 0x80);
        }

        List<byte[]> units = [.. source.Take(51), raised, source[52], source[44], source[27], source[28], .. Enumerable.Repeat(source[13], 16), after, .. Enumerable.Repeat(source[28], 10)];
        var bench = new DamageBench("spliced.m4a", LdMpsWithheldTests.MovieOf(entry, units, 4096), "usac");

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.LostPacket, 52, 1));

        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }

    // The units from the one with the unknown gain: without SBR and at 2:1, 8:3 and 4:1 by copy-up, and with the harmonic transposer, MPEG Surround before SBR or behind it.
    [Theory]
    [InlineData(0, false, false, false, 1024, 2)]
    [InlineData(3, false, false, false, 2048, 2)]
    [InlineData(2, false, false, false, 2048, 2)]
    [InlineData(1, false, false, false, 4096, 2)]
    [InlineData(3, true, false, false, 2048, 4)]
    [InlineData(2, true, false, false, 2048, 4)]
    [InlineData(1, true, false, false, 4096, 4)]
    [InlineData(3, false, true, false, 2048, 3)]
    [InlineData(3, true, true, false, 2048, 5)]
    [InlineData(3, false, false, true, 2048, 3)]
    [InlineData(3, true, false, true, 2048, 5)]
    public void TheGainsSpanIsCountedFromTheReach(int ratioIndex, bool isHarmonic, bool isBehindMps, bool isMpsBehindSbr, int outputLines, int units) =>
        Assert.Equal(units, UsacFrameDecoder.GainUnits(ratioIndex, isHarmonic, isBehindMps, isMpsBehindSbr, outputLines));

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

    // A frame of 768 lines: three TCX20 frames, of which the first has no known filter, leave 288 samples built without it; the ACELP frame after them has lags of 140. The postfilter's window before
    // the frame reaches lag / 2 + 96 samples back, further than the lag, so the frame depends on the unknown filter and so does the unit after it.
    [Fact]
    public void ThePostfiltersReachBeforeAnAcelpFrameCountsForTheMemory()
    {
        var lpd = new UsacLpd(768, 12800);
        uint seed = 0x3039;
        var output = new float[768];
        var tail = new float[768];
        int[] slot = Slot([1, 1, 1, 0], [192, 192, 192, 0], 0, isFirst: false);
        int acelp = BlockRecord.LpdAcelp + (3 * BlockRecord.AcelpFrameInts) + 1;
        slot[acelp] = 400; // 128 + (400 - 376) / 2
        slot[acelp + BlockRecord.AcelpSubframeInts] = 32; // 132 + 32 / 4
        slot[acelp + (2 * BlockRecord.AcelpSubframeInts)] = 32;

        slot[BlockRecord.LpdBassPostfilter] = 1;
        lpd.Decode(slot, ref seed, false, tail, false, output);
        Assert.True(lpd.IsTainted);
        int[] next = Slot([3, 3, 3, 3], [768, 0, 0, 0], 0, isFirst: false);
        next[BlockRecord.LpdBassPostfilter] = 1;
        lpd.Decode(next, ref seed, true, tail, false, output);
        Assert.True(lpd.IsTainted);
    }

    // usac-lpd-tcx.m4a with the bits of every unit that say "the previous core is LPD, no forward aliasing cancellation data": a stream that starts mid-way. The first unit has no lpc0 and is
    // decoded with the stand-in filter; its half frame and tail lag into the second unit, the third rests on nothing unknown: 2,048 samples written and left out of the measurements, no gap.
    [Fact]
    public void AStreamThatStartsWithoutLpc0WritesTheFirstTwoUnitsAndLeavesThemOutOfTheMeasurements()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "usac-lpd-tcx.m4a"));
        StreamMeasurements whole = Measurements(data);
        Assert.Equal(0, whole.WithheldSamples);
        foreach (int at in new[] { 617, 629, 641 })
        {
            Assert.Equal(0, data[at] & 0x18);
            data[at] |= 0x10;
        }

        StreamMeasurements m = Measurements(data);
        Assert.Equal((2048L, 2048L, 0L), (m.WithheldSamples, m.WithheldByReason.StartUpFilter, m.WithheldByReason.AfterGap));
        Assert.Equal((2048L, 0, 0L), (m.LeadingWithheldSamples, m.Gaps, m.LostSamples));
        Assert.Equal(whole.Samples, m.Samples + 2048);
    }

    // ISO/IEC 23003-3 7.18.3.3: a decoder that is already running skips a pre-roll of an unchanged configuration, the first one the stream holds included. The file starts at unit 43, and unit 45
    // carries the first pre-roll element of what is left: nothing is rebuilt there, so nothing is withheld after a gap.
    [Theory]
    [InlineData("xaac-lpd-random-access.m4a")]
    [InlineData("xaac-switched-random-access.m4a")]
    public void TheFirstPrerollOfAStreamDoesNotRebuildARunningDecoder(string file)
    {
        byte[] data = UsacStartUpIndependenceTests.From(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", file)), 43);
        StreamMeasurements m = Measurements(data);
        Assert.Equal((0L, 0), (m.WithheldByReason.AfterGap, m.Gaps));
    }

    // ISO/IEC 23003-3 4.4.1.2, 6.1.15.2 and 7.18.3.3: a pre-roll element with another configuration re-initializes the decoder, which is a start of decoding, so 7.13.12's stand-in applies to a
    // pre-roll that starts without lpc0: the samples are written and left out of the measurements, and there is no gap. Unit 45 is the cut file's (its pre-roll units start without lpc0), with one
    // bit of the pre-roll's UsacConfig changed: of the stream ID (its value is what tells two otherwise identical configurations apart) or of the channel configuration.
    [Theory]
    [InlineData(84)]
    [InlineData(11)]
    public void AChangeOfConfigurationInMidStreamIsAStartOfDecoding(int configBit)
    {
        StreamMeasurements m = Measurements(WithConfigBitChanged(configBit));
        Assert.True(m.WithheldByReason.StartUpFilter > 0);
        Assert.Equal((0L, 0, 0L), (m.WithheldByReason.AfterGap, m.Gaps, m.LostSamples));
    }

    // 6.1.15.2: the finding follows the compared bits, and says when the stream ID is all that differs (bit 84 is one of streamIdentifier's, bit 11 one of the channel configuration's).
    [Theory]
    [InlineData(84, true)]
    [InlineData(11, false)]
    public void TheFindingSaysWhenOnlyTheStreamIdDiffers(int configBit, bool idAlone)
    {
        Finding finding = Assert.Single(Analyze(WithConfigBitChanged(configBit), "xaac-lpd-random-access.m4a").Findings, f => f.Code == "aac.usac-preroll-config-differs");
        Assert.Equal(idAlone, finding.Message.Contains("in its stream ID alone", StringComparison.Ordinal));
    }

    // Several pre-rolls with another configuration: the finding counts them all, so what it says of the stream ID alone it says of the first. Unit 45's differs in the stream ID, unit 60's in the
    // channel configuration too.
    [Fact]
    public void TheStreamIdAloneIsSaidOfTheFirstOfSeveralOnly()
    {
        byte[] real = WithConfigBitChanged(11);
        (int at, int length) = Unit(real, 45);
        byte[] data = Replaced(WithConfigBitChanged(84), 60, real.AsSpan(at, length).ToArray());

        Finding finding = Assert.Single(Analyze(data, "two.m4a").Findings, f => f.Code == "aac.usac-preroll-config-differs");
        Assert.True(finding.Count > 1);
        Assert.StartsWith($"{finding.Count} access units hold an audio pre-roll element whose UsacConfig differs from the one the stream is read with; the first, at 0x", finding.Message);
        Assert.EndsWith(", in its stream ID alone.", finding.Message);
    }

    // 6.1.15.2: the configuration extensions after the stream ID (here the loudness info) need not be compared, so no finding says the configurations differ. The decoder is still rebuilt
    // there, as libxaac, FDK AAC and FAAC 3.2's decoder do, and decoding starts again from the pre-roll's unknown filter.
    [Fact]
    public void AChangeAfterTheStreamIdRebuildsTheDecoderWithoutAFinding()
    {
        byte[] data = WithConfigBitChanged(141);

        Assert.True(Measurements(data).WithheldByReason.StartUpFilter > 0);
        Assert.DoesNotContain(Analyze(data, "xaac-lpd-random-access.m4a").Findings, f => f.Code == "aac.usac-preroll-config-differs");
    }

    // Two starts in mid-stream: unit 45 carries the cut file's pre-roll unit with another stream ID, unit 60 the same pre-roll unit unchanged, which is another configuration again. The finding
    // counts both and names the first.
    [Fact]
    public void EveryStartOfDecodingFromAnUnknownFilterIsCounted()
    {
        byte[] data = WithConfigBitChanged(84);
        (int from, int length) = Unit(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-lpd-cut-preroll.m4a")), 0);
        byte[] unit = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-lpd-cut-preroll.m4a")).AsSpan(from, length).ToArray();
        data = Replaced(data, 60, unit);

        Finding finding = Assert.Single(Analyze(data, "starts.m4a").Findings, f => f.Code == "decode.preroll-state-unknown");
        Assert.Equal(2, finding.Count);
        Assert.StartsWith("2 access units where decoding starts", finding.Message);
    }

    // The file with its access unit of the number replaced: the units (one chunk) move to a box of media data at the end, which the sample tables then point at.
    private static byte[] Replaced(byte[] file, int number, byte[] unit)
    {
        int count = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(file.AsSpan().IndexOf("stsz"u8) + 4 + 8));
        var units = new MemoryStream();
        for (int i = 0; i < count; i++)
        {
            (int at, int length) = Unit(file, i);
            units.Write(i == number ? unit : file.AsSpan(at, length));
        }

        byte[] data = new byte[file.Length + 8 + (int)units.Length];
        file.CopyTo(data, 0);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(file.Length), 8 + (int)units.Length);
        "mdat"u8.CopyTo(data.AsSpan(file.Length + 4));
        units.ToArray().CopyTo(data, file.Length + 8);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(data.AsSpan().IndexOf("stsz"u8) + 4 + 12 + (4 * number)), unit.Length);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(data.AsSpan().IndexOf("stco"u8) + 4 + 8), file.Length + 8);
        return data;
    }

    // The random access file with its unit 45 replaced by the cut file's and one bit of that pre-roll's UsacConfig, which starts at the unit's bit 35, changed.
    private static byte[] WithConfigBitChanged(int configBit)
    {
        const string file = "xaac-lpd-random-access.m4a";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", file));
        byte[] cutData = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-lpd-cut-preroll.m4a"));
        (int at, int length) = Unit(data, 45);
        (int from, int cutLength) = Unit(cutData, 0);
        Assert.Equal(length, cutLength);
        cutData.AsSpan(from, cutLength).CopyTo(data.AsSpan(at));
        int bit = 35 + configBit;
        data[at + (bit >> 3)] ^= (byte)(0x80 >> (bit & 7));
        return data;
    }

    // Where the access unit of the number starts in the file and how long it is, by its sample tables (one chunk).
    private static (int At, int Length) Unit(byte[] data, int unit)
    {
        int stsz = data.AsSpan().IndexOf("stsz"u8) + 4;
        int stco = data.AsSpan().IndexOf("stco"u8) + 4;
        int at = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(stco + 8));
        for (int i = 0; i < unit; i++)
        {
            at += BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(stsz + 12 + (4 * i)));
        }

        return (at, BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(stsz + 12 + (4 * unit))));
    }

    // The synthesis takes the stand-in too: the first frame's filter before it (of one transform frame of 1,024 lines, whose envelope gains come from it) is the linear prediction filter of
    // lpc0 = (mean vector of Table 151 + LPC4) / 2, built here from the line spectral frequencies (A(z) = (P(z) + Q(z)) / 2, 6,400 Hz = pi), apart from the decoder.
    [Fact]
    public void TheSynthesisStartsFromTheStandInFilter()
    {
        UsacLpd lpd = Decoded(mod: 3, setOneMode: 0);
        ReadOnlySpan<float> lsf = lpd.LineSpectralFrequencies;
        var p = new double[18];
        var q = new double[18];
        p[0] = p[1] = 1;
        (q[0], q[1]) = (1, -1);
        for (int i = 0; i < 16; i += 2)
        {
            Multiply(p, 0.5 * (MeanLsf[i] + lsf[(4 * 16) + i]));
            Multiply(q, 0.5 * (MeanLsf[i + 1] + lsf[(4 * 16) + i + 1]));
        }

        ReadOnlySpan<float> a = lpd.FilterBefore;
        for (int i = 0; i <= 16; i++)
        {
            Assert.Equal(0.5 * (p[i] + q[i]), a[i], 2);
        }

        static void Multiply(double[] polynomial, double frequency)
        {
            double b = -2 * Math.Cos(Math.PI * frequency / 6400);
            for (int i = polynomial.Length - 1; i > 0; i--)
            {
                polynomial[i] += (b * polynomial[i - 1]) + (i > 1 ? polynomial[i - 2] : 0);
            }
        }
    }

    // The stand-in (7.13.12) applies where the decoder starts; a reset after a gap does not use it, and the taint of its samples is not one of the start.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheStandInFilterIsOnlyUsedWhereDecodingStarts(bool isAtStart)
    {
        var lpd = new UsacLpd(Lines, 48000);
        uint seed = 0x3039;
        var output = new float[Lines];
        var tail = new float[Lines];

        lpd.Decode(Slot([3, 3, 3, 3], [1024, 0, 0, 0], 0, isFirst: false), ref seed, false, tail, false, output, isAtStart);
        Assert.True(lpd.IsTainted);
        Assert.Equal(isAtStart, lpd.IsFromStartUp);
        lpd.Reset();
        Assert.False(lpd.IsFromStartUp);
        lpd.Decode(Slot([3, 3, 3, 3], [1024, 0, 0, 0], 0, isFirst: true), ref seed, false, tail, false, output, isAtStart);
        Assert.False(lpd.IsTainted);
        Assert.False(lpd.IsFromStartUp);
    }

    // ISO/IEC 23003-3 7.13.12, checked against the clause: lpc0 is the average of the mean vector (Table 151, typed here from the page, apart from the decoder's copy) and the vector of the filter that
    // Table 150 names (mod[0] of 0 or 1: LPC1; 2: LPC2; 3: LPC4).
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    public void TheStandInFilterIsTheAverageOfTheMeanVectorAndTheFilterTable150Names(int mod, int set)
    {
        var lpd = Decoded(mod, setOneMode: 0);
        ReadOnlySpan<float> lsf = lpd.LineSpectralFrequencies;
        for (int i = 0; i < 16; i++)
        {
            Assert.Equal((MeanLsf[i] + lsf[(set * 16) + i]) / 2, lsf[i], 0.001f);
        }
    }

    // Before the inverse quantization the mean vector stands for lpc0: LPC1 in its mode 1 is the average of lpc0 and LPC2, so of the mean vector and LPC2, and lpc0 is then the average of the mean vector and that LPC1.
    [Fact]
    public void TheMeanVectorStandsForLpc0InTheInverseQuantization()
    {
        var lpd = Decoded(1, setOneMode: 1);
        ReadOnlySpan<float> lsf = lpd.LineSpectralFrequencies;
        for (int i = 0; i < 16; i++)
        {
            float first = (MeanLsf[i] + lsf[32 + i]) / 2;
            Assert.Equal(first, lsf[16 + i], 0.001f);
            Assert.Equal((MeanLsf[i] + first) / 2, lsf[i], 0.001f);
        }
    }

    private static readonly float[] MeanLsf =
    [
        394.21f, 754.45f, 1209.89f, 1580.47f, 1953.97f, 2325.80f, 2684.41f, 3038.39f, 3392.56f, 3744.71f, 4118.14f, 4483.09f, 4862.21f, 5219.69f, 5594.41f, 5945.73f,
    ];

    private static UsacLpd Decoded(int mod, int setOneMode)
    {
        var lpd = new UsacLpd(Lines, 48000);
        uint seed = 0x3039;
        int lines = mod == 3 ? 1024 : mod == 2 ? 512 : mod == 1 ? 256 : 0;
        int[] parts = [mod, mod, mod, mod];
        int[] slot = Slot(parts, [lines, mod == 1 ? lines : 0, mod is 1 or 2 ? lines : 0, mod == 1 ? lines : 0], setOneMode, isFirst: false);
        lpd.Decode(slot, ref seed, false, new float[Lines], false, new float[Lines], true);
        return lpd;
    }

    // xaac-lpd-random-access.m4a with 300 bytes in the middle of its media data overwritten: units are lost, and the units after it, which have no lpc0, are withheld after a gap as before, with nothing for the start.
    [Fact]
    public void AGapInMidStreamStillWithholdsWhatRestsOnAnUnknownFilter()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-lpd-random-access.m4a"));
        int middle = data.AsSpan().IndexOf("mdat"u8) + 4 + 4096;
        data.AsSpan(middle, 300).Fill(0xFF);

        StreamMeasurements m = Measurements(data);
        Assert.Equal(0, m.WithheldByReason.StartUpFilter);
        Assert.True(m.WithheldByReason.AfterGap >= 2048);
        Assert.Equal(1, m.Gaps);
    }

    // A frame of the frequency domain core goes by between the tainted frame and a unit with its own lpc0: the taint ends with the frame (23003-3 6.2.10.2 and 7.13.3: lpc0 is
    // transmitted when first_lpd_flag is 1, otherwise it equals the last filter of the frame before), so the unit is not withheld for it (it was, in the pack's `08_xhe_aac-stereo_32k`).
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

        // The frame of the other core that follows takes the lagged samples of a tainted frame as its first, so it is tainted; the taint ends there.
        lpd.Reset();
        lpd.Decode(without, ref seed, false, tail, false, output);
        Assert.True(lpd.Skip(Lines));
        lpd.Decode(own, ref seed, false, tail, false, output);
        Assert.False(lpd.IsTainted);
        Assert.False(lpd.Skip(Lines));
    }

    // xaac-lpd-cut-preroll.m4a: the first access unit's audio pre-roll holds copies of the two units before it, the first stating Previous Core 1, and ends with a linear prediction frame: decoding
    // starts with that frame, so the stand-in filter is used, its samples are written, those that may depend on it are left out of the measurements (six units, through the ACELP memory), and the report says why.
    // xaac-switched-cut-preroll.m4a: the pre-roll is a linear prediction unit stating Previous Core 1, a frequency domain unit and a linear prediction unit that starts from its own filter: eSBR
    // carries the first unit's samples over the next two, so one unit is left out, with no finding (cautious: another mean vector changes nothing). xaac-switched-cut-preroll-one.m4a ends with the
    // first linear prediction unit alone, so the first unit depends on the stand-in, and ACELP hands it on. The two -ends-fd- files have that unit and then a frequency domain unit as their pre-roll,
    // before a first unit of either core: the frequency domain frame ends the taint, so there is no finding and only what eSBR carries over (two units) is left out.
    [Theory]
    [InlineData("xaac-lpd-cut-preroll.m4a", 12288, true)]
    [InlineData("xaac-switched-cut-preroll.m4a", 2048, false)]
    [InlineData("xaac-switched-cut-preroll-one.m4a", 10240, true)]
    [InlineData("xaac-switched-preroll-ends-fd-lpd.m4a", 4096, false)]
    [InlineData("xaac-switched-preroll-ends-fd-fd.m4a", 4096, false)]
    public void TheFirstUnitAfterAPrerollThatStartsFromAnUnknownFilterIsWrittenAndNotMeasured(string name, long leftOut, bool hasFinding)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        Report report = Analyze(data, name);
        StreamMeasurements m = report.Streams.Single().Measurements!;
        Assert.Equal((leftOut, leftOut, 0), (m.WithheldSamples, m.WithheldByReason.StartUpFilter, m.Gaps));
        Finding? finding = report.Findings.SingleOrDefault(f => f.Code == "decode.preroll-state-unknown");
        Assert.Equal(hasFinding, finding is not null);
        if (finding is not null)
        {
            Assert.Contains("those that may depend on it are left out of the measurements (start-up filter)", finding.Message);
        }
    }

    // A pre-roll frame of the frequency domain core hands nothing on: the lagged samples a tainted linear prediction frame leaves it are in its own discarded output (the 32 kbit/s file of the pack:
    // a linear prediction frame with a carry beyond half a frame, then a frequency domain frame, and a first unit that is written).
    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, true, false)]
    [InlineData(false, false, true, false)]
    public void AFrequencyDomainPrerollFrameEndsThePrerollTaint(bool isLpd, bool kept, bool isTainted, bool expected)
    {
        Assert.Equal(expected, UsacFrameDecoder.NextPreTaint(isLpd, kept, isTainted));
    }

    // A loss before the unit that carries the audio pre-roll: the pre-roll does not give the linear prediction core's filter, memory and ACELP gain threshold back for certain, so the frames that may
    // depend on them are left out as after any gap. The figure is the samples left out; MeasuredBoundTests holds the two rules on signal.
    [Theory]
    [InlineData("xaac-lpd-random-access.m4a", 16384)]
    [InlineData("xaac-mps212-lpd.m4a", 32768)]
    public void TheCoreStateStaysUnknownBehindAPreroll(string name, long leftOut)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        DamageOutcome outcome = new DamageBench(name, data, "usac").Apply(new Damage(DamageKind.LostPacket, 44, 1));
        Assert.Equal(leftOut, outcome.LeftOut);
        Assert.True(outcome.LargestInStep <= DamageRule.MaximumLsb);
    }

    // usac-preroll-dependent.m4a: an audio pre-roll element whose first unit has usacIndependencyFlag 0 (7.18.2 asks for 1).
    [Fact]
    public void ADependentFirstPrerollUnitIsReported()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "usac-preroll-dependent.m4a"));
        using var stream = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("usac-preroll-dependent.m4a", stream, new AnalysisOptions());
        Assert.Contains(report.Findings, f => f.Code == "aac.usac-preroll-dependent");
    }

    private static Report Analyze(byte[] data, string name)
    {
        using var stream = new MemoryStream(data);
        return Analyzer.CreateDefault().Analyze(name, stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink(), Measure = new MeasureOptions() } });
    }

    private static StreamMeasurements Measurements(byte[] data) => Analyze(data, "usac.m4a").Streams.Single().Measurements!;

    internal static int[] Slot(int[] parts, int[] lines, int setOneMode, bool isFirst)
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
