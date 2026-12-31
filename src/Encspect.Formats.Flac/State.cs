using Encspect.Core;

namespace Encspect.Formats.Flac;

// The names the checksums of a FLAC stream are declared with, which the decoder's results use too.
internal static class ChecksumNames
{
    public const string HeaderCrc8 = "frame header CRC-8";
    public const string FrameCrc16 = "frame CRC-16";
    public const string StreamInfoMd5 = "STREAMINFO MD5";
}

// The state of one analysis: the records the nodes are built from, the figures worked out as frames are read, and the session the frames
// are handed to. Shared by the raw format parser and the Ogg codec parser, which differ in how they find frames.
internal sealed class State
{
    // Frames past these are kept as 56-byte entries without their subframes.
    public const int MaxDetailedFrames = 4096;

    public State(AnalysisContext context, bool isContained)
    {
        Context = context;
        IsContained = isContained;
    }

    public AnalysisContext Context { get; }

    // The node of the stream, which holds the frames; set before the first frame is read.
    public Node Stream { get; set; } = null!;

    public bool IsContained { get; }

    // CodecConfiguration.IsStatedForPart: STREAMINFO's figures hold for one part of the stream only, so nothing is checked against them.
    public bool IsStatedForPart { get; init; }

    public Records Records { get; } = new();

    public ChunkedList<Entry> Entries => Records.Entries;

    public FindingCollector Findings { get; } = new();

    // The nodes before the frames: the marker, the metadata blocks, then the encoder, the writer and the statistics.
    public List<Node> Leading { get; } = [];

    // The container's node for the bytes of the metadata blocks where they lie apart from the stream's own node (MP4's dfLa box in moov, the samples in mdat), or null.
    public Node? HeaderParent { get; set; }

    // Adds a node before the frames: to the stream node's leading nodes, or, in a stream a container holds, to the container's node, or to the node of the box that holds the
    // metadata blocks where the node's bytes lie outside the stream's.
    public void AddLeading(Node node)
    {
        if (IsContained)
        {
            (HeaderParent is { } holder && (node.Offset < Stream.Offset || node.End > Stream.End) ? holder : Stream).Add(node);
        }
        else
        {
            Leading.Add(node);
        }
    }

    public StreamInfoBlock? Info { get; private set; }

    // The Vorbis comment the stream holds (the first), whose vendor string and ENCODER field name the encoder.
    public Node? CommentTag { get; set; }

    private readonly Dictionary<int, int> _seen = [];

    // Counts a metadata block of a type and returns how many of the type have been read.
    public int Seen(int type) => _seen[type] = _seen.GetValueOrDefault(type) + 1;

    public MappedBytes? InfoBytes { get; private set; }

    public Node? Md5Node { get; set; }

    // Whether a "riff" application block held the data chunk's header: a fact chunk after it is not before the data.
    public bool IsRiffDataSeen { get; set; }

    public IDecodeSession? Session { get; private set; }

    public int MetadataBlocks { get; set; }

    public long ProbedBytes { get; set; }

    public bool IsProbeLimitReached { get; set; }

    // Counts over the frames.
    public long Frames { get; private set; }

    public long CutFrames { get; private set; }

    public long Samples { get; private set; }

    // The block sizes of the frames that are cut or unreadable (design: docs/design/samples-definition.md); part of Samples.
    public long LostSamples { get; private set; }

    public long Crc8Failures { get; private set; }

    public long Crc16Failures { get; private set; }

    public long UnreadableFrames { get; private set; }

    // Bytes of the stream that were not read as a frame or a metadata block and so may have held audio: skipped, after a tag inside the data, or after
    // the frame or block of an Ogg packet.
    public long UnreadBytes { get; set; }

    public bool HasGap { get; private set; }

    public long VariableFrames { get; private set; }

    public long[] AssignmentFrames { get; } = new long[4];

    // Frames of a stereo stream, counted from frame 0 without a gap before them, that libFLAC's adaptive levels (-M) before 1.5.0 could not have written: they try
    // every assignment only on every Nth frame (N is 0.4 s in frames) and otherwise keep left/right where the frame before was left/right and write mid/side
    // elsewhere, so a left/side or side/right frame between two such frames, or a change between left/right and another assignment, is a break.
    public long AdaptiveBreaks { get; private set; }

    // The left/side and side/right frames of a stereo stream whose header CRC-8 holds and that are neither cut nor unreadable: releases 1.4.0 and later never write them at levels 1 and 4.
    public long SideFrames { get; private set; }

    private ChannelAssignment _previousAssignment;
    private bool _hasPreviousAssignment;

    public static readonly Category[] StereoCodings =
    [
        new("Left/right stereo", Explain.StatIndependent) { Topic = Topics.ChannelAssignment },
        new("Left/side stereo", Explain.StatLeftSide) { Topic = "left-side-stereo" },
        new("Side/right stereo", Explain.StatSideRight) { Topic = Topics.ChannelAssignment },
        new("Mid/side stereo", Explain.StatMidSide) { Topic = Topics.MidSideStereo },
    ];

