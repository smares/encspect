using Encspect.Core;

namespace Encspect.Formats.Mp4;

// What reading the boxes collects for the tracks, the layout checks and the codecs.
public sealed partial class Mp4Parser
{
    private sealed class State(ParseContext context, ByteReader reader)
    {
        public ParseContext Context => context;

        public ByteReader Reader => reader;

        public FindingCollector Findings { get; } = new();

        // The rows of downmix gains listed so far, of all dmix boxes.
        public int ListedDownmixRows { get; set; }

        // The identifiers of the imda boxes read so far.
        public HashSet<uint> ImdaIdentifiers { get; } = [];

        public Node File { get; set; } = null!;

        public string? MajorBrand { get; set; }

        // QuickTime lays out sound sample descriptions of version 1 and 2 differently from ISO/IEC
        // 14496-12. A file without an ftyp box is taken as QuickTime's: our choice, as the files at hand
        // without one are QuickTime's, where ISO/IEC 14496-12 5.2.1 has a reader read it as brand mp41.
        public bool IsQuickTime { get; set; } = true;

        public bool HasQuickTimeBrand { get; set; }

        public long? Moov { get; set; }

        public Node? MoovNode { get; set; }

        // The top-level compressed movie box, whose movie is not read.
        public Node? CompressedMovie { get; set; }

        public int MoovCount { get; set; }

        // Whether the boxes being read lie in a moov box that is not the movie (a second one, or one inside another box): its tracks are shown
        // and not routed.
        public bool IsMovieIgnored { get; set; }

        // The nodes of the tree so far, against MaxNodes, and how many boxes were read and not made into nodes of it (the boxes inside one are
        // not either), so that the checks that look at a box's children can tell that some are missing.
        public int Nodes { get; set; }

        // The text items of user data atoms listed as nodes so far, against one budget for the file.
        public int TextItemsListed { get; set; }

        public int DetachedBoxes { get; set; }

        // What the file has left to place samples in, in bytes: samples of a valid file do not overlap, so they cannot add up to more than the
        // file holds. Fragments draw on it as they are read, and a track's sample tables when the track is routed.
        public long SampleBytesLeft { get; set; }

        // The samples all track fragments of the file have stored, against MaxFragmentSamples.
        public int FragmentSampleCount { get; set; }

        public int MaxFragmentSamples { get; init; }

        // The mdat boxes' ranges sorted by start, once reading ends, for the lookup of the box a sample lies in.
        public (long Start, long End, Node Node)[] MdatIndex { get; set; } = [];

        // The first track of each ID and how many tracks have it, for the track fragments' lookups.
        public Dictionary<uint, Track> TracksById { get; } = [];

        public Dictionary<uint, int> TrackIdCounts { get; } = [];

        public long? FirstMdat { get; set; }

        public List<(long Start, long End, Node Node)> Mdats { get; } = [];

        // Where the last top-level free box ends, and whether an mdat box follows one with its data starting
        // on a 4,096-byte boundary: how Apple's file writer pads the audio data to a page.
        public long FreeEnd { get; set; } = -1;

        public bool HasPageAlignedMdat { get; set; }

        public List<Track> Tracks { get; } = [];

        public Track? Track { get; set; }

        public uint MovieTimescale { get; set; }

        public ulong? MovieDuration { get; set; }

        public Node? MovieHeader { get; set; }

        // The moof box being read, the number of them, and the track fragment being read.
        public (long Offset, Node Node)? Moof { get; set; }

        public int Fragments { get; set; }

        // How many moof boxes are open around the box being read.
        public int OpenMoofs { get; set; }

        public FragmentTrack? Fragment { get; set; }

        // Where the last track fragment's data ended, by the moof it belongs to, for a fragment that
        // neither states its base offset nor takes the moof's.
        public long? LastFragmentEnd { get; set; }

        public long? LastFragmentMoof { get; set; }

        // The sequence number of the movie fragment that is open (its mfhd box).
        public uint SequenceNumber { get; set; }

        // Where the payload of each imda box starts, by its identifier; read once, where a data reference first names one.
        public Dictionary<uint, long>? ImdaPayloads { get; set; }

