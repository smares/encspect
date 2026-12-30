using System.Runtime.InteropServices;
using Encspect.Core;

namespace Encspect.Formats.Aac;

// Raw AAC files: ADTS (ISO/IEC 14496-3 1.A.3.2 and ISO/IEC 13818-7 6.2), a header before every
// frame, and ADIF (1.A.3.1), one header before raw data blocks that nothing delimits. As with MPEG
// sync, an ADTS header only starts a stream when a chain of consistent frames follows it: two more
// with the same fixed header at the positions its length gives, or frames that end exactly at the
// end of the data. Once in sync, frames are followed by their lengths; anything else is a gap, and
// sync is searched again after it.
public sealed class RawAacParser : IFormatParser
{
    private const int SniffLimit = 1 << 20;
    private const int ChainLength = 3;

    // A chain further in than the start of the data, where other formats' frames or junk can repeat header-like bytes at a fixed distance,
    // must be longer to count for the sniff: the ones that FFmpeg's E-AC-3 samples make hold three frames at most.
    private const int FurtherChainLength = 8;

    // Frames (and gaps) kept as records, as MP4 caps the samples of a fragmented track: a stream of
    // frames that hold one byte of audio each costs a record, a stored block and a figure per 8 bytes
    // of input. The bytes past the cap are not read.
    internal const int MaxFrames = 1 << 21;

    public string Name => "AAC";

    // An ADTS chain at the start of the data, after any zero bytes, is class 91, one above MPEG audio's
    // 90, so a file that is ADTS from the start is never taken for MPEG; one found further in, as in
    // junk inside an MP3, is class 50, below it, and needs eight consistent frames or frames to the end
    // of the data, since other formats' frames repeat ADTS-looking header bytes in chains of three
    // (E-AC-3's among them). ADTS's layer bits are 00, which no MPEG audio header has, so neither takes
    // the other's headers. ADTS frames have a CRC only when the header says so and it takes the frame's
    // elements to check, which the sniff does not read: no frame is counted as verified.
    public SniffResult Sniff(SniffContext context)
    {
        ByteReader reader = context.Reader;
        if (reader.MatchesAt(reader.Start, "ADIF"u8))
        {
            int evidence = Adif.Evidence(reader);
            return new SniffResult(evidence, reader.Start, 1, Note: evidence == 91 ? "ADIF header" : "ADIF signature with a header that is cut or invalid");
        }

        var cache = new BlockCache(reader);
        long start = ZeroRunEnd(cache, reader.Start, reader.End);
        long limit = Math.Min(reader.End, start + SniffLimit);
        if (FindChain(cache, start, Math.Min(limit, start + 1), reader.End) == start)
        {
            return Chain(91, cache, start, reader.End);
        }

        long found = FindChain(cache, start, limit, reader.End, FurtherChainLength);
        return found < 0 ? SniffResult.None : Chain(50, cache, found, reader.End);
    }

    // The whole frames of the chain at position that follow one another with the same fixed header, at most SniffResult.MaxFrames.
    private static SniffResult Chain(int sniffClass, BlockCache cache, long position, long end)
    {
        long start = position;
        long chainEnd = position;
        AdtsHeader? first = null;
        int frames = 0;
        while (frames < SniffResult.MaxFrames && HeaderAt(cache, position, end) is { } header && (first is not { } stream || header.IsSameStream(stream))
            && position + header.FrameLength <= end)
        {
            first ??= header;
            frames++;
            position += header.FrameLength;
            chainEnd = position;
            position += ZeroBytesBefore(cache, position, end);
        }

        return new SniffResult(sniffClass, start, frames, End: chainEnd);
    }

    public void Parse(ParseContext context) => ParseInto(context.Reader, context.Root, context, context.EncoderClaims, context.EmbeddedTags);

    // Raw AAC as a file or as a payload a container hands to the codec: nodes go under parent.
    internal static void ParseInto(ByteReader reader, Node parent, AnalysisContext context, IReadOnlyList<EncoderClaim> claims, IReadOnlyList<Node>? embedded = null)
    {
        if (reader.MatchesAt(reader.Start, "ADIF"u8))
        {
            Adif.Parse(reader, parent, context, claims);
            return;
        }

        var state = new State(new BlockCache(reader), context.CancellationToken, context);
        long position = reader.Start;
        foreach (Node? tag in (embedded ?? []).OrderBy(t => t.Offset).Append<Node?>(null))
        {
            long end = tag?.Offset ?? reader.End;
            if (end > position)
            {
                ParseSegment(state, parent, position, end);
            }

            position = tag?.End ?? position;
        }

        AddStreams(state, context, claims);
        state.Findings.Flush(context);
    }

    private static void ParseSegment(State state, Node parent, long start, long end)
    {
        var region = new Region(state.Frames.Count);
        state.Regions.Add(region);
        Records records = state.Records;
        region.Node = parent.Add(new Node("ADTS", start, end - start, null, () => RegionChildren(records, region))
        {
            Kind = NodeKind.Stream,
            Description = Explain.Adts,
            Topic = Topics.Adts,
        });
        BlockCache cache = state.Cache;
        long position = start;
        AdtsHeader? stream = null;
        var buffer = new byte[1 << 13];
        int frames = 0;

        // Whether the entry before position is a whole frame, which zero bytes may follow without breaking the chain.
        bool followsFrame = false;
        while (position < end)
        {
            if (frames % 4096 == 0)
            {
                state.Cancellation.ThrowIfCancellationRequested();
            }

            if (state.Frames.Count >= MaxFrames)
            {
                AddOverflow(state, stream, position, end);
                break;
            }

            if (followsFrame && stream is { } running && ZeroBytesBefore(cache, position, end) is var zeros and > 0
                && HeaderAt(cache, position + zeros, end) is { } afterZeros && afterZeros.IsSameStream(running))
            {
                AddZeroBytes(state, position, position + zeros);
                position += zeros;
                followsFrame = false;
                continue;
            }

            followsFrame = false;
            if (stream is { } current && HeaderAt(cache, position, end) is { } header && header.IsSameStream(current))
            {
                long frameEnd = position + header.FrameLength;
                if (frameEnd > end)
                {
                    AddFrame(state, region, position, end, header, buffer, truncated: true);
                    position = end;
                    frames++;
                    break;
                }

                // A frame is only taken on its header while a frame of the stream follows it;
                // otherwise a stream that starts inside it cuts it short where it was damaged.
                long afterFrame = frameEnd < end ? frameEnd + ZeroBytesBefore(cache, frameEnd, end) : frameEnd;
                AdtsHeader? next = frameEnd < end ? HeaderAt(cache, afterFrame, end) : null;
                if (frameEnd < end && (next is null || !next.Value.IsSameStream(header)))
                {
                    long restart = FindChain(cache, position + 1, frameEnd, end);
                    if (restart > position)
                    {
                        AddFrame(state, region, position, restart, header, buffer, cut: true);
                        position = restart;
                        frames++;
                        continue;
                    }
                }

                AddFrame(state, region, position, frameEnd, header, buffer);
                position = frameEnd;
                frames++;
                followsFrame = true;
                continue;
            }

            long found = FindChain(cache, position, end, end);
            long gapEnd = found < 0 ? end : found;
            if (gapEnd > position)
            {
                AddGap(state, position, gapEnd, leading: frames == 0, trailing: found < 0 && frames > 0);
            }

            if (found < 0)
            {
                break;
            }

            stream = HeaderAt(cache, found, end);
            position = found;
        }

        region.End = state.Frames.Count;
    }

    // Sync losses that the counting past MaxFrames follows, each with a record of its own (the gap).
    private const int MaxOverflowBreaks = 4096;

