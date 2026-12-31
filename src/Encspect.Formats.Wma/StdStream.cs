using System.Buffers.Binary;
using Encspect.Core;

namespace Encspect.Formats.Wma;

// The frames of one Windows Media Audio version 1 or 2 stream, read from its media objects (docs/design/wma-standard-format.md,
// "Superframes"): a record per superframe and per frame, the bytes of the superframes in a store, and the figures over everything
// read. The nodes are built from these when asked for, by reading the frames again.
internal sealed class StdStream
{
    // The reservoir a superframe leaves is at most this many bytes, and so is what superframes inside a frame add up to.
    private const int MaxReservoir = 32_768;
    private const int MaxReservoirAppended = 65_536;

    // The middle superframes of a frame are found again when the frame is read for its nodes; this many fit one frame.
    private const int MaxMiddles = 8_192;

    // Rebuilding the file ranges of a media object from more fragments than a store item holds is not done: it maps to the whole span.
    private const int MaxRanges = 4_000;

    // The bytes of superframes kept for the nodes of their frames' blocks, up to this many; the frames of later superframes get no blocks.
    // Reading never depends on the store: the reservoir's superframes are held in a window of their own.
    internal const long MaxStoredBytes = 4L << 20;

    private readonly SortedDictionary<int, byte[]> _window = [];
    private long _stored;

    public StdStream(StdParameters parameters)
    {
        Parameters = parameters;
        Blocks = new StdBlockSeries(parameters);
    }

    public StdParameters Parameters { get; }

    public ChunkedList<SuperframeRecord> Superframes { get; } = new();

    public ChunkedList<StdFrameRecord> Frames { get; } = new();

    public ByteStore Store { get; } = new();

    public StdTotals Totals { get; } = new();

    // The series over the blocks, recorded while the frames are read.
    public StdBlockSeries Blocks { get; }

    // Superframes handed over (a media object holds one or several), and those past the limit that were counted and not read.
    public long Skipped { get; private set; }

    public int MaxFramesPerSuperframe { get; private set; }

    public long SpanningFrames { get; private set; }

    public long InsideFrame { get; private set; }

    public long FillerFrames { get; private set; }

    public long FillerBits { get; private set; }

    public long ValidFrames { get; private set; }

    public long InvalidFrames { get; private set; }

    public BitrateDistribution Distribution { get; } = new();

    public static readonly Category[] StereoCodings =
    [
        new("Left/right stereo", StdText.StereoLeftRight) { Topic = Topics.MidSideStereo },
        new("Mid/side stereo", StdText.StereoMidSide) { Topic = Topics.MidSideStereo },
    ];

    // The coding of each valid frame of a stream of two channels, in the order of Frames (the units of the series of bitrates).
    public UnitCategoryTally Stereo { get; } = new("Stereo Coding", StereoCodings, "frame", GraphConcept.StereoCoding);

    private long _midSideSeen;

    public long SmallestFrameBits { get; private set; } = long.MaxValue;

    public long LargestFrameBits { get; private set; }

    public long NotShortSuperframes { get; private set; }

    public long PaddedSuperframes { get; private set; }

    public bool IsPaddingAllN { get; private set; } = true;

    // The reservoir after the last superframe, which no later superframe finishes.
    public int FinalReservoirBytes { get; private set; }

    public int FinalReservoirStartBit { get; private set; }

    // Whether the frame's blocks can be listed: the bytes of every superframe it lies in were kept.
    public bool HasBytes(in StdFrameRecord frame)
    {
        if (Superframes[frame.Superframe].DataRef == uint.MaxValue)
        {
            return false;
        }

        if (!frame.IsSpanning)
        {
            return true;
        }

        for (int i = frame.StartSuperframe; i < frame.Superframe; i++)
        {
            if (Superframes[i].DataRef == uint.MaxValue && Superframes[i].State is SuperframeState.Read or SuperframeState.Middle)
            {
                return false;
            }
        }

        return true;
    }

    public long UndetailedSuperframes { get; private set; }

    public long FramesRead => ValidFrames + InvalidFrames;

    // The frames a superframe declares after a frame that broke its syntax, including the one it announces: they are not read, and are lost
    // with the invalid frame.
    public long UnreadFrames { get; private set; }

    public long LostFrames => InvalidFrames + UnreadFrames;

    // The frames the bit reservoir held whole before a gap, among the valid ones.
    public long GapFrames { get; private set; }

    // The frame the last superframe announces and no superframe finishes, among the unread frames. Microsoft's rule leaves it out of the samples.
    public long UnfinishedLast { get; private set; }

    private StdDecodeFeed? _feed;

    // The values of the frame being read where a session decodes, which the walk stores.
    private StdRecordWriter? Writer => _feed?.Writer;

    // Frames lost from here on, before they are counted. The decoder drops the first frames (two with the bit reservoir, else one), which are no output positions: a lost frame
    // among them is no lost sample, and the tail written before a gap counts only where it lies past them.
    private void Lose(long count)
    {
        if (count <= 0)
        {
            return;
        }

        long index = ValidFrames + LostFrames;
        if (!_isLostSinceValid)
        {
            _isLostSinceValid = true;
            _lostAt = index;
        }

        LostDropped += Math.Max(0, Math.Min(index + count, DroppedFrames) - index);
    }

