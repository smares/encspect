using Encspect.Core;

namespace Encspect.Formats.Dts;

// Raw DTS files (.dts, .cpt; a .dtshd file is the DTS-HD parser's, which hands its stream chunk to the codec parser, which reads it as this does): core frames, each possibly followed by extension substreams, in any of the four forms of
// the core stream (ETSI TS 102 114 5.4.2, 7.2; MediaInfo's File_Dts.cpp for the other forms), or extension substreams alone. As
// with MPEG sync, a sync word only starts a stream when a chain of frames follows it: two more at the positions the frame
// sizes give, in the same form and at the same sampling frequency, or frames that end exactly at the end of the data. Once in sync, frames
// are followed by their lengths; a frame in which a new chain starts is cut short there as damaged, and anything else is a gap, after
// which sync is searched again.
public sealed class DtsParser : IFormatParser
{
    private const int SniffLimit = 1 << 20;

    // The first bytes of every sync word: 0x7F, 0xFE, 0x1F and 0xFF start the core's four forms, 0x64 and 0x58 the extension substream's two.
    private static readonly bool[] SyncStartTable = Table(0x7F, 0xFE, 0x1F, 0xFF, 0x64, 0x58);

    internal static ReadOnlySpan<bool> SyncStarts => SyncStartTable;

    private static bool[] Table(params byte[] values)
    {
        bool[] table = new bool[256];
        foreach (byte value in values)
        {
            table[value] = true;
        }

        return table;
    }

    public string Name => "DTS";

    // A chain at the start of the data, after any zero bytes, is class 93, above AC-3's 92, ADTS's 91 and MPEG audio's 90: the sync words
    // of these formats differ in their first bytes (0x7F, 0xFE, 0x1F, 0xFF with a second byte that is not 0xFx, 0x64 and 0x58, against 0x0B,
    // and 0xFF with 0xFx), so no chain is two formats' at once. One found further in is class 50, as AC-3's is, below MPEG audio, ADTS
    // (91 at the start of the data), Ogg's 60, Musepack's 60 and WavPack's 60, so a DTS stream in the junk of another format does not take
    // its file; MPEG audio does not take DTS data with junk in front, since it asks a free-format chain for frames that hold what their
    // headers promise and, in Layers I and II, a CRC that holds. A DTS chain is a four-byte sync word, a header that must be valid and
    // two more frames of the same form and sampling frequency at the offsets the sizes give, which junk or another format's data does not
    // make. It stays below every container's 95 and 100. The units counted are those of the chain; an extension substream that starts a
    // unit has passed the CRC of its header (7.5.2), which a chain demands of it, and counts as verified.
    public SniffResult Sniff(SniffContext context)
    {
        ByteReader reader = context.Reader;
        var cache = new BlockCache(reader);
        long start = cache.ZeroRunEnd(reader.Start, reader.End);
        long found = FindChain(cache, start, Math.Min(reader.End, start + SniffLimit), reader.End, new CrcBudget());
        if (found < 0)
        {
            return SniffResult.None;
        }

        (int units, int verified, long chainEnd) = CountChain(cache, found, reader.End);
        return new SniffResult(found == start ? 93 : 50, found, units, verified, End: chainEnd);
    }

    // Whether a chain of frames starts at the start of the data (a stream in the samples of a PCM file): after any zero bytes, up to SniffLimit of them (silence before the
    // stream), and at most the largest core frame after those (the rest of a frame that a capture or a cut starts inside). Nowhere further in, so that samples that
    // hold a stream later on stay samples.
    internal static bool StartsWithChain(ByteReader reader)
    {
        var cache = new BlockCache(reader);
        long start = cache.ZeroRunEnd(reader.Start, Math.Min(reader.End, reader.Start + SniffLimit));
        return start < reader.End && FindChain(cache, start, Math.Min(reader.End, start + Framing.MaxFrameSpacing), reader.End, new CrcBudget()) >= 0;
    }

    private static (int Units, int Verified, long End) CountChain(BlockCache cache, long position, long end)
    {
        int units = 0;
        int verified = 0;
        UnitInfo? previous = null;
        long chainEnd = position;
        int zeros = 0;
        while (units < SniffResult.MaxFrames && Framing.UnitAt(cache, position, end, true) is { } unit && position + unit.Length <= end
            && (previous is not { } before || (zeros == 0 ? unit.First.Continues(before.First) : Framing.ContinuesAfterZeros(unit, before))))
        {
            units++;
            if (!unit.First.IsCore)
            {
                verified++;
            }

            previous = unit;
            position += unit.Length;
            chainEnd = position;
            zeros = Framing.ZeroBytesBefore(cache, position, end);
            position += zeros;
        }

        return (units, verified, chainEnd);
    }