    // Past MaxFrames records the frames that follow one another with the stream's fixed header are only counted, from their headers: their
    // frames, bytes, samples and bitrate extremes join the stream's figures in AddStream, but they get no node of their own, no raw data
    // block is read, and the graphs and coding statistics cover the frames before. After a sync loss the counting resyncs on the next chain
    // of the same stream, as before the limit, and the bytes between are a gap; it stops at another stream, after MaxOverflowBreaks sync
    // losses or where no frame follows, and the bytes left are not analyzed.
    private static void AddOverflow(State state, AdtsHeader? stream, long position, long end)
    {
        long first = position;
        Overflow? total = stream is { } current ? new Overflow(-1, current) : null;
        var splitter = new RunSplitter(int.MaxValue);
        Node? firstNode = null;
        long gapBytes = 0;

        void Emit((long Offset, long Length, long Frames)? record)
        {
            if (record is not { } run)
            {
                return;
            }

            int index = state.Frames.Count;
            total!.Index = total.Index < 0 ? index : total.Index;
            state.Frames.Add(Frame.Run(run.Offset, run.Length));
            state.Records.Runs[index] = run.Frames;
            firstNode ??= new Node("Counted Frames", run.Offset, run.Length, NodeValue.Integer(run.Frames, "frames", "frame")) { Description = state.IsLimited ? Explain.CountedFramesPastStreams : Explain.CountedFrames };
        }

        int breaks = 0;
        while (total is not null && position < end)
        {
            while (position < end && HeaderAt(state.Cache, position, end) is { } header && header.IsSameStream(total.Header) && position + header.FrameLength <= end)
            {
                if (total.Frames % 4096 == 0)
                {
                    state.Cancellation.ThrowIfCancellationRequested();
                }

                total.Add(header, IsAppleHeader(header));
                Emit(splitter.Add(position, header.FrameLength));
                position += header.FrameLength;
            }

            Emit(splitter.Flush());
            if (position >= end || ++breaks > MaxOverflowBreaks)
            {
                break;
            }

            long found = FindChain(state.Cache, position, end, end);
            if (found <= position || HeaderAt(state.Cache, found, end) is not { } next || !next.IsSameStream(total.Header))
            {
                break;
            }

            foreach ((long offset, int length) in RunSplitter.Pieces(position, found - position))
            {
                state.Frames.Add(Frame.Gap(offset, length));
            }

            gapBytes += found - position;
            position = found;
        }

        if (total is { Frames: > 0 })
        {
            state.Overflows.Add(total);
        }

        long rest = end - position;
        foreach ((long offset, int length) in RunSplitter.Pieces(position, rest))
        {
            state.Frames.Add(Frame.Unread(offset, length));
            firstNode ??= new Node("Unread Bytes", offset, length, NodeValue.Integer(length, "bytes", "byte")) { Description = Explain.UnreadFrames };
        }

        long frames = total?.Frames ?? 0;
        long skipped = gapBytes;
        long start = first;
        // Past the limit of streams the frames are in no stream, so they are counted in aac.streams-limited and not in a stream's figures.
        bool isLimited = state.IsLimited;
        string counted = isLimited ? $"are in no stream (past the limit of {MaxStreams} streams) and are counted in aac.streams-limited" : "are counted in its figures (frames, samples, duration, bitrates)";
        string countedMany = isLimited ? $"are in no stream (past the limit of {MaxStreams} streams) and are counted in aac.streams-limited" : "are counted in the figures of their stream";
        state.Findings.Add(Severity.Warning, "aac.frames-limit", firstNode!, count => count == 1
            ? $"The file has more than {Counts.Number(MaxFrames)} ADTS frames and gaps; the {Plural(frames, "frame")} from 0x{start:X} on that follow the stream's header {counted} "
              + $"but have no node, and the graphs and statistics cover the frames before them{(skipped > 0 ? $"; the {Plural(skipped, "byte")} between them that are no frames are skipped" : string.Empty)}"
              + $"{(rest > 0 ? $"; the {Plural(rest, "byte")} after them are not analyzed" : string.Empty)}."
            : $"The file has more than {Counts.Number(MaxFrames)} ADTS frames and gaps in {Counts.Number(count)} places; the frames after the limit {countedMany} but have no node, and the graphs and statistics cover the frames before them; bytes that are not such frames are skipped or not analyzed.");
    }

    private static string Plural(long count, string noun) => count == 1 ? $"1 {noun}" : $"{Counts.Number(count)} {noun}s";

    // Zero bytes between two frames of a chain are no loss of sync: the stream goes on, and a decoder gets no gap.
    private static void AddZeroBytes(State state, long start, long end)
    {
        state.Frames.Add(Frame.ZeroBytes(start, end - start));
        state.Findings.Add(Severity.Warning, "aac.zero-bytes-between-frames", ZeroBytesNode(start, end - start), count =>
            $"Zero bytes lie between ADTS frames in {Counts.Of(count, "place", "places")}, the first at 0x{start:X}; they are not audio, and the frames on both sides read as one stream.");
    }

    private static Node ZeroBytesNode(long offset, long length) => new("Zero Bytes", offset, length, NodeValue.Integer(length, "bytes")) { Description = Explain.ZeroBytes, Topic = Topics.ZeroBytesBetweenFrames };

    private static void AddGap(State state, long start, long end, bool leading, bool trailing)
    {
        state.Frames.Add(Frame.Gap(start, end - start));
        var node = new Node("Gap", start, end - start, NodeValue.Integer(end - start, "bytes")) { Description = Explain.Gap };
        long length = end - start;
        if (leading)
        {
            string what = ZeroRunEnd(state.Cache, start, end) == end ? " (all zero bytes)" : string.Empty;
            state.Findings.AddNow(Severity.Warning, "aac.leading-junk", $"{Counts.Of(length, "byte", "bytes")} before the first ADTS frame {Counts.Agree(length, "is", "are")} not audio{what}.", node);
        }
        else if (trailing)
        {
            state.Findings.AddNow(Severity.Warning, "aac.trailing-data", $"{Counts.Of(length, "byte", "bytes")} after the last ADTS frame at 0x{start:X} {Counts.Agree(length, "is", "are")} not a frame.", node);
        }
        else
        {
            state.Findings.AddNow(Severity.Warning, "aac.sync-lost", $"ADTS sync is lost for {Counts.Of(length, "byte", "bytes")} at 0x{start:X}.", node);
        }

        // A stream that starts after these bytes starts late; one or two zero bytes hold no frame, so nothing is missing there.
        state.StartsLate |= length > 2 || ZeroRunEnd(state.Cache, start, end) != end;

        if (!leading && state.Logs.Count > 0)
        {
            state.Logs[^1].Log.Feed?.Gap();
            state.Logs[^1].Log.Gap();
        }
    }