    private long DroppedFrames => Parameters.UsesBitReservoir ? 2 : 1;

    private long _lostAt;

    // The lost frames among the dropped first frames: they count as lost at the coded stage (docs/design/samples-definition.md), and lie outside the samples.
    public long LostDropped { get; private set; }

    private void LoseUnread(long count, bool isUnfinished = false)
    {
        Lose(count);
        UnreadFrames += count;
        _feed?.Lost(count, isUnfinished);
    }

    // The media objects the container's own check failed (a Matroska CRC-32 element): the frames that lie in them are decoded and written, and left out of the measurements.
    private readonly HashSet<int> _failedSuperframes = [];

    private bool FailsChecksum(int first, int last)
    {
        if (_failedSuperframes.Count == 0)
        {
            return false;
        }

        for (int i = first; i <= last; i++)
        {
            if (_failedSuperframes.Contains(i))
            {
                return true;
            }
        }

        return false;
    }

    // Takes note of a valid frame. Where lost ones precede it, the decoder writes the part of the last block's overlap that no block changes any more, after the last valid
    // frame, as at the end of the stream (docs/design/wma-standard-decoding.md, "What crosses a lost frame"). That part lies in the positions of the first lost frame, which
    // are lost less those samples; they count only past the first two frames, which the decoder drops.
    private void Valid(in FrameState state)
    {
        if (_isLostSinceValid && _hasLast && _lostAt >= DroppedFrames && Parameters.UsesBitReservoir)
        {
            int length = Parameters.FrameLength;
            RecoveredSamples += (length - Math.Min(length >> _lastSize, length >> _lastNext)) / 2;
        }

        _isLostSinceValid = false;
        _hasLast = true;
        _lastSize = state.Current;
        _lastNext = state.Next;
    }

    // Hands a valid frame whose values the walk stored to the decoding.
    private void Feed(ReadOnlyMemory<byte> bytes, in StdFrameRecord frame, int startBit, int frameIndex, StdNodes nodes, in FrameState state)
    {
        Valid(state);
        _feed?.Frame(bytes, startBit, frame.Bits, _feed.IsDecoding ? nodes.Frame(frameIndex) : null, FailsChecksum(frame.StartSuperframe, frame.Superframe));
    }

    // The feed is held only while the packets are read: the report's lazy frame nodes keep this stream, and through the feed it would
    // keep the decode session and the input alive (InputReleaseTests).
    public void Read(IEnumerable<MappedBytes> packets, int limit, StdNodes nodes, FindingCollector findings, StdDecodeFeed? feed, CancellationToken cancellationToken)
    {
        _feed = feed;
        try
        {
            ReadPackets(packets, limit, nodes, findings, cancellationToken);
        }
        finally
        {
            _feed = null;
        }
    }

