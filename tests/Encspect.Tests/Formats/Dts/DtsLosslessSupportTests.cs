using Encspect.Formats.Dts;

namespace Encspect.Tests.Formats.Dts;

// The refusals of XllSupport in their order (docs/design/dts-xll-decoding.md, "What step 1 refuses"); the fixtures cover some of them end to end.
public class DtsLosslessSupportTests
{
    // A secondary set unless primary; its speakers are its own where first names the first of them.
    private static XllSetFacts Set(int channels = 2, int resolution = 24, int storage = 24, int rate = 48000, int first = 0, bool primary = false) =>
        new(channels, resolution, storage, rate, 1, ((1u << channels) - 1) << first, true, primary) { Residual = uint.MaxValue, HasRoleFlags = true };

    private static XllSetFacts Primary(int channels = 2, int first = 0) => Set(channels, first: first, primary: true);

    private static string? Refusal(int version = 1, int delay = 0, params XllSetFacts[] sets) => XllSupport.Refusal(version, sets.Length, sets, delay, null);

    // A 48 kHz 5.1 core, and a 5.1 set whose channels are all coded against it.
    private static XllCoreFacts Core(int amode = 9, bool sumDifference = false, int lff = 2, string? extension = null) => new(amode, sumDifference, lff, extension, 48000);

    private static XllSetFacts Residual(int rate = 48000) => Set(6, rate: rate, primary: true) with { Residual = 0, ChannelMask = 0x3F };

    private static string? CoreRefusal(XllCoreFacts core, XllSetFacts? set = null) => XllSupport.Refusal(1, 1, [set ?? Residual()], 0, core);

    [Fact]
    public void AStreamOfPlainSetsIsDecoded()
    {
        Assert.Null(Refusal(sets: [Primary(6), Set(first: 6)]));
        Assert.Null(Refusal(sets: [Set(resolution: 20, storage: 20, rate: 96000, primary: true)]));
        // An embedded downmix of the first set alone is not reversed and does not matter.
        Assert.Null(Refusal(sets: [Primary() with { IsDownmixEmbedded = true }, Set(first: 2)]));
        // A set alone need not be hierarchical.
        Assert.Null(Refusal(sets: [Primary() with { IsHierarchical = false }]));
    }

    [Fact]
    public void EachRefusalNamesItsReason()
    {
        Assert.Equal("its version is 2", Refusal(version: 2, sets: [Primary()]));
        Assert.Contains("does not have", Refusal(sets: [Primary() with { Residual = 1 }]), StringComparison.Ordinal);
        Assert.Contains("embedded downmix", Refusal(sets: [Primary(), Set(first: 2) with { IsDownmixEmbedded = true }]), StringComparison.Ordinal);
        Assert.Contains("more than one", Refusal(sets: [Primary(), Primary(first: 2)]), StringComparison.Ordinal);
        Assert.Contains("first channel set is not", Refusal(sets: [Set(), Set(first: 2)]), StringComparison.Ordinal);
        Assert.Contains("not hierarchical", Refusal(sets: [Primary(), Set(first: 2) with { IsHierarchical = false }]), StringComparison.Ordinal);
        Assert.Contains("same loudspeaker", Refusal(sets: [Primary(), Set(first: 1)]), StringComparison.Ordinal);
        Assert.Contains("192 kHz", Refusal(sets: [Set(rate: 192000, primary: true)]), StringComparison.Ordinal);
        Assert.Contains("interpolated", Refusal(sets: [Primary() with { HasInterpolation = true }]), StringComparison.Ordinal);
        Assert.Contains("replacement set", Refusal(sets: [Primary() with { Replacement = 1 }]), StringComparison.Ordinal);
        Assert.Contains("differ", Refusal(sets: [Primary(), Set(rate: 96000, first: 2)]), StringComparison.Ordinal);
        Assert.Contains("differ", Refusal(sets: [Primary(), Set(resolution: 16, first: 2)]), StringComparison.Ordinal);
        Assert.Contains("differ", Refusal(sets: [Primary(), Set(storage: 20, first: 2)]), StringComparison.Ordinal);
        Assert.Contains("mapping coefficients", Refusal(sets: [Primary() with { HasMappingCoefficients = true }]), StringComparison.Ordinal);
        Assert.Contains("loudspeaker feed", Refusal(sets: [Primary(6) with { IsLoudspeaker = false }]), StringComparison.Ordinal);
        Assert.Null(Refusal(sets: [Primary() with { IsLoudspeaker = false }]));
        Assert.Contains("eight channels", Refusal(sets: [Primary(1), Set(1, first: 1), Set(1, first: 2), Set(1, first: 3)]), StringComparison.Ordinal);
        Assert.Contains("eight channels", Refusal(sets: [Primary(8), Set(1, first: 8)]), StringComparison.Ordinal);
        Assert.Contains("decoding delay", Refusal(delay: 1, sets: [Primary()]), StringComparison.Ordinal);
        Assert.Equal("its samples are stored in 18 bits", Refusal(sets: [Set(resolution: 18, storage: 18, primary: true)]));
    }