    private static void AddFrame(State state, Region region, long position, long end, AdtsHeader header, byte[] buffer, bool truncated = false, bool cut = false)
    {
        int length = (int)(end - position);
        Span<byte> bytes = buffer.AsSpan(0, length);
        state.Cache.Read(position, bytes);
        int index = state.Frames.Count;
        var node = new Node("Frame", position, length, header.Summary(length)) { Kind = NodeKind.Frame, Description = Explain.AdtsFrame };
        if (truncated)
        {
            state.Findings.AddNow(Severity.Warning, "aac.frame-truncated", $"The last ADTS frame at 0x{position:X} has {Counts.Number(length)} of its {Counts.Of(header.FrameLength, "byte", "bytes")}.", node);
        }

        if (cut)
        {
            state.Findings.Add(Severity.Warning, "aac.frame-damaged", node, count =>
                $"{(count == 1 ? "An ADTS frame is" : $"{Counts.Number(count)} ADTS frames are")} cut short by the next frame's header, first at 0x{position:X}: their header or data is damaged, or bytes are missing.");
        }

        if (header.Id == 1 && header.Profile == 3)
        {
            state.Findings.Add(Severity.Warning, "aac.reserved-profile", node, count => $"The MPEG-2 ADTS profile 3 is reserved, first at 0x{position:X} ({FindingCollector.Times(count)}).");
        }

        BlockLog? log = state.LogFor(index, header);
        if (log is null)
        {
            // Past the stream limit the frame is in no stream, so its raw data blocks are not read (and no log is kept for its header).
            // Its CRC word is kept, unchecked; the raw data block has no elements (NotRead) and is shown without a value.
            int crc = header.IsProtected && length >= header.HeaderLength ? (bytes[header.HeaderLength - 2] << 8) | bytes[header.HeaderLength - 1] : -1;
            state.Frames.Add(new Frame(position, length, header.Raw)
            {
                Crc = crc,
                CrcState = crc >= 0 ? CrcState.OutsideStreams : CrcState.None,
                Elements = NotRead,
                IsTruncated = truncated,
                IsCut = cut,
            });
            return;
        }

        FrameDetails details = Analyze(bytes, buffer.AsMemory(0, length), position, header, length < header.FrameLength || cut, log, () => node, state.Findings);
        log.EndUnit();
        if (details.CrcState == CrcState.Mismatch)
        {
            state.Findings.Add(Severity.Warning, "aac.crc-mismatch", node, count =>
                $"{(count == 1 ? "1 ADTS frame fails" : $"{Counts.Number(count)} ADTS frames fail")} the CRC check, first at 0x{position:X}.");
        }
        else if (details.CrcState == CrcState.NotVerified)
        {
            state.Findings.Add(Severity.Info, "aac.crc-not-verified", node, count =>
                $"The CRC of {(count == 1 ? "1 ADTS frame" : $"{Counts.Number(count)} ADTS frames")}, first at 0x{position:X}, covers elements of a raw data block that could not be read to its end, so it is not verified.");
        }

        if (details.HasBadPositions)
        {
            state.Findings.Add(Severity.Warning, "aac.block-positions-invalid", node, count =>
                $"The raw data block positions of {(count == 1 ? "1 ADTS frame" : $"{Counts.Number(count)} ADTS frames")}, first at 0x{position:X}, do not lie in increasing order inside the frame.");
        }

        if (log.Tally.FirstText is { } text && !state.Signatures.ContainsKey(log))
        {
            state.Signatures[log] = (text, index, position);
        }

        if (details.Blocks.Length > 1 || details.Positions.Length > 0 || details.BlocksHeld >= 0)
        {
            state.Details[index] = details;
        }

        if (details.Channels is { } channels)
        {
            region.PceChannels ??= channels;
            region.PceLayout ??= details.Layout;
        }

        // A new stream right after a frame that is damaged may be the rest of the one before, its start lost.
        state.StartsLate = truncated || cut || details.CrcState == CrcState.Mismatch || details.LostBlocks > 0;

        Block first = details.Blocks[0];
        state.Frames.Add(new Frame(position, length, header.Raw)
        {
            Crc = details.Crc,
            CrcState = details.CrcState,
            Elements = first.Elements,
            Skeleton = first.Skeleton,
            IsTruncated = truncated,
            IsCut = cut,
            LostBlocks = details.LostBlocks,
        });
    }