    private void ReadPackets(IEnumerable<MappedBytes> packets, int limit, StdNodes nodes, FindingCollector findings, CancellationToken cancellationToken)
    {
        StdParameters p = Parameters;
        int align = p.BlockAlign;
        byte[] buffer = new byte[align + 8];
        FrameState state = FrameState.Initial;
        var reservoir = new Reservoir();

        long count = 0;
        using IEnumerator<(MappedBytes Piece, int Trailing, bool FollowsGap)> items = Superframed(packets, align).GetEnumerator();
        bool hasItem = items.MoveNext();
        while (hasItem)
        {
            (MappedBytes packet, int trailing, bool followsGap) = items.Current;
            hasItem = items.MoveNext();
            bool isLastSuperframe = !hasItem;
            if (count % 1024 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (count++ >= limit)
            {
                Skipped++;
                continue;
            }

            int index = Superframes.Count;
            if (packet.FailsChecksum)
            {
                _failedSuperframes.Add(index);
            }

            if (followsGap)
            {
                // Media objects the file does not hold lie before this one, so the decoder is told, with or without the bit reservoir. With it, the superframe starts with no frame in
                // progress. A frame the reservoir holds whole is decoded first, as Microsoft's decoder does (docs/design/samples-definition.md, question 9 (d)); one it holds in
                // part cannot be finished.
                if (reservoir.Bytes > 0)
                {
                    if (Superframes[reservoir.First].State != SuperframeState.Read || !ReadReservoirFrame(reservoir, ref state, nodes))
                    {
                        LoseUnread(1);
                    }

                    reservoir.Bytes = 0;
                }

                _feed?.Gap();
            }

            var record = new SuperframeRecord { Length = Math.Min(packet.Length, align), RangesRef = uint.MaxValue, DataRef = uint.MaxValue, BitOffset = -1, FirstFrame = Frames.Count, EndBit = -1 };
            SetRanges(ref record, packet, record.Length);

            if (packet.Length < align)
            {
                record.State = SuperframeState.Short;
                if (packet.Length >= 1)
                {
                    // A short object, cut or whole, whose first byte is there declares frames by it: those that start in it and, with the bit
                    // reservoir, the one in progress that it would finish. Not read, they are lost, except that a frame in progress the reservoir
                    // holds whole is decoded, as Microsoft's decoder does (run 49258083908, short object 3); in the last input it drains
                    // what it holds instead, so there the frame is the pending one.
                    bool isHeldRead = false;
                    if (p.UsesBitReservoir && reservoir.Bytes > 0 && Superframes[reservoir.First].State == SuperframeState.Read)
                    {
                        if (isLastSuperframe)
                        {
                            ReadAnnouncedLast(reservoir, state);
                            isHeldRead = HasAnnouncedLast;
                        }
                        else
                        {
                            isHeldRead = ReadReservoirFrame(reservoir, ref state, nodes);
                            record.FirstFrame = Frames.Count;
                        }
                    }

                    LoseUnread(p.UsesBitReservoir ? (packet.Span[0] & 15) + (reservoir.Bytes > 0 && !isHeldRead ? 1 : 0) : 1);
                }

                if (p.UsesBitReservoir)
                {
                    _feed?.Gap();
                }

                reservoir.Bytes = 0;
                Superframes.Add(record);
                findings.Add(Severity.Warning, "wma.superframe-short", () => nodes.Superframe(index), n => StdText.SuperframeShort(n, align, SuperframeOffset(index)));
                continue;
            }

            NotShortSuperframes++;
            if (trailing > 0)
            {
                findings.Add(Severity.Info, "wma.superframe-long", () => nodes.Superframe(index), n => StdText.SuperframeLong(n, align));
            }

            packet.Span[..align].CopyTo(buffer);
            if (_stored + align <= MaxStoredBytes)
            {
                record.DataRef = Store.Add(buffer.AsSpan(0, align));
                _stored += align;
            }
            else
            {
                UndetailedSuperframes++;
            }

            if (!p.UsesBitReservoir)
            {
                ReadWithoutReservoir(record, index, buffer, ref state, nodes, findings);
            }
            else
            {
                _window[index] = buffer.AsSpan(0, align).ToArray();
                ReadWithReservoir(record, index, buffer, isLastSuperframe, ref state, ref reservoir, nodes, findings);
            }

            if (_failedSuperframes.Count > 0)
            {
                int oldest = p.UsesBitReservoir && reservoir.Bytes > 0 ? reservoir.First : index + 1;
                _failedSuperframes.RemoveWhere(i => i < oldest);
            }

            if (p.UsesBitReservoir)
            {
                int keepFrom = reservoir.Bytes > 0 ? reservoir.First : int.MaxValue;
                while (_window.Count > 0)
                {
                    int lowest = _window.Keys.First();
                    if (lowest >= keepFrom)
                    {
                        break;
                    }

                    _window.Remove(lowest);
                }
            }
        }

        FinalReservoirBytes = reservoir.Bytes;
        FinalReservoirStartBit = reservoir.StartBit;
        if (!HasAnnouncedLast)
        {
            FinalBlockSize = state.Current;
            FinalNextBlockSize = state.Next;
        }

        if (p.UsesBitReservoir && reservoir.Bytes > 0 && Superframes.Count > 0 && Superframes[reservoir.First].State == SuperframeState.Read)
        {
            ReadAnnouncedLast(reservoir, state);
        }

        // The frame the last superframe announces and no superframe finishes, whose bits the file does not hold whole: declared, unreadable, lost.
        if (p.UsesBitReservoir && reservoir.Bytes > 0 && !HasAnnouncedLast)
        {
            UnfinishedLast = 1;
            LoseUnread(1, isUnfinished: true);
        }
    }

    // A media object holds whole superframes of the block alignment's size one after the other, as the files of Microsoft's encoder put several in each: they are read in order as
    // consecutive superframes. The bytes after the last whole one (fewer than the block alignment) of an object that is not cut are not read (the last piece carries their count);
    // those of a cut object are a short superframe of their own.
    private static IEnumerable<(MappedBytes Piece, int Trailing, bool FollowsGap)> Superframed(IEnumerable<MappedBytes> packets, int align)
    {
        foreach (MappedBytes packet in packets)
        {
            if (packet.Length <= align)
            {
                yield return (packet, 0, packet.FollowsGap);
                continue;
            }

            int whole = packet.Length / align;
            int trailing = packet.Length % align;

            // The rest of an object the file or the container cut is a superframe that lost its end, as a short object is: it is read that way, and the frames it declares are lost.
            bool isRestShort = packet.IsCut && trailing > 0;
            for (int i = 0; i < whole; i++)
            {
                MappedBytes piece = packet.Slice(i * align, align);
                yield return (packet.FailsChecksum ? piece.AsChecksumFailed() : piece, i == whole - 1 && !isRestShort ? trailing : 0, i == 0 && packet.FollowsGap);
            }

            if (isRestShort)
            {
                MappedBytes rest = packet.Slice(whole * align, trailing);
                yield return (packet.FailsChecksum ? rest.AsChecksumFailed() : rest, 0, false);
            }
        }
    }

    // The frame the last superframe announces and whose bits the file holds whole, which no later superframe finishes.
    private void ReadAnnouncedLast(Reservoir reservoir, FrameState state)
    {
        if (TryReadReservoir(reservoir, ref state, null, out int bits, out int margin, out (byte[] Data, int Start, int Blocks) read, Writer))
        {
            _feed?.Frame(read.Data, read.Start, bits, null, FailsChecksum(reservoir.First, Superframes.Count - 1));
            HasAnnouncedLast = true;
            AnnouncedLastBits = bits;
            AnnouncedLastMargin = margin;
            FinalBlockSize = state.Current;
            FinalNextBlockSize = state.Next;
        }
    }

    // The same before a gap, where the frame is one more of the stream's frames, listed and counted as the others are. It ends in the last superframe read, which is
    // where it started unless superframes inside it follow.
    private bool ReadReservoirFrame(Reservoir reservoir, ref FrameState state, StdNodes nodes)
    {
        // Read once without the figures and the decoding, so that a frame held only in part leaves no trace.
        FrameState probe = state;
        if (!TryReadReservoir(reservoir, ref probe, null, out _, out _, out _))
        {
            return false;
        }

        int last = Superframes.Count - 1;
        var frame = new StdFrameRecord { Superframe = last, StartSuperframe = reservoir.First, StartBit = reservoir.FirstBit, State = state.Pack() };
        TryReadReservoir(reservoir, ref state, Totals, out int bits, out _, out (byte[] Data, int Start, int Blocks) read, Writer);
        frame.Bits = bits;
        frame.Blocks = read.Blocks;
        GapFrames++;
        SuperframeRecord record = Superframes[last];
        record.Frames++;
        Superframes.SetLast(record);
        MaxFramesPerSuperframe = Math.Max(MaxFramesPerSuperframe, record.Frames);
        Feed(read.Data, frame, read.Start, AddFrame(frame), nodes, state);
        return true;
    }

    // Reads the frame the reservoir holds (in its superframe and the middles after it) from the bytes after the last frame the superframe's frames end in, where those
    // bytes hold it whole. bits: its length; margin: the bits after it up to the end of the bytes; read: the buffer it was read from, its first bit and its blocks.
    private bool TryReadReservoir(Reservoir reservoir, ref FrameState state, StdTotals? totals, out int frameBits, out int margin, out (byte[] Data, int Start, int Blocks) read,
        StdRecordWriter? writer = null)
    {
        frameBits = 0;
        margin = 0;
        read = default;
        int align = Parameters.BlockAlign;
        int first = reservoir.FirstBit >> 3;
        int middles = Superframes.Count - 1 - reservoir.First;
        for (int i = reservoir.First + 1; i < Superframes.Count; i++)
        {
            if (Superframes[i].State != SuperframeState.Middle || !_window.ContainsKey(i))
            {
                return false;
            }
        }

        byte[] data = new byte[(align - first) + (middles * (align - 1)) + 8];
        _window[reservoir.First].AsSpan(first).CopyTo(data);
        int at = align - first;
        for (int i = reservoir.First + 1; i < Superframes.Count; i++)
        {
            _window[i].AsSpan(1).CopyTo(data.AsSpan(at));
            at += align - 1;
        }

        int total = 8 * at;
        // The last superframe states where the frame ends; what follows in it is not the frame's.
        int after = 0;
        int last = Superframes.Count - 1;
        if (last > reservoir.First && Superframes[last] is { State: SuperframeState.Middle, BitOffset: >= 0 and int offset })
        {
            int w = Parameters.BitOffsetBits;
            at -= align - 1;
            AppendBits(_window[last], 8 + w, offset, data, at);
            data.AsSpan(at + ((offset + 7) / 8)).Clear();
            total = (8 * at) + offset;
            after = (8 * align) - 8 - w - offset;
        }

        var bits = new Bits(data, total) { Position = reservoir.FirstBit & 7 };
        int start = bits.Position;
        FrameFault fault = StdFrameReader.Read(Parameters, bits, ref state, totals, null, out int blocks, writer);
        if (fault != FrameFault.None || bits.Position > total)
        {
            return false;
        }

        read = (data, start, blocks);
        frameBits = bits.Position - start;
        margin = total - bits.Position + after;
        return true;
    }

    // The last block size code and the next block size code after the last frame read (the announced last frame included).
    public int FinalBlockSize { get; private set; }

    public int FinalNextBlockSize { get; private set; }

    // Whether the last frame the final superframes announce is whole in their bytes, and its bits and the bits after it up to the superframe's end.
    public bool HasAnnouncedLast { get; private set; }

    public int AnnouncedLastBits { get; private set; }

    public int AnnouncedLastMargin { get; private set; }

    // The count where the rule does not apply, times the frame length. With the bit reservoir: the valid frames, the lost ones and the announced last where it is whole (it is
    // decoded, though it is no valid frame), less the two the decoder drops. Without: the valid frames less the first, plus the lost ones. A stream with no valid frame counts the
    // lost frames past the dropped first ones only.
    public long FramesCountSamples => (Parameters.UsesBitReservoir
        ? Math.Max(0, ValidFrames + LostFrames + (HasAnnouncedLast ? 1 : 0) - DroppedFrames)
        : Math.Max(0, ValidFrames - 1) + LostFrames - (ValidFrames == 0 ? LostDropped : 0)) * Parameters.FrameLength;

    // The declared samples of the lost frames, at the coded stage: each counts a frame length. Under the rule only the frame the last superframe announces and nothing finishes (UnfinishedLast) is lost; off the rule every lost frame counts.
    public long LostSamples => (LostFrames * Parameters.FrameLength) - RecoveredSamples;

    // The samples the decoder writes in the positions of lost frames: the tail of the last valid frame's overlap before each gap, which are no lost samples.
    public long RecoveredSamples { get; private set; }

    private bool _isLostSinceValid;
    private bool _hasLast;
    private int _lastSize;
    private int _lastNext;

    // The valid frames, the lost frames and the frame the last superframe announces where the file holds it whole, times the frame length, before any overlap is taken off.
    public long CodedSamples => (ValidFrames + LostFrames + (HasAnnouncedLast ? 1 : 0)) * Parameters.FrameLength;

    // The frames whose bits are complete: the valid frames and the announced last one.
    public long CompleteFrames => ValidFrames + (HasAnnouncedLast ? 1 : 0);

    public bool IsRuleApplicable => Parameters.UsesBitReservoir && Parameters.UsesVariableBlocks && Parameters.Version == 2 && CompleteFrames >= 2 && !IsDamaged;

    private long _tail;

    // The count of a damaged stream adds the tail the decoder writes after its last frame (docs/design/samples-definition.md, question 9).
    internal void SetTail(long positions)
    {
        if (!IsRuleApplicable && Parameters.UsesBitReservoir && IsDamaged)
        {
            _tail = positions;
        }
    }

    // A loss, an invalid frame or superframe, or data skipped.
    private bool IsDamaged
    {
        get
        {
            if (InvalidFrames > 0 || UnreadFrames > UnfinishedLast || GapFrames > 0 || Skipped > 0)
            {
                return true;
            }

            for (int i = 0; i < Superframes.Count; i++)
            {
                if (Superframes[i].State is not (SuperframeState.Read or SuperframeState.Middle))
                {
                    return true;
                }
            }

            return false;
        }
    }

    // What Microsoft's decoder outputs, per the records: (K - 2) * F + (F - min(B, L)) / 2, for K the frames complete so far,
    // B the last block of frame K and L its Next Block Size; the valid frames' count (plus the tail of a damaged stream) where the rule does not apply (records back it for
    // version 2 with variable block lengths and a bit reservoir only).
    public long Samples
    {
        get
        {
            if (!IsRuleApplicable)
            {
                return FramesCountSamples + _tail;
            }

            int f = Parameters.FrameLength;
            int smaller = Math.Min(Parameters.BlockLength(FinalBlockSize), Parameters.BlockLength(FinalNextBlockSize));
            return ((CompleteFrames - 2) * f) + ((f - smaller) / 2);
        }
    }

    // The frame in progress: the reservoir's bytes from a start bit on, held in the superframes from First, whose bit FirstBit it starts at.
    private struct Reservoir
    {
        public int Bytes;
        public int StartBit;
        public int First;
        public int FirstBit;
        public int Middles;
    }

    private void ReadWithReservoir(SuperframeRecord record, int index, byte[] buffer, bool isLast, ref FrameState state, ref Reservoir reservoir, StdNodes nodes, FindingCollector findings)
    {
        StdParameters p = Parameters;
        int align = p.BlockAlign;
        record.Index = buffer[0] >> 4;
        record.Count = buffer[0] & 15;
        bool isInProgress = reservoir.Bytes > 0;
        int due = isInProgress ? record.Count : record.Count - 1;
        if (due < 0 || (due == 0 && (8 * align) - 8 <= 8))
        {
            record.State = SuperframeState.InvalidHeader;
            record.Kept = reservoir.Bytes;
            Superframes.Add(record);
            findings.Add(Severity.Warning, "wma.superframe-header", () => nodes.Superframe(index), n => StdText.SuperframeHeader(n, SuperframeOffset(index)));
            return;
        }

        int headerBits = 8 + p.BitOffsetBits;
        if (due == 0)
        {
            // Microsoft's decoder reads the bit offset in a frame count of 0 too where a frame is in progress, and the frame ends at that bit
            // (docs/development.md, "Where our samples differ from Microsoft's", rule 1). Seen in the stream's last superframe only; before it the count
            // is read as FFmpeg reads it, without the field.
            bool isEnd = isLast && isInProgress;
            record.State = SuperframeState.Middle;
            if (isEnd && !TryReadBitOffset(ref record, buffer))
            {
                RejectBitOffset(record, index, isInProgress, ref reservoir, nodes, findings);
                return;
            }

            InsideFrame += isEnd ? 0 : 1;
            if (!isInProgress)
            {
                reservoir = new Reservoir { First = index, FirstBit = 8 };
            }

            if (reservoir.Bytes + align - 1 > MaxReservoirAppended || reservoir.Middles >= MaxMiddles)
            {
                // The frame in progress cannot be finished.
                LoseUnread(1);
                reservoir.Bytes = 0;
            }
            else
            {
                reservoir.Bytes += align - 1;
                reservoir.Middles++;
            }

            record.Kept = reservoir.Bytes;
            Superframes.Add(record);
            return;
        }

        if (!TryReadBitOffset(ref record, buffer))
        {
            RejectBitOffset(record, index, isInProgress, ref reservoir, nodes, findings);
            return;
        }

        int bitOffset = record.BitOffset;
        record.State = SuperframeState.Read;
        Superframes.Add(record);
        int framesHere = 0;
        if (isInProgress)
        {
            FrameFault spanningFault = ReadSpanning(index, reservoir.First, reservoir.FirstBit, ref state, nodes, findings);
            framesHere++;
            if (spanningFault != FrameFault.None)
            {
                LoseUnread(record.Count);
                FinishSuperframe(index, framesHere, -1, 0);
                reservoir.Bytes = 0;
                return;
            }
        }

        state.Reset = true;
        int end = headerBits + bitOffset;
        var reader = new Bits(buffer, 8 * align) { Position = end };
        for (int i = 0; i < record.Count - 1; i++)
        {
            var frame = new StdFrameRecord { Superframe = index, StartSuperframe = index, StartBit = reader.Position, State = state.Pack() };
            FrameFault fault = StdFrameReader.Read(p, reader, ref state, Totals, null, out int blocks, Writer);
            frame.Blocks = blocks;
            frame.Fault = fault;
            frame.Bits = Math.Max(0, Math.Min(reader.Position, 8 * align) - frame.StartBit);
            framesHere++;
            int frameIndex = AddFrame(frame);
            if (fault == FrameFault.None)
            {
                Feed(buffer, frame, frame.StartBit, frameIndex, nodes, state);
            }

            if (fault != FrameFault.None)
            {
                ReportInvalid(findings, nodes, frameIndex, index, fault, frame.StartBit / 8);
                LoseUnread(record.Count - 1 - i);
                FinishSuperframe(index, framesHere, -1, 0);
                reservoir.Bytes = 0;
                return;
            }

            end = reader.Position;
        }

        int left = align - (end / 8);
        if (left > MaxReservoir)
        {
            // The frame this superframe announces cannot be finished.
            LoseUnread(1);
            reservoir.Bytes = 0;
            FinishSuperframe(index, framesHere, end, 0);
            findings.Add(Severity.Warning, "wma.reservoir-length", () => nodes.Superframe(index), n => StdText.ReservoirLength(n, true));
            return;
        }

        reservoir = new Reservoir { Bytes = left, StartBit = end & 7, First = index, FirstBit = end };
        FinishSuperframe(index, framesHere, end, left);
    }

    // Whether the superframe holds the whole bit offset field and the bits it states. The record keeps the value, or -1 where the field does not fit.
    private bool TryReadBitOffset(ref SuperframeRecord record, byte[] buffer)
    {
        int align = Parameters.BlockAlign;
        int headerBits = 8 + Parameters.BitOffsetBits;
        record.BitOffset = headerBits <= 8 * align ? (int)new Bits(buffer, 8 * align) { Position = 8 }.Read(Parameters.BitOffsetBits) : -1;
        return record.BitOffset >= 0 && record.BitOffset <= (8 * align) - headerBits;
    }

    private void RejectBitOffset(SuperframeRecord record, int index, bool isInProgress, ref Reservoir reservoir, StdNodes nodes, FindingCollector findings)
    {
        record.State = SuperframeState.BitOffsetRejected;
        // The frames its header declares are not read, and neither is the frame in progress it would finish.
        LoseUnread(record.Count + (isInProgress ? 1 : 0));
        reservoir.Bytes = 0;
        Superframes.Add(record);
        findings.Add(Severity.Warning, "wma.bit-offset", () => nodes.Superframe(index), n => StdText.BitOffset(n, SuperframeOffset(index)));
    }

    // Reads the frame the reservoir holds the start of, which ends in this superframe.
    private FrameFault ReadSpanning(int index, int first, int firstBit, ref FrameState state, StdNodes nodes, FindingCollector findings)
    {
        var frame = new StdFrameRecord { Superframe = index, StartSuperframe = first, StartBit = firstBit, State = state.Pack() };
        FrameBuffer buffer = BuildBuffer(frame, i => _window[i]);
        var bits = new Bits(buffer.Data, buffer.Total) { Position = buffer.Start };
        FrameFault fault = StdFrameReader.Read(Parameters, bits, ref state, Totals, null, out int blocks, Writer);
        frame.Blocks = blocks;
        frame.Fault = fault;
        frame.Bits = Math.Max(0, Math.Min(bits.Position, buffer.Total) - buffer.Start);
        if (fault == FrameFault.None)
        {
            int leftover = buffer.Total - bits.Position;
            if (leftover > 0)
            {
                frame.Filler = bits.IsZero(bits.Position, buffer.Total) ? FrameFiller.Stuffing : FrameFiller.Filler;
                frame.FillerBits = leftover;
                FillerFrames++;
                FillerBits += leftover;
            }
        }

        SpanningFrames++;
        int frameIndex = AddFrame(frame);
        if (fault == FrameFault.None)
        {
            Feed(buffer.Data, frame, buffer.Start, frameIndex, nodes, state);
        }

        if (frame.Filler != FrameFiller.None)
        {
            ReportFiller(findings, nodes, frameIndex, index, frame.Filler == FrameFiller.Stuffing, frame.FillerBits);
        }

        if (fault != FrameFault.None)
        {
            ReportInvalid(findings, nodes, frameIndex, index, fault, 0);
        }

        return fault;
    }

    private void ReportInvalid(FindingCollector findings, StdNodes nodes, int frameIndex, int superframe, FrameFault fault, int byteInSuperframe) =>
        findings.Add(Severity.Warning, "wma.frame-invalid", () => nodes.Frame(frameIndex), n => StdText.FrameInvalid(n, fault, SuperframeOffset(superframe) + byteInSuperframe));

    private void ReportFiller(FindingCollector findings, StdNodes nodes, int frameIndex, int superframe, bool isStuffing, int bits) =>
        findings.Add(Severity.Info, isStuffing ? "wma.frame-stuffing" : "wma.frame-filler", () => nodes.Frame(frameIndex), n => StdText.Filler(n, isStuffing, bits, SuperframeOffset(superframe)));

    public long SuperframeOffset(int index) => Superframes[index].Offset;

    // Writes the superframe's figures into its record once its frames are read.
    private void FinishSuperframe(int index, int frames, int endBit, int reservoir)
    {
        SuperframeRecord record = Superframes[index];
        record.Frames = frames;
        record.EndBit = endBit;
        record.Reservoir = reservoir;
        record.Kept = reservoir;
        Superframes.SetLast(record);
        MaxFramesPerSuperframe = Math.Max(MaxFramesPerSuperframe, frames);
    }

    private int AddFrame(StdFrameRecord frame)
    {
        if (frame.IsValid)
        {
            ValidFrames++;
            SmallestFrameBits = Math.Min(SmallestFrameBits, frame.Bits);
            LargestFrameBits = Math.Max(LargestFrameBits, frame.Bits);
            Distribution.Add(frame.Bits * (Parameters.SampleRate / 1000.0) / Parameters.FrameLength);
        }
        else
        {
            Lose(1);
            InvalidFrames++;
            _feed?.Lost(1);
        }

        long midSide = Totals.MidSide - _midSideSeen;
        _midSideSeen = Totals.MidSide;
        Stereo.Add(Parameters.Channels == 2 && frame.IsValid ? (midSide > 0 ? 1 : 0) : null);
        Blocks.Add(Frames.Count, frame.IsValid, Totals.Notes);
        Totals.Notes.Clear();
        Frames.Add(frame);
        return Frames.Count - 1;
    }

    // The 'N' bytes that end a superframe whose walk left bits unread before they count as ffmpeg's padding.
    private const int MinimumTrailingPadding = 4;

    private void ReadWithoutReservoir(SuperframeRecord record, int index, byte[] buffer, ref FrameState state, StdNodes nodes, FindingCollector findings)
    {
        StdParameters p = Parameters;
        int align = p.BlockAlign;
        var frame = new StdFrameRecord { Superframe = index, StartSuperframe = index, StartBit = 0, State = state.Pack() };
        var bits = new Bits(buffer, 8 * align);
        long stopsBefore = Totals.LimitStops;
        FrameFault fault = StdFrameReader.Read(p, bits, ref state, Totals, null, out int blocks, Writer);
        frame.Blocks = blocks;
        frame.Fault = fault;
        frame.Bits = Math.Max(0, Math.Min(bits.Position, 8 * align));
        record.State = SuperframeState.Read;
        bool isStoppedAtLimit = Totals.LimitStops != stopsBefore;
        int frameIndex = AddFrame(frame);
        record.Frames = 1;
        MaxFramesPerSuperframe = Math.Max(MaxFramesPerSuperframe, 1);
        if (fault != FrameFault.None)
        {
            Superframes.Add(record);
            ReportInvalid(findings, nodes, frameIndex, index, fault, 0);
            return;
        }

        record.EndBit = bits.Position;
        int padStart = (bits.Position + 7) / 8;
        if (padStart < align)
        {
            ReadOnlySpan<byte> tail = buffer.AsSpan(padStart, align - padStart);
            if (isStoppedAtLimit)
            {
                // Version 1's coefficient limit: the encoder's remaining coefficient bits lie unread after the frame, and where the encoder padded the superframe the padding ends it;
                // a superframe the encoder filled to its end has none, and is neither counted nor held against the rest.
                if (tail.Length >= MinimumTrailingPadding && !tail[^MinimumTrailingPadding..].ContainsAnyExcept((byte)'N'))
                {
                    PaddedSuperframes++;
                }
            }
            else
            {
                PaddedSuperframes++;
                if (IsPaddingAllN && tail.ContainsAnyExcept((byte)'N'))
                {
                    IsPaddingAllN = false;
                }
            }
        }

        Superframes.Add(record);
        Feed(buffer, frame, 0, frameIndex, nodes, state);
    }

    // Keeps the file ranges of a media object that is not one run of bytes.
    private void SetRanges(ref SuperframeRecord record, MappedBytes packet, int length)
    {
        IReadOnlyList<ByteRange> ranges = packet.FileRanges(0, length);
        if (ranges.Count == 0)
        {
            record.Offset = packet.FileStart;
            return;
        }

        record.Offset = ranges[0].Offset;
        if (ranges.Count == 1)
        {
            return;
        }

        if (ranges.Count > MaxRanges)
        {
            // A crafted file's object of thousands of fragments maps to its whole span.
            ByteRange whole = new(ranges[0].Offset, ranges[^1].End - ranges[0].Offset);
            record.RangesRef = StoreRanges([whole]);
            record.RangeCount = 1;
            return;
        }

        record.RangesRef = StoreRanges(ranges);
        record.RangeCount = ranges.Count;
    }

    private uint StoreRanges(IReadOnlyList<ByteRange> ranges)
    {
        byte[] bytes = new byte[ranges.Count * 12];
        for (int i = 0; i < ranges.Count; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 12), ranges[i].Offset);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan((i * 12) + 8), (int)ranges[i].Length);
        }

        return Store.Add(bytes);
    }

    // The bytes of a superframe kept in the store, for the nodes.
    public byte[] StoredBytes(int superframe) => Store.Span(Superframes[superframe].DataRef, Parameters.BlockAlign).ToArray();

    // The bits a frame is read from: the superframe's bytes for a frame read in one superframe; for a frame spanning superframes
    // the reservoir from its first byte on, then the bits after the header of the superframe where the frame ends.
    public FrameBuffer BuildBuffer(in StdFrameRecord frame, Func<int, byte[]> bytesOf)
    {
        int align = Parameters.BlockAlign;
        if (!frame.IsSpanning)
        {
            byte[] single = new byte[align + 8];
            bytesOf(frame.Superframe).CopyTo(single, 0);
            return new FrameBuffer(single, 8 * align, frame.StartBit);
        }

        int first = frame.StartBit >> 3;
        int middles = 0;
        // A frame read at a gap can end in a superframe inside it, which has no header's bit offset: its bytes belong to the frame whole.
        SuperframeRecord end = Superframes[frame.Superframe];
        bool isEndInside = end.State == SuperframeState.Middle;
        int after = frame.Superframe + (isEndInside ? 1 : 0);
        for (int i = frame.StartSuperframe + 1; i < after; i++)
        {
            if (Superframes[i].State == SuperframeState.Middle)
            {
                middles++;
            }
        }

        int reservoir = (align - first) + (middles * (align - 1));
        int bitOffset = isEndInside ? 0 : end.BitOffset;
        byte[] data = new byte[reservoir + ((bitOffset + 7) / 8) + 8];
        int at = 0;
        bytesOf(frame.StartSuperframe).AsSpan(first).CopyTo(data);
        at += align - first;
        for (int i = frame.StartSuperframe + 1; i < after; i++)
        {
            if (Superframes[i].State == SuperframeState.Middle)
            {
                bytesOf(i).AsSpan(1).CopyTo(data.AsSpan(at));
                at += align - 1;
            }
        }

        AppendBits(bytesOf(frame.Superframe), 8 + Parameters.BitOffsetBits, bitOffset, data, reservoir);
        return new FrameBuffer(data, (8 * reservoir) + bitOffset, frame.StartBit & 7);
    }

    // Copies count bits from a bit of the source to a byte of the target, which is zero from there on.
    private static void AppendBits(ReadOnlySpan<byte> source, int sourceBit, int count, byte[] target, int targetByte)
    {
        int shift = sourceBit & 7;
        int from = sourceBit >> 3;
        int bytes = (count + 7) / 8;
        for (int i = 0; i < bytes; i++)
        {
            int high = from + i < source.Length ? source[from + i] : 0;
            int low = from + i + 1 < source.Length ? source[from + i + 1] : 0;
            target[targetByte + i] = (byte)(((high << shift) | (low >> (8 - shift))) & 0xFF);
        }

        int extra = (bytes * 8) - count;
        if (extra > 0 && bytes > 0)
        {
            target[targetByte + bytes - 1] &= (byte)(0xFF << extra);
        }
    }
}

internal readonly record struct FrameBuffer(byte[] Data, int Total, int Start);
