using Encspect.Core;

namespace Encspect.Formats.Dts;

// Finds the frames of a stream by their sync words and lengths, as the MPEG, ADTS and AC-3 parsers do: a sync word starts a
// stream only when a chain of frames follows it, at the lengths their headers give, or frames that end exactly at the end of the data.
internal static class Framing
{
    public const int ChainLength = 3;

    // The first bytes an item needs: a core header in a 14-bit form takes 14 bytes.
    private const int HeaderBytes = 16;

    // The item that starts at position, or null. An extension substream counts only with the right CRC-16 where strict, which
    // chains start with, since its sync word has nothing else to check it against; budget limits the CRC work that a
    // search spends on candidates (see CrcBudget).
    public static Item? ItemAt(ISource source, long position, long end, bool strict, CrcBudget? budget = null)
    {
        if (position >= end)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[HeaderBytes];
        int read = source.Read(position, bytes[..(int)Math.Min(HeaderBytes, end - position)]);
        if (read < ExssHeader.Bytes)
        {
            return null;
        }

        ReadOnlySpan<byte> file = bytes[..read];
        if (CoreHeader.Read(file) is { } core)
        {
            int length = core.Header.FileLength(core.Form);
            return new Item(ItemKind.Core, core.Form, length, core.Header, default);
        }

        // An extension substream's sync word is 0x64582025; a little endian stream swaps each pair of bytes, so it reads 0x58642520.
        StreamForm? form = file[0] == 0x64 && file[1] == 0x58 ? StreamForm.BigEndian16 : file[0] == 0x58 && file[1] == 0x64 ? StreamForm.LittleEndian16 : null;
        if (form is not { } found)
        {
            return null;
        }

        Span<byte> packed = stackalloc byte[HeaderBytes];
        Forms.Unpack(file[..ExssHeader.Bytes], found, packed);
        if (ExssHeader.Read(packed[..ExssHeader.Bytes]) is not { } exss)
        {
            return null;
        }

        if (strict && !HasValidCrc(source, position, end, found, exss, budget))
        {
            return null;
        }

        return new Item(ItemKind.Exss, found, exss.TotalSize, default, exss);
    }

    // 7.5.2: the CRC-16 over the header from byte 5 to its end, the CRC included, comes to zero.
    public static bool HasValidCrc(ISource source, long position, long end, StreamForm form, ExssHeader header, CrcBudget? budget = null)
    {
        int size = header.HeaderSize;
        if (size > ExssHeader.MaximumHeaderSize || position + size > end || (budget is not null && !budget.TryCharge(size)))
        {
            return false;
        }

        Span<byte> file = stackalloc byte[ExssHeader.MaximumHeaderSize + 2];
        file = file[..(size + (size & 1))];
        file.Clear();
        if (source.Read(position, file[..size]) < size)
        {
            return false;
        }

        Span<byte> packed = stackalloc byte[ExssHeader.MaximumHeaderSize + 2];
        packed = packed[..file.Length];
        Forms.Unpack(file, form, packed);
        return Crc16.Compute(packed.Slice(5, size - 5)) == 0;
    }

    // A unit starting with first: its core frame, if it is one, and the extension substreams that follow, each with a higher index
    // than the one before, at the end of the core frame or of the previous substream, or at the next 32-bit boundary after it (7.5.1
    // adds one to three null bytes to align them). A substream right after the end, off the boundary, is kept in the unit but flagged
    // (ExssRef.IsMisaligned): ffprobe looks for it at the boundary only and so does not read it (exss-misaligned).
    // A substream after a core frame needs the right CRC-16, or to be whole and followed by a unit that passes the same test or the end of the data, so a
    // damaged header is still reported and a sync word in junk is not taken for one. Null bytes that align the next unit's sync word
    // belong to the unit.
    public static UnitInfo? UnitAt(ISource source, long position, long end, bool strict, CrcBudget? budget = null)
    {
        if (ItemAt(source, position, end, strict, budget) is not { } first)
        {
            return null;
        }

        var unit = new UnitInfo(first, first.Length);
        if (first.Form.Is14Bit())
        {
            return Padded(source, position, end, unit);
        }

        int lastIndex = first.IsCore ? -1 : first.Exss.Index;
        while (unit.Count < UnitLayout.MaxExtensionSubstreams)
        {
            long next = position + unit.Length;
            long aligned = position + ((unit.Length + 3L) & ~3L);
            Item? exss = null;
            long at = 0;
            foreach (long candidate in aligned == next ? [next] : new[] { next, aligned })
            {
                if (candidate < end && ItemAt(source, candidate, end, false) is { IsCore: false } item && item.Exss.Index > lastIndex && item.Form == first.Form
                    && IsSubstream(source, candidate, end, item, budget))
                {
                    exss = item;
                    at = candidate;
                    break;
                }
            }

            if (exss is not { } found)
            {
                break;
            }

            unit = unit.With(new ExssRef((int)(at - position), found.Length, found.Exss.Index, found.Length, at != aligned), (int)(at + found.Length - position));
            lastIndex = found.Exss.Index;
        }

        return Padded(source, position, end, unit);
    }

