using System.Globalization;
using Encspect.Tests.Decoding;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// A lost unit can take a change of SBR's header with it, which the units after it do not show until the next one that states it: they are left out where that header differs
// (docs/design/measured-bound.md). Each stream here is one encode's start and then another's, whose first unit is lost.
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

    private static void AssertMeasuredWithinBound(byte[] file, string name, DamageKind kind, int unit)
    {
        DamageOutcome outcome = new DamageBench(name, file, "aac").Apply(new Damage(kind, unit, 1));

        Assert.True(outcome.LargestInStep <= DamageRule.MaximumFor("aac"), string.Create(CultureInfo.InvariantCulture, $"{outcome.LargestInStep:F1} LSB off"));
    }
}
