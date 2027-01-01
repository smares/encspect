using Encspect.Core;

namespace Encspect.Formats.Aac;

// What a stream's configuration says, from an AudioSpecificConfig (ISO/IEC 14496-3 1.6.2.1) or an
// ADTS header: the core coding, and SBR and PS where they are signaled explicitly; and, once its
// raw data blocks are read, whether they hold SBR data and the PS extension, which implicit
// signaling leaves to them.
internal sealed record AacConfig
{
    // The object type of the core coding: the one after SBR (5) or PS (29) in hierarchical
    // signaling.
    public required int ObjectType { get; init; }

    public required int CoreSampleRate { get; init; }

    public required int ChannelConfiguration { get; init; }

    // The core's channels, from the channel configuration or a program config element; null where
    // neither says.
    public int? Channels { get; init; }

    // The core's speakers where a program config element or USAC's channel positions give them;
    // otherwise the channel configuration's (Table 1.23).
    public IReadOnlyList<Speaker>? Layout { get; init; }

    // The elements that carry the channels of Layout, where a program config element gives it (PceChannels.Elements).
    public int[]? Elements { get; init; }

    // True where SBR or PS is signaled present, false where signaled absent, null where the
    // configuration says nothing (implicit signaling remains possible).
    public bool? Sbr { get; init; }

    public bool? Ps { get; init; }

    // "hierarchical" (object type 5 or 29 first) or "backward compatible" (the sync extension
    // 0x2B7 after the core's configuration), for explicit signaling.
    public string? Signaling { get; init; }

    public int? ExtensionSampleRate { get; init; }

    // Samples per access unit at the core's sample rate.
    public required int CoreFrameLength { get; init; }

    // The error resilient syntax's switches (ISO/IEC 14496-3 4.4.1, Table 4.1, and 1.6.3.6): epConfig, and the three resilience flags of GASpecificConfig and ELDSpecificConfig, which
    // are zero where the configuration does not carry them.
    public int EpConfig { get; init; }

    public bool HasSectionResilience { get; init; }

    public bool HasScalefactorResilience { get; init; }

    public bool HasSpectralResilience { get; init; }

    // ELD with low delay SBR (ELDSpecificConfig, Tables 4.199 and 4.200): the sbr_header of each single channel and channel pair element, whether low_delay_sbr_data starts with a CRC, and
    // whether SBR doubles the rate (dual rate) or works at the core's (downsampled).
    public IReadOnlyList<SbrHeader> LowDelaySbrHeaders { get; init; } = [];

    // ldSbrPresentFlag: only the flag says that er_low_delay_sbr_block follows the elements, whatever a backward compatible SBR extension signals.
    public bool HasLowDelaySbr { get; init; }

    public bool HasLowDelaySbrCrc { get; init; }

    public bool IsLowDelaySbrDualRate { get; init; }

    // ER AAC ELD: the configuration of low-delay MPEG Surround (ELDEXT_LDSAC).
    public LdMpsConfig? LdMps { get; init; }

    // USAC (object type 42): the output rate and samples per access unit, which UsacConfig gives.
    public int? UsacSampleRate { get; init; }

    public int? UsacOutputFrameLength { get; init; }

    public int? UsacSbrRatio { get; init; }

    // How the UsacConfig lays out its elements and configuration extensions, where it was read to
    // its end; encoders differ in it (AacEncoder).
    public UsacLayout? UsacLayout { get; init; }

    // Whether the access units hold SBR data, and SBR data with the parametric stereo extension;
    // null where they were not read.
    public bool? SbrFound { get; init; }

    // The configuration signals SBR with an extension rate below the core's, which 1.6.5 does not define: Sbr is false and the blocks' SBR data is not used.
    public bool IsSbrRefused { get; init; }

    public bool? PsFound { get; init; }

    // SBR as decoders apply it: signaled, or found where the configuration says nothing about it.
    public bool HasSbr => Sbr == true || (Sbr is null && SbrFound == true);

    // PS applies only to a core of one channel: the parametric stereo extension sits in a single channel element's SBR data (ISO/IEC 14496-3 1.5.2.3).
    public bool IsPsPossible => Channels == 1;

    // PS data in a stream of SBR and a core of one channel: signaled, or found in any block (ISO/IEC 14496-3 1.6.6.3 has PS applied from whatever block its data starts in).
    public bool HasPs => IsPsPossible && (Ps == true || (HasSbr && Ps is null && PsFound == true));

    // SBR found that the configuration does not signal, and PS likewise.
    public bool IsSbrImplicit => Sbr is null && SbrFound == true;

    public bool IsPsImplicit => IsPsPossible && HasSbr && Ps is null && PsFound == true;

    public bool IsUsac => ObjectType == 42;

    // Whether each access unit is a raw_data_block whose first element ID can be read.
    public bool HasRawDataBlocks => AacTables.HasRawDataBlock(ObjectType);

