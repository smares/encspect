using Encspect.Core;

namespace Encspect.Formats.Ac3;

// Raw AC-3 and E-AC-3 files (.ac3, .eac3, .ec3): syncframes one after another (A/52 5.1). As with
// MPEG sync, a sync word only starts a stream when a chain of frames follows it: two more at the
// positions the frame sizes give, with the same sample rate, or frames that end exactly at the end
// of the data. Once in sync, frames are followed by their lengths; a frame in which a new chain
// starts is cut short there as damaged, and anything else is a gap, after which sync is searched
// again.
public sealed class Ac3Parser : IFormatParser
{
    private const int SniffLimit = 1 << 20;
    private const int ChainLength = 3;

    public string Name => "AC-3";

    // Set by a test to check that frame nodes read the bits the analysis kept (see FrameRecords).
    internal Action<long, int, int>? RecordMismatch { get; init; }

    // A chain at the start of the data, after any zero bytes, is class 92, above MPEG audio (90) and
    // ADTS (91), since a chain of AC-3 frames is no MPEG or ADTS chain: their sync words, 0xFFE and
    // 0xFFF, cannot start with 0x0B. One found further in is class 50, below MPEG audio and Ogg, so a
    // stray run inside another format's junk never takes the file. Against the ADTS and MPEG chains
    // that AC-3 frames' own bytes make further in, the host's ranking decides (SniffResult): the AC-3
    // chain usually starts first; where the start of the file is cut off and a look-alike in the
    // partial first frame starts before the first whole frame, the two overlap, and the chain whose
    // frames pass their CRCs wins. The CRCs are counted over the first 16 frames of the chain (crc1
    // over the first 5/8 and crc2 over the whole frame in AC-3, the one CRC over the whole frame in
    // E-AC-3; A/52 7.10.1 and Annex E 3.2): junk passes a frame about once in 2^16 (E-AC-3) or 2^32,
    // and a bit error or two in the first frames does not lower the count much.
    public SniffResult Sniff(SniffContext context)
    {
        ByteReader reader = context.Reader;
        var cache = new BlockCache(reader);
        long start = ZeroRunEnd(cache, reader.Start, reader.End);
        long found = FindChain(cache, start, Math.Min(reader.End, start + SniffLimit), reader.End);
        if (found < 0)
        {
            return SniffResult.None;
        }

        (int frames, int verified, long chainEnd) = CountChain(cache, found, reader.End);
        return new SniffResult(found == start ? 92 : 50, found, frames, verified, End: chainEnd);
    }

    // The whole frames that follow the one at position in the same stream, at most SniffResult.MaxFrames, how many of them pass their CRCs,
    // and where the last one ends.
    private static (int Frames, int Verified, long End) CountChain(BlockCache cache, long position, long end)
    {
        var buffer = new byte[Ac3Analysis.MaxFrame];
        int frames = 0;
        int verified = 0;
        SyncFrame? previous = null;
        SyncFrame? lastIndependent = null;
        long chainEnd = position;
        int zeros = 0;
        while (frames < SniffResult.MaxFrames)
        {
            if (HeaderAt(cache, position, end) is not { } header
                || (previous is { } before && !(zeros == 0 ? header.Continues(before) : header.ContinuesAfterZeros(before, lastIndependent))))
            {
                break;
            }

            int length = header.FrameLength;
            if (position + length > end)
            {
                break;
            }

            frames++;

            cache.Read(position, buffer.AsSpan(0, length));
            bool holds = Crc16.Compute(buffer.AsSpan(2, length - 2)) == 0;
            if (holds && !header.IsEac3)
            {
                int words = header.FrameSizeWords;
                holds = Crc16.Compute(buffer.AsSpan(2, (((words >> 1) + (words >> 3)) * 2) - 2)) == 0;
            }

            if (holds)
            {
                verified++;
            }

            previous = header;
            lastIndependent = header.IsDependent ? lastIndependent : header;
            position += length;
            chainEnd = position;
            zeros = ZeroBytesBefore(cache, position, end);
            position += zeros;
        }

        return (frames, verified, chainEnd);
    }

    public void Parse(ParseContext context)
    {
        var analysis = new Ac3Analysis(context, RecordMismatch, context.Root);
        var cache = new BlockCache(context.Reader);
        long position = context.Reader.Start;
        foreach (Node? tag in context.EmbeddedTags.OrderBy(t => t.Offset).Append<Node?>(null))
        {
            long end = tag?.Offset ?? context.Reader.End;
            if (end > position)
            {
                ParseSegment(analysis, cache, context.Root, position, end);
            }

            position = tag?.End ?? position;
        }

        analysis.Finish(context.EncoderClaims);
    }

