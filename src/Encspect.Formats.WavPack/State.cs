using Encspect.Core;

namespace Encspect.Formats.WavPack;

// What the first block that holds a kind of sub-block says, and where it is, for the stream's
// figures and the nodes that point back to it.
internal readonly record struct Located<T>(T Value, int Entry, int SubBlock);

internal readonly record struct ChannelInfoValue(int Channels, int Streams, uint Mask, int Length);

internal readonly record struct ConfigValue(uint Flags, int? ExtraLevel);

internal readonly record struct NewConfigValue(int FileFormat, int QualityFlags, int LayoutTag, int LayoutChannels);

// What nodes are built from once the analysis is over, and nothing else: the entries, the details of
// the first blocks and the channel count the blocks' configuration is read with. The state, with
// the source's caches and reader and the findings, is not reachable from a node builder, so a build
// can neither consume nor keep it. Written only while parsing.
internal sealed class Records
{
    public ChunkedList<Entry> Entries { get; } = new();

    public List<Detail> Details { get; } = [];

    public int? ChannelCount { get; set; }

    public uint? ChannelMask { get; set; }
}

// The state of one analysis: the entries (blocks and runs of bytes between them) in file order, the
// details of the first blocks, and the figures worked out as the blocks are read.
internal sealed class State(Source source, CancellationToken cancellation, AnalysisContext context)
{
    // Blocks past these are kept as 64-byte entries without their sub-blocks, so a file of a million
    // blocks costs no more than that per block.
    public const int MaxDetailedBlocks = 4096;
    public const int MaxExtraDetailedBlocks = 64;
    public const int MaxListedSubBlocks = 1024;
    public const int MaxStoredPerSubBlock = 4096;
    public const int MaxStoredPerBlock = 1 << 16;

    // What all the detailed blocks together may list and keep, so the caps per block cannot multiply
    // with the number of blocks: about 2.5 MB of sub-block records and 16 MiB of bytes at most.
    public const int MaxListedSubBlocksInAll = 1 << 16;
    public const int MaxStoredInAll = 1 << 24;
    public const int MaxSetBlocks = 4096;

    public Source Source { get; } = source;

    public CancellationToken Cancellation { get; } = cancellation;

    public AnalysisContext Context { get; } = context;

    // The context of the file, through which the correction file is asked for (the context of a container's packets has none).
    public ParseContext? ParseContext { get; init; }

    // The host's lookup of the correction file and the walk of it, once the first hybrid block asked for it (Pairing.Open).
    public Opened? Opened { get; set; }

    // The walk is over the correction file of a pair, which the host opened for the main file's parser.
    public bool IsCompanion { get; init; }

    // lossyWAV's text in the fact chunk of the wrapper's RIFF header (the first one found), and where its body lies in the file.
    public FactText? FactText { get; set; }

    public long FactTextAt { get; set; }

    public int FactTextLength { get; set; }

    // The stream's node, which the decoding session names for findings about the whole stream; built before the blocks are read.
    public Node Stream { get; set; } = null!;

    // What hands the blocks to the decoding session and declares the checksums.
    public DecodeFeed Feed { get; } = new();

    public Records Records { get; } = new();

    public ChunkedList<Entry> Entries => Records.Entries;

    public List<Detail> Details => Records.Details;

    public FindingCollector Findings { get; } = new();

    public List<Node> Leading { get; } = [];

    // Counts of blocks.
    public int Blocks { get; set; }

    public int AudioBlocks { get; set; }

    public int WvBlocks { get; set; }

    public int WvcBlocks { get; set; }

    public int WvxBlocks { get; set; }

    public int DsdBlocks { get; set; }

    public int MetadataBlocks { get; set; }

    public int ChecksumValid { get; set; }

    public int ChecksumInvalid { get; set; }

    public int ChecksumMissing { get; set; }

    // Audio blocks that carry a block checksum, and MD5 sub-blocks of 16 bytes.
    public int AudioChecksummed { get; set; }

    public int Md5Count { get; set; }

    public int ExtraDetailedBlocks { get; set; }

    // Blocks that are not handed to the decoder because they cannot be read, sets that are broken, and whether samples are
    // missing or repeated between sets: what keeps the checksums of the blocks from vouching for all of the audio.
    public int UnreadableBlocks { get; set; }

    public int BrokenSets { get; set; }

    public bool HasGap { get; set; }

    // The next audio block follows a gap in the sample positions.
    public bool FollowsGap { get; set; }

    public int ExtraOnly { get; set; }

    public int ExtraOnlyFirst { get; set; } = -1;

    public static readonly Category[] StereoCodings =
    [
        new("Left/right stereo", Explain.StatLeftRight) { Topic = Topics.MidSideStereo },
        new("Mid/side stereo", Explain.StatMidSide) { Topic = Topics.MidSideStereo },
        new("Pseudo-stereo", Explain.StatPseudoStereo) { Topic = Topics.MidSideStereo },
    ];