    // The core's rate where band replication doubles it (StreamInfo.CoreSampleRate), else 0.
    public int ReplicatedCoreSampleRate => OutputSampleRate == 2 * CoreSampleRate ? CoreSampleRate : 0;

    // With implicit SBR, FDK AAC 2.0.2 and ffmpeg output any core rate doubled; the faad CLI
    // doubles only a core rate of up to 24 kHz, which the implicit SBR finding says.
    public int OutputSampleRate => UsacSampleRate ?? (Sbr == true ? ExtensionSampleRate ?? CoreSampleRate * 2
        : IsSbrImplicit ? CoreSampleRate * 2 : CoreSampleRate);

    public int OutputFrameLength => UsacOutputFrameLength
        ?? (CoreSampleRate > 0 ? (int)((long)CoreFrameLength * OutputSampleRate / CoreSampleRate) : CoreFrameLength);

    // The channels the stream carries: two where PS data is signaled or found, else the core's. The decoder outputs two channels for a single channel with SBR unless PS is signaled
    // absent, with the one coded channel on both where no PS data comes (14496-3 1.6.6.3; DecodeFeed.StartSession), which the report's channels do not say.
    public int? OutputChannels => HasPs || HasLdMpsUpmix ? 2 : Channels;

    // Why the low delay MPEG Surround of an ER AAC ELD configuration is not applied, or null where it is applied or there is none.
    public string? LdMpsNotApplied => ObjectType == 39 && LdMps is { } mps ? mps.NotApplied(Channels ?? 0, OutputFrameLength, Sbr == true && ExtensionSampleRate == CoreSampleRate, Sbr == true && ExtensionSampleRate != CoreSampleRate) : null;

    // Whether the mono core of ER AAC ELD decodes to two channels through low delay MPEG Surround 2-1-2.
    public bool HasLdMpsUpmix => ObjectType == 39 && LdMps is not null && LdMpsNotApplied is null;

    // With PS, signaled or found, a mono core gives left and right.
    public IReadOnlyList<Speaker>? OutputLayout => HasPs || HasLdMpsUpmix ? ChannelLayouts.Stereo
        : Layout ?? (ChannelConfiguration == 0 ? null : AacTables.Layout(ChannelConfiguration));

    // Whether implicit signaling could still add SBR or PS that the access units were not read for:
    // SBR to a GA core that signals nothing about it, PS to an SBR stream of one channel.
    public bool ImplicitPossible =>
        HasRawDataBlocks && SbrFound is null && (Sbr is null || (Sbr == true && Ps is null && Channels == 1));

    public string Codec
    {
        get
        {
            if (IsUsac)
            {
                return "xHE-AAC (USAC)";
            }

            string core = AacTables.ObjectTypeName(ObjectType);
            if (LdMps is not null && ObjectType == 39)
            {
                return HasSbr ? $"{core} with SBR and MPEG Surround" : $"{core} with MPEG Surround";
            }

            if (HasSbr)
            {
                if (ObjectType != 2)
                {
                    return HasPs ? $"{core} with SBR and PS" : $"{core} with SBR";
                }

                return HasPs ? "HE-AAC v2" : Ps is null && Channels == 1 && PsFound is null ? "HE-AAC (no PS signaled explicitly)" : "HE-AAC";
            }

            return Sbr is null && HasRawDataBlocks && SbrFound is null ? $"{core} (no SBR signaled explicitly)" : core;
        }
    }

    // A program config element whose two channels are a pair (a channel pair element or two single channel elements) names them left and right.
    private bool IsPceChannelPair => !IsUsac && ChannelConfiguration == 0
        && Layout is [Speaker.FrontLeft, Speaker.FrontRight] or [Speaker.SideLeft, Speaker.SideRight] or [Speaker.BackLeft, Speaker.BackRight];

    // USAC's pair with a mono core (stereoConfigIndex 1) has no residual: the second channel comes from MPEG Surround 2-1-2 parameters alone, as with low delay MPEG Surround.
    private bool HasUsacParametricPair => Channels == 2 && UsacLayout is { } usac && usac.Elements.Any(e => e.StereoConfigIndex == 1);

    public string? ChannelMode => HasPs || HasLdMpsUpmix || HasUsacParametricPair ? "Parametric stereo"
        : IsPceChannelPair ? AacTables.ChannelMode(2)
        : ChannelConfiguration == 0 ? (Channels is { } count ? $"{Counts.Of(count, "channel", "channels")}" : null)
        : AacTables.ChannelMode(ChannelConfiguration);

    // The channel mode of a stream whose channel pairs have been read: joint stereo where one of them is coded together.
    public string? ChannelModeOf(CodingTally? tally) => tally is { CodesTogether: true } && ChannelMode == AacTables.ChannelMode(2) ? "Joint stereo" : ChannelMode;
}