    private static void ParseSegment(Ac3Analysis analysis, BlockCache cache, Node parent, long start, long end)
    {
        var region = new Ac3Analysis.Region(analysis.Frames.Count);
        analysis.Regions.Add(region);
        FrameRecords records = analysis.Records;
        region.Node = parent.Add(new Node("AC-3", start, end - start, null, () => RegionChildren(records, region))
        {
            Kind = NodeKind.Stream,
            Description = Explain.Stream,
            Topic = Topics.FramesAndBsi,
        });
        long position = start;
        SyncFrame? stream = null;
        var buffer = new byte[Ac3Analysis.MaxFrame];
        int frames = 0;
        bool hasEac3 = false;

        // Whether the entry before position is a whole frame, which zero bytes may follow without breaking the chain.
        bool followsFrame = false;
        SyncFrame? lastIndependent = null;
        while (position < end)
        {
            if (frames % 4096 == 0)
            {
                analysis.Cancellation.ThrowIfCancellationRequested();
            }

            if (followsFrame && stream is { } running && ZeroBytesBefore(cache, position, end) is var zeros and > 0
                && HeaderAt(cache, position + zeros, end) is { } afterZeros && afterZeros.ContinuesAfterZeros(running, lastIndependent))
            {
                analysis.AddZeroBytes(position, position + zeros);
                position += zeros;
                followsFrame = false;
                continue;
            }

            followsFrame = false;
            if (stream is { } current && HeaderAt(cache, position, end) is { } header && header.Continues(current))
            {
                long frameEnd = position + header.FrameLength;
                long cutAt = frameEnd;
                int zerosAfter = frameEnd < end ? ZeroBytesBefore(cache, frameEnd, end) : 0;
                long afterFrame = frameEnd + zerosAfter;
                SyncFrame? independentNow = header.IsDependent ? lastIndependent : header;
                if (frameEnd < end && (HeaderAt(cache, afterFrame, end) is not { } next
                    || !(zerosAfter == 0 ? next.Continues(header) : next.ContinuesAfterZeros(header, independentNow))))
                {
                    long restart = FindChain(cache, position + 1, Math.Min(frameEnd, end), end);
                    if (restart > position)
                    {
                        cutAt = restart;
                    }
                }

                long stop = Math.Min(cutAt, end);
                int length = (int)(stop - position);
                cache.Read(position, buffer.AsSpan(0, length));
                analysis.AddFrame(region, position, buffer.AsSpan(0, length), header, cut: cutAt < frameEnd, truncated: cutAt == frameEnd && frameEnd > end);
                hasEac3 |= header.IsEac3;
                lastIndependent = header.IsDependent ? lastIndependent : header;
                position = stop;
                frames++;
                followsFrame = cutAt == frameEnd && stop == frameEnd;
                continue;
            }

            long found = FindChain(cache, position, end, end);
            long gapEnd = found < 0 ? end : found;
            if (gapEnd > position)
            {
                analysis.AddGap(region, position, gapEnd, leading: frames == 0, trailing: found < 0 && frames > 0, cache);
            }

            if (found < 0)
            {
                break;
            }

            stream = HeaderAt(cache, found, end);
            lastIndependent = null;
            position = found;
        }

        region.End = analysis.Frames.Count;
        if (hasEac3)
        {
            region.Node.Value = "E-AC-3";
        }
    }

    private static IReadOnlyList<Node> RegionChildren(FrameRecords records, Ac3Analysis.Region region)
    {
        int first = region.First;
        int end = region.End ?? records.Count;
        return new BlockedChildren(region.Leading, end - first, i => records.FrameNode(first + i));
    }

    // The offset of the first sync word in [from, limit) that a chain of frames follows, or -1.
    internal static long FindChain(BlockCache cache, long from, long limit, long end)
    {
        for (long position = cache.IndexOf(0x0B, from, limit); position >= 0; position = cache.IndexOf(0x0B, position + 1, limit))
        {
            if (cache.ByteAt(position + 1) != 0x77)
            {
                continue;
            }

            if (HeaderAt(cache, position, end) is { } header && Chains(cache, position, header, end))
            {
                return position;
            }
        }

        return -1;
    }

    private static bool Chains(BlockCache cache, long position, SyncFrame header, long end)
    {
        long next = position + header.FrameLength;
        SyncFrame previous = header;
        SyncFrame? lastIndependent = header.IsDependent ? null : header;
        for (int count = 1; count < ChainLength; count++)
        {
            if (next == end)
            {
                return true;
            }

            int zeros = ZeroBytesBefore(cache, next, end);
            next += zeros;
            if (HeaderAt(cache, next, end) is not { } following || !(zeros == 0 ? following.Continues(previous) : following.ContinuesAfterZeros(previous, lastIndependent)))
            {
                return false;
            }

            next += following.FrameLength;
            previous = following;
            lastIndependent = following.IsDependent ? lastIndependent : following;
            if (next > end)
            {
                return count >= 2;
            }
        }

        return true;
    }

    internal static SyncFrame? HeaderAt(BlockCache cache, long position, long end)
    {
        if (position + SyncFrame.Length > end)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[SyncFrame.Length];
        if (cache.Read(position, bytes) < SyncFrame.Length)
        {
            return null;
        }

        SyncFrame header = SyncFrame.Read(bytes);
        return header.IsValid ? header : null;
    }

    // The most zero bytes that can lie between two frames of a chain without breaking it, as in MPEG audio (the lead, 2026-12-15); more are junk
    // like any other bytes.
    internal const int MaxZeroBytesBetweenFrames = 2;

    // How many zero bytes (at most MaxZeroBytesBetweenFrames) lie at position where a valid sync frame follows them, else 0. A sync frame starts
    // with 0x0B, so a position that holds one has none.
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
}