    // The channel assignment of each frame of two channels that the series of bitrates has a point for.
    public UnitCategoryTally Stereo { get; } = new("Stereo Coding", StereoCodings, "frame", GraphConcept.StereoCoding);

    public long[] SubframeTypes { get; } = new long[4];

    public long WastedSubframes { get; private set; }

    // The wasted bits of every subframe as coded (a side channel as the side channel it is), the changes between a channel's consecutive frames and where they fall.
    public WastedBitsTally Wasted { get; } = new();

    public long Subframes { get; private set; }

    public long LpcOrderTotal { get; private set; }

    public int LpcOrderMax { get; private set; }

    public int LpcPrecisionMin { get; private set; } = int.MaxValue;

    public int LpcPrecisionMax { get; private set; }

    public long[] FixedOrders { get; } = new long[5];

    public long[] PartitionOrders { get; } = new long[16];

    public long ResidualSubframes { get; private set; }

    public long Rice2Subframes { get; private set; }

    public long EscapedPartitions { get; private set; }

    public int MinBlockSize { get; private set; } = int.MaxValue;

    // The first frame's block size, how many frames differ from it, and whether the latest does: a stream of one block size has at most its last frame different.
    public int FirstBlockSize { get; private set; }

    public long DifferentBlockFrames { get; private set; }

    public bool IsLatestBlockDifferent { get; private set; }

    public int MaxBlockSize { get; private set; }

    public int FirstChannels { get; private set; }

    public int FirstBits { get; private set; }

    public int FirstRate { get; private set; }

    public int MaxFrameLength { get; private set; }

    public int MinFrameLength { get; private set; } = int.MaxValue;

    public bool IsFirstSampleKnown { get; private set; }

    public long FirstSample { get; private set; }

    public StreamFigures? Figures { get; private set; }

    // The series of the subframes, one unit for each frame that has a bitrate point.
    public PredictionSeries? Prediction { get; private set; }

    public long NextSample { get; private set; }

    private bool _hasFrame;
    private bool _firstStrategy;
    // While STREAMINFO's block sizes differ and the headers say fixed, until two adjoining frames settle what their numbers count.
    private bool _isUndecided;
    private bool _isPlaced;
    private bool _isLastPairSamples;

    // The second frame of the first pair that counted samples.
    private int _samplesAt = -1;
    private HashSet<int>? _pendingLosses;
    private int _previousBlockSize;
    private int _previousNode = -1;

    // The block size that frame numbers count in when the stream has fixed block sizes: STREAMINFO's maximum, or the first frame's.
    private int _fixedBlockSize;

    public void SetStreamInfo(in StreamInfoBlock info, MappedBytes bytes)
    {
        Info = info;
        InfoBytes = bytes;
        Records.StreamRate = info.SampleRate;
        Records.StreamBits = info.BitsPerSample;
    }

    // The frames that wait for the session: damaged ones that state another layout than STREAMINFO, before any frame could decide which of the two is right.
    private const int MaxHeldFrames = 64;
    private readonly List<CodedFrame> _held = [];
    private long _heldBytes;

    // The channels and bit depth the audio has: those of the first frame whose checksums hold, where it differs from STREAMINFO (which is then wrong
    // about the frames, flac.frame-differs-from-streaminfo), else STREAMINFO's; the first frame's where the stream has no STREAMINFO.
    public int Channels { get; private set; }

    public int Bits { get; private set; }

    // Starts the decoding of the stream: `isIntact` says whether the header CRC-8 and CRC-16 of the frame `first` hold. The frames held until now are decoded.
    public void StartSession(in FrameHeader first, bool isIntact)
    {
        if (Session is not null)
        {
            return;
        }

        int channels = isIntact || Info is null ? first.Channels : Info.Value.Channels;
        int bits = isIntact || Info is null ? first.BitsPerSample : Info.Value.BitsPerSample;
        Channels = channels;
        Bits = bits;
        Session = Context.StartDecoding(FlacCodecParser.CodecId, new DecodeSetup
        {
            Stream = Stream,
            Channels = channels,
            BitsPerSample = bits,
            Samples = !IsStatedForPart && Info is { TotalSamples: > 0 } info ? info.TotalSamples : null,
            Configuration = IsStatedForPart && InfoBytes is { } stated ? WithoutMd5(stated) : InfoBytes,
        });
        foreach (CodedFrame frame in _held)
        {
            if (Session.IsDecoding)
            {
                Session.Decode(frame);
            }
        }

        _held.Clear();
    }

    public bool IsHoldingFrames => _held.Count > 0;

    // Whether the frame, damaged, leaves the layout undecided: it states another one than STREAMINFO, or follows one that did.
    private bool IsLayoutOpen(in FrameHeader header, int length) =>
        Info is { } info && (_held.Count > 0 || header.Channels != info.Channels || header.BitsPerSample != info.BitsPerSample)
        && _held.Count < MaxHeldFrames && _heldBytes + length <= FrameWalker.MaxFrameBytes;

