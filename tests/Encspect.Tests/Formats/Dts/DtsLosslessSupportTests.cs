using Encspect.Formats.Dts;

namespace Encspect.Tests.Formats.Dts;

// The refusals of XllSupport in their order (docs/design/dts-xll-decoding.md, "What step 1 refuses"); the fixtures cover some of them end to end.
public class DtsLosslessSupportTests
{
    // A secondary set unless primary; its speakers are its own where first names the first of them.
    private static XllSetFacts Set(int channels = 2, int resolution = 24, int storage = 24, int rate = 48000, int first = 0, bool primary = false) =>
        new(channels, resolution, storage, rate, 1, ((1u << channels) - 1) << first, true, primary) { Residual = uint.MaxValue, HasRoleFlags = true };

    private static XllSetFacts Primary(int channels = 2, int first = 0) => Set(channels, first: first, primary: true);

    private static string? Refusal(int version = 1, int delay = 0, params XllSetFacts[] sets) => XllSupport.Refusal(version, sets.Length, sets, delay);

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
        Assert.Contains("lossy core", Refusal(sets: [Primary() with { Residual = 1 }]), StringComparison.Ordinal);
        Assert.Contains("embedded downmix", Refusal(sets: [Primary(), Set(first: 2) with { IsDownmixEmbedded = true }]), StringComparison.Ordinal);
        Assert.Contains("more than one", Refusal(sets: [Primary(), Primary(first: 2)]), StringComparison.Ordinal);
        Assert.Contains("first channel set is not", Refusal(sets: [Set(), Set(first: 2)]), StringComparison.Ordinal);
        Assert.Contains("not hierarchical", Refusal(sets: [Primary(), Set(first: 2) with { IsHierarchical = false }]), StringComparison.Ordinal);
        Assert.Contains("same loudspeaker", Refusal(sets: [Primary(), Set(first: 1)]), StringComparison.Ordinal);
        Assert.Contains("96 kHz", Refusal(sets: [Set(rate: 192000, primary: true)]), StringComparison.Ordinal);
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
}
