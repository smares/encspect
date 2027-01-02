using Encspect.Core;

namespace Encspect.Formats.Dts;

// What reading a unit found, for the statistics, the streams and the checks against a container's
// configuration: the fields the analysis keeps after the unit's own record is made.
internal sealed class UnitFacts
{
    public bool HasCore { get; set; }

    // A header of the unit runs past its data.
    public bool HasHeaderOverrun { get; set; }

    public CoreHeader Core { get; set; }

    public StreamForm Form { get; set; }

    // Fields after those of CoreHeader (5.4.2).
    public int EncoderRevision { get; set; }

    public int Pcmr { get; set; }

    // Where PCMR starts, in bits of the unit.
    public int PcmrStart { get; set; }

    public bool IsPerfectReconstruction { get; set; }

    public bool IsSumDifferenceFront { get; set; }

    public bool IsSumDifferenceSurround { get; set; }

    // Some primary channel copies subbands from another one by joint intensity coding (JOINX above 0).
    public bool HasJointIntensity { get; set; }

    // The dialog normalization gain in dB, or null where VERNUM carries none.
    public int? DialogNormalization { get; set; }

    // DIALNORM_rev2aux of a Rev2 auxiliary data chunk whose CRC-16 holds, which takes priority over DIALNORM (5.8.3.3); null where there is none.
    public int? Rev2DialogNormalization { get; set; }

    // The primary audio coding header was read to its end.
    public bool HasAudioHeader { get; set; }

    // What the subframes' syntax needs of the headers (the analysis only), and the bit range of the core's audio data in the unit: from the end of the
    // audio coding header to the extension or the end of the frame.
    public CoreAudioHeader? Audio { get; set; }

    public int CoreDataStart { get; set; }

    public int CoreDataEnd { get; set; }

    // XCh's audio header (6.4.3) and the bit range of its subframes (the analysis only); null where the frame has none or it cannot be read.
    public CoreAudioHeader? XchAudio { get; set; }

    public int XchDataStart { get; set; }

    public int XchDataEnd { get; set; }

    // XXCH in a core frame (the analysis only); null where the frame has none that is decoded.
    public XxchPlan? XxchPlan { get; set; }

    // Why a frame's XXCH, whose headers can be read, is not decoded; null otherwise.
    public string? XxchUnsupported { get; set; }

    // The frame header says that the XXCH extension follows (EXT_AUDIO and EXT_AUDIO_ID 6), whether or not it is there.
    public bool ClaimsXxch => HasCore && Core.HasExtendedAudio && Core.ExtensionAudioId == 6;

    // X96's channel set header in a core frame whose REVNO a decoder reads, and the bit range of its subframes (the analysis only); null where the frame has none.
    public X96Header? X96 { get; set; }

    public int X96DataStart { get; set; }

    public int X96DataEnd { get; set; }

    // The frame header says that the X96 extension follows (EXT_AUDIO and EXT_AUDIO_ID 2), whether or not it is there.
    public bool ClaimsX96 => HasCore && Core.HasExtendedAudio && Core.ExtensionAudioId == 2;

    // The extension the frame header says follows, of those the decoder adds to the core.
    public CoreExtension Claim => ClaimsXch ? CoreExtension.Xch : ClaimsX96 ? CoreExtension.X96 : ClaimsXxch ? CoreExtension.Xxch : CoreExtension.None;

    // The frame header says that the XCh extension follows (EXT_AUDIO and EXT_AUDIO_ID 0), whether or not it is there.
    public bool ClaimsXch => HasCore && Core.HasExtendedAudio && Core.ExtensionAudioId == 0;

    // What the walk over the subframes found; null where the frame has no audio header or the walk was not made.
    public SubframeWalk? Walk { get; set; }

    public int PrimaryChannels { get; set; }

    // The core's Rev2 auxiliary data chunk, with a CRC-16 that holds, states dynamic range values (5.8.3), which replace the core's RANGE; the lowest of them in quarter
    // dB, or SubframeWalk.NoRange where their version is not one a decoder reads.
    public bool HasRev2Drc { get; set; }