    // The frame's bytes lie in a window that moves on, so a held frame needs its own copy.
    private static MappedBytes Copy(MappedBytes bytes) =>
        bytes.IsOpaque ? MappedBytes.Opaque(bytes.Span.ToArray(), bytes.FileStart, bytes.FileEnd) : new MappedBytes(bytes.Span.ToArray(), bytes.FileRanges(), bytes.FileEnd);

    // The decoder compares the MD5 it is handed; an MD5 of 0 is one that was not stored.
    private static MappedBytes WithoutMd5(MappedBytes info)
    {
        byte[] bytes = info.Span.ToArray();
        bytes.AsSpan(StreamInfoBlock.Md5Offset, StreamInfoBlock.Md5Length).Clear();
        return new MappedBytes(bytes, info.FileStart);
    }

    // A stream without a frame has STREAMINFO's figures; it gets its session when its end is reached.
    public void StartSession()
    {
        if (Info is { } info)
        {
            StartSession(new FrameHeader { ChannelCode = info.Channels - 1, BitsPerSample = info.BitsPerSample }, isIntact: false);
        }
    }

    public void AddSkipped(long offset, long length, string? reason = null)
    {
        int index = Entries.Count;
        Entries.Add(new Entry { Kind = EntryKind.Skipped, Offset = offset, Length = length, Detail = -1 });
        UnreadBytes += length;
        Records records = Records;
        long framesBefore = Frames;
        Findings.Add(Severity.Warning, "flac.data-skipped", () => Nodes.Skipped(records, index), count =>
            $"{Counts.Of(length, "byte", "bytes")} at 0x{offset:X} {Counts.Agree(length, "holds", "hold")} no frame{(count > 1 ? $", and {Counts.Of(count - 1, "more such stretch", "more such stretches")} {Counts.Agree(count - 1, "does", "do")}" : string.Empty)}; {(Frames > framesBefore ? "frames are found again after" : "no frame follows")} {(length == 1 && count == 1 ? "it" : "them")}.{(reason is null ? string.Empty : $" {reason}")}");
    }

    private void TrackAdaptive(in FrameHeader header, long first, bool followsGap)
    {
        if (header.Channels != 2 || header.IsVariable || _isUndecided || Records.IsNumberedBySample || followsGap || FirstSample != 0 || FirstBlockSize <= 0 || first % FirstBlockSize != 0)
        {
            _hasPreviousAssignment = false;
            return;
        }

        // The same arithmetic as the encoder's: the double product of the rate and 0.4, over the block size, plus one half, truncated.
        long frames = Math.Max(1, (long)((double)FirstRate * 0.4 / FirstBlockSize + 0.5));
        long number = first / FirstBlockSize;
        if (_hasPreviousAssignment && number % frames != 0
            && (header.Assignment is ChannelAssignment.LeftSide or ChannelAssignment.SideRight
                || (header.Assignment == ChannelAssignment.Independent) != (_previousAssignment == ChannelAssignment.Independent)))
        {
            AdaptiveBreaks++;
        }

        _previousAssignment = header.Assignment;
        _hasPreviousAssignment = true;
    }

    // Frames that adjoin, with no loss between them and both headers' CRC-8 holding: a number that grows by 1 counts frames, and two such steps in a row by the
    // earlier frame's block size count samples (one alone can be a fixed stream that lost as many frames as its block size has samples, less one).
    private void ReadNumbering(in FrameHeader header, int index, bool followsLoss)
    {
        Entry previous = Records.Entries[index - 1];
        bool isPair = !followsLoss && previous.Kind == EntryKind.Frame && (previous.Status & EntryStatus.Crc8Fails) == 0 && header.StoredCrc8 == header.ComputedCrc8
            && !previous.IsVariable && !header.IsVariable;
        long step = isPair ? header.Number - previous.Number : 0;
        if (step == 1)
        {
            Settle(countsSamples: false);
        }
        else if (isPair && step == previous.BlockSize)
        {
            if (_samplesAt < 0)
            {
                _samplesAt = index;
            }

            if (_isLastPairSamples)
            {
                Settle(countsSamples: true);
            }
        }

        _isLastPairSamples = isPair && step == previous.BlockSize;
    }

    // Judges the positions of the frames added while what their numbers count was open.
    private void Settle(bool countsSamples)
    {
        _isUndecided = false;
        Records records = Records;
        if (countsSamples)
        {
            records.IsNumberedBySample = true;
            int index = _samplesAt;
            long offset = records.Entries[index].Offset;
            Findings.Add(Severity.Info, "flac.unmarked-variable-block-size", () => Nodes.Frame(records, index), _ =>
                $"The frame at 0x{offset:X} says the stream has fixed block sizes, but its number counts samples and STREAMINFO's block sizes differ: variable block sizes as written before July 2007, when headers had no bit for them (RFC 9639, Appendix B.1). The numbers of all frames are read as sample numbers.");
        }

        NextSample = 0;
        _isPlaced = false;
        for (int i = 0; i < records.Entries.Count; i++)
        {
            if (i % 4096 == 4095)
            {
                Context.CancellationToken.ThrowIfCancellationRequested();
            }

            Entry e = records.Entries[i];
            if (e.Kind != EntryKind.Frame)
            {
                continue;
            }

            if (countsSamples && !e.IsVariable)
            {
                VariableFrames++;
            }

            long first = e.IsVariable || countsSamples ? e.Number : e.Number * _fixedBlockSize;
            EntryStatus status = Place(i, e.Offset, first, e.BlockSize, _pendingLosses?.Contains(i) == true)
                ? e.Status | EntryStatus.FollowsGap
                : e.Status & ~EntryStatus.FollowsGap;
            records.Entries.Set(i, e with { Status = status });
        }

        _pendingLosses = null;
    }