    public void Parse(ParseContext context)
    {
        var analysis = new DtsAnalysis(context);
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

    internal static void ParseSegment(DtsAnalysis analysis, BlockCache cache, Node parent, long start, long end)
    {
        var region = new DtsAnalysis.Region(analysis.Frames.Count);
        analysis.Regions.Add(region);
        DtsRecords records = analysis.Records;
        region.Node = parent.Add(new Node("DTS", start, end - start, null, () => RegionChildren(records, region))
        {
            Kind = NodeKind.Stream,
            Description = Explain.Stream,
            Topic = Topics.CoreFrames,
        });
        long position = start;
        UnitInfo? stream = null;
        int frames = 0;

        // Whether the entry before position is a whole unit, which zero bytes may follow without breaking the chain.
        bool followsUnit = false;

        // The distance from one unit to the next at which the stream pads its frames with zero bytes, or 0 while none holds.
        long spacing = 0;
        // One allowance of CRC work for the whole segment, not one per search, so that chains broken by extension substream headers that
        // fail their CRC-16 cost a fixed amount of work per byte of the file.
        var budget = new CrcBudget();
        while (position < end)
        {
            if (frames % 4096 == 0)
            {
                analysis.Cancellation.ThrowIfCancellationRequested();
            }

            if (followsUnit && stream is { } running && Framing.ZeroBytesBefore(cache, position, end) is var zeros and > 0
                && Framing.UnitAt(cache, position + zeros, end, true) is { } afterZeros && Framing.ContinuesAfterZeros(afterZeros, running))
            {
                analysis.AddZeroBytes(position, position + zeros);
                position += zeros;
                followsUnit = false;
                continue;
            }

            followsUnit = false;
            if (stream is { } current && Framing.UnitAt(cache, position, end, true) is { } unit && unit.First.Continues(current.First))
            {
                long unitEnd = position + unit.Length;
                long cutAt = unitEnd;
                int zerosAfter = unitEnd < end ? Framing.ZeroBytesBefore(cache, unitEnd, end) : 0;
                long afterUnit = unitEnd + zerosAfter;

                // Zero padding up to the next frame: at the stream's distance, or at a distance that three frames keep.
                long paddedNext = zerosAfter == 0 ? Framing.PaddedNext(cache, position, unit, end, budget) : -1;
                if (paddedNext >= 0 && (spacing != 0 ? paddedNext - position != spacing : !Framing.Chains(cache, position, unit, end, budget)))
                {
                    paddedNext = -1;
                }

                // The padding after the last frame of the data.
                bool isPaddedToEnd = paddedNext < 0 && spacing != 0 && unitEnd < end && position + spacing >= end && cache.ZeroRunEnd(unitEnd, end) == end;
                // A last frame that the data ends inside the header of one of its extension substreams: the unit is cut there.
                bool isCutInSubstream = unit.First.IsCore && unit.Count < current.Count && StartsCutSubstream(cache, position, unit, end);
                cutAt = isCutInSubstream ? end : cutAt;
                bool swallows = Swallows(cache, position, unit, current, end);
                if (swallows || (!isCutInSubstream && unitEnd < end && paddedNext < 0 && !isPaddedToEnd && (Framing.UnitAt(cache, afterUnit, end, true) is not { } next
                    || !(zerosAfter == 0 ? next.First.Continues(unit.First) : Framing.ContinuesAfterZeros(next, unit)))))
                {
                    long restart = FindChain(cache, position + 1, Math.Min(unitEnd, end), end, budget);
                    if (restart > position)
                    {
                        cutAt = restart;
                    }
                }

                long stop = Math.Min(cutAt, end);
                analysis.AddUnit(region, LayoutOf(position, stop, unit, cutAt < unitEnd, isCutInSubstream || (cutAt == unitEnd && unitEnd > end)), cache);
                position = stop;
                stream = swallows ? current : unit;
                frames++;
                followsUnit = cutAt == unitEnd && stop == unitEnd;
                long paddingEnd = paddedNext >= 0 ? paddedNext : isPaddedToEnd ? end : -1;
                if (followsUnit && paddingEnd >= 0)
                {
                    spacing = paddedNext >= 0 ? paddedNext - (stop - unit.Length) : spacing;
                    analysis.AddPadding(unitEnd, paddingEnd, spacing);
                    position = paddingEnd;
                    followsUnit = false;
                }

                continue;
            }

            long found = FindChain(cache, position, end, end, budget);
            long gapEnd = found < 0 ? end : found;
            if (gapEnd > position)
            {
                ReportInvalidHeader(analysis, cache, position, end, gapEnd);
                analysis.AddGap(position, gapEnd, leading: frames == 0, trailing: found < 0 && frames > 0, cache);
            }

            if (found < 0)
            {
                break;
            }

            stream = Framing.UnitAt(cache, found, end, true);
            spacing = 0;
            position = found;
        }

        region.End = analysis.Frames.Count;
    }

    // Whether what is left after the unit is an extension substream that the end of the data cuts inside its header, which no CRC-16 can then vouch for: its
    // synchronization word, or as much of it as is there, at the unit's end or the next 32-bit boundary (7.5.1), and a header that does not fit in what is left.
    private static bool StartsCutSubstream(BlockCache cache, long position, UnitInfo unit, long end)
    {
        ReadOnlySpan<byte> sync = unit.First.Form == StreamForm.LittleEndian16 ? [0x58, 0x64, 0x25, 0x20] : [0x64, 0x58, 0x20, 0x25];
        Span<byte> file = stackalloc byte[ExssHeader.Bytes];
        Span<byte> packed = stackalloc byte[ExssHeader.Bytes];
        long aligned = position + ((unit.Length + 3L) & ~3L);
        foreach (long at in (ReadOnlySpan<long>)[position + unit.Length, aligned])
        {
            if (at >= end)
            {
                continue;
            }

            int read = cache.Read(at, file[..(int)Math.Min(file.Length, end - at)]);
            int common = Math.Min(read, sync.Length);
            if (!file[..common].SequenceEqual(sync[..common]))
            {
                continue;
            }

            if (read < ExssHeader.Bytes)
            {
                return true;
            }

            Forms.Unpack(file, unit.First.Form, packed);
            return ExssHeader.Read(packed) is { } header && header.HeaderSize > end - at;
        }

        return false;
    }

    // Whether a frame's size is damaged so that it holds the frames after it: it is a multiple longer than the frame before it, and the stream's headers follow inside it at
    // the old spacing. A real change of frame size has no header there.
    private static bool Swallows(BlockCache cache, long position, UnitInfo unit, UnitInfo previous, long end)
    {
        if (!unit.First.IsCore || unit.Length <= previous.Length || unit.Length % previous.Length != 0)
        {
            return false;
        }

        for (long inner = position + previous.Length; inner < Math.Min(position + unit.Length, end); inner += previous.Length)
        {
            if (Framing.UnitAt(cache, inner, end, true) is not { } held || !held.First.Continues(previous.First))
            {
                return false;
            }
        }

        return position + previous.Length < end;
    }

    // What a gap starts with, where it is a sync word of a core frame whose header cannot be a frame's.
    private static void ReportInvalidHeader(DtsAnalysis analysis, BlockCache cache, long position, long end, long gapEnd)
    {
        Span<byte> bytes = stackalloc byte[16];
        int read = cache.Read(position, bytes[..(int)Math.Min(16, end - position)]);
        if (read >= 14 && CoreHeader.ReadUnchecked(bytes[..read]) is { } header && header.Header.InvalidReason is { } reason)
        {
            analysis.AddInvalidHeader(position, gapEnd - position, reason);
        }
    }

    // The unit of info from position as far as stop, where a cut or the end of the data stops it.
    internal static UnitLayout LayoutOf(long position, long stop, UnitInfo unit, bool isCut, bool isTruncated)
    {
        int length = (int)(stop - position);
        var layout = new UnitLayout
        {
            Form = unit.First.Form,
            Offset = position,
            Length = length,
            IsCut = isCut,
            IsTruncated = isTruncated,
            CoreLength = unit.First.IsCore ? Math.Min(unit.First.Length, length) : 0,
            CoreDeclaredLength = unit.First.IsCore ? unit.First.Length : 0,
        };
        if (!unit.First.IsCore)
        {
            layout.Substreams.Add(new ExssRef(0, unit.First.Length, unit.First.Exss.Index, Math.Min(unit.First.Length, length)));
        }

        for (int i = 0; i < unit.Count; i++)
        {
            ExssRef substream = unit[i];
            if (substream.Start < length)
            {
                layout.Substreams.Add(substream with { Available = Math.Min(substream.Length, length - substream.Start) });
            }
        }

        return layout;
    }

    private static IReadOnlyList<Node> RegionChildren(DtsRecords records, DtsAnalysis.Region region)
    {
        int end = region.End ?? records.Count;
        return new BlockedChildren(region.Leading, end - region.First, i => records.FrameNode(region.First + i));
    }

    // The offset of the first sync word in [from, limit) that a chain of frames follows, or -1.
    internal static long FindChain(BlockCache cache, long from, long limit, long end, CrcBudget budget)
    {
        for (long position = cache.IndexOfAny(SyncStarts, from, limit); position >= 0; position = cache.IndexOfAny(SyncStarts, position + 1, limit))
        {
            budget.Scanned(position);
            if (Framing.UnitAt(cache, position, end, true, budget) is { } unit && Framing.Chains(cache, position, unit, end, budget))
            {
                return position;
            }
        }

        return -1;
    }
}