    public int Rev2DrcLowest { get; set; } = SubframeWalk.NoRange;

    public int Subframes { get; set; }

    // The core extension found by its sync word and distance: 0 none, XCh, X96 or XXCH.
    public CoreExtension Extension { get; set; }

    public int XxchChannels { get; set; }

    public uint XxchSpeakerMask { get; set; }

    public int XxchCoreMask { get; set; }

    // The bytes of the core frame's extension, from its sync word to the end of the frame.
    public int CoreExtensionSize { get; set; }

    // The bytes of each component of the unit, in the bit-packed stream: the core without its extension, XCh, X96, XBR and XXCH (those of the first asset of the extension substream where they lie there).
    public ComponentSizes Sizes
    {
        get
        {
            if (!HasCore)
            {
                return default;
            }

            int Extended(CoreExtension kind) => Extension == kind ? CoreExtensionSize : 0;
            AssetFacts? first = FirstAsset;
            return new ComponentSizes(CorePackedLength - (Extension == CoreExtension.None ? 0 : CoreExtensionSize), Extended(CoreExtension.Xch),
                Extended(CoreExtension.X96) + (first?.X96Size ?? 0), first?.XbrSize ?? 0, Extended(CoreExtension.Xxch) + (first?.XxchSize ?? 0));
        }
    }

    public List<SubstreamFacts> Substreams { get; } = [];

    // The first asset of the first extension substream, which names the stream and whose XBR extends the core.
    private AssetFacts? FirstAsset => Substreams.FirstOrDefault()?.Assets.FirstOrDefault();

    public XbrPlan? Xbr => FirstAsset?.Xbr;

    public bool HasX96Component => ClaimsX96 || (FirstAsset?.Components & Tables.ExtensionX96) is > 0;

    // XBR states more than 32 active subbands, as only a stream with X96 may (6.3.6). It is not read.
    public bool IsXbrAboveCoreBands => HasX96Component && Xbr is { } plan && plan.ActiveSubbands.Any(set => set.Any(bands => bands > 32));

    // The asset's descriptor says that the core's residual in XBR is there, whether or not it can be read.

    public bool ClaimsXbr => HasCore && (FirstAsset?.Components & Tables.ExtensionXbr) is > 0;

    // The channel sets' data of XBR (the analysis only), in the bit-packed stream, with spare bytes after it; null where it was not read.
    public byte[]? XbrData { get; set; }

    // What the active assets of the unit's extension substreams state: whether any carries dynamic range coefficients, and the lowest gain of those in quarter dB
    // (SubframeWalk.NoRange where none is readable). An asset is active where some audio presentation of the unit's substream headers activates it (7.5.2,
    // nuActiveAssetMask); a header without static fields has one asset and one presentation.
    public (bool HasDrc, bool HasRevision2, int Lowest) AssetDrc()
    {
        bool has = false;
        bool hasRevision2 = false;
        int lowest = SubframeWalk.NoRange;
        foreach (SubstreamFacts substream in Substreams)
        {
            int mask = substream.HasStaticFields ? 0 : -1;
            foreach (SubstreamFacts header in Substreams)
            {
                mask |= header.ActiveAssetMasks[substream.Index];
            }

            foreach (AssetFacts asset in substream.Assets)
            {
                if (asset.HasDrc && ((mask >> asset.Index) & 1) != 0)
                {
                    has = true;
                    hasRevision2 |= asset.HasRevision2;
                    lowest = Math.Min(lowest, asset.DrcLowest);
                }
            }
        }

        return (has, hasRevision2, lowest);
    }

    // The core frame's size in bytes of the bit-packed stream (FSIZE + 1), or the substream core's.
    public int CorePackedLength { get; set; }

    // Frames whose header or substream CRC failed.
    public bool HasCrcMismatch { get; set; }