    // The end of the stream: one pair that steps by a block size stands where no other pair says otherwise.
    public void FinishNumbering()
    {
        if (_isUndecided)
        {
            Settle(countsSamples: _samplesAt >= 0);
        }
    }

    // Puts the frame at its position after the frames before it, and reports a gap: whether one precedes it.
    private bool Place(int index, long offset, long first, int blockSize, bool followsLoss)
    {
        Records records = Records;
        bool followsGap = followsLoss;
        HasGap |= followsLoss;
        if (!_isPlaced)
        {
            _isPlaced = true;
            FirstSample = first;
            if (first != 0)
            {
                followsGap = true;
                HasGap = true;
                Findings.Add(Severity.Info, "flac.first-sample-not-zero", () => Nodes.Frame(records, index), _ =>
                    $"The first frame, at 0x{offset:X}, starts at sample {Counts.Number(first)} instead of 0{(followsLoss ? ": the container lost data before it, or the stream was cut out of a longer one" : ", as in a stream cut out of a longer one")}.");
            }
        }
        else if (first != NextSample)
        {
            followsGap = true;
            HasGap = true;
            long expected = NextSample;
            Findings.Add(Severity.Warning, "flac.sample-number-discontinuity", () => Nodes.Frame(records, index), count =>
                $"The frame at 0x{offset:X} starts at sample {Counts.Number(first)}, but the frame before it ends at {Counts.Number(expected)}: {(first > expected ? $"{Counts.Of(first - expected, "sample", "samples")} {Counts.Agree(first - expected, "is", "are")} missing{StreamInfo.AmountSuffix(first - expected, 0, Info is { SampleRate: > 0 } info ? info.SampleRate : FirstRate)}" : "the frames overlap or are out of order")}{(count > 1 ? $", and {Counts.Of(count - 1, "more frame", "more frames")} {Counts.Agree(count - 1, "breaks", "break")} the sequence" : string.Empty)}.");
        }

        NextSample = first + blockSize;
        return followsGap;
    }

    // Whether what the numbers of headers that say fixed block sizes count is still to be settled.
    public bool IsNumberingOpen => _isUndecided;

    // The block size that a frame number counts in.
    public int FixedBlockSize => _fixedBlockSize;