    // The raw data blocks of a frame, each read element by element (BlockReader), and the CRC verdict
    // (1.A.3.2.3, Tables 1.A.8 to 1.A.10, and ISO/IEC 13818-7): with one raw data block, the CRC after the header covers the header
    // and the regions of the block's elements that Crc16.AddElements gives; with more blocks it
    // covers the header and the block positions, and each block ends in its own CRC over its
    // elements. A block that cannot be read to its end leaves its CRC unverified. Blocks of an
    // unprotected frame lie one after another; a damaged or cut frame's blocks are read without
    // reporting what breaks in them, which the frame's own finding covers.
    private static FrameDetails Analyze(ReadOnlySpan<byte> frame, ReadOnlyMemory<byte> memory, long offset, AdtsHeader header, bool damaged, BlockLog log, Func<Node> frameNode, FindingCollector findings)
    {
        DecodeFeed? feed = log.Feed;
        int headerLength = header.HeaderLength;
        int blocks = header.RawDataBlocks;
        if (frame.Length < headerLength)
        {
            for (int i = 0; i < blocks; i++)
            {
                log.Skip();
                feed?.Lost(new MappedBytes(ReadOnlyMemory<byte>.Empty, offset), "Frame", frameNode());
            }

            return new FrameDetails([new Block(headerLength, 0, -1, -1, -1, CrcState.None)], [], -1, CrcState.None, false, null, -1, blocks);
        }

        int[] positions = [];
        bool separate = header.IsProtected && blocks > 1;
        if (separate)
        {
            positions = new int[blocks - 1];
            for (int i = 0; i < positions.Length; i++)
            {
                positions[i] = (frame[AdtsHeader.Length + (2 * i)] << 8) | frame[AdtsHeader.Length + (2 * i) + 1];
            }
        }

        int crc = header.IsProtected ? (frame[headerLength - 2] << 8) | frame[headerLength - 1] : -1;
        var starts = new List<int> { headerLength };
        bool badPositions = false;
        foreach (int position in positions)
        {
            int start = headerLength + position;
            if (damaged && start > frame.Length)
            {
                break;
            }

            if (start <= starts[^1] || start > frame.Length)
            {
                badPositions = true;
                break;
            }

            starts.Add(start);
        }

        var result = new List<Block>(blocks);
        var reads = new List<(BlockResult Read, int Index)>(blocks);
        // The blocks of a protected frame wait for the verdict of its CRC, which decides whether they count as evidence for implicit SBR, as they do in the tally below; each keeps its values.
        List<(MappedBytes Bytes, bool IsLost, bool Fails, RecordStore Values)>? deferred = header.IsProtected && !damaged && feed is not null ? [] : null;
        CrcState overall = CrcState.None;
        int next = headerLength;
        bool readable = true;
        if (header.IsProtected)
        {
            log.Tally.BeginCheckedFrame();
        }

        for (int i = 0; i < blocks && readable; i++)
        {
            int start;
            int end;
            if (separate)
            {
                if (badPositions && i > 0 || i >= starts.Count)
                {
                    break;
                }

                start = starts[i];
                end = i + 1 < starts.Count ? starts[i + 1] : frame.Length;
            }
            else
            {
                start = next;
                end = frame.Length;
                if (start >= end && i > 0)
                {
                    break;
                }
            }

            int blockCrc = -1;
            if (separate && !damaged && end - start >= 2)
            {
                blockCrc = (frame[end - 2] << 8) | frame[end - 1];
                end -= 2;
            }

            ReadOnlySpan<byte> data = frame[start..end];
            var where = new UnitBytes(offset + start, end - start, null);
            int logIndex = log.Count;
            (long skeleton, BlockResult read) = log.Read(data, 0, data.Length * 8, where, frameNode, report: !damaged, decode: !damaged);
            reads.Add((read, logIndex));
            readable = read.Ok;
            var blockBytes = feed is null ? null : new MappedBytes(memory.Slice(start, end - start), offset + start);
            if (read.Ok && (separate || i == blocks - 1) && read.End < data.Length * 8 && !damaged)
            {
                Node trailing = TrailingNode(where, read.End, data.Length);
                long at = trailing.Offset;
                findings.Add(Severity.Warning, "aac.block-trailing-bytes", trailing, count => count == 1
                    ? $"The raw data block at 0x{offset + start:X} holds bytes after its END element, from 0x{at:X}."
                    : $"{Counts.Number(count)} raw data blocks hold bytes after their END element, first at 0x{at:X}.");
            }

            CrcState state = CrcState.None;
            if (blockCrc >= 0)
            {
                var block = new Crc16();
                state = Verdict(read, data, ref block, blockCrc, log);
            }

            if (feed is not null)
            {
                bool isLost = damaged || !read.Ok;
                if (deferred is not null)
                {
                    deferred.Add((blockBytes!, isLost, state == CrcState.Mismatch || read.HasSbrCrcFailure, feed.Keep()));
                }
                else if (isLost)
                {
                    feed.Lost(blockBytes!, "Frame", frameNode());
                }
                else
                {
                    feed.Decode(blockBytes!, "Frame", frameNode(), read.HasSbrCrcFailure);
                }
            }

            // The last block of an unprotected frame reaches the frame's end, so bytes after its END element lie inside it.
            result.Add(new Block(start, separate || blocks > 1 ? (read.Ok && !separate && i < blocks - 1 ? read.End / 8 : end - start) : -1, read.Elements, skeleton, blockCrc, state));
            next = start + (read.End / 8);
        }

        if (result.Count == 0)
        {
            result.Add(new Block(headerLength, 0, -1, -1, -1, CrcState.None));
        }

        // Blocks without positions follow one another, so a frame that ends early holds fewer than its
        // header declares; they are counted for the samples as read.
        int held = -1;
        if (!separate && !damaged && blocks > 1 && readable && result.Count < blocks)
        {
            held = result.Count;
            long frameOffset = offset;
            findings.Add(Severity.Warning, "aac.blocks-missing", frameNode(), count => count == 1
                ? $"The ADTS frame at 0x{frameOffset:X} declares {Counts.Number(blocks)} raw data blocks, but holds {held}; the samples are counted for the blocks it holds."
                : $"{Counts.Number(count)} ADTS frames hold fewer raw data blocks than their headers declare, the first at 0x{frameOffset:X}; the samples are counted for the blocks they hold.");
        }

        if (header.IsProtected && !damaged)
        {
            var crc16 = new Crc16();
            crc16.Add(frame, 0, (headerLength - 2) * 8);
            if (separate)
            {
                overall = crc16.Value == crc ? CrcState.Verified : CrcState.Mismatch;
                foreach (Block block in result)
                {
                    overall = Worst(overall, block.CrcState);
                }

                if (result.Count < blocks)
                {
                    overall = Worst(overall, CrcState.NotVerified);
                }
            }
            else if (!readable || result[0].Skeleton < 0)
            {
                overall = CrcState.NotVerified;
            }
            else
            {
                crc16.AddElements(frame[headerLength..], log.LastElements);
                overall = crc16.Value == crc ? CrcState.Verified : CrcState.Mismatch;
            }
        }

        if (header.IsProtected)
        {
            log.Tally.EndCheckedFrame(damaged || overall == CrcState.Mismatch);
        }

        int skippedBefore = log.Skipped;
        if (feed is not null)
        {
            // The blocks of a protected frame waited for the verdict of the frame's CRC; the blocks a break or the end of the data kept the reading from reaching are lost.
            if (deferred is not null)
            {
                foreach ((MappedBytes bytes, bool isLost, bool fails, RecordStore values) in deferred)
                {
                    feed.Restore(values);
                    if (isLost)
                    {
                        feed.Lost(bytes, "Frame", frameNode());
                    }
                    else
                    {
                        feed.Decode(bytes, "Frame", frameNode(), fails || overall == CrcState.Mismatch, overall != CrcState.Mismatch);
                    }
                }
            }

            for (int i = reads.Count; i < (held >= 0 ? held : blocks); i++)
            {
                log.Skip();
                feed.Lost(new MappedBytes(ReadOnlyMemory<byte>.Empty, offset), "Frame", frameNode());
            }
        }

        // A damaged frame, or one that fails its CRC, is no evidence of what the stream holds.
        if (!damaged && overall != CrcState.Mismatch)
        {
            foreach ((BlockResult read, int index) in reads)
            {
                log.AddEvidence(read, index, skippedBefore);
            }
        }

        IReadOnlyList<Speaker>? layout = null;
        if (BlockLog.FirstElement(result[0].Elements) == 5 && header.ChannelConfiguration == 0)
        {
            try
            {
                var fields = new BitFields(new MappedBytes(frame[starts[0]..].ToArray(), 0));
                fields.Skip(3);
                ProgramConfigElement.Read(fields, new Node("PCE", 0, 1), 0, (_, _, _, _) => { }, out IReadOnlyList<Speaker> read);
                layout = read;
            }
            catch (EndOfStreamException)
            {
                layout = null;
            }
        }

        // A cut frame loses all its blocks; otherwise those the reading did not reach the end of (a block that breaks stops the frame's reading).
        int counted = held >= 0 ? held : blocks;
        int lostBlocks = damaged ? counted : Math.Max(0, counted - reads.Count(r => r.Read.Ok));
        return new FrameDetails([.. result], positions, crc, overall, badPositions, layout, held, lostBlocks);
    }

    private static CrcState Verdict(BlockResult read, ReadOnlySpan<byte> block, ref Crc16 crc, int expected, BlockLog log)
    {
        if (!read.Ok)
        {
            return CrcState.NotVerified;
        }

        crc.AddElements(block, log.LastElements);
        return crc.Value == expected ? CrcState.Verified : CrcState.Mismatch;
    }

    private static CrcState Worst(CrcState a, CrcState b) => (CrcState)Math.Max((int)a, (int)b);

    private static Node TrailingNode(UnitBytes where, int blockEnd, int length) =>
        where.Bits("Trailing Bytes", blockEnd, length * 8, NodeValue.Integer(length - (blockEnd / 8), "bytes"), Explain.TrailingUnitBytes);

    // The offset of the first header in [from, limit) that a chain of consistent frames follows, or
    // -1.
    internal static long FindChain(BlockCache cache, long from, long limit, long end, int chainLength = ChainLength)
    {
        for (long position = cache.IndexOf(0xFF, from, limit); position >= 0; position = cache.IndexOf(0xFF, position + 1, limit))
        {
            if ((cache.ByteAt(position + 1) & 0xF6) != 0xF0)
            {
                continue;
            }

            if (HeaderAt(cache, position, end) is { } header && Chains(cache, position, header, end, chainLength))
            {
                return position;
            }
        }

        return -1;
    }

    private static bool Chains(BlockCache cache, long position, AdtsHeader header, long end, int chainLength)
    {
        long next = position + header.FrameLength;
        for (int count = 1; count < chainLength; count++)
        {
            if (next == end)
            {
                return true;
            }

            next += ZeroBytesBefore(cache, next, end);
            if (HeaderAt(cache, next, end) is not { } following || !following.IsSameStream(header))
            {
                return false;
            }

            next += following.FrameLength;
            if (next > end)
            {
                return count >= chainLength - 1;
            }
        }

        return true;
    }

    private static AdtsHeader? HeaderAt(BlockCache cache, long position, long end)
    {
        if (position + AdtsHeader.Length > end)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[AdtsHeader.Length];
        if (cache.Read(position, bytes) < AdtsHeader.Length)
        {
            return null;
        }

        var header = AdtsHeader.Read(bytes);
        return header.IsValid ? header : null;
    }

    // The most zero bytes that can lie between two frames of a chain without breaking it, as in MPEG audio (the lead, 2026-12-15); more are junk
    // like any other bytes.
    internal const int MaxZeroBytesBetweenFrames = 2;

