using Encspect.Formats.Dts;

namespace Encspect.Tests.Formats.Dts;

// The refusals of XllSupport in their order (docs/design/dts-xll-decoding.md, "What step 1 refuses"); the fixtures cover some of them end to end.
public class DtsLosslessSupportTests
{
    private static XllSetFacts Set(int channels = 2, int resolution = 24, int storage = 24, int rate = 48000) =>
        new(channels, resolution, storage, rate, 1, 3, true, true) { Residual = uint.MaxValue };

    private static string? Refusal(int version = 1, int delay = 0, params XllSetFacts[] sets) => XllSupport.Refusal(version, sets.Length, sets, delay);

    [Fact]
    public void AStreamOfPlainSetsIsDecoded()
    {
        Assert.Null(Refusal(sets: [Set(6), Set()]));
        Assert.Null(Refusal(sets: [Set(resolution: 20, storage: 20, rate: 96000)]));
        // An embedded downmix of the first set alone is not reversed and does not matter.
        Assert.Null(Refusal(sets: [Set() with { IsDownmixEmbedded = true }, Set()]));
    }

    [Fact]
    public void EachRefusalNamesItsReason()
    {
        Assert.Equal("its version is 2", Refusal(version: 2, sets: [Set()]));
        Assert.Contains("lossy core", Refusal(sets: [Set() with { Residual = 1 }]), StringComparison.Ordinal);
        Assert.Contains("embedded downmix", Refusal(sets: [Set(), Set() with { IsDownmixEmbedded = true }]), StringComparison.Ordinal);
        Assert.Contains("96 kHz", Refusal(sets: [Set(rate: 192000)]), StringComparison.Ordinal);
        Assert.Contains("interpolated", Refusal(sets: [Set() with { HasInterpolation = true }]), StringComparison.Ordinal);
        Assert.Contains("replacement set", Refusal(sets: [Set() with { Replacement = 1 }]), StringComparison.Ordinal);
        Assert.Contains("differ", Refusal(sets: [Set(), Set(rate: 96000)]), StringComparison.Ordinal);
        Assert.Contains("differ", Refusal(sets: [Set(), Set(resolution: 16)]), StringComparison.Ordinal);
        Assert.Contains("differ", Refusal(sets: [Set(), Set(storage: 20)]), StringComparison.Ordinal);
        Assert.Contains("mapping coefficients", Refusal(sets: [Set() with { HasMappingCoefficients = true }]), StringComparison.Ordinal);
        Assert.Contains("loudspeaker feed", Refusal(sets: [Set(6) with { IsLoudspeaker = false }]), StringComparison.Ordinal);
        Assert.Null(Refusal(sets: [Set() with { IsLoudspeaker = false }]));
        Assert.Contains("eight channels", Refusal(sets: [Set(1), Set(1), Set(1), Set(1)]), StringComparison.Ordinal);
        Assert.Contains("eight channels", Refusal(sets: [Set(8), Set(1)]), StringComparison.Ordinal);
        Assert.Contains("decoding delay", Refusal(delay: 1, sets: [Set()]), StringComparison.Ordinal);
        Assert.Equal("its samples are stored in 18 bits", Refusal(sets: [Set(resolution: 18, storage: 18)]));
    }
}