    private static bool IsSubstream(ISource source, long position, long end, Item item, CrcBudget? budget)
    {
        if (HasValidCrc(source, position, end, item.Form, item.Exss, budget))
        {
            return true;
        }

        long after = position + item.Length;
        return after <= end && (after == end || ItemAt(source, after, end, true, budget) is not null);
    }

    // Adds the one to three null bytes that bring the next unit's sync word to a 32-bit boundary (7.5.1), where one follows or the data ends.
    private static UnitInfo Padded(ISource source, long position, long end, UnitInfo unit)
    {
        int pad = (4 - (unit.Length & 3)) & 3;
        long at = position + unit.Length;
        if (pad == 0 || at + pad > end)
        {
            return unit;
        }

        Span<byte> bytes = stackalloc byte[3];
        if (source.Read(at, bytes[..pad]) < pad || bytes[..pad].IndexOfAnyExcept((byte)0) >= 0
            || (at + pad < end && ItemAt(source, at + pad, end, false) is null && ZeroBytesBefore(source, at + pad, end) == 0))
        {
            return unit;
        }

        return unit.WithLength(unit.Length + pad);
    }

    // The most zero bytes that can lie between two units of a chain without breaking it, as in MPEG audio (the lead, 2026-12-15); more are junk
    // like any other bytes. The null bytes that align a unit's end to 32 bits (7.5.1) are no such zero bytes: they belong to the unit (Padded).
    public const int MaxZeroBytesBetweenFrames = 2;

    // How many zero bytes (at most MaxZeroBytesBetweenFrames) lie at position where an item follows them, else 0. No sync word starts with a zero byte.
    public static int ZeroBytesBefore(ISource source, long position, long end)
    {
        Span<byte> bytes = stackalloc byte[MaxZeroBytesBetweenFrames];
        int read = source.Read(position, bytes[..(int)Math.Min(MaxZeroBytesBetweenFrames, Math.Max(0, end - position))]);
        for (int zeros = 1; zeros <= MaxZeroBytesBetweenFrames; zeros++)
        {
            if (zeros > read || bytes[zeros - 1] != 0)
            {
                return 0;
            }

            if (ItemAt(source, position + zeros, end, false) is not null)
            {
                return zeros;
            }
        }

        return 0;
    }

    // Whether next follows previous after zero bytes in one stream, which asks for more than a chain does without them: the report splits streams on the
    // configuration, so a run between units of different configurations is a gap, and a core frame is never separated from its extension substreams.
    // A unit without a core frame is compared by the assets' structure and rate in the report, which only the substream syntax with the static fields
    // carried over from earlier headers gives, so a run next to one is always a gap.
    public static bool ContinuesAfterZeros(UnitInfo next, UnitInfo previous)
    {
        if (!next.First.Continues(previous.First) || !next.First.IsCore || !previous.First.IsCore || next.Count != previous.Count)
        {
            return false;
        }

        CoreHeader a = next.First.Core;
        CoreHeader b = previous.First.Core;
        return a.Amode == b.Amode && (a.Lff is 1 or 2) == (b.Lff is 1 or 2) && a.HasExtendedAudio == b.HasExtendedAudio
            && (!a.HasExtendedAudio || a.ExtensionAudioId == b.ExtensionAudioId);
    }

    // The largest core frame as a file holds it: 16,384 bytes (FSIZE + 1, 5.4.2), which the 14-bit forms carry in 18,726. It is the largest distance from one core frame's
    // start to the next that zero padding can fill.
    public const int MaxFrameSpacing = 18726;

    // Where the unit after unit starts when only zero bytes, more than a chain takes between frames (MaxZeroBytesBetweenFrames), lie between them: the next core frame of
    // the stream, at most MaxFrameSpacing after unit starts, or -1. Streams that keep their frames at a constant distance pad them with zeros, which a chain and
    // the stream accept only where that distance holds; a unit with extension substreams has its own sizes and is not padded. The zeros read count against budget.
    public static long PaddedNext(BlockCache cache, long position, UnitInfo unit, long end, CrcBudget? budget = null)
    {
        long after = position + unit.Length;
        if (!unit.First.IsCore || unit.Count != 0 || after >= end)
        {
            return -1;
        }

        long next = ChargedZeroRunEnd(cache, after, Math.Min(end, position + MaxFrameSpacing + 1), budget);
        if (next - after <= MaxZeroBytesBetweenFrames || next - position > MaxFrameSpacing || next >= end
            || UnitAt(cache, next, end, true, budget) is not { } following || following.Count != 0 || !following.First.Continues(unit.First))
        {
            return -1;
        }

        return next;
    }