        // Whether the data of the last track fragment is not in this file, where a fragment that continues from it lies too.
        public bool IsLastFragmentElsewhere { get; set; }

        public Dictionary<uint, TrackDefaults> TrackDefaults { get; } = [];

        // The metadata handler of the meta box being read, and the keys of an mdta one.
        public string? MetaHandler { get; set; }

        public List<string> Keys { get; } = [];

        public GaplessInfo? Smpb { get; set; }

        // The ReplayGain values of the freeform items that are the file's (those of a track are on the track).
        public StatedLevelText.ReplayGain? FileReplayGain { get; set; }

        // What Nero's tags box holds, for the comparison with the iTunes metadata and the chapter list once the boxes are read: its text fields, its covers, the
        // number of the segment being read and the field count; the iTunes items' text by key (the item's type, or a freeform item's name), their cover images,
        // and the chapter titles of the chpl box.
        public List<NeroField> NeroFields { get; } = [];

        public List<(long Offset, long Length, Node Node)> NeroCovers { get; } = [];

        public int? NeroSegment { get; set; }

        public int NeroFieldCount { get; set; }

        public Dictionary<string, string> ItunesText { get; } = [];

        public List<(long Offset, long Length)> ItunesCovers { get; } = [];

        public List<(string Title, byte[] Raw)> ChapterTitles { get; } = [];

        public bool HasChapterList { get; set; }

        public EncodingParams? EncodingParams { get; set; }

        // The sample entry whose boxes are being read, which its esds box describes.
        public SampleEntry? CurrentEntry { get; set; }

        // Whether the box being read lies in a minf box, whose dinf box holds the track's data references.
        public bool IsInMediaInformation { get; set; }

        // Whether the box being read lies in a sinf box (a frma box in QuickTime's wave box is no protection).
        public bool InSinf { get; set; }

        // The tlou and alou boxes of version 1 or later that the ludt box being read holds so far (ISO/IEC 14496-12 12.2.7.2 allows one of each).
        public HashSet<string> LoudnessBoxes { get; } = [];

        // Whether an mehd box states the fragmented movie's duration.
        public bool HasMovieExtendsHeader { get; set; }

        // The type of the box whose children are being read.
        public string? ParentType { get; set; }

        // The DRM systems the file's pssh boxes name, in file order; the tracks whose track fragments hold something that says their samples are protected;
        // whether a box outside any track and track fragment does (it is taken to apply to every track); and whether a track fragment has no tfhd box.
        public List<string> Systems { get; } = [];

        public HashSet<string> SystemSet { get; } = [];

        public HashSet<uint> ProtectedTracks { get; } = [];

        public bool DoesEveryTrackHaveProtectingEvidence { get; set; }

        public bool IsFragmentHeaderMissing { get; set; }

        // Whether a sinf or schm box lies outside any track, sample entry and track fragment (it is taken to apply to every track).
        public bool DoesEveryTrackHaveProtectionScheme { get; set; }

        // The sample descriptions the track fragments of each track use (tfhd, else trex).
        public Dictionary<uint, HashSet<uint>> FragmentDescriptions { get; } = [];
    }

    private sealed class Track(Node box)
    {
        // The sample rate of the track's stream as the codec parser reports it, 0 where the track has none or several streams.
        public double StreamRate { get; set; }

        public Node Box => box;

        // What the track's ludt box and items state about gain and loudness; the track's streams list it.
        public StatedLevelList Stated { get; } = new();

        public StatedLevelText.ReplayGain? ReplayGain { get; set; }

        public bool IsEditListRepeated { get; set; }

        // Where the entries of the track's dref box say the media data is, null without one.
        public List<DataPlace>? DataReferences { get; set; }

        // The identifiers of the imda boxes that the entries of the dref box name, by data reference (from 1).
        public Dictionary<int, uint> ImdaReferences { get; } = [];

        // The sample descriptions whose data reference names another file or an imda box that the file does not have: their samples are not read.
        public HashSet<uint> ElsewhereDescriptions { get; } = [];

        // The sample descriptions whose chunk offsets count from the payload of an imda box: where that payload starts.
        public Dictionary<uint, long> ImdaBases { get; } = [];