    // The components that name the stream: those of the core and its extension, and of the first asset of the first extension
    // substream only, as ffprobe's decoder reads a stream (it reads the first asset).
    public int ProfileComponents
    {
        get
        {
            int mask = HasCore ? Tables.CoreSubstreamCore : 0;
            mask |= Extension switch { CoreExtension.Xch => Tables.CoreSubstreamXch, CoreExtension.X96 => Tables.CoreSubstreamX96, CoreExtension.Xxch => Tables.CoreSubstreamXxch, _ => 0 };
            AssetFacts? first = Substreams.FirstOrDefault()?.Assets.FirstOrDefault();
            mask |= first?.Components ?? 0;
            return first?.XllExtension switch { XllExtension.X => mask | Tables.FlagDtsX, XllExtension.XImax => mask | Tables.FlagDtsXImax, _ => mask };
        }
    }

    // The components Table E-2 lists, as Tables.CoreSubstreamCore and the like, that this unit holds.
    public int Components
    {
        get
        {
            int mask = HasCore ? Tables.CoreSubstreamCore : 0;
            mask |= Extension switch { CoreExtension.Xch => Tables.CoreSubstreamXch, CoreExtension.X96 => Tables.CoreSubstreamX96, CoreExtension.Xxch => Tables.CoreSubstreamXxch, _ => 0 };
            foreach (SubstreamFacts substream in Substreams)
            {
                foreach (AssetFacts asset in substream.Assets)
                {
                    mask |= asset.Components;
                }
            }

            return mask;
        }
    }
}

internal readonly record struct ComponentSizes(int Core, int Xch, int X96, int Xbr, int Xxch);

internal enum CoreExtension : byte
{
    None,
    Xch,
    X96,
    Xxch,
}

internal sealed class SubstreamFacts
{
    public int Index { get; set; }

    public bool HasStaticFields { get; set; }

    // The frame's duration in seconds from the reference clock (7.5.2, nuExSSFrameDurationCode), or 0 where none is known; a header
    // without static fields has the one of the last header that carried them.
    public double Duration { get; set; }

    public bool IsCrcValid { get; set; }

    // The assets this header's audio presentations activate in each substream, by the substream's index: a bit per asset index.
    public int[] ActiveAssetMasks { get; } = new int[4];

    public List<AssetFacts> Assets { get; } = [];
}

internal sealed class AssetFacts
{
    // The bytes the descriptor gives the asset's XBR, X96 and XXCH components.
    public int XbrSize { get; set; }

    public int X96Size { get; set; }

    public int XxchSize { get; set; }

    public int Index { get; set; }

    // The asset's dialog normalization gain in dB (nuDialNormCode, 7.5.3.3), or null where its descriptor states none.
    public int? DialogNormalization { get; set; }

    // The coding mode (Table 7-14) and the components in Table E-2's bits for the extension substream.
    public int CodingMode { get; set; }

    public int Components { get; set; }

    public bool HasStaticFields { get; set; }

    // The figures below are the header's own or those of the last header that stated them; false before any.
    public bool AreFiguresKnown { get; set; }

    public int Channels { get; set; }

    public int BitResolution { get; set; }

    public int MaxSampleRate { get; set; }

    // bOne2OneMapChannels2Speakers (7.5.3.2): each channel is a loudspeaker feed.
    public bool IsOneToOne { get; set; }

    // The asset states dynamic range coefficients: nuDRCCode, or revision 2 metadata (7.5.3.3, 7.5.3.4).
    public bool HasDrc { get; set; }

    // The asset states revision 2 metadata, which also replaces the Rev2 auxiliary values of the core (7.5.3.4).
    public bool HasRevision2 { get; set; }

    // The lowest gain of those coefficients in quarter dB, or SubframeWalk.NoRange where the asset states none a decoder can read.
    public int DrcLowest { get; set; } = SubframeWalk.NoRange;

    // The loudspeaker activity mask where the asset has one, else 0.
    public int SpeakerMask { get; set; }

    public bool HasSpeakerMask { get; set; }

    public bool HasEmbeddedStereo { get; set; }

    public bool HasEmbeddedSixChannel { get; set; }

    // The core component of the asset's core frame, read like a core frame: its header, if the core is in the substream.
    public CoreHeader? Core { get; set; }

