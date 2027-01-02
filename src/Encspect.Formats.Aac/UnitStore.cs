namespace Encspect.Formats.Aac;

// What an access unit's nodes are rebuilt from, since the report outlives the file it was read
// from: the bits of each raw data block without the ranges its nodes only show as a whole (the
// scalefactors, the Huffman-coded spectral data, fill bytes, SBR data), plus where those ranges were
// and how long; a block that could not be read is kept whole, to be read again as it was. Entries
// lie one after another in shared chunks, as the MPEG parser keeps its side information, so a
// stream keeps a few tens of bytes per access unit and never one array per unit.
//
// An entry: a flag byte (1: kept whole), the bits kept, the length of the cut list, the kept bytes
// and the cut list (per cut a varint of its length and kind, and for SBR data its extra value). The
// chunks stay below the large object heap's threshold, so the last one wastes little.
internal sealed class UnitStore
{
    private const int ChunkBits = 16;
    private const int ChunkSize = 1 << ChunkBits;

    private readonly List<byte[]> _chunks = [];
    private int _used;

    public long Bytes { get; private set; }

    // The setup the units were read with, where it is not the stream's (USAC's audio pre-roll elements that carry a UsacConfig of their own): the positions where it changes, which
    // rise, and the setup from there on.
    private readonly List<(long Position, StreamSetup Setup)> _setupChanges = [];

    // Notes the setup the unit at position was read with, keeping only a change from the one before it (the stream's own setup, until one is noted).
    public void NoteSetup(long position, StreamSetup setup, StreamSetup streams)
    {
        StreamSetup current = _setupChanges.Count > 0 ? _setupChanges[^1].Setup : streams;
        if (!ReferenceEquals(current, setup))
        {
            _setupChanges.Add((position, setup));
        }
    }

    // The low delay SBR headers and parametric stereo states in force before the broken units, noted where they differ from those noted last: only a broken unit is read again from its own bytes.
    private readonly List<(long Position, KeyValuePair<int, SbrHeader>[] Headers, KeyValuePair<int, int>[] PsStates)> _sbrStates = [];

    public void NoteSbrState(long position, IReadOnlyList<KeyValuePair<int, SbrHeader>> headers, IReadOnlyList<KeyValuePair<int, int>> psStates)
    {
        if (_sbrStates.Count > 0 ? !headers.SequenceEqual(_sbrStates[^1].Headers) || !psStates.SequenceEqual(_sbrStates[^1].PsStates) : headers.Count > 0 || psStates.Count > 0)
        {
            _sbrStates.Add((position, [.. headers], [.. psStates]));
        }
    }