    // How many zero bytes (at most MaxZeroBytesBetweenFrames) lie at position where a valid header follows them, else 0. A header starts with
    // 0xFF, so a position that holds one has none.
    private static int ZeroBytesBefore(BlockCache cache, long position, long end)
    {
        for (int zeros = 1; zeros <= MaxZeroBytesBetweenFrames; zeros++)
        {
            if (position + zeros > end || cache.ByteAt(position + zeros - 1) != 0)
            {
                return 0;
            }

            if (HeaderAt(cache, position + zeros, end) is not null)
            {
                return zeros;
            }
        }

        return 0;
    }

    private static long ZeroRunEnd(BlockCache cache, long start, long end)
    {
        long position = start;
        while (position < end && cache.ByteAt(position) == 0)
        {
            position++;
        }

        return position;
    }

    private static IReadOnlyList<Node> RegionChildren(Records records, Region region)
    {
        int first = region.First;
        int end = region.End ?? records.Frames.Count;
        return new BlockedChildren(region.Leading, end - first, i => FrameNode(records, first + i));
    }

    private static Node FrameNode(Records records, int index)
    {
        Frame frame = records.Frames[index];
        if (frame.IsRun)
        {
            return new Node("Counted Frames", frame.Offset, frame.Length, NodeValue.Integer(records.Runs[index], "frames", "frame"))
            {
                Description = records.LimitedFrom >= 0 && index >= records.LimitedFrom ? Explain.CountedFramesPastStreams : Explain.CountedFrames,
            };
        }

        if (frame.IsUnread)
        {
            return new Node("Unread Bytes", frame.Offset, frame.Length, NodeValue.Integer(frame.Length, "bytes", "byte")) { Description = Explain.UnreadFrames };
        }

        if (frame.IsZeroBytes)
        {
            return ZeroBytesNode(frame.Offset, frame.Length);
        }

        if (frame.IsGap)
        {
            return new Node("Gap", frame.Offset, frame.Length, NodeValue.Integer(frame.Length, "bytes")) { Description = Explain.Gap };
        }

        var header = new AdtsHeader(frame.Header);
        return new Node("Frame", frame.Offset, frame.Length, header.Summary(frame.Length), () => FrameChildren(records, index, frame, header))
        {
            Kind = NodeKind.Frame,
            Description = Explain.AdtsFrame,
        };
    }

    private static List<Node> FrameChildren(Records records, int index, Frame frame, AdtsHeader header)
    {
        var nodes = new List<Node>();
        long offset = frame.Offset;
        nodes.AddRange(header.Nodes(offset).Where(n => n.End <= frame.Offset + frame.Length));
        records.Details.TryGetValue(index, out FrameDetails? details);
        if (details is not null)
        {
            for (int i = 0; i < details.Positions.Length; i++)
            {
                long at = offset + AdtsHeader.Length + (2 * i);
                if (at + 2 <= frame.Offset + frame.Length)
                {
                    nodes.Add(new Node("Raw Data Block Position", at, 2, NodeValue.Offset(details.Positions[i])) { Description = Explain.RawDataBlockPosition });
                }
            }
        }

        int headerLength = header.HeaderLength;
        if (frame.Crc >= 0)
        {
            Node crc = new("CRC", offset + headerLength - 2, 2, NodeValue.Hex(frame.Crc, 4)) { Description = Explain.Crc, Topic = Topics.Crc };
            crc.Add(new Node("Check", crc.Offset, 2, Verdict(frame.CrcState)) { Description = Explain.CrcCheck });
            nodes.Add(crc);
        }

        Block[] blocks = details?.Blocks ?? [new Block(headerLength, -1, frame.Elements, frame.Skeleton, -1, CrcState.None)];
        (StreamSetup setup, UnitStore store) = records.UnitsAt(index);
        foreach (Block block in blocks)
        {
            // Each block's own entry: the store may start a block's entry in a new chunk.
            long position = block.Skeleton;
            long start = offset + block.Start;
            if (start >= frame.Offset + frame.Length)
            {
                continue;
            }

            long length = block.Length >= 0 ? block.Length : frame.Offset + frame.Length - start;
            var unit = new UnitBytes(start, (int)length, null);
            Node node = block.Elements == NotRead
                ? new("Raw Data Block", start, length) { Description = Explain.RawDataBlockUnread, Topic = Topics.RawDataBlocks }
                : new("Raw Data Block", start, length, BlockLog.ElementList(block.Elements)) { Description = Explain.RawDataBlock, Topic = Topics.RawDataBlocks };
            if (position >= 0)
            {
                UnitStore.Entry entry = store.Read(position);
                List<Node> elements = BlockLog.Nodes(store, setup, position, unit);
                foreach (Node child in elements)
                {
                    node.Add(child);
                }

                long last = elements.Count > 0 ? elements.Max(n => n.End) : start;
                if (!entry.IsWhole && last < start + length)
                {
                    node.Add(TrailingNode(unit, (int)(last - start) * 8, (int)length));
                }
            }

            nodes.Add(node);
            if (block.Crc >= 0)
            {
                Node crc = new("Raw Data Block CRC", start + length, 2, NodeValue.Hex(block.Crc, 4)) { Description = Explain.BlockCrc, Topic = Topics.Crc };
                crc.Add(new Node("Check", crc.Offset, 2, Verdict(block.CrcState)) { Description = Explain.CrcCheck });
                nodes.Add(crc);
            }
        }

        return nodes;
    }

    private static string Verdict(CrcState state) => state switch
    {
        CrcState.Verified => "verified",
        CrcState.Mismatch => "mismatch",
        CrcState.NotVerified => "not verified: the raw data block could not be read to its end",
        CrcState.OutsideStreams => "not checked: the frame is in no stream",
        _ => "not checked: the frame is cut short",
    };

    // Streams end where the fixed header changes; a stream continues across gaps and tags. A header that returns starts a
    // stream of its own, and the change that would start stream MaxStreams + 1 starts none: the frames from there on are in
    // no stream (aac.streams-limited). Every change is counted in one aac.stream-changed.
    public const int MaxStreams = 64;

    private static void AddStreams(State state, AnalysisContext context, IReadOnlyList<EncoderClaim> claims)
    {
        int start = -1;
        int streams = 0;
        int limitedFrom = -1;
        AdtsHeader? previous = null;
        for (int i = 0; i <= state.Frames.Count; i++)
        {
            if (i % 4096 == 0)
            {
                state.Cancellation.ThrowIfCancellationRequested();
            }

            if (i < state.Frames.Count && state.Frames[i].IsGap)
            {
                continue;
            }

            AdtsHeader? header = i < state.Frames.Count ? new AdtsHeader(state.Frames[i].Header) : null;
            if (start >= 0 && (header is null || !header.Value.IsSameStream(previous!.Value)))
            {
                AddStream(state, context, claims, start, i);
                streams++;
                start = -1;
            }

            if (header is not { } current)
            {
                continue;
            }

            if (previous is { } before && !current.IsSameStream(before))
            {
                Node node = FrameNode(state.Records, i);
                state.Findings.Add(Severity.Info, "aac.stream-changed", WithoutChildren(node), count => count == 1
                    ? $"The ADTS stream changes at 0x{node.Offset:X} from {Describe(before)} to {Describe(current)}."
                    : $"The ADTS stream changes {Counts.Number(count)} times, first at 0x{node.Offset:X} from {Describe(before)} to {Describe(current)}.");
                if (limitedFrom < 0 && streams >= MaxStreams)
                {
                    limitedFrom = i;
                    state.Records.LimitedFrom = i;
                }
            }

            if (limitedFrom >= 0)
            {
                LimitedFrames(state, FrameNode(state.Records, i), 1);
            }
            else
            {
                start = start < 0 ? i : start;
            }

            previous = current;
        }

        // The frames past the record cap are only counted (AddOverflow); the ones after the limit are in no stream either.
        if (limitedFrom >= 0)
        {
            foreach (Overflow run in state.Overflows.Where(o => o.Index >= limitedFrom))
            {
                LimitedFrames(state, FrameNode(state.Records, run.Index), (int)Math.Min(int.MaxValue, run.Frames));
            }
        }
    }