    // A false stereo block codes one channel for both (format document, section 2.0, bit 30), whatever its joint stereo flag says.
    public static byte StereoCodeOf(in BlockHeader header) => header.IsFalseStereo ? (byte)2 : (header.Flags & BlockHeader.JointStereoFlag) != 0 ? (byte)1 : (byte)0;

    // The coding of each stereo block, for each set of blocks that the series of bitrates has a point for (one value for each stereo block of the set).
    public UnitCategoryTally Stereo { get; } = new("Stereo Coding", StereoCodings, "stereo block", GraphConcept.StereoCoding, isVariable: true);

    // The codes of the stereo blocks of the set being read.
    public List<byte> SetStereoCodes { get; } = [];

    public int JointStereoBlocks { get; set; }

    // The most decorrelation passes of a block of the set being read, -1 for none, and that figure for each set the series of bitrates has a point for (255: none).
    public int SetPasses { get; set; } = -1;

    // The passes the terms of the block being walked state, -1 where it has none.
    public int BlockPasses { get; set; } = -1;

    public ChunkedList<byte> PassesPerSet { get; } = new();

    public int CrossDecorrBlocks { get; set; }

    public int HybridBlocks { get; set; }

    public long BlockBytes { get; set; }

    // Sub-blocks listed and bytes of them kept across the detailed blocks, against the caps above.
    public int ListedSubBlocks { get; set; }

    public long StoredBytes { get; set; }

    public bool HasLossyBlocks { get; set; }

    public int TermsBlocks { get; set; }

    public int TermsMinimum { get; set; } = int.MaxValue;

    public int TermsMaximum { get; set; }

    public long SkippedBytes { get; set; }

    // The first block with audio, and what it says about the format.
    public int FirstAudio { get; set; } = -1;

    public BlockHeader FirstAudioHeader { get; set; }

    public int SampleRate { get; set; }

    public bool SampleRateMissing { get; set; }

    public int DsdPower { get; set; } = -1;

    public Located<ChannelInfoValue>? ChannelInfo
    {
        get;
        set
        {
            field = value;
            Records.ChannelCount = value?.Value.Channels;
            Records.ChannelMask = value?.Value.Mask;
        }
    }

    public Located<ConfigValue>? Config { get; set; }

    public Located<NewConfigValue>? NewConfig { get; set; }

    public Located<string>? Md5 { get; set; }

    public Located<int>? SampleRateField { get; set; }

    public Located<string>? Extension { get; set; }

    public Located<HybridTargetValue>? HybridTarget { get; set; }

    // The block that says how many samples the file holds (index 0 and a count other than unknown).
    public long? DeclaredTotal { get; set; }

    public int DeclaredEntry { get; set; } = -1;

    public bool IsDeclaredUnknown { get; set; }

    // Whether the first audio block is walked: libwavpack has settled the channels by then, from a channel
    // info in the blocks up to it or from that block's flags.
    public bool IsConfigured { get; set; }

    // Whether the open set began without the initial block flag, so that libwavpack decodes none of its blocks.
    public bool SetIsOrphan { get; set; }

    // The header of the block that settled them.
    public BlockHeader ConfigHeader { get; set; }

    // The first block's float and integer details, for the lossless verdict.
    public bool HasFloatInfo { get; set; }

    public bool HasNewConfig { get; set; }

    // Where each kind of finding that points at a sub-block first happened is kept by the finding
    // collector; the block sets are followed here.
    public bool SetOpen { get; set; }

    public long SetOffset { get; set; }

    public long SetIndex { get; set; }

    public uint SetSamples { get; set; }

    public long SetBits { get; set; }

    public int SetBlocks { get; set; }

    public int SetChannels { get; set; }

    public int SetFirstEntry { get; set; }

    public bool SetSawFinal { get; set; }

    public bool SetCapped { get; set; }

    public uint SetFormat { get; set; }

    public long FiguresScale { get; set; } = 1;

    public long NextIndex { get; set; } = -1;

    public int Sets { get; set; }

    public long SetSampleTotal { get; set; }

    public long CountedSamples { get; set; }

    // The Zero Bits of the block just walked (0 where it has no INT32_INFO sub-block), and the wasted bits of every audio block as coded.
    public int ZeroBitsOfBlock { get; set; }

    public WastedBitsTally Wasted { get; } = new();

    // The samples of the sets that hold a block the parser cannot read (cut, malformed or refused), once for each set, as the set's
    // first block declares them; part of CountedSamples. LastLostSet is the offset of the set last added.
    public long LostSamples { get; set; }

    public long LastLostSet { get; set; } = -1;

    public int FirstSetChannels { get; set; }

    public uint FormatFlags { get; set; }

    public StreamFigures? Figures { get; set; }

    public long FirstIndex { get; set; } = -1;

    public int StereoSetsSamples { get; set; }
}