        public uint? Id { get; set; }

        public string? Handler { get; set; }

        public uint Timescale { get; set; }

        public ulong? MediaDuration { get; set; }

        public ulong? TrackDuration { get; set; }

        public Node? MediaHeader { get; set; }

        public Node? TrackHeader { get; set; }

        public List<SampleEntry> Entries { get; } = [];

        // The sample descriptions in use whose coding or configuration differs from that of the entry the track is read by: their samples are not analyzed.
        public HashSet<uint> OtherDescriptions { get; } = [];

        // The sample description indexes (from 1) that the track's chunks and fragments give their samples, as Decide collects them.
        public IReadOnlySet<uint> UsedDescriptions { get; set; } = new HashSet<uint>();

        // The samples of those descriptions, the file offsets of the read samples that follow one of them, and whether the track's last sample is one.
        public long OtherSamples { get; set; }

        public SortedSet<long> AfterOtherSamples { get; } = [];

        public bool EndsInOtherSamples { get; set; }

        public List<(uint Count, uint Delta)>? TimeToSample { get; set; }

        public Node? TimeToSampleNode { get; set; }

        public List<(uint FirstChunk, uint Samples, uint Description)>? SampleToChunk { get; set; }

        public Node? SampleToChunkNode { get; set; }

        public uint SampleSize { get; set; }

        public uint SampleCount { get; set; }

        public int[]? Sizes { get; set; }

        public Node? SampleSizeNode { get; set; }

        public long[]? ChunkOffsets { get; set; }

        // Which description of the audio pre-roll group each sample names, where the sample table has an sbgp or csgp box of type prol.
        public GroupRuns? PreRollRuns { get; set; }

        // Whether a csgp box of a version that is not read stands in the sample table: where no other box gives the runs, the samples' groups are unknown.
        public bool HasUnreadCompactGroups { get; set; }

        // The description of the samples in no run: default_group_description_index of the prol sgpd box, 0 for none (ISO/IEC 14496-12 8.9.3.3).
        public uint PreRollDefault { get; set; }

        // The sample numbers of the stss box (from 1, as stored), where the track has one.
        public uint[]? SyncSamples { get; set; }

        public bool HasSyncSampleBox { get; set; }

        public Node? ChunkOffsetNode { get; set; }

        public List<(uint Count, long Offset)>? CompositionOffsets { get; set; }

        public List<Edit>? Edits { get; set; }

        public Node? EditListNode { get; set; }

        public List<(string Type, int Distance, Node Node)> Rolls { get; } = [];

        public ChunkedList<FragmentSample> FragmentSamples { get; } = new();

        // The samples of track fragments whose data is not in this file, counted by sample description and never kept; and whether
        // any of them came after the last kept sample.
        public SortedDictionary<uint, long> ElsewhereFragmentSamples { get; } = [];

        public bool HasElsewhereSinceSample { get; set; }

        // What the fragments of the track hold past the cap on kept samples: counted for the stream's figures, never kept.
        public long UnkeptSamples { get; set; }

        public long UnkeptBytes { get; set; }

        public ulong UnkeptDuration { get; set; }

        // The durations of all samples the track's runs state, in the media's timescale, kept or not: the media's duration of a fragmented file (ISO/IEC 14496-12 8.8.8).
        public ulong FragmentDuration { get; set; }

        // Where the media timeline of the fragments ends: the largest of each fragment's tfdt (else where the previous one ended) plus its runs' durations.
        public ulong FragmentEnd { get; set; }

        // The fragment samples of no bytes, counted and not stored.
        public long EmptyFragmentSamples { get; set; }

        // What the budget of sample bytes allowed this track's sample tables, fixed when its ranges are collected so that its packets stop at the same sample.
        public long SampleBudget { get; set; }

        public Node? FirstFragment { get; set; }

        // Whether anything inside the track says that its samples are protected: a seig sample group description that protects, cannot be read or is of
        // a version the project does not know (wherever in the track it lies), or a sample encryption box.
        public bool HasProtectingEvidence { get; set; }