    public (IReadOnlyList<KeyValuePair<int, SbrHeader>> Headers, IReadOnlyList<KeyValuePair<int, int>> PsStates) SbrStateAt(long position)
    {
        int low = 0;
        int high = _sbrStates.Count - 1;
        (long Position, KeyValuePair<int, SbrHeader>[] Headers, KeyValuePair<int, int>[] PsStates) found = (0, [], []);
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (_sbrStates[middle].Position <= position)
            {
                found = _sbrStates[middle];
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return (found.Headers, found.PsStates);
    }

    // The setup of the unit at position: that of the last change at or before it, or null where it was never changed.
    public StreamSetup? SetupAt(long position)
    {
        int low = 0;
        int high = _setupChanges.Count - 1;
        StreamSetup? found = null;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (_setupChanges[middle].Position <= position)
            {
                found = _setupChanges[middle].Setup;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    // The in-band uniDrcConfig() of EXT_UNI_DRC payloads, where a block read one that differs from the one before: the positions of those blocks, which rise, and the configuration each
    // read. A later block's gains are read with the last one before it. Once a differing configuration comes past MaxUniDrcConfigs the list is closed at its position, and no block after
    // it has a configuration here (its gains are shown as bits), so a stale one is never used.
    private const int MaxUniDrcConfigs = 1024;
    private readonly List<(long Position, MpegDrcConfig Config)> _uniDrcConfigs = [];
    private long _uniDrcClosedAt = long.MaxValue;

    public void NoteUniDrcConfig(long position, MpegDrcConfig config)
    {
        if (_uniDrcClosedAt != long.MaxValue || (_uniDrcConfigs.Count > 0 && _uniDrcConfigs[^1].Config.Equals(config)))
        {
            return;
        }

        if (_uniDrcConfigs.Count < MaxUniDrcConfigs)
        {
            _uniDrcConfigs.Add((position, config));
        }
        else
        {
            _uniDrcClosedAt = position;
        }
    }

    // The authentication resilience levels in force before a unit (BlockReader.AuthLevelsBefore), noted where they differ from those noted last. Past MaxAuthStates the list closes, and no
    // unit after it has levels here.
    private const int MaxAuthStates = 4096;
    private readonly List<(long Position, int[] Levels)> _authStates = [];
    private long _authClosedAt = long.MaxValue;

    public void NoteAuthLevels(long position, int[] levels)
    {
        int[] last = _authStates.Count > 0 ? _authStates[^1].Levels : [];
        if (_authClosedAt != long.MaxValue || ReferenceEquals(last, levels) || last.AsSpan().SequenceEqual(levels))
        {
            return;
        }

        if (_authStates.Count < MaxAuthStates)
        {
            _authStates.Add((position, levels));
        }
        else
        {
            _authClosedAt = position;
        }
    }

    public int[] AuthLevelsAt(long position)
    {
        int low = 0;
        int high = position >= _authClosedAt ? -1 : _authStates.Count - 1;
        int[] found = [];
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (_authStates[middle].Position <= position)
            {
                found = _authStates[middle].Levels;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    // The configuration in force at the start of the block at position: that of the last block before it that read one, or null (also for every block after the list was closed).
    public MpegDrcConfig? UniDrcConfigBefore(long position)
    {
        if (position > _uniDrcClosedAt)
        {
            return null;
        }

        int low = 0;
        int high = _uniDrcConfigs.Count - 1;
        MpegDrcConfig? found = null;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (_uniDrcConfigs[middle].Position < position)
            {
                found = _uniDrcConfigs[middle].Config;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    // Stores the bits [0, end) of a block that its reader read without error, minus the cuts, which
    // lie in order inside it; returns where the entry starts.
    public long AddSkeleton(ReadOnlySpan<byte> block, int start, int end, IReadOnlyList<BlockCut> cuts, bool isRebuilt = false, bool isUnreadable = false)
    {
        int kept = end - start;
        foreach (BlockCut cut in cuts)
        {
            kept -= cut.Length;
        }

        var cutBytes = new List<byte>(cuts.Count * 4);
        // Each cut as its length and kind in one varint, and an SBR cut's extra value after it.
        foreach (BlockCut cut in cuts)
        {
            WriteVarint(cutBytes, (cut.Length << 3) | (int)cut.Kind);
            if (cut.Kind == CutKind.Sbr)
            {
                WriteVarint(cutBytes, cut.Extra + 1);
            }
        }

        int keptBytes = (kept + 7) >> 3;
        Span<byte> bits = keptBytes <= 4096 ? stackalloc byte[keptBytes] : new byte[keptBytes];
        bits.Clear();
        int to = 0;
        int from = start;
        foreach (BlockCut cut in cuts)
        {
            CopyBits(block, from, cut.Start - from, bits, to);
            to += cut.Start - from;
            from = cut.Start + cut.Length;
        }

        CopyBits(block, from, end - from, bits, to);
        var head = new List<byte>(12) { (byte)((isRebuilt ? 2 : 0) | (isUnreadable ? 4 : 0)) };
        WriteVarint(head, kept);
        WriteVarint(head, cutBytes.Count);
        return Write(head, bits, cutBytes);
    }

    // Stores a block whole, as a block of bits from start to end.
    public long AddWhole(ReadOnlySpan<byte> block, int start, int end, bool isRebuilt = false, bool isUnreadable = false)
    {
        int length = end - start;
        int bytes = (length + 7) >> 3;
        Span<byte> bits = bytes <= 4096 ? stackalloc byte[bytes] : new byte[bytes];
        bits.Clear();
        CopyBits(block, start, length, bits, 0);
        var head = new List<byte>(12) { (byte)(1 | (isRebuilt ? 2 : 0) | (isUnreadable ? 4 : 0)) };
        WriteVarint(head, length);
        WriteVarint(head, 0);
        return Write(head, bits, []);
    }

    // The entry at position: whether it is kept whole, its bits and its cut list. Entries are found
    // by the positions Add returned, never by walking from one to the next, since an entry that does
    // not fit its chunk starts a new one.
    public Entry Read(long position)
    {
        byte[] chunk = _chunks[(int)(position >> ChunkBits)];
        int at = (int)(position & (ChunkSize - 1));
        byte flags = chunk[at++];
        bool whole = (flags & 1) == 1;
        int bits = ReadVarint(chunk, ref at);
        int cuts = ReadVarint(chunk, ref at);
        int bytes = (bits + 7) >> 3;
        var data = new ReadOnlyMemory<byte>(chunk, at, bytes);
        var cutList = new ReadOnlyMemory<byte>(chunk, at + bytes, cuts);
        return new Entry(whole, bits, data, cutList, (flags & 2) != 0, (flags & 4) != 0);
    }

    // The bits of the block an entry keeps, the ones its cuts leave out included: where the block
    // ends, counted from its start.
    public static int BlockBits(Entry entry)
    {
        int bits = entry.Bits;
        ReadOnlySpan<byte> cuts = entry.Cuts.Span;
        for (int at = 0; at < cuts.Length;)
        {
            int packed = ReadVarint(cuts, ref at);
            bits += packed >> 3;
            if ((CutKind)(packed & 7) == CutKind.Sbr)
            {
                ReadVarint(cuts, ref at);
            }
        }

        return bits;
    }

    public static int ReadVarint(ReadOnlySpan<byte> data, ref int at)
    {
        int value = 0;
        int shift = 0;
        while (true)
        {
            byte b = data[at++];
            value |= (b & 0x7F) << shift;
            if (b < 0x80)
            {
                return value;
            }

            shift += 7;
        }
    }

    private static void WriteVarint(List<byte> to, int value)
    {
        uint v = (uint)value;
        while (v >= 0x80)
        {
            to.Add((byte)(v | 0x80));
            v >>= 7;
        }

        to.Add((byte)v);
    }

    private long Write(List<byte> head, ReadOnlySpan<byte> bits, List<byte> cuts)
    {
        int size = head.Count + bits.Length + cuts.Count;
        if (_chunks.Count == 0 || _used + size > _chunks[^1].Length)
        {
            // An entry larger than a chunk gets a chunk of its own, which nothing else joins.
            // Chunks double up to their full size, so a stream of a few frames keeps little (a file may change its header thousands of times).
            int grown = _chunks.Count == 0 ? 1024 : Math.Min(ChunkSize, _chunks[^1].Length * 2);
            _chunks.Add(new byte[Math.Max(grown, size)]);
            _used = 0;
        }

        long position = ((long)(_chunks.Count - 1) << ChunkBits) | (long)_used;
        Copy(_chunks[^1], _used, head, bits, cuts);
        _used += size;
        Bytes += size;
        return position;
    }

    private static void Copy(byte[] chunk, int at, List<byte> head, ReadOnlySpan<byte> bits, List<byte> cuts)
    {
        foreach (byte b in head)
        {
            chunk[at++] = b;
        }

        bits.CopyTo(chunk.AsSpan(at));
        at += bits.Length;
        foreach (byte b in cuts)
        {
            chunk[at++] = b;
        }
    }

    // Copies count bits from bit from of source to bit to of target, which is zero there.
    private static void CopyBits(ReadOnlySpan<byte> source, int from, int count, Span<byte> target, int to)
    {
        // Eight bits at a time while they last, read from wherever they start and written where
        // they go; the target is clear.
        for (; count >= 8; from += 8, to += 8, count -= 8)
        {
            int at = from >> 3;
            int shift = from & 7;
            int value = shift == 0 ? source[at] : ((source[at] << shift) | (source[at + 1] >> (8 - shift))) & 0xFF;
            int into = to >> 3;
            int offset = to & 7;
            target[into] |= (byte)(value >> offset);
            if (offset != 0)
            {
                target[into + 1] |= (byte)(value << (8 - offset));
            }
        }

        for (int i = 0; i < count; i++)
        {
            int bit = (source[(from + i) >> 3] >> (7 - ((from + i) & 7))) & 1;
            target[(to + i) >> 3] |= (byte)(bit << (7 - ((to + i) & 7)));
        }
    }

    public readonly record struct Entry(bool IsWhole, int Bits, ReadOnlyMemory<byte> Data, ReadOnlyMemory<byte> Cuts, bool IsRebuilt = false, bool IsUnreadable = false);
}

// A range of a raw data block that a skeleton leaves out: its kind, first bit and length, and an
// extra value (where in an SBR payload the parametric stereo extension's ID lies, or -1).
internal readonly record struct BlockCut(CutKind Kind, int Start, int Length, int Extra);