    // Adds a frame, in stream order. failsContainerChecksum: the container's check over the frame's packet failed (MappedBytes.FailsChecksum), which keeps the frame out of the measurements like its own CRC-16 does and is no tally of the stream's. bytes are the frame's bytes to its end, as far as it has one; for a cut frame, as far as the data goes.
    public void AddFrame(MappedBytes bytes, in FrameHeader header, in FrameWalk walk, ReadOnlySpan<SubframeFacts> facts, EntryStatus status, PartitionLog[]? logs, bool followsLoss = false, bool failsContainerChecksum = false)
    {
        int index = Entries.Count;
        long offset = bytes.FileStart;
        long length = bytes.FileEnd - bytes.FileStart;

        // The frame's own bytes: a frame that spans Ogg pages covers more of the file than it holds.
        int coded = bytes.Length;
        bool isCut = (status & EntryStatus.Cut) != 0;
        bool isWalked = walk.IsComplete && (status & (EntryStatus.Unreadable | EntryStatus.ExtentFound)) == 0;
        if (Session is null)
        {
            bool isIntact = header.StoredCrc8 == header.ComputedCrc8 && walk.IsComplete && walk.Crc16Holds;
            if (isIntact || !IsLayoutOpen(header, bytes.Length))
            {
                StartSession(header, isIntact);
            }
        }

        if (!_hasFrame)
        {
            _firstStrategy = header.IsVariable;
            _fixedBlockSize = Info is { MaxBlockSize: > 0 } info ? info.MaxBlockSize : header.BlockSize;
            FirstChannels = header.Channels;
            FirstBits = header.BitsPerSample;
            FirstRate = header.SampleRate;
        }

        // Before July 2007 variable block sizes had no bit of their own (RFC 9639, Appendix B.1; Flake 0.11 writes this): the header says fixed, the coded number counts
        // samples and STREAMINFO's two block sizes differ. Two adjoining frames settle what the numbers count: see Settle.
        if (!_hasFrame)
        {
            _isUndecided = !header.IsVariable && Info is { } sizes && sizes.MinBlockSize != sizes.MaxBlockSize;
        }
        else if (_isUndecided)
        {
            ReadNumbering(header, index, followsLoss);
        }

        bool followsGap;
        Records records = Records;
        long first;
        if (_isUndecided)
        {
            // Until then the number is read as libFLAC reads it, as a sample number, for what is fed as the frames pass; the gaps are judged once it is settled.
            first = header.Number;
            followsGap = followsLoss || (_hasFrame ? first != NextSample : first != 0);
            NextSample = first + header.BlockSize;
            if (followsLoss)
            {
                (_pendingLosses ??= []).Add(index);
            }
        }
        else
        {
            first = header.IsVariable || Records.IsNumberedBySample ? header.Number : header.Number * _fixedBlockSize;
            followsGap = Place(index, offset, first, header.BlockSize, followsLoss);
        }

        if (followsGap)
        {
            status |= EntryStatus.FollowsGap;
        }

        bool isVariable = header.IsVariable;
        bool firstIsVariable = _firstStrategy;
        if (_hasFrame && isVariable != firstIsVariable)
        {
            Findings.Add(Severity.Warning, "flac.blocking-strategy-changes", () => Nodes.Frame(records, index), _ =>
                $"The frame at 0x{offset:X} uses {(isVariable ? "variable" : "fixed")} block sizes, but the stream began with {(firstIsVariable ? "variable" : "fixed")} ones; a stream uses one blocking strategy.");
        }

        if (!_hasFrame)
        {
            FirstBlockSize = header.BlockSize;
        }

        IsLatestBlockDifferent = header.BlockSize != FirstBlockSize;
        if (IsLatestBlockDifferent)
        {
            DifferentBlockFrames++;
        }

        _hasFrame = true;

        CheckAgainstStreamInfo(header, coded, offset, index, isCut);
        if (_previousBlockSize != 0 && !IsStatedForPart && Info is { MinBlockSize: > 0 } minimum && _previousBlockSize < minimum.MinBlockSize && !isCut)
        {
            int previousSize = _previousBlockSize;
            int previousIndex = _previousNode;
            Findings.Add(Severity.Warning, "flac.block-size-out-of-range", () => Nodes.Frame(records, previousIndex), _ =>
                $"A frame before the last has {Counts.Of(previousSize, "sample", "samples")}, fewer than the {Counts.Number(minimum.MinBlockSize)} STREAMINFO gives as the smallest block size; only the last frame may be shorter.");
        }

        _previousBlockSize = header.BlockSize;
        _previousNode = index;

        ushort stored = 0;
        ushort computed = 0;
        if (!isCut && coded >= header.Length + 2)
        {
            ReadOnlySpan<byte> data = bytes.Span;
            stored = (ushort)((data[^2] << 8) | data[^1]);
            computed = walk.IsComplete && walk.Length == data.Length ? walk.ComputedCrc16 : FlacCrc.Crc16(data[..^2]);
            if (stored != computed)
            {
                status |= EntryStatus.Crc16Fails;
            }
        }
        else if (!isCut)
        {
            status |= EntryStatus.Cut;
            isCut = true;
        }

        if (walk.HasNonZeroPadding)
        {
            status |= EntryStatus.PaddingSet;
            Findings.Add(Severity.Info, "flac.padding-bits-set", () => Nodes.Frame(records, index), count =>
                $"The padding bits that bring the frame at 0x{offset:X} to a byte boundary are not all 0{(count > 1 ? $", and {Counts.Of(count - 1, "more frame", "more frames")} {Counts.Agree(count - 1, "has", "have")} the same fault" : string.Empty)}.");
        }

        Frames++;
        if (header.SampleRateBytes > 0 && header.SampleRate == 0)
        {
            Findings.Add(Severity.Info, "flac.sample-rate-zero", () => Nodes.Frame(records, index), count =>
                $"The header of the frame at 0x{offset:X} states the sample rate 0, which the specification allows for content that is not audio{(count > 1 ? $"; {Counts.Of(count - 1, "more frame", "more frames")} {Counts.Agree(count - 1, "does", "do")}" : string.Empty)}.");
        }

        if (header.StoredCrc8 != header.ComputedCrc8)
        {
            Crc8Failures++;
            status |= EntryStatus.Crc8Fails;
            byte storedCrc8 = header.StoredCrc8;
            byte computedCrc8 = header.ComputedCrc8;
            bool isCrc16Right = !isCut && (status & EntryStatus.Crc16Fails) == 0;
            Findings.Add(Severity.Warning, "flac.header-crc-mismatch", () => Nodes.Frame(records, index), count =>
                $"The header of the frame at 0x{offset:X} has the CRC-8 0x{storedCrc8:X2}, but 0x{computedCrc8:X2} is computed over it; {(isCrc16Right ? "the rest of the frame reads and holds its CRC-16" : "the frame has no CRC-16 that holds either")}{(count > 1 ? $"; {Counts.Of(count - 1, "more header", "more headers")} {Counts.Agree(count - 1, "differs", "differ")}" : string.Empty)}.");
        }

        Samples += header.BlockSize;
        if (isCut || (status & EntryStatus.Unreadable) != 0)
        {
            LostSamples += header.BlockSize;
        }

        if (isCut)
        {
            CutFrames++;
            long cutLength = length;
            int blockSize = header.BlockSize;
            Findings.Add(Severity.Warning, "flac.frame-cut", () => Nodes.Frame(records, index), _ =>
                $"The data ends inside the frame at 0x{offset:X}, after {Counts.Of(cutLength, "byte", "bytes")} of its {Counts.Of(blockSize, "sample", "samples")}.");
        }
        else
        {
            if ((status & EntryStatus.Crc16Fails) != 0)
            {
                Crc16Failures++;
                ushort storedCrc = stored;
                ushort computedCrc = computed;
                Findings.Add(Severity.Warning, "flac.crc16-mismatch", () => Nodes.Frame(records, index), count =>
                    $"The frame at 0x{offset:X} has the CRC-16 0x{storedCrc:X4}, but 0x{computedCrc:X4} is computed over it{(count > 1 ? $"; {Counts.Of(count - 1, "more frame", "more frames")} {Counts.Agree(count - 1, "differs", "differ")}" : string.Empty)}.");
            }

            MaxFrameLength = Math.Max(MaxFrameLength, coded);
            MinFrameLength = Math.Min(MinFrameLength, coded);
            Figures ??= new StreamFigures(Info is { SampleRate: > 0 } rate ? rate.SampleRate : header.SampleRate);
            Figures.Add(offset, coded * 8L, header.BlockSize);
            Prediction ??= new PredictionSeries(Info is { SampleRate: > 0 } known ? known.SampleRate : header.SampleRate);
            Stereo.Add(header.Channels == 2 ? (int)header.Assignment : null);
        }

        if (header.IsVariable || Records.IsNumberedBySample)
        {
            VariableFrames++;
        }

        AssignmentFrames[(int)header.Assignment]++;
        if (header.Assignment is ChannelAssignment.LeftSide or ChannelAssignment.SideRight && header.Channels == 2 && (status & (EntryStatus.Crc8Fails | EntryStatus.Cut | EntryStatus.Unreadable)) == 0)
        {
            SideFrames++;
        }

        TrackAdaptive(header, first, followsGap || (status & (EntryStatus.Crc8Fails | EntryStatus.Cut | EntryStatus.Unreadable)) != 0);
        MinBlockSize = Math.Min(MinBlockSize, header.BlockSize);
        MaxBlockSize = Math.Max(MaxBlockSize, header.BlockSize);
        int detail = -1;
        if (isWalked)
        {
            // The tallies and the series of the subframes cover the frames that have a bitrate point, so they stay equal.
            if (!isCut)
            {
                Count(facts[..header.Channels], first, header.Assignment);
                Prediction!.AddFrame(header.BlockSize, facts[..header.Channels]);
            }

            ReportResidualLimits(facts[..header.Channels], offset, index);
            if (index < MaxDetailedFrames && Records.Details.Count < MaxDetailedFrames)
            {
                detail = Records.Details.Count;
                Records.Details.Add(DetailOf(header, facts, logs));
            }
        }

        if (!isCut && !isWalked)
        {
            Prediction!.AddEmpty(header.BlockSize);
        }

        if ((status & EntryStatus.Unreadable) != 0)
        {
            UnreadableFrames++;
            SubframeFault fault = walk.Fault;
            int channel = walk.FaultChannel;
            int value = walk.FaultValue;
            Findings.Add(Severity.Warning, "flac.subframe-invalid", () => Nodes.Frame(records, index), count =>
                $"The frame at 0x{offset:X} cannot be read: {Describe(fault, channel, value)}{(count > 1 ? $"; {Counts.Of(count - 1, "more frame", "more frames")} {Counts.Agree(count - 1, "fails", "fail")} the same way" : string.Empty)}.", fault.ToString());
        }

        if (bytes.IsOpaque)
        {
            status |= EntryStatus.IsOpaque;
        }

        if (bytes.FileRanges() is { Count: > 1 } ranges)
        {
            status |= EntryStatus.HasRanges;
            Records.Ranges[index] = [.. ranges];
        }

        Entries.Add(new Entry
        {
            Kind = EntryKind.Frame,
            Status = status,
            Offset = offset,
            Length = length,
            Number = header.Number,
            BlockSize = header.BlockSize,
            StatedRate = header.SampleRateBytes > 0 ? header.SampleRate : 0,
            BlockSizeCode = (byte)header.BlockSizeCode,
            RateCode = (byte)header.SampleRateCode,
            ChannelCode = (byte)header.ChannelCode,
            SizeCode = (byte)header.SampleSizeCode,
            NumberLength = (byte)header.NumberLength,
            Crc8 = header.StoredCrc8,
            ComputedCrc8 = header.ComputedCrc8,
            IsVariable = header.IsVariable,
            Crc16 = stored,
            ComputedCrc16 = computed,
            Detail = detail,
        });

        if (Session is null or { IsDecoding: true })
        {
            var codedFrame = new CodedFrame(Session is null ? Copy(bytes) : bytes, "Frame", first, header.BlockSize)
            {
                IsDamaged = (status & (EntryStatus.Crc16Fails | EntryStatus.Cut | EntryStatus.Unreadable | EntryStatus.ExtentFound | EntryStatus.Crc8Fails)) != 0,
                FailsChecksum = (status & EntryStatus.Crc16Fails) != 0 || failsContainerChecksum,
                // A cut frame has no CRC-16 to compare (docs/design/damaged-units.md).
                IsInDoubt = (status & EntryStatus.Cut) != 0,
                FollowsGap = followsGap,
                IsWalked = walk.IsStored && isWalked,
                IsUnreadable = (status & EntryStatus.Unreadable) != 0,
            };
            if (Session is null)
            {
                _held.Add(codedFrame);
                _heldBytes += codedFrame.Bytes.Length;
            }
            else
            {
                Session.Decode(codedFrame);
            }
        }
    }