        // Whether a sinf or schm box lies in the track outside any sample entry, which says that its samples are protected by a scheme.
        public bool HasProtectionScheme { get; set; }

        // The sample entry the track is read through, once routed.
        public SampleEntry? ReadEntry { get; set; }
    }

    // One sample description of a track's stsd box: its format, the fields of an audio sample entry
    // and, for MPEG-4 audio, what its esds box says.
    private sealed class SampleEntry(string format, Node node)
    {
        public string Format => format;

        public Node Node => node;

        // The protection scheme information of a protected entry.
        public EntryProtection? Protection { get; set; }

        // The formats the frma boxes of the entry's rinf and cinf boxes name (ISO/IEC 14496-12 13.5, 13.6).
        public List<string> WrappedFormats { get; } = [];

        // The coding the samples have once decrypted: the original format a protected entry names, and for Audible's
        // aavd, whose layout is that of mp4a (GStreamer's qtdemux reads it so), mp4a.
        public string EffectiveFormat => Unwrapped ?? Protection?.OriginalFormat ?? (format == "aavd" ? "mp4a" : format);

        // The format behind restriction and incompleteness, which can stand around one another and around encryption (13.5.2, 13.6.1): the first one that is no wrapper itself.
        // A rinf or cinf box means nothing in an entry that is neither.
        private string? Unwrapped => IsWrapper(Format) || IsWrapper(Protection?.OriginalFormat)
            ? WrappedFormats.Prepend(Protection?.OriginalFormat).FirstOrDefault(f => f is not null && !IsWrapper(f) && f != "enca")
            : null;

        public static bool IsWrapper(string? format) => format is "resa" or "icpa";

        public int Channels { get; set; }

        // The entry's data reference, counted from 1.
        public int DataReferenceIndex { get; set; }

        // Whether the entry's channel count must be correct: ISO/IEC 14496-12's AudioSampleEntryV1 (entry version 1 outside QuickTime's layout), against version 0's,
        // whose count a codec that states its own may override (ISO/IEC 14496-12 12.2.3).
        public bool IsChannelCountBinding { get; set; }

        public int SampleSize { get; set; }

        public double SampleRate { get; set; }

        // Whether an srat box gave the rate, which a 16.16 field cannot hold above 65,535 Hz (ISO/IEC 14496-12 12.2.3).
        public bool HasSamplingRateBox { get; set; }

        public int? ObjectType { get; set; }

        public MappedBytes? DecoderSpecificInfo { get; set; }

        public Node? DecoderSpecificInfoNode { get; set; }

        public uint? MaxBitrate { get; set; }

        public uint? AverageBitrate { get; set; }

        // The DecoderConfigDescriptor's byte of stream type, upstream flag and reserved bit, and the sbtd box.
        public int? StreamTypeByte { get; set; }

        public Node? SourceBitDepthNode { get; set; }

        // The speakers a chan or chnl box in the entry states, the box's node and its type.
        public IReadOnlyList<Speaker>? Layout { get; set; }

        // False where the chnl box says that the channels are in the codec's own order.
        public bool IsLayoutInListedOrder { get; set; } = true;

        // The channels a downmix starts from, and their speakers, as the chnl box states them (ISO/IEC 14496-12 12.2.4, 12.2.5).
        public int? BaseChannels { get; set; }

        public IReadOnlyList<Speaker>? BaseLayout { get; set; }

        public Node? LayoutNode { get; set; }

        public string? LayoutBox { get; set; }

        // The pcmC box (ISO/IEC 23003-5): whether the samples are little-endian and the bits of a sample, or null without the box.
        public (bool IsLittleEndian, int Bits)? PcmConfiguration { get; set; }

        // QuickTime's enda box (inside the wave box of a version 1 entry): whether the samples are little-endian, or null without the box.
        public bool? IsLittleEndianByEnda { get; set; }

        // QuickTime's sound sample description version 2: the format flags, bits per channel, bytes and frames per audio packet, which a linear PCM entry (lpcm) describes
        // its samples by.
        public (uint Flags, uint Bits, uint BytesPerPacket, uint FramesPerPacket)? LpcmFormat { get; set; }
    }