    private static void LimitedFrames(State state, Node frame, int cases)
    {
        Node node = WithoutChildren(frame);
        state.Findings.Add(Severity.Warning, "aac.streams-limited", node, count =>
            $"{(count == 1 ? "One frame is" : $"{Counts.Number(count)} frames are")} in no stream: the analyzer keeps at most {MaxStreams} streams, one per run of one fixed header, and the frame at 0x{node.Offset:X} is the first to start another.", cases);
    }

    // The elements of a raw data block that was not read, for a frame in no stream.
    private const int NotRead = int.MinValue;

    private const int AppleMinimumFrames = 20;

    // The headers afconvert writes (macOS 15.7, 16 ADTS files of AAC-LC, HE-AAC and HE-AAC v2 of at least 20 frames, 8 on each of arm64 and
    // x86-64): the MPEG-2 ID, no CRC, the original/copy bit set, the other flag bits clear and a buffer fullness of 0 in
    // every frame. In the 56 other ADTS fixtures (FAAC, fdkaac, ffmpeg, hand-built) the original/copy bit is clear and
    // the buffer fullness is 0x7FF, 256, or varies.
    private static bool IsAppleHeader(AdtsHeader header) =>
        header.Id == 1 && !header.IsProtected && header.IsOriginal && !header.IsHome && !header.IsPrivate && !header.CopyrightIdBit
        && !header.IsCopyrightIdStart && header.BufferFullness == 0;

    private static string Describe(AdtsHeader header) =>
        $"{header.ProfileName}, {Counts.Number(header.SampleRate)} Hz, channel configuration {header.ChannelConfiguration}";

    private static Node WithoutChildren(Node node) => new(node.Name, node.Offset, node.Length, node.Value) { Kind = node.Kind };

    // Whether the packed element IDs (BlockResult.Elements) hold one single_channel_element (ID 0) and no channel_pair_element (ID 1).
    private static bool HoldsOneChannel(int elements)
    {
        int singles = 0;
        for (int i = 0; i < Math.Min((elements >> 24) & 0xF, 8); i++)
        {
            int id = (elements >> (3 * i)) & 7;
            if (id == 1)
            {
                return false;
            }

            singles += id == 0 ? 1 : 0;
        }

        return singles == 1;
    }

    // How many frames of a stream the check of the header's rate reads, and how many it needs.
    private const int RateCheckFrames = 16;
    private const int RateCheckMinimum = 8;

    // ADTS states the sampling rate of the core (ISO/IEC 14496-3 1.A.3.2.1, 1.A.4.3 and 1.6.3.4); SBR's output rate, twice that, is not signaled in it (1.6.5.3). A writer that states the output rate instead leaves
    // the raw data blocks read with the scalefactor bands of the wrong rate. The finding needs both: at least half of the first blocks fail at the stated rate, and all of them read
    // to their last byte at half of it, at least one with SBR data. Damage does not do the second.
    private static RateContradiction? CheckHeaderRate(State state, AdtsHeader header, int start, int end)
    {
        if (AacTables.SampleRate(header.SampleRateIndex) is not { } rate || StreamSetup.SampleRateIndex(rate / 2) < 0 || AacTables.SampleRate(StreamSetup.SampleRateIndex(rate / 2)) != rate / 2)
        {
            return null;
        }

        var stated = new BlockReader(new StreamSetup(header.Config), null);
        BlockReader? halved = null;
        var buffer = new byte[1 << 13];
        int read = 0;
        int failed = 0;
        int sbr = 0;
        bool isMono = true;
        bool hasPs = false;
        for (int i = start; i < end && read < RateCheckFrames; i++)
        {
            state.Cancellation.ThrowIfCancellationRequested();
            Frame frame = state.Frames[i];
            var frameHeader = new AdtsHeader(frame.Header);
            if (frame.IsGap || frame.IsTruncated || frame.IsCut || frameHeader.RawDataBlocks != 1 || frame.Length <= frameHeader.HeaderLength)
            {
                continue;
            }

            Span<byte> bytes = buffer.AsSpan(0, frame.Length);
            state.Cache.Read(frame.Offset, bytes);
            ReadOnlySpan<byte> data = bytes[frameHeader.HeaderLength..];
            var where = new UnitBytes(frame.Offset + frameHeader.HeaderLength, data.Length, null);
            bool isReadable = stated.Read(data, 0, data.Length * 8, read, where).Ok;
            // With a tally of its own: the reader looks for the parametric stereo extension only where it counts.
            halved ??= new BlockReader(new StreamSetup(header.Config with { CoreSampleRate = rate / 2 }), new CodingTally());
            BlockResult half = halved.Read(data, 0, data.Length * 8, read, where);
            if (!half.Ok || (half.End + 7) / 8 != data.Length)
            {
                return null;
            }

            read++;
            failed += isReadable ? 0 : 1;
            sbr += half.HasSbr ? 1 : 0;
            hasPs |= half.HasPs;
            isMono &= HoldsOneChannel(half.Elements);
        }

        if (read < RateCheckMinimum || failed * 2 < read || sbr == 0)
        {
            return null;
        }

        return new RateContradiction(rate, read, failed, sbr, isMono && header.ChannelConfiguration == 2, hasPs);
    }

    // What CheckHeaderRate found: of the Read first blocks, Failed cannot be read at the stated Rate, all read to their end at half of it, Sbr of them with SBR data.
    private readonly record struct RateContradiction(int Rate, int Read, int Failed, int Sbr, bool IsOneChannelAsStereo, bool HasPs)
    {
        public string Message
        {
            get
            {
                string channels = !IsOneChannelAsStereo ? string.Empty
                    : HasPs ? " Its channel configuration 2 is that of the output too: each block holds one channel, which parametric stereo makes two."
                    : " Its channel configuration 2 does not fit the blocks either: each holds one channel.";
                return $"The ADTS header states {Counts.Number(Rate)} Hz, which is the output rate where it has to state the core's: {Counts.Number(Failed)} of the first {Counts.Number(Read)} raw data blocks cannot be read at that rate, and all {Counts.Number(Read)} read to their end at {Counts.Number(Rate / 2)} Hz, "
                    + $"{Counts.Number(Sbr)} of them with SBR data.{channels} The codec, sampling rate, channels and frame and coding figures here follow the header, as a decoder has to: the core runs at {Counts.Number(Rate / 2)} Hz, so the audio lasts twice as long as the duration shown, at half the bitrate.";
            }
        }
    }

