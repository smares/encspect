using System.Globalization;
using System.Runtime.CompilerServices;
using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Tests.Decoding;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// A lost unit can take a change of SBR's header with it, which the units after it do not show until the next one that states it: they are left out where that header differs
// (docs/design/measured-bound.md). Each stream here is one encode's start and then another's, whose first unit is lost; a unit that failed its checksum can hide such a change too.
public class AacSettingsChangeTests
{
    [Fact]
    public void AfterALostUnitThatChangedTheHeaderNothingIsMeasuredFarOff()
    {
        byte[] first = Read("faac-2.2-he-24k-adts.aac");
        byte[] second = Read("fdkaac-he-adts.aac");

        AssertMeasuredWithinBound([.. first.AsSpan(0, FramesLength(first, 30)), .. second.AsSpan(0, FramesLength(second, 70))], "joined.aac", DamageKind.ZeroedUnit, 30);
    }

    [Fact]
    public void AfterALostPacketThatChangedTheHeaderNothingIsMeasuredFarOff()
    {
        (byte[] entry, List<byte[]> first) = DecoderWorkTests.AacCases.Mp4Units(Read("apple/apple-intel-passthru-m4a-from-fdkaac-he-adts.m4a"));
        (_, List<byte[]> second) = DecoderWorkTests.AacCases.Mp4Units(Read("apple-he-m4a-cbr-st44.m4a"));
        List<byte[]> units = [.. first.Take(40), .. second.Take(70)];

        AssertMeasuredWithinBound(LdMpsWithheldTests.MovieOf(entry, units, 2048), "joined.m4a", DamageKind.LostPacket, Math.Min(40, first.Count));
    }