    // nuInitLLDecDlyFrames and nuExSSXLLSyncOffset of the lossless component (7.5.3.4), 0 where the descriptor states none.
    public int XllDelay { get; set; }

    // nVersion + 1 of the lossless common header, 0 before it is read (8.3.1).
    public int XllVersion { get; set; }

    // The lossless component's header CRC-16 words (common header, channel set sub-headers, navigation index): how many the frame has, compares and fails.
    public int XllCrcs { get; private set; }

    public int XllCrcsChecked { get; private set; }

    public int XllCrcsFailed { get; private set; }

    // nNumChSetsInFrame + 1 of the lossless common header, 0 before it is read.
    public int XllSetCount { get; set; }

    // What the walk over the band data needs, where the headers and the navigation index are sound.
    public XllWalkPlan? XllPlan { get; set; }

    // What the walk over XBR needs, where its frame header is sound.
    public XbrPlan? Xbr { get; set; }

    public void CountXllCrc(int verdict)
    {
        XllCrcs++;
        XllCrcsChecked += verdict == 2 ? 0 : 1;
        XllCrcsFailed += verdict == 0 ? 1 : 0;
    }

    // XLL's common header: samples per frame of the first frequency band, or 0.
    public int XllSamples { get; set; }

    // The channel sets of the lossless component whose sub-header CRC-16 holds and whose fields fit it (8.3.2), in order.
    public List<XllSetFacts> XllSets { get; } = [];

    // Every channel set sub-header of the component was read and passed its checks, so the figures of XllSets describe the whole
    // lossless layer.
    public bool IsXllComplete { get; set; }

    // The CRC-16 words of the common header and of every channel set sub-header hold (of the common header alone for a version whose sets are not read), so what
    // the headers say can be relied on to choose the stream's decoder.
    public bool AreXllHeadersSound { get; set; }

    // The extension data after the band data of the lossless frame, the sync word of DTS:X or of DTS:X IMAX (the words are MediaInfo's, File_Dts.cpp Extensions2; the position, right at the
    // next 32-bit boundary, is what ffprobe's reading of the DTS:X fixtures shows), or None.
    public XllExtension XllExtension { get; set; }

    // LBR's decoder initialization: its sample rate, speaker mask and bit rate, or 0.
    public int LbrSampleRate { get; set; }

    public int LbrSpeakerMask { get; set; }

    public int LbrBitRate { get; set; }

    public int LbrFlags { get; set; }

    // The sizes of the asset's components in bytes, by their bit in Table 7-15.
    public Dictionary<int, int> ComponentSizes { get; set; } = [];
}

// One channel set of the lossless extension (8.3.2, Table 8-4).
internal sealed record XllSetFacts(int Channels, int Resolution, int StorageWidth, int SampleRate, int FrequencyBands, uint ChannelMask, bool HasChannelMask, bool IsPrimary, XllBandParameters? Parameters = null)
{
    // nResidualChEncode: bit c set where channel c is coded as the original audio, clear where it is coded against the lossy core.
    public uint Residual { get; init; }

    public bool IsDownmixEmbedded { get; init; }

    // The 9-bit codes of an embedded downmix of a set after the primary one (8.3.2 DownmixCoeffs): for each channel of the sets before it in the hierarchy a row of a scale and one
    // coefficient for every channel of this set. Empty for a set without such a downmix.
    public ushort[] DownmixCodes { get; init; } = [];

    // The sub-header says whether the set is a primary set and whether it is in the hierarchy, which it does where the asset's channels map one to one to loudspeakers.
    public bool HasRoleFlags { get; init; }

    public bool IsHierarchical { get; init; } = true;

    public bool HasInterpolation { get; init; }

    public int Replacement { get; init; }

    // Each channel is a loudspeaker feed (bOne2OneMapChannels2Speakers).
    public bool IsLoudspeaker { get; init; } = true;

    public bool HasMappingCoefficients { get; init; }
}

internal enum XllExtension : byte
{
    None,
    X,
    XImax,
}