    private static void AddStream(State state, AnalysisContext context, IReadOnlyList<EncoderClaim> claims, int start, int end)
    {
        var header = new AdtsHeader(state.Frames[start].Header);
        RateContradiction? contradiction = CheckHeaderRate(state, header, start, end);
        if (contradiction is { } wrong)
        {
            state.Findings.AddNow(Severity.Warning, "aac.header-rate-not-core", wrong.Message, WithoutChildren(FrameNode(state.Records, start)));
        }

        List<Region> regions = state.Regions.Where(r => r.First < end && (r.End ?? state.Frames.Count) > start).ToList();
        Region first = regions[0];
        BlockLog found = state.LogAt(start);
        AacConfig config = header.Config with
        {
            Channels = header.ChannelConfiguration == 0 ? first.PceChannels : AacTables.Channels(header.ChannelConfiguration),
            Layout = header.ChannelConfiguration == 0 ? first.PceLayout : null,
            SbrFound = found.Tally.IsSbrEvident,
            PsFound = found.Tally.IsPsEvident,
        };
        var figures = new StreamFigures(config.OutputSampleRate);
        long vbr = 0;
        long frames = 0;
        long appleHeaders = 0;
        long crcsStored = 0;
        for (int i = start; i < end; i++)
        {
            if (i % 4096 == 0)
            {
                state.Cancellation.ThrowIfCancellationRequested();
            }

            ref readonly Frame frame = ref state.Frames[i];
            if (frame.IsGap)
            {
                continue;
            }

            var frameHeader = new AdtsHeader(frame.Header);
            int counted = state.Details.TryGetValue(i, out FrameDetails? held) && held.BlocksHeld >= 0 ? held.BlocksHeld : frameHeader.RawDataBlocks;
            figures.Add(frame.Offset, frame.Length, config.OutputFrameLength * counted);
            figures.SetFullness(frameHeader.IsVbr ? StreamFigures.Variable : frameHeader.BufferFullness);

            // A frame cut by the data or the next frame loses all its blocks (also one past the stream limit, whose blocks are not read).
            figures.AddLost(config.OutputFrameLength * (long)(frame.IsTruncated || frame.IsCut ? counted : frame.LostBlocks));
            if (frame.CrcState is CrcState.Verified or CrcState.Mismatch)
            {
                figures.AddChecksum(frame.CrcState == CrcState.Verified);
            }

            crcsStored += frame.Crc >= 0 && frame.CrcState != CrcState.OutsideStreams ? 1 : 0;

            vbr += frameHeader.IsVbr ? 1 : 0;
            appleHeaders += IsAppleHeader(frameHeader) ? 1 : 0;
            frames++;
        }

        foreach (Overflow run in state.Overflows.Where(o => o.Index > start && o.Index < end && o.Header.IsSameStream(header)))
        {
            double rate = 8.0 * figures.SampleRate / config.OutputFrameLength / 1000;
            figures.AddRun(run.Frames, run.Bytes, (long)config.OutputFrameLength * run.Blocks, run.Smallest, run.Largest, run.MinimumPerBlock * rate, run.MaximumPerBlock * rate);
            vbr += run.VariableBitrate;
            appleHeaders += run.Apple;
            frames += run.Frames;
        }

        Node FirstFrame() => WithoutChildren(FrameNode(state.Records, start));
        if (vbr > 0 && vbr < frames)
        {
            state.Findings.AddNow(Severity.Info, "aac.buffer-fullness-mixed",
                $"{Counts.Number(vbr)} of {Counts.Number(frames)} ADTS frames signal a variable bitrate (buffer fullness 0x7FF), the others a buffer fullness.", FirstFrame());
        }

        found.ReportSignaling(config, FirstFrame(), "ADTS", isRateContradicted: contradiction is not null);

        // The encoder and statistics go into the stream's first region, which holds its first frame,
        // and cover it.
        Node Cover(string name, NodeValue? value, NodeKind kind, string description, string? topic = null) =>
            new(name, first.Node!.Offset, first.Node.Length, value) { Kind = kind, Description = description, Topic = topic };

        // Apple's ADTS writer: see IsAppleHeader. A habit of one writer, so a claim of low confidence; it names the
        // writer, which writes these headers around any stream it is given.
        if (frames >= AppleMinimumFrames && appleHeaders == frames)
        {
            claims = [.. claims, new EncoderClaim("Apple AudioToolbox", FirstFrame(),
                $"ADTS header layout of Apple's AudioToolbox writer: all {Counts.Of(frames, "frame", "frames")} {Counts.Agree(frames, "has", "have")} the MPEG-2 ID, the original/copy bit set and an adts_buffer_fullness of 0", ClaimRole.Writer)
            {
                IsLayout = true,
            }];
        }

        Node? encoder = AacEncoder.Detect(
            state.Signatures.TryGetValue(found, out (string Text, int Index, long Offset) signature) && signature.Index >= start && signature.Index < end
                ? new AacEncoder.Signature(signature.Text, WithoutChildren(FrameNode(state.Records, signature.Index)), signature.Index - start)
                : null,
            claims,
            (name, value, description) => Cover(name, value, NodeKind.Detail, description, ClaimRoles.TopicOf(name)),
            (claim, text, name) => state.Findings.Add(Severity.Info, "aac.encoder-claim-differs", claim.Source, _ =>
                AacEncoder.Disagreement(claim, text, name, "the tag may have been written by other software, or kept when the audio was re-encoded.")),
            tally: found.Tally);
        if (encoder is not null)
        {
            first.Leading.Add(encoder);
        }

        Node? writer = WriterDetection.Detect(claims, (name, value, description) => Cover(name, value, NodeKind.Detail, description, ClaimRoles.TopicOf(name)),
            (claim, text, name) => state.Findings.Add(Severity.Info, "aac.writer-claim-differs", claim.Source, _ => WriterDetection.Disagreement(claim, text, name)),
            AacEncoder.WriterName,
            format: new WriterDetection.StreamFormat(KnownWriters.Aac, "AAC", (claim, message, node) => state.Findings.Add(Severity.Info, "aac.writer-other-format", node, _ => message)));
        if (writer is not null)
        {
            first.Leading.Add(writer);
        }

        ClaimRoles.CompleteVersion(encoder, claims, AacEncoder.WriterName);

        figures.AddLost(found.SbrLostSamples(config));

        Node statistics = figures.Statistics((name, value, kind, description) => Cover(name, value, kind, description), "Frame", "Frames", out Node bitrate);
        CodingNodes nodes = CodingStatistics.Add(statistics, found, config, figures.Bytes, (name, value, description, topic) => Cover(name, value, NodeKind.Detail, description, topic));
        first.Leading.Add(statistics);

        (string? encoderName, Confidence? encoderConfidence) = ClaimRoles.Resolved(encoder);
        (string? writerName, Confidence? writerConfidence) = ClaimRoles.Resolved(writer);
        List<Series> series = figures.Series(bitrate, state.Cancellation);
        IReadOnlyList<CategorySeries> categories = found.Recorder.Build(series.Count > 0 ? series[0].X : Array.Empty<double>(), series.Count > 0 ? series[0] : null, figures.Time, nodes, series, state.Cancellation);
        context.AddStream(new StreamInfo
        {
            Nodes = regions.Select(r => r.Node!).ToList(),
            Codec = config.Codec,
            SampleRate = config.OutputSampleRate,
            CoreSampleRate = config.ReplicatedCoreSampleRate,
            Channels = config.OutputChannels ?? 0,
            ChannelMode = config.ChannelModeOf(found.Tally),
            ChannelLayout = config.OutputLayout,
            Samples = figures.Samples,
            LostSamples = figures.Lost,
            CodedSamples = figures.CodedSamples,
            Duration = figures.Duration,
            AverageBitrate = figures.AverageBitrate,
            IsVbr = figures.IsVariable,
            Encoder = encoderName,
            EncoderConfidence = encoderConfidence,
            Writer = writerName,
            WriterConfidence = writerConfidence,
            Series = series,
            CategorySeries = categories,
            StatedLevels = nodes.Stated.Items,
            StatedLevelsOmitted = nodes.Stated.Omitted,
            Verification = found.Feed?.Finish(BlockLog.StoredChecksums(found.Tally, crcsStored == 0 ? null : new ChecksumTally
            {
                Name = FrameCrc,
                Covers = ChecksumCoverage.CodedData,
                Stored = crcsStored,
                Checked = figures.VerifiedChecksums + figures.FailedChecksums,
                Failed = figures.FailedChecksums,
            })),
        });
    }

    internal const string FrameCrc = "frame CRC-16";