    // What one sinf box of an entry holds of its schm and schi boxes.
    private sealed class SchemeBoxes(Node sinf)
    {
        public Node SinfNode => sinf;

        public string? SchemeType { get; set; }

        public bool HasSchemeInformation { get; set; }
    }

    // What the sinf boxes of an entry say: the first one's node, the original format, the scheme and the track encryption defaults.
    private sealed class EntryProtection(Node sinf)
    {
        public Node SinfNode => sinf;

        public string? OriginalFormat { get; set; }

        public string? SchemeType { get; set; }

        public Node? SchemeNode { get; set; }

        // What each sinf box of the entry holds of schm and schi, which 13.4.2.1 asks of each box by itself.
        public List<SchemeBoxes> Boxes { get; } = [];

        public TrackEncryptionInfo? Encryption { get; set; }

        // Everything the entry's sinf boxes state (an entry may hold several, and a sinf box several of each): every original format, scheme type
        // and track encryption default. The entry is clear only if they all agree that it is.
        public List<string> OriginalFormats { get; } = [];

        public List<string> SchemeTypes { get; } = [];

        public List<(int IsProtected, int IvSize)> TrackEncryptions { get; } = [];
    }

    private sealed record TrackEncryptionInfo(int IsProtected, Node Node);

    private enum DataPlace
    {
        ThisFile,
        OtherFile,
        ImdaById,
        ImdaByFragment,
    }

    private readonly record struct Edit(ulong SegmentDuration, long MediaTime, double Rate);

    // Description: the sample description the sample's track fragment uses. FollowsElsewhere: samples that are not in this file come before it.
    private readonly record struct FragmentSample(long Offset, int Size, bool? IsSync = null, uint Description = 1, bool FollowsElsewhere = false);

    private sealed record FragmentRun(long? DataOffset, uint Count, List<uint>? Sizes, List<uint>? Durations, Node Node, List<uint>? Flags = null, uint? FirstFlags = null);

    private sealed record TrackDefaults(uint Description, uint Duration, uint Size, uint Flags);

    // A track fragment as its boxes are read, and the moof it belongs to.
    private sealed class FragmentTrack(Node node, (long Offset, Node Node)? moof)
    {
        public Node Node => node;

        public (long Offset, Node Node)? Moof => moof;

        public uint TrackId { get; set; }

        // What the tfhd box states, else what the track's trex box gives.
        public uint? Description { get; set; }

        // Whether the fragment has a tfhd box (without one its track is not known), and whether anything in it says its samples are protected.
        public bool HasHeader { get; set; }

        // How many tfhd boxes the fragment holds (a fragment has one), and whether it lies inside a trak box.
        public int HeaderCount { get; set; }

        public bool IsInTrack { get; set; }

        // Whether the fragment lies in another track fragment, where ISO/IEC 14496-12 8.8.6 does not place it.
        public bool IsMisplaced { get; set; }

        public bool HasProtectingEvidence { get; set; }

        public ulong? BaseDataOffset { get; set; }

        public bool BaseIsMoof { get; set; }

        public uint? DefaultSize { get; set; }

        public uint? DefaultDuration { get; set; }

        public uint? DefaultFlags { get; set; }

        // The tfdt box's base media decode time, where the fragment has one.
        public ulong? DecodeTime { get; set; }

        // Each run's data offset, sample count, and the samples' sizes and durations where the run states them.
        public List<FragmentRun> Runs { get; } = [];
    }

    // iTunSMPB: the encoder delay, padding and the samples between them, in the hexadecimal words
    // Apple's encoder writes.
    private sealed record GaplessInfo(long Delay, long Padding, long Samples, Node Node);

    private sealed class NeroField(string key, string text, Node node, int? segment)
    {
        public string Key { get; } = key;

        public string Text { get; } = text;

        public Node Node { get; } = node;

        // The segment's number, -1 for a segment without a header; null for a field of the box itself.
        public int? Segment { get; set; } = segment;
    }

    // Apple's Encoding Params: the encoder's bitrate mode (acbf) and bitrate (brat).
    private sealed record EncodingParams(int? Mode, long? Bitrate, Node Node);
}