    // Unit 8 changes parametric stereo's iid_mode. A flipped bit of its element's instance tag (5, 6) or of enable_ps_header (1162) hides the header, and the units after it are read with the
    // old modes until the next header.
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(1162)]
    public void AfterAFailedUnitThatHidAParametricStereoHeaderNothingIsMeasuredFarOff(int bit)
    {
        var bench = new DamageBench("windows-hev2-m4a-cbr-st44.m4a", Read("windows-hev2-m4a-cbr-st44.m4a"), "aac") { Bits = [bit] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, 8, 1));

        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }

    // The same with SBR's header: the first unit of the second encode states it, and a flipped bit of its element's instance tag hides it.
    [Fact]
    public void AfterAFailedUnitThatHidAnSbrHeaderNothingIsMeasuredFarOff()
    {
        (byte[] entry, List<byte[]> first) = DecoderWorkTests.AacCases.Mp4Units(Read("apple/apple-intel-passthru-m4a-from-fdkaac-he-adts.m4a"));
        (_, List<byte[]> second) = DecoderWorkTests.AacCases.Mp4Units(Read("apple-he-m4a-cbr-st44.m4a"));
        List<byte[]> units = [.. first.Take(40), .. second.Take(70)];
        var bench = new DamageBench("joined.m4a", LdMpsWithheldTests.MovieOf(entry, units, 2048), "aac") { Bits = [5] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, Math.Min(40, first.Count), 1));

        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }

    // A header that changes in the failed unit and changes back: the next one equals the one in force before it, and the units between are still the changed ones.
    [Theory]
    [InlineData(5)]
    [InlineData(1162)]
    public void AfterAFailedUnitAHeaderThatEqualsTheOneBeforeDoesNotShowThatNothingChanged(int bit)
    {
        (byte[] entry, List<byte[]> units) = DecoderWorkTests.AacCases.Mp4Units(Read("windows-hev2-m4a-cbr-st44.m4a"));
        List<byte[]> joined = [.. units.Take(18), units[19], units[20], units[0], .. units.Skip(4).Take(4), .. units.Skip(4).Take(4)];
        var bench = new DamageBench("joined.m4a", LdMpsWithheldTests.MovieOf(entry, joined, 2048), "aac") { Bits = [bit] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, 8, 1));

        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    public void AUnitLostWhileAFailedOneIsWaitedForKeepsTheUnitsBeforeItOut(int lost)
    {
        var bench = new DamageBench("windows-hev2-m4a-cbr-st44.m4a", Read("windows-hev2-m4a-cbr-st44.m4a"), "aac") { Bits = [5], AlsoLost = lost };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, 8, 1));

        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }

    // A unit that failed waits where a header has been stated, and not longer ago than a wait lasts.
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, true)]
    [InlineData(1, SettingsAhead.MaxUnits, false)]
    [InlineData(2, 0, true)]
    [InlineData(2, SettingsAhead.MaxUnits - 1, true)]
    [InlineData(2, SettingsAhead.MaxUnits, false)]
    public void AFailedUnitWaitsOnlyWhereAHeaderWasRestatedNotLongAgo(int statements, int unitsSince, bool isWaiting)
    {
        var ahead = new SettingsAhead();
        for (int i = 0; i < statements; i++)
        {
            ahead.Count(Headers((0, true, 5)), true);
        }

        for (int i = 0; i < unitsSince; i++)
        {
            ahead.Count(Headers((0, false, 5)), true);
        }

        // The failed unit.
        ahead.Count(Headers((0, false, 5)), false);
        ahead.Fail(Sbr);

        Assert.Equal(isWaiting, ahead.IsWaiting);
    }

    // A header stated only once before the failed unit is compared with the next statement: an equal one shows nothing, a different one that the unit may have hidden a change.
    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public void AHeaderStatedOnceIsComparedWithTheNextStatement(int startFrequency, bool isDoubted)
    {
        var ahead = new SettingsAhead();
        ahead.Note(Sbr, Headers((0, true, 5)));
        ahead.Count(Headers((0, true, 5)), true);
        ahead.Fail(Sbr);
        ahead.Hold(Waiting, []);

        Assert.True(ahead.IsWaiting);
        Assert.Equal(isDoubted, ahead.Ask(Headers((0, true, startFrequency))));
    }

    // Two elements stated their header once: the first states another, then a unit is lost before the second states its own. What was seen stays seen.
    [Fact]
    public void AHeaderThatDifferedKeepsTheUnitsBeforeALaterLossInDoubt()
    {
        var ahead = new SettingsAhead();
        ahead.Note(Sbr, Headers((0, true, 5), (1, true, 5)));
        ahead.Count(Headers((0, true, 5), (1, true, 5)), true);
        ahead.Fail(Sbr);
        ahead.Hold(Waiting, []);
        Assert.Null(ahead.Ask(Headers((0, true, 6), (1, false, 5))));
        ahead.Hold(Waiting, []);

        ahead.Lose(Sbr, []);

        Assert.Equal(..2, ahead.DoubtedAtEnd);
    }

    // Parametric stereo's header is first stated by a unit that waits after a loss, so its modes are noted nowhere: after a failed unit the next one counts as differing.
    [Fact]
    public void ModesThatOnlyAUnitThatWaitedStatedCountAsDiffering()
    {
        var ahead = new SettingsAhead();
        ahead.Note(Sbr, Headers((0, true, 5)));
        ahead.Count(Headers((0, true, 5)), true);
        ahead.Lose(Sbr, []);
        ahead.Count(WithPsHeader(Headers((0, false, 5))), true);
        ahead.Hold(Waiting, []);
        Assert.False(ahead.Ask(Headers((0, true, 5))));
        ahead.Take(true);
        ahead.Fail(Sbr);
        ahead.Hold(Waiting, []);

        Assert.True(ahead.Ask(WithPsHeader(Headers((0, true, 5)))));
    }

    // Both encoders' files: the failed unit's flipped instance tag hides parametric stereo's modes, stated once before it, and the next header states them.
    [Theory]
    [InlineData("apple-hev2-m4a-cbr-st44.m4a", 1)]
    [InlineData("sample-kit/external-winamp-aacplus-hev2-cbr32.m4a", 13)]
    public void AfterAFailedUnitThatHidTheSecondStatementOfAHeaderNothingIsMeasuredFarOff(string name, int unit)
    {
        var bench = new DamageBench(Path.GetFileName(name), Read(name), "aac") { Bits = [5] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, unit, 1));

        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }

    // A header that a stream states once is not waited for, while the other one, which recurs, is. Neither encoder writes such a stream; it is put together from its units: Nero's
    // unit 0 states both headers and units 11 to 19 SBR's alone, FDK AAC's unit 0 both and units 1 to 8 parametric stereo's alone.
    [Theory]
    [InlineData("sample-kit/external-neroaacenc-1002-hev2-cbr32.m4a", 11, 9)]
    [InlineData("fdkaac-he-v2.m4a", 1, 8)]
    public void AFailedUnitDoesNotWaitForAHeaderThatIsStatedOnce(string name, int first, int count)
    {
        (byte[] entry, List<byte[]> source) = DecoderWorkTests.AacCases.Mp4Units(Read(name));
        List<byte[]> units = [source[0], .. Enumerable.Repeat(source.Skip(first).Take(count), 80).SelectMany(x => x)];
        var bench = new DamageBench("joined.m4a", LdMpsWithheldTests.MovieOf(entry, units, 2048), "aac") { Bits = [5] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, 100, 1));

        Assert.InRange(outcome.LeftOut, 2048, 16 * 2048);
        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }

    // A wait ends after as many units as it holds, also where no header came: what the failed unit hid is measured then (docs/design/damaged-units.md, the exception). Units 9 to 16
    // state no header, so the change of unit 8's is never restated.
    [Fact]
    public void AFailedUnitsWaitEndsWithTheUnitsItHolds()
    {
        (byte[] entry, List<byte[]> source) = DecoderWorkTests.AacCases.Mp4Units(Read("windows-hev2-m4a-cbr-st44.m4a"));
        List<byte[]> units = [.. source.Take(9), .. Enumerable.Repeat(source.Skip(9).Take(8), 70).SelectMany(x => x), .. source.Skip(17).Take(15)];
        var bench = new DamageBench("joined.m4a", LdMpsWithheldTests.MovieOf(entry, units, 2048), "aac") { Bits = [5] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, 8, 1));

        Assert.InRange(outcome.LeftOut, SettingsAhead.MaxUnits * 2048, (SettingsAhead.MaxUnits + 4) * 2048);
        Assert.InRange(outcome.LargestInStep, 1000, double.MaxValue);
    }

    // The second encode states its configuration once, in the lost unit: only that the units after it do not read shows the change.
    [Fact]
    public void AfterALostConfigurationThatIsNotStatedAgainUnitsThatDoNotReadLeaveTheRestOut()
    {
        (byte[] entry, List<byte[]> first) = DecoderWorkTests.AacCases.Mp4Units(Read("xaac-drc-mono.m4a"));
        (_, List<byte[]> second) = DecoderWorkTests.AacCases.Mp4Units(Read("xaac-esbr-copy-up-mono.m4a"));

        AssertMeasuredWithinBound(LdMpsWithheldTests.MovieOf(entry, [.. first.Take(30), .. second.Take(80)], 2048), "joined.m4a", DamageKind.LostPacket, 30, "usac");
    }

    // FDK AAC's and Fraunhofer IIS's Extended HE-AAC states its configuration every 214 units (10 s): the wait lasts that long.
    [Fact]
    public void AConfigurationStatedEveryTenSecondsIsWaitedFor()
    {
        (byte[] entry, List<byte[]> first) = DecoderWorkTests.AacCases.Mp4Units(Read("xaac-drc-mono.m4a"));
        (_, List<byte[]> second) = DecoderWorkTests.AacCases.Mp4Units(Read("ezcd-iis-xhe-m4a-cbr32-st44.m4a"));

        AssertMeasuredWithinBound(LdMpsWithheldTests.MovieOf(entry, [.. first.Take(20), .. second], 2048), "joined.m4a", DamageKind.LostPacket, 20, "usac");
    }

    // A damaged unit after a loss does not read either: one alone shows nothing about the configuration.
    [Fact]
    public void OneDamagedUnitAfterALossDoesNotTakeTheRestOfTheStream()
    {
        var bench = new DamageBench("xaac-fd-mono.m4a", Read("xaac-fd-mono.m4a"), "usac") { AlsoLost = 12 };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FlippedUnit, 28, 1));

        Assert.Equal(3072, outcome.LeftOut);
    }

    [Fact]
    public void AUnitThatWaitsKeepsNoneOfItsBytes()
    {
        var ahead = new SettingsAhead();

        ahead.Hold(new DecodeFeed.Held(new MappedBytes(new byte[4_000_000], 100), "Access Unit", null, 0, false, false, false, null), []);
        DecodeFeed.Held held = Assert.Single(ahead.Take(true)).Unit;

        Assert.Equal((0, 4_000_000, 100L, 4_000_100L), (held.Frame.Length, held.ReleasedBytes, held.Frame.FileStart, held.Frame.FileEnd));
    }

    [Fact]
    public void AUnitInSeveralPlacesKeepsThemWhileItWaits()
    {
        var ahead = new SettingsAhead();
        ByteRange[] ranges = [new(100, 4), new(200, 4)];

        ahead.Hold(new DecodeFeed.Held(new MappedBytes(new byte[8], ranges), "Access Unit", null, 0, false, false, false, null), []);

        Assert.Equal(ranges, Assert.Single(ahead.Take(true)).Unit.Node?.Ranges);
    }

    // 5.1 and 7.1 have up to 12 slots of values a unit: the wait takes as many of their units as of stereo's.
    [Fact]
    public void UnitsOfManyChannelsWaitAsLongAsUnitsOfTwo()
    {
        var ahead = new SettingsAhead();
        int[] record = [.. Enumerable.Range(0, 12 * BlockRecord.Stride).Select(i => i % 10 == 0 ? (i % 17) - 8 : 0)];
        var unit = new DecodeFeed.Held(new MappedBytes(new byte[1], 0), "Access Unit", null, 0, false, false, false, null);
        for (int i = 0; i < SettingsAhead.MaxUnits - 1; i++)
        {
            ahead.Hold(unit, record);
        }

        Assert.False(ahead.IsFull);
        Assert.Equal(record, RecordPacking.Unpack(ahead.Take(true)[0].Record!));
    }

    // AAC-ELD's header can be in force from the AudioSpecificConfig alone: a lost unit may still have changed it, and the first unit after it may state the changed one.
    [Fact]
    public void AHeaderThatNoUnitStatedIsWaitedForAfterALoss()
    {
        var ahead = new SettingsAhead();
        ahead.Note(Sbr, Headers((0, false, 5)));

        ahead.Lose(Sbr, Headers((0, true, 6)));

        Assert.True(ahead.IsWaiting);
        Assert.True(ahead.Ask(Headers((0, true, 6))));
    }

    // The first unit of a stream was lost: the header in force is the one the first unit read holds, unstated.
    [Fact]
    public void AHeaderInForceAfterALostFirstUnitIsWaitedFor()
    {
        var ahead = new SettingsAhead();

        ahead.Lose(Sbr, Headers((0, false, 5)));

        Assert.True(ahead.IsWaiting);
        Assert.True(ahead.Ask(Headers((0, true, 6))));
    }

    // A unit that states the changed header and then breaks leaves it in force in the units after it, which the wait must not take for the one to compare with.
    [Fact]
    public void ASecondLossDuringTheWaitKeepsTheHeaderComparedWith()
    {
        var ahead = new SettingsAhead();
        ahead.Note(Sbr, Headers((0, true, 5)));
        ahead.Lose(Sbr, []);

        ahead.Lose(Sbr, Headers((0, false, 6)));

        Assert.True(ahead.Ask(Headers((0, true, 6))));
    }

    // Each element states its own header: one that is unchanged says nothing about the next one's.
    [Fact]
    public void TheWaitLastsUntilEveryElementHasStatedItsHeader()
    {
        var ahead = new SettingsAhead();
        ahead.Note(Sbr, Headers((0, true, 5), (1, true, 5)));
        ahead.Lose(Sbr, []);

        Assert.Null(ahead.Ask(Headers((0, true, 5), (1, false, 5))));
        Assert.True(ahead.Ask(Headers((0, false, 5), (1, true, 6))));

        ahead.Lose(Sbr, []);
        Assert.Null(ahead.Ask(Headers((1, true, 5))));
        Assert.False(ahead.Ask(Headers((0, true, 5))));
    }

    // Damaged units under the right configuration do not read either: units that read to their end after them show that it is.
    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void UnitsThatReadToTheirEndTakeTheDoubtBack(int whole, bool isDoubted)
    {
        var ahead = new SettingsAhead();
        ahead.Lose(new DecodeConfig(42, 24000, 6, 1024, true, false, null, Usac: Usac), []);
        ahead.Read(UnitReading.Broken);
        ahead.Read(UnitReading.Broken);

        for (int i = 0; i < whole; i++)
        {
            ahead.Read(UnitReading.WithoutContext);
            ahead.Read(UnitReading.Whole);
        }

        Assert.Equal(isDoubted, ahead.IsDoubtedByReading);
    }

    // Units that do not read near the end of a file say nothing about those before units that read to their end.
    [Fact]
    public void UnitsBrokenAtTheEndDoNotCostTheUnitsSinceAnEarlierLoss()
    {
        (byte[] entry, List<byte[]> units) = DecoderWorkTests.AacCases.Mp4Units(Read("xaac-fd-mono.m4a"));
        var random = new Random(1);
        random.NextBytes(units[^5]);
        random.NextBytes(units[^3]);
        var bench = new DamageBench("late.m4a", LdMpsWithheldTests.MovieOf(entry, units, 1024), "usac");

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.LostPacket, 8, 1));

        Assert.InRange(outcome.LeftOut, 1024, 8 * 1024);
    }

    private static DecodeFeed.Held Waiting => new(new MappedBytes(new byte[1], 0), "Access Unit", null, 0, false, false, false, null);

    // The values of Headers with parametric stereo's header in the first element's payload.
    private static int[] WithPsHeader(int[] record)
    {
        Span<int> slot = record.AsSpan(BlockRecord.Stride, BlockRecord.Stride);
        slot[SbrRecord.HasPs] = 1;
        slot[SbrRecord.Ps + SbrRecord.PsHasHeader] = 1;
        return record;
    }

    // Only that there is one matters to the wait.
    private static UsacSetup Usac => (UsacSetup)RuntimeHelpers.GetUninitializedObject(typeof(UsacSetup));

    private static DecodeConfig Sbr => new(39, 24000, 6, 512, true, false, null);

    // A block's values with one channel stream and an SBR payload per header: the slot of its element, whether the unit states the header, and its start frequency.
    private static int[] Headers(params (int Slot, bool States, int StartFrequency)[] headers)
    {
        var record = new int[(1 + headers.Length) * BlockRecord.Stride];
        record[BlockRecord.Slots] = 1;
        record[BlockRecord.SbrSlots] = headers.Length;
        for (int i = 0; i < headers.Length; i++)
        {
            Span<int> slot = record.AsSpan((1 + i) * BlockRecord.Stride, BlockRecord.Stride);
            slot[SbrRecord.ChannelSlot] = headers[i].Slot;
            slot[SbrRecord.HasHeader] = headers[i].States ? 1 : 0;
            slot[SbrRecord.Valid] = 1;
            slot[SbrRecord.StartFrequency] = headers[i].StartFrequency;
        }

        return record;
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));

    // The bytes of the first count ADTS frames.
    private static int FramesLength(byte[] file, int count)
    {
        int at = 0;
        for (int i = 0; i < count && at + 6 <= file.Length; i++)
        {
            at += ((file[at + 3] & 3) << 11) | (file[at + 4] << 3) | (file[at + 5] >> 5);
        }

        return Math.Min(at, file.Length);
    }

    private static void AssertMeasuredWithinBound(byte[] file, string name, DamageKind kind, int unit, string codec = "aac")
    {
        DamageOutcome outcome = new DamageBench(name, file, codec).Apply(new Damage(kind, unit, 1));

        Assert.True(outcome.LargestInStep <= DamageRule.MaximumFor(codec), string.Create(CultureInfo.InvariantCulture, $"{outcome.LargestInStep:F1} LSB off"));
    }
}
