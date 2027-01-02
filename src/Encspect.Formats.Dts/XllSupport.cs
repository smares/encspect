namespace Encspect.Formats.Dts;

// What the analyzer's decoder of the lossless extension can decode, and why not (docs/design/dts-xll-decoding.md, "What step 1 refuses"): the one place that says so.
internal static class XllSupport
{
    public const int MaxSets = 3;
    public const int MaxChannels = 8;
    public const int MaxBandRate = 96000;

    private const int MaxArrangement = 9;
    private const int SumDifferenceArrangement = 3;

    // The reason a frame with this version, these channel sets of the common header's count and this decoding delay cannot be decoded, the first that holds, as a clause
    // without a full stop; null where it can. Sets holds those that were read, which may be fewer than commonSets; core is the unit's, null where it has none.
    public static string? Refusal(int version, int commonSets, IReadOnlyList<XllSetFacts> sets, int delay, XllCoreFacts? core)
    {
        if (version > 1)
        {
            return $"its version is {version}";
        }

        if (UsesCore(sets) && CoreResidualRefusal(sets, core) is { } coreReason)
        {
            return coreReason;
        }

        if (DownmixRefusal(sets) is { } downmixReason)
        {
            return downmixReason;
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

        // Table 8-4's bXtraFreqBands gives four bands from 192 kHz on; their joining is not known (docs/design/dts-xll-decoding.md).
        if (sets.Any(s => s.FrequencyBands > XllWalkPlan.MaxBands))
        {
            return "a channel set has four frequency bands";
        }

        if (sets.Any(s => s.BandRate > MaxBandRate || s.HasInterpolation))
        {
            return "its sampling frequency is above 192 kHz or interpolated";
        }

        if (sets.Any(s => s.Parameters is { Upper.HasUnreadTools: true }))
        {
            return "its upper frequency band has a least significant part or a bit width adjustment";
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

    // Some channel is coded against the core: its residual flag (8.3.2, nResidualChEncode) is 0.
    public static bool UsesCore(IReadOnlyList<XllSetFacts> sets) => sets.Any(s => (s.Residual & ((1u << s.Channels) - 1)) != (1u << s.Channels) - 1);

    // The core a stream's lossless channels are built on where it can be decoded for them; null otherwise.
    public static XllCoreShape? CoreShape(XllCoreFacts? core, IReadOnlyList<XllSetFacts> sets) =>
        core is { } facts && sets.Count > 0 && CoreConfigurationRefusal(facts, sets[0].BandRate) is null
            ? new XllCoreShape(PrimaryChannels(facts), facts.Lff == 2, sets[0].BandRate == 2 * facts.SampleRate, facts.HasCenterSurround)
            : null;

    // Whether the core a session reconstructs serves these sets, which the core's own checks have passed: at the same sampling frequency, with the planes the channels
    // coded against it ask for.
    public static bool Fits(XllCoreShape mine, XllCoreFacts core, IReadOnlyList<XllSetFacts> sets) =>
        CoreShape(core, sets) is { } other && mine.Primary == other.Primary && mine.IsDoubled == other.IsDoubled
        && CoreChannels(core, sets) is { } map && map.All(c => c < mine.Primary || mine.HasLfe);

    // Whether a channel of the sets is coded against XCh's center surround.
    public static bool UsesCenter(XllCoreFacts? core, IReadOnlyList<XllSetFacts> sets) =>
        core is { HasCenterSurround: true } facts && CoreChannels(facts, sets) is { } map && map.Contains(PrimaryChannels(facts) - 1);

    // For each channel of the sets, in set order and original channel order, the core channel (its place in AMODE's order, the LFE channel behind the primary ones) that is added
    // to it, or -1. A channel takes the core channel of its speaker, and the side pair takes the core's surround pair (docs/design/dts-xll-core.md, "Which core channel
    // belongs to which lossless channel"). Null where a channel coded against the core has no core channel of its own.
    public static int[]? CoreChannels(XllCoreFacts core, IReadOnlyList<XllSetFacts> sets)
    {
        List<Position> positions = Layouts.Arrangement(core.Amode);
        // XCh's channel follows the core's primary ones. The surround pair beside it holds its downmix (6.4.1), which is not taken out here: the residual was formed against
        // the pair as it is coded.
        if (core.HasCenterSurround)
        {
            positions.Add(Position.CenterSurround);
        }

        if (core.Lff > 0)
        {
            positions.Add(Position.Lfe);
        }

        var map = new List<int>();
        var taken = new bool[positions.Count];
        foreach (XllSetFacts set in sets)
        {
            uint left = set.HasChannelMask ? set.ChannelMask : 0;
            for (int channel = 0; channel < set.Channels; channel++, left &= left - 1)
            {
                if ((set.Residual & (1u << channel)) != 0)
                {
                    map.Add(-1);
                    continue;
                }

                int found = left == 0 ? -1 : positions.IndexOf(CorePosition(Layouts.SpeakerMask(left & (0 - left))[0]));
                if (found < 0 || taken[found])
                {
                    return null;
                }

                taken[found] = true;
                map.Add(found);
            }
        }

        return [.. map];
    }

    private static Position CorePosition(Position speaker) => speaker switch
    {
        Position.LeftSide => Position.LeftSurround,
        Position.RightSide => Position.RightSurround,
        _ => speaker,
    };

    private static string? CoreResidualRefusal(IReadOnlyList<XllSetFacts> sets, XllCoreFacts? core)
    {
        if (core is not { } facts)
        {
            return "a channel is coded against a core the stream does not have";
        }

        if (CoreConfigurationRefusal(facts, sets[0].BandRate) is { } reason)
        {
            return reason;
        }

        // The LFE channel of a core decimated by 128 serves no channel: where a channel coded against the core asks for it, FFmpeg refuses the frame.
        if (facts.Lff == 1 && CoreChannels(facts, sets) is { } map && map.Contains(PrimaryChannels(facts)))
        {
            return "the core's LFE channel is decimated by 128";
        }

        return CoreChannels(facts with { Lff = facts.Lff == 1 ? 2 : facts.Lff }, sets) is null ? "a channel is coded against a core channel that does not exist" : null;
    }

    private static int PrimaryChannels(XllCoreFacts core) => Tables.CoreChannels(core.Amode) + (core.HasCenterSurround ? 1 : 0);

    private static string? CoreConfigurationRefusal(XllCoreFacts core, int sampleRate)
    {
        if (core.Amode > MaxArrangement)
        {
            return "the core's channel arrangement is not decoded";
        }

        if (core.Amode == SumDifferenceArrangement || core.IsSumDifference)
        {
            return "the core's channels are coded as sum and difference";
        }

        if (core.Extension is { } extension)
        {
            return $"the core has an extension ({extension})";
        }

        return sampleRate == core.SampleRate || sampleRate == 2 * core.SampleRate ? null : "the lossless extension's sampling frequency is not the core's or twice it";
    }

    private static string? DownmixRefusal(IReadOnlyList<XllSetFacts> sets)
    {
        if (!sets.Skip(1).Any(s => s.IsDownmixEmbedded))
        {
            return null;
        }

        // Only three sets of which both later ones carry a downmix have been measured.
        if (sets.Count > 2 && sets.Skip(1).Any(s => !s.IsDownmixEmbedded))
        {
            return "only one of its two later channel sets carries an embedded downmix";
        }

        // FFmpeg takes the second set's coefficients through the third set's scales in band 1 also where the third does not reverse there, against bEmbDMixInExtBand's
        // words (8.3.2): nothing can settle which is right.
        if (sets.Count > 2 && sets[1].Parameters is { Upper.IsDownmixReversed: true } && sets[2].Parameters is { Upper.IsDownmixReversed: false })
        {
            return "its upper frequency band reverses the second set's downmix and not the third's";
        }

        int before = sets[0].Channels;
        foreach (XllSetFacts set in sets.Skip(1))
        {
            if (set.IsDownmixEmbedded && DownmixSetRefusal(set, before) is { } reason)
            {
                return reason;
            }

            before += set.Channels;
        }

        return null;
    }

    // before is the number of channels of the sets ahead of this one: its downmix has a row for each.
    private static string? DownmixSetRefusal(XllSetFacts set, int before)
    {
        if (!set.IsHierarchical)
        {
            return "a channel set outside the hierarchy carries an embedded downmix";
        }

        int row = set.Channels + 1;
        for (int i = 0; i < set.DownmixCodes.Length; i++)
        {
            int code = set.DownmixCodes[i];
            int index = (code & 0xFF) - 1;
            if (i % row == 0)
            {
                // A negative scale is decoded as FFmpeg decodes it (docs/design/dts-xll-core.md, "Where FFmpeg and C.9 differ").
                if (index < 0)
                {
                    return "a downmix scale is zero";
                }

                if (index < XllDownmixCode.FirstScaleIndex)
                {
                    return "a downmix scale has no reciprocal in the table";
                }
            }

            if (index > XllDownmixCode.LastIndex)
            {
                return "a downmix coefficient is not in the table";
            }
        }

        return set.DownmixCodes.Length == before * row ? null : "its embedded downmix does not fit its channels";
    }
}

// The index range of D.11 a 9-bit downmix code can name (C.9): DmixTable has 241 entries, and InvDmixTable starts at index 40.
internal static class XllDownmixCode
{
    public const int FirstScaleIndex = 40;
    public const int LastIndex = 240;
}

// What the checks of a lossless frame need of the unit's core: its channel arrangement (AMODE), whether channels are coded as sum and difference, its LFF, the name of an
// extension of it that is not decoded, its sampling frequency, and whether XCh adds the center surround to it.
internal readonly record struct XllCoreFacts(int Amode, bool IsSumDifference, int Lff, string? Extension, int SampleRate, bool HasCenterSurround = false);

// The core a decoding session reconstructs beside the lossless channels: its primary channels, XCh's center surround among them as the last one where it has XCh, whether
// it has an LFE channel at the decimation of 64, and whether it is upsampled to twice the core's sampling frequency.
internal sealed record XllCoreShape(int Primary, bool HasLfe, bool IsDoubled, bool HasCenterSurround = false)
{
    // The channels the core's own audio header counts.
    public int CoreHeaderChannels => Primary - (HasCenterSurround ? 1 : 0);

    // The planes lent for the walk: the LFE channel's is there also where no lossless channel takes it, since the walk writes it for every frame that has one.
    public int Planes => Primary + 1;
}