    // Channels coded against the core (docs/design/dts-xll-core.md, "What is refused").
    [Fact]
    public void ChannelsCodedAgainstTheCoreNeedACoreThatIsDecoded()
    {
        Assert.Null(CoreRefusal(Core()));
        Assert.Null(CoreRefusal(Core(), Residual(rate: 96000)));
        Assert.Contains("arrangement", CoreRefusal(Core(amode: 10)), StringComparison.Ordinal);
        Assert.Contains("sum and difference", CoreRefusal(Core(amode: 3)), StringComparison.Ordinal);
        Assert.Contains("sum and difference", CoreRefusal(Core(sumDifference: true)), StringComparison.Ordinal);
        Assert.Contains("extension (XCh)", CoreRefusal(Core(extension: "XCh")), StringComparison.Ordinal);
        Assert.Contains("twice", CoreRefusal(Core(), Residual(rate: 44100)), StringComparison.Ordinal);
        Assert.Contains("decimated by 128", CoreRefusal(Core(lff: 1)), StringComparison.Ordinal);
        Assert.Contains("does not exist", CoreRefusal(Core(lff: 0)), StringComparison.Ordinal);
        Assert.Contains("does not exist", CoreRefusal(Core(amode: 2)), StringComparison.Ordinal);
    }

    // Two channels that would take one core channel, and three sets of which only one later one carries a downmix, are refused.
    [Fact]
    public void ACoreChannelIsTakenOnceAndALoneDownmixOfThreeSetsIsRefused()
    {
        XllSetFacts sides = Set(2, primary: true) with { Residual = 0, ChannelMask = (1u << 3) | (1u << 9) };

        Assert.Contains("does not exist", CoreRefusal(Core(), sides), StringComparison.Ordinal);
        Assert.Contains("only one of its two later", Refusal(sets: [Primary(), Set(first: 2) with { IsDownmixEmbedded = true }, Set(first: 4)]), StringComparison.Ordinal);
    }

    // A scale of the downmix below index 40 has no entry in InvDmixTable (C.9).
    [Fact]
    public void ADownmixScaleWithoutAReciprocalIsRefused()
    {
        XllSetFacts second = Set(1, first: 2) with { IsDownmixEmbedded = true, DownmixCodes = [0x100 | 40, 0, 0x100 | 40, 0] };

        Assert.Contains("no reciprocal", Refusal(sets: [Primary(), second]), StringComparison.Ordinal);
    }

    // The core a session starts with serves a later frame only at the same sampling frequency and with the same channels; an LFE channel decimated by 128 is not
    // reconstructed.
    [Fact]
    public void TheSessionsCoreServesOnlyTheSameCore()
    {
        XllCoreShape mine = XllSupport.CoreShape(Core(), [Residual()])!;

        Assert.True(XllSupport.Fits(mine, Core(), [Residual()]));
        Assert.False(XllSupport.Fits(mine, Core(), [Residual(96000)]));
        Assert.False(XllSupport.Fits(mine, Core(amode: 2), [Residual() with { Residual = 0x3C }]));
        Assert.True(mine.HasLfe);
        Assert.False(XllSupport.CoreShape(Core(lff: 1), [Residual()])!.HasLfe);
    }

    // The center surround is XCh's channel behind the core's primary ones: the LFE channel moves behind it, and a set that codes it as it is does not use it.
    [Fact]
    public void TheCenterSurroundIsACoreChannelOfItsOwn()
    {
        XllCoreFacts core = Core() with { HasCenterSurround = true };
        XllSetFacts six = Set(7, primary: true) with { Residual = 0, ChannelMask = 0x7F };

        Assert.Null(CoreRefusal(core, six));
        Assert.Equal([0, 1, 2, 3, 4, 6, 5], XllSupport.CoreChannels(core, [six])!);
        Assert.True(XllSupport.UsesCenter(core, [six]));
        Assert.False(XllSupport.UsesCenter(core, [six with { Residual = 1u << 6 }]));
        Assert.Contains("decimated by 128", CoreRefusal(core with { Lff = 1 }, six), StringComparison.Ordinal);
        // Only the channel coded against the LFE channel meets that, not the one coded against the center surround.
        Assert.Null(CoreRefusal(core with { Lff = 1 }, six with { Residual = 1u << 5 }));
    }
}