    // Where the zero bytes from start end, before limit, or -1 where the search's allowance runs out first: each piece is charged before it is read.
    private static long ChargedZeroRunEnd(BlockCache cache, long start, long limit, CrcBudget? budget)
    {
        const int Piece = 1024;
        while (start < limit)
        {
            int step = (int)Math.Min(Piece, limit - start);
            if (budget is not null && !budget.TryCharge(step))
            {
                return -1;
            }

            long stop = cache.ZeroRunEnd(start, start + step);
            if (stop < start + step)
            {
                return stop;
            }

            start = stop;
        }

        return limit;
    }

    // A chain of units from position: each one at the end of the one before, in the same stream; or each at the same distance from the one before, with zero bytes
    // between them.
    public static bool Chains(BlockCache cache, long position, UnitInfo first, long end, CrcBudget? budget = null)
    {
        long next = position + first.Length;
        UnitInfo previous = first;
        long previousStart = position;
        long spacing = 0;
        bool isPadded = false;
        for (int count = 1; count < ChainLength; count++)
        {
            // Padding needs the distance twice before it counts, so a padded chain takes all three units.
            if (next == end && !isPadded)
            {
                return true;
            }

            if (next > end)
            {
                return false;
            }

            int zeros = ZeroBytesBefore(cache, next, end);
            next += zeros;
            if (UnitAt(cache, next, end, true, budget) is not { } following || !(zeros == 0 ? following.First.Continues(previous.First) : ContinuesAfterZeros(following, previous)))
            {
                next = PaddedNext(cache, previousStart, previous, end, budget);
                if (next < 0 || UnitAt(cache, next, end, true, budget) is not { } padded)
                {
                    return false;
                }

                following = padded;
                isPadded = true;
            }

            if (isPadded && spacing != 0 && next - previousStart != spacing)
            {
                return false;
            }

            spacing = next - previousStart;
            previousStart = next;
            next += following.Length;
            previous = following;
            if (next > end)
            {
                return count >= 2;
            }
        }

        return true;
    }
}

// The CRC work a search for a chain may spend on extension substream candidates: a header of up to 4 KiB is read and checked for each
// sync word, and a file of sync words 16 bytes apart would otherwise cost 256 times its size. The searches of one segment of data (or
// of a sniff) share one budget, which earns some bytes of work for every byte the searches advance, after a start allowance that
// covers the headers of a real stream.
internal sealed class CrcBudget
{
    private const long StartAllowance = 1 << 20;
    private const int PerScannedByte = 4;

    private long _allowance = StartAllowance;
    private long _scanned;

    public void Scanned(long position)
    {
        if (_scanned == 0)
        {
            _scanned = position;
        }

        _allowance += Math.Max(0, position - _scanned) * PerScannedByte;
        _scanned = Math.Max(_scanned, position);
    }

    public bool TryCharge(int bytes)
    {
        if (_allowance < bytes)
        {
            return false;
        }

        _allowance -= bytes;
        return true;
    }
}

// A unit's items as the chain sees them: its first item, its length in bytes and the extension substreams after the core frame.
internal readonly struct UnitInfo
{
    private readonly ExssRef _a;
    private readonly ExssRef _b;
    private readonly ExssRef _c;
    private readonly ExssRef _d;

    public UnitInfo(Item first, int length)
    {
        First = first;
        Length = length;
        Count = 0;
        _a = _b = _c = _d = default;
    }

    private UnitInfo(Item first, int length, int count, ExssRef a, ExssRef b, ExssRef c, ExssRef d)
    {
        First = first;
        Length = length;
        Count = count;
        _a = a;
        _b = b;
        _c = c;
        _d = d;
    }

    public Item First { get; }

    // The bytes from the unit's start to the end of its last item.
    public int Length { get; }

    // The extension substreams after the core frame (or after the first substream, where it is the first item).
    public int Count { get; }

    public ExssRef this[int index] => index switch { 0 => _a, 1 => _b, 2 => _c, _ => _d };

    public UnitInfo WithLength(int length) => new(First, length, Count, _a, _b, _c, _d);

    public UnitInfo With(ExssRef substream, int length) => Count switch
    {
        0 => new UnitInfo(First, length, 1, substream, _b, _c, _d),
        1 => new UnitInfo(First, length, 2, _a, substream, _c, _d),
        2 => new UnitInfo(First, length, 3, _a, _b, substream, _d),
        _ => new UnitInfo(First, length, 4, _a, _b, _c, substream),
    };
}

// A buffer that a container handed over, read as a source: offsets are file offsets, Start the file offset of its first byte.
internal sealed class BufferSource(byte[] data, long start) : ISource
{
    public long Start => start;

    public long End => start + data.Length;

    public int Read(long offset, Span<byte> buffer)
    {
        long from = offset - start;
        if (from < 0 || from >= data.Length)
        {
            return 0;
        }

        int count = (int)Math.Min(buffer.Length, data.Length - from);
        data.AsSpan((int)from, count).CopyTo(buffer);
        return count;
    }
}
