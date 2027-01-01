namespace Encspect.Formats.Dts;

// What the analyzer's decoder of the lossless extension can decode, and why not (docs/design/dts-xll-decoding.md, "What step 1 refuses"): the one place that says so.
internal static class XllSupport
{
    public const int MaxSets = 3;
    public const int MaxChannels = 8;
    public const int MaxSampleRate = 96000;

    // The reason a frame with this version, these channel sets of the common header's count and this decoding delay cannot be decoded, the first that holds, as a clause
    // without a full stop; null where it can. Sets holds those that were read, which may be fewer than commonSets.
    public static string? Refusal(int version, int commonSets, IReadOnlyList<XllSetFacts> sets, int delay)
    {
        if (version > 1)
        {
            return $"its version is {version}";
        }

        if (sets.Any(s => (s.Residual & ((1u << s.Channels) - 1)) != (1u << s.Channels) - 1))
        {
            return "its channels are coded against the lossy core, whose exact integers the analyzer does not have";
        }

        if (sets.Skip(1).Any(s => s.IsDownmixEmbedded))
        {
            return "a channel set carries an embedded downmix";
        }

        if (sets.Skip(1).Any(s => s.HasRoleFlags && s.IsPrimary))
        {
            return "more than one of its channel sets is a primary set";
        }

        if (sets.Count > 0 && sets[0] is { HasRoleFlags: true, IsPrimary: false })
        {
            return "its first channel set is not a primary set";
        }

        if (commonSets > 1 && sets.Any(s => !s.IsHierarchical))
        {
            return "it has several channel sets and one of them is not hierarchical";
        }

        // A loudspeaker feed without a mask would take its speakers from the asset's; FFmpeg gives no sample of such a set.
        if (sets.Any(s => s.IsLoudspeaker && !s.HasChannelMask))
        {
            return "a channel set has no channel mask";
        }

        uint named = 0;
        foreach (XllSetFacts set in sets.Where(s => s.HasChannelMask))
        {
            if ((named & set.ChannelMask) != 0)
            {
                return "two of its channel sets name the same loudspeaker";
            }

            named |= set.ChannelMask;
        }

        if (sets.Any(s => s.SampleRate > MaxSampleRate || s.HasInterpolation))
        {
            return "its sampling frequency is above 96 kHz or interpolated";
        }

        if (sets.Any(s => s.Replacement > 0))
        {
            return "a channel set belongs to a replacement set";
        }

        if (sets.Any(s => s.SampleRate != sets[0].SampleRate || s.Resolution != sets[0].Resolution || s.StorageWidth != sets[0].StorageWidth))
        {
            return "its channel sets differ in sampling frequency, resolution or storage width";
        }

        if (sets.Any(s => s.HasMappingCoefficients || (!s.IsLoudspeaker && (commonSets != 1 || s.Channels != 2))))
        {
            return "a channel set is no loudspeaker feed or has mapping coefficients";
        }

        if (commonSets > MaxSets || sets.Any(s => s.Channels > MaxChannels) || sets.Sum(s => s.Channels) > MaxChannels)
        {
            return "it has more than three channel sets or more than eight channels";
        }

        if (delay > 0)
        {
            return "its lossless frames have a decoding delay";
        }

        // 24 bits and below; FFmpeg decodes the widths of 16, 20 and 24, and no run has checked another.
        return sets.FirstOrDefault(s => s.StorageWidth is not (16 or 20 or 24)) is { } wide ? $"its samples are stored in {wide.StorageWidth} bits" : null;
    }
}