    public static string Describe(SubframeFault fault, int channel, int value) => fault == SubframeFault.EndsBeforeCrc ? "the data ends before the CRC-16 of the frame" : $"the subframe of channel {channel + 1} {fault switch
    {
        SubframeFault.Overrun => "runs past the data",
        SubframeFault.ReservedBit => "starts with a bit the specification reserves as 0",
        SubframeFault.ReservedType => $"has the type code {value}, which the specification reserves",
        SubframeFault.WastedBits => $"states {value} or more wasted bits, as many as a sample has bits or more",
        SubframeFault.Order => $"has the predictor order {value}, which is above the block size",
        SubframeFault.Precision => $"states the coefficient precision code {value}, which the specification forbids",
        SubframeFault.Shift => $"states the coefficient shift {value}, and a shift may not be negative",
        SubframeFault.ResidualMethod => $"has the residual coding method {value}, which the specification reserves",
        SubframeFault.PartitionOrder => $"has the partition order {value}, which does not divide the block into partitions that each hold the predictor order's samples",
        SubframeFault.ResidualOverflow => "has a Rice code whose value does not fit 32 bits",
        SubframeFault.TooLong => "is not over after 16 MiB, the most STREAMINFO can state for a frame",
        _ => "is damaged",
    }}";

    private void CheckAgainstStreamInfo(in FrameHeader header, long length, long offset, int index, bool isCut)
    {
        if (Info is not { } info)
        {
            return;
        }

        Records records = Records;
        if (!IsStatedForPart && header.BlockSize > info.MaxBlockSize && info.MaxBlockSize >= 16)
        {
            int size = header.BlockSize;
            Findings.Add(Severity.Warning, "flac.block-size-out-of-range", () => Nodes.Frame(records, index), _ =>
                $"The frame at 0x{offset:X} has {Counts.Of(size, "sample", "samples")}, more than the {Counts.Number(info.MaxBlockSize)} STREAMINFO gives as the largest block size.");
        }

        if (!isCut && !IsStatedForPart && ((info.MaxFrameSize != 0 && length > info.MaxFrameSize) || (info.MinFrameSize != 0 && length < info.MinFrameSize)))
        {
            Findings.Add(Severity.Warning, "flac.frame-size-out-of-range", () => Nodes.Frame(records, index), count =>
                $"The frame at 0x{offset:X} is {Counts.Of(length, "byte", "bytes")} long, outside the {Counts.Number(info.MinFrameSize)} to {Counts.Number(info.MaxFrameSize)} bytes STREAMINFO states{(count > 1 ? $"; {Counts.Of(count - 1, "more frame", "more frames")} {Counts.Agree(count - 1, "is", "are")} outside them" : string.Empty)}.");
        }

        void Differs(string problem, string text) =>
            Findings.Add(Severity.Warning, "flac.frame-differs-from-streaminfo", () => Nodes.Frame(records, index), count =>
                $"The frame at 0x{offset:X} {text}, but STREAMINFO says otherwise{(count > 1 ? $"; {Counts.Of(count - 1, "more frame", "more frames")} {Counts.Agree(count - 1, "differs", "differ")} in the same way" : string.Empty)}.", problem);
        if (header.SampleRateCode != 0 && header.SampleRate != 0 && header.SampleRate != info.SampleRate)
        {
            Differs("sample rate", $"has the sample rate {Counts.Number(header.SampleRate)} Hz");
        }

        if (header.SampleSizeCode != 0 && header.BitsPerSample != info.BitsPerSample)
        {
            Differs("bits per sample", $"has {Counts.Of(header.BitsPerSample, "bit", "bits")} per sample");
        }

        if (header.Channels != info.Channels)
        {
            Differs("channels", $"has {Counts.Of(header.Channels, "channel", "channels")}");
        }
    }

    private void ReportResidualLimits(ReadOnlySpan<SubframeFacts> facts, long offset, int index)
    {
        // Each finding counts frames, so only the first subframe of a frame with a fault adds it.
        bool hasTooHighOrder = false;
        bool hasMinimumResidual = false;
        foreach (ref readonly SubframeFacts f in facts)
        {
            if (!hasTooHighOrder && f.IsPartitionOrderTooHigh && f.ResidualMethod >= 0)
            {
                hasTooHighOrder = true;
                int order = f.PartitionOrder;
                int predictor = f.Order;
                Findings.Add(Severity.Warning, "flac.partition-order-too-high", () => Nodes.Frame(Records, index), count =>
                    $"The residual of a subframe in the frame at 0x{offset:X} has partition order {order}, which leaves as many samples in each partition as the predictor order {predictor}; the specification requires more{(count > 1 ? $" ({Counts.Of(count - 1, "more frame", "more frames")})" : string.Empty)}.");
            }

            if (!hasMinimumResidual && f.HasMinimumResidual)
            {
                hasMinimumResidual = true;
                Findings.Add(Severity.Warning, "flac.residual-out-of-range", () => Nodes.Frame(Records, index), count =>
                    $"A subframe in the frame at 0x{offset:X} has the residual sample -2^31, which the specification excludes{(count > 1 ? $" ({Counts.Of(count - 1, "more frame", "more frames")})" : string.Empty)}.");
            }
        }
    }

    private void Count(ReadOnlySpan<SubframeFacts> facts, long position, ChannelAssignment assignment)
    {
        int channel = 0;
        foreach (ref readonly SubframeFacts f in facts)
        {
            // Mid and side subframes carry the coding's own count, so only a channel coded as itself is compared with the same channel's previous subframe.
            bool isSource = assignment switch
            {
                ChannelAssignment.LeftSide => channel == 0,
                ChannelAssignment.SideRight => channel == 1,
                ChannelAssignment.MidSide => false,
                _ => true,
            };
            Wasted.Add(channel++, position, f.WastedBits, f.Type == SubframeType.Constant && f.Constant == 0, isSource);
            Subframes++;
            SubframeTypes[(int)f.Type]++;
            if (f.WastedBits > 0)
            {
                WastedSubframes++;
            }

            if (f.Type == SubframeType.Lpc)
            {
                LpcOrderTotal += f.Order;
                LpcOrderMax = Math.Max(LpcOrderMax, f.Order);
                LpcPrecisionMin = Math.Min(LpcPrecisionMin, f.Precision);
                LpcPrecisionMax = Math.Max(LpcPrecisionMax, f.Precision);
            }
            else if (f.Type == SubframeType.Fixed)
            {
                FixedOrders[f.Order]++;
            }

            if (f.ResidualMethod >= 0)
            {
                ResidualSubframes++;
                PartitionOrders[f.PartitionOrder]++;
                EscapedPartitions += f.EscapedPartitions;
                if (f.ResidualMethod == 1)
                {
                    Rice2Subframes++;
                }
            }
        }
    }

    private FrameDetail DetailOf(in FrameHeader header, ReadOnlySpan<SubframeFacts> facts, PartitionLog[]? logs)
    {
        var records = new SubframeRecord[header.Channels];
        Span<byte> stored = stackalloc byte[(SubframeLayout.MaxOrder * 2) + (PartitionLog.Capacity * 6) + 4];
        for (int c = 0; c < records.Length; c++)
        {
            ref readonly SubframeFacts f = ref facts[c];
            int count = f.Type is SubframeType.Fixed or SubframeType.Lpc && logs is not null ? Math.Min(logs[c].Count, PartitionLog.Capacity) : 0;
            int coefficients = f.Type == SubframeType.Lpc ? f.Order : 0;
            bool hasMore = count > 0 && (1 << f.PartitionOrder) > count;
            int size = (coefficients * 2) + (count * 6) + (hasMore ? 4 : 0);
            for (int i = 0; i < coefficients; i++)
            {
                stored[i * 2] = (byte)(f.Coefficients[i] >> 8);
                stored[(i * 2) + 1] = (byte)f.Coefficients[i];
            }

            for (int i = 0; i < count; i++)
            {
                int at = (coefficients * 2) + (i * 6);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(stored[at..], logs![c].StartBits[i]);
                stored[at + 4] = logs[c].Parameters[i];
                stored[at + 5] = logs[c].IsEscaped[i] ? (byte)1 : (byte)0;
            }

            if (hasMore)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(stored[((coefficients * 2) + (count * 6))..], logs![c].StartBits[count]);
            }

            records[c] = new SubframeRecord
            {
                Type = f.Type,
                StartBit = f.StartBit,
                EndBit = f.EndBit,
                ResidualStartBit = f.ResidualStartBit,
                Order = f.Order,
                WastedBits = f.WastedBits,
                SampleBits = f.SampleBits,
                Precision = f.Precision,
                Shift = f.Shift,
                ResidualMethod = f.ResidualMethod,
                PartitionOrder = f.PartitionOrder,
                EscapedPartitions = f.EscapedPartitions,
                MinParameter = f.MinParameter,
                MaxParameter = f.MaxParameter,
                StoredAt = size == 0 ? 0 : Records.Store.Add(stored[..size]),
                Partitions = count,
                Constant = f.Constant,
            };
        }

        return new FrameDetail(records);
    }
}