    internal enum CrcState
    {
        None,
        Verified,
        NotVerified,
        Mismatch,
        OutsideStreams,
    }

    // A raw data block of a frame: where it starts in the frame and its length (-1: to the frame's
    // end), its packed element IDs, where the store keeps it, and its own CRC and verdict.
    private sealed record Block(int Start, int Length, int Elements, long Skeleton, int Crc, CrcState CrcState);

    // Layout: the speakers of a program config element that starts the frame's first block.
    // BlocksHeld: the raw data blocks an unprotected frame holds when that is fewer than its header declares, else -1.
    // LostBlocks: the raw data blocks the frame counts that were not read to their end (their syntax breaks) or that the data cuts short.
    private sealed record FrameDetails(Block[] Blocks, int[] Positions, int Crc, CrcState CrcState, bool HasBadPositions, IReadOnlyList<Speaker>? Layout, int BlocksHeld, int LostBlocks = 0)
    {
        public int? Channels => Layout?.Count;
    }

    // A frame or, with a zero header (never a valid one), a gap, in about 40 bytes.
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Frame(long offset, int length, ulong header)
    {
        public long Offset => offset;

        public int Length => length;

        public ulong Header => header;

        // Zero (never a valid header) marks a gap, one the bytes past MaxFrames that are not analyzed, two the frames past it that are counted,
        // three zero bytes between two frames. IsGap is every record that is no frame.
        public bool IsGap => header <= 3;

        public bool IsZeroBytes => header == 3;

        public bool IsUnread => header == 1;

        public bool IsRun => header == 2;

        public int Crc { get; init; } = -1;

        public CrcState CrcState { get; init; }

        // The packed element IDs of the first raw data block (BlockResult.Elements).
        public int Elements { get; init; }

        // Where the store keeps the first raw data block, the others following it, or -1.
        public long Skeleton { get; init; } = -1;

        public bool IsTruncated { get; init; }

        // Cut short by the next frame's header (aac.frame-damaged).
        public bool IsCut { get; init; }

        // The raw data blocks of the frame that are lost: cut by the data, or not read to their end.
        public int LostBlocks { get; init; }

        public static Frame Gap(long offset, long length) => new(offset, (int)Math.Min(length, int.MaxValue), 0);

        public static Frame Unread(long offset, long length) => new(offset, (int)Math.Min(length, int.MaxValue), 1);

        public static Frame ZeroBytes(long offset, long length) => new(offset, (int)length, 3);

        public static Frame Run(long offset, long length) => new(offset, (int)Math.Min(length, int.MaxValue), 2);
    }

    // The frames past MaxFrames that were only counted (AddOverflow), with the extremes AddStream needs for its figures.
    private sealed class Overflow(int index, AdtsHeader header)
    {
        public int Index { get; set; } = index;

        public AdtsHeader Header => header;

        public long Frames { get; private set; }

        public long Bytes { get; private set; }

        public long Blocks { get; private set; }

        public int Smallest { get; private set; } = int.MaxValue;

        public int Largest { get; private set; }

        // Bytes per raw data block, from which the bitrate follows once the stream's frame length is known.
        public double MinimumPerBlock { get; private set; } = double.MaxValue;

        public double MaximumPerBlock { get; private set; }

        public long VariableBitrate { get; private set; }

        public long Apple { get; private set; }

        public void Add(AdtsHeader frame, bool isApple)
        {
            Frames++;
            Bytes += frame.FrameLength;
            Blocks += frame.RawDataBlocks;
            Smallest = Math.Min(Smallest, frame.FrameLength);
            Largest = Math.Max(Largest, frame.FrameLength);
            double perBlock = frame.FrameLength / (double)frame.RawDataBlocks;
            MinimumPerBlock = Math.Min(MinimumPerBlock, perBlock);
            MaximumPerBlock = Math.Max(MaximumPerBlock, perBlock);
            VariableBitrate += frame.IsVbr ? 1 : 0;
            Apple += isApple ? 1 : 0;
        }
    }

    private sealed class Region(int first)
    {
        public int First => first;

        public int? End { get; set; }

        public Node? Node { get; set; }

        public List<Node> Leading { get; } = [];

        public int? PceChannels { get; set; }

        public IReadOnlyList<Speaker>? PceLayout { get; set; }
    }

    // What frame nodes are built from once the parse is over, and nothing else: the frames, their
    // details and, per run of frames with one fixed header, the setup and store their blocks were
    // kept in. The parse's block cache (and the reader it reads), findings and block readers stay
    // with State, which node factories must not capture (hoist `state.Records` into a local first):
    // a report that holds State keeps the input stream alive and a build could consume its readers.
    private sealed class Records
    {
        private readonly List<(int First, StreamSetup Setup, UnitStore Store)> _units = [];

        public ChunkedList<Frame> Frames { get; } = new();

        public Dictionary<int, FrameDetails> Details { get; } = [];

        // The frames of each run counted past MaxFrames, by the index of its record.
        public Dictionary<int, long> Runs { get; } = [];

        // The index of the first frame that is in no stream, past the limit of streams, or -1.
        public int LimitedFrom { get; set; } = -1;

        public void AddUnits(int first, StreamSetup setup, UnitStore store) => _units.Add((first, setup, store));

        public (StreamSetup Setup, UnitStore Store) UnitsAt(int index)
        {
            int at = _units.FindLastIndex(l => l.First <= index);
            (int _, StreamSetup setup, UnitStore store) = _units[Math.Max(at, 0)];
            return (setup, store);
        }
    }

    private sealed class State(BlockCache cache, CancellationToken cancellation, AnalysisContext context)
    {
        public BlockCache Cache => cache;

        public Records Records { get; } = new();

        public CancellationToken Cancellation => cancellation;

        public ChunkedList<Frame> Frames => Records.Frames;

        public List<Region> Regions { get; } = [];

        public Dictionary<int, FrameDetails> Details => Records.Details;

        public FindingCollector Findings { get; } = new();

        public List<Overflow> Overflows { get; } = [];

        // The encoder's signature text of each stream, by the log of its blocks: the first frame that holds one.
        public Dictionary<BlockLog, (string Text, int Index, long Offset)> Signatures { get; } = [];

        // The raw data blocks of each run of frames with the same fixed header, by the run's first
        // frame, in order.
        public List<(int First, AdtsHeader Header, BlockLog Log)> Logs { get; } = [];

        // Set once a header would start stream MaxStreams + 1: no further log is made, and the frames after it are not read.
        private bool _isLimited;

        // Whether what lies before the next frame is bytes that may have been frames, or a damaged frame.
        public bool StartsLate { get; set; }

        public bool IsLimited => _isLimited;

        // The log of the frame's run of one fixed header, or null past the stream limit.
        public BlockLog? LogFor(int index, AdtsHeader header)
        {
            if (_isLimited)
            {
                return null;
            }

            if (Logs.Count == 0 || !Logs[^1].Header.IsSameStream(header))
            {
                if (Logs.Count >= MaxStreams)
                {
                    _isLimited = true;
                    return null;
                }

                var log = new BlockLog(new StreamSetup(header.Config), Findings);
                if (Regions.Count > 0 && Regions[^1].Node is { } stream)
                {
                    log.Feed = BlockLog.CreateFeed(context, stream, header.Config);
                    if (StartsLate)
                    {
                        // Its first block is taken as one after a gap: the overlap it needs is missing.
                        log.Feed.Gap();
                    }
                }

                Logs.Add((index, header, log));
                Records.AddUnits(index, log.Setup, log.Store);
            }

            return Logs[^1].Log;
        }

        public BlockLog LogAt(int index)
        {
            int at = Logs.FindLastIndex(l => l.First <= index);
            return Logs[Math.Max(at, 0)].Log;
        }
    }
}
