namespace Encspect.Core;

// Bytes as a parser sees them once a container or a tag has taken them apart, together with the
// file offset each byte came from: a packet that spans Ogg pages, MP4 sample data, ID3v2 data with
// unsynchronization undone. Nodes built from them (Node.FromMapped, Node.FromBits) still point at
// the file. The map is a list of segments, each a run of bytes that lie next to each other in the
// file, in file order.
//
// Bytes that a coding placed off the file's byte grid, such as a LATM payload, are a copy made by
// SliceBits: bit n of the copy is bit n + BitShift of the source bytes it keeps the map of. Byte i
// of the copy then lies in source bytes i and i + 1, so a range of the copy maps to the source bytes
// its bits touch, one more than its length, and two copies that follow one another share a byte.
public sealed class MappedBytes
{
    // Segment i maps source bytes [_starts[i], _starts[i + 1]) to the file from _offsets[i] on. The source bytes are the data's own where BitShift is 0.
    private readonly int[] _starts;
    private readonly long[] _offsets;
    private readonly int _sourceLength;

    // Bytes [0, Length) that come from [fileOffset, fileOffset + Length).
    public MappedBytes(ReadOnlyMemory<byte> data, long fileOffset)
        : this(data, [new ByteRange(fileOffset, data.Length)], fileOffset + data.Length)
    {
    }

    // Bytes that come from the ranges in turn, which are in file order and do not overlap.
    // fileEnd is where index Length maps to, the end of the last range by default; it may lie
    // further on when the decoding dropped bytes after the last one (ID3v2 unsynchronization).
    public MappedBytes(ReadOnlyMemory<byte> data, IReadOnlyList<ByteRange> ranges, long? fileEnd = null)
        : this(data, ranges, fileEnd, 0)
    {
    }

    private MappedBytes(ReadOnlyMemory<byte> data, IReadOnlyList<ByteRange> ranges, long? fileEnd, int bitShift)
    {
        ArgumentNullException.ThrowIfNull(ranges);

        // Shifted data reaches into one source byte more than its own length, or, where its last byte is filled up with zero bits, as many.
        int most = bitShift == 0 || data.Length == 0 ? data.Length : data.Length + 1;

        // Checked and counted first, then filled, so a packet handed over by the million allocates
        // only its two arrays.
        int segments = 0;
        int used = 0;
        long total = 0;
        long previousEnd = -1;
        for (; used < ranges.Count && total <= most; used++)
        {
            ByteRange range = ranges[used];
            if (range.Offset < 0 || range.Length < 0)
            {
                throw new ArgumentException("A range cannot have a negative offset or length.", nameof(ranges));
            }

            if (range.Length == 0)
            {
                continue;
            }

            if (range.Offset < previousEnd)
            {
                throw new ArgumentException("The ranges must be in file order and must not overlap.", nameof(ranges));
            }

            // Ranges that touch form one segment, so a contiguous packet maps in one step.
            if (range.Offset != previousEnd)
            {
                segments++;
            }

            total += range.Length;
            previousEnd = range.End;
        }

        if (total < data.Length || total > most)
        {
            throw new ArgumentException($"The ranges hold {Counts.Of(total, "byte", "bytes")}, the data {data.Length}.", nameof(ranges));
        }

        long end = previousEnd < 0 ? fileEnd ?? 0 : previousEnd;
        if (fileEnd is { } explicitEnd && explicitEnd < end)
        {
            throw new ArgumentException("The end lies before the last range ends.", nameof(fileEnd));
        }

        _starts = new int[segments];
        _offsets = new long[segments];
        int segment = -1;
        long position = 0;
        previousEnd = -1;
        for (int i = 0; i < used; i++)
        {
            ByteRange range = ranges[i];
            if (range.Length == 0)
            {
                continue;
            }

            if (range.Offset != previousEnd)
            {
                segment++;
                _starts[segment] = (int)position;
                _offsets[segment] = range.Offset;
            }

            position += range.Length;
            previousEnd = range.End;
        }

        Data = data;
        _sourceLength = (int)total;
        BitShift = bitShift;
        FileEnd = fileEnd ?? end;
        FileStart = segments > 0 ? _offsets[0] : FileEnd;
    }

    private MappedBytes(MappedBytes other, bool isCut, bool failsChecksum, bool followsGap)
    {
        Data = other.Data;
        _starts = other._starts;
        _offsets = other._offsets;
        _sourceLength = other._sourceLength;
        BitShift = other.BitShift;
        FileStart = other.FileStart;
        FileEnd = other.FileEnd;
        IsOpaque = other.IsOpaque;
        EndPosition = other.EndPosition;
        EndPositionField = other.EndPositionField;
        IsEndOfStream = other.IsEndOfStream;
        FollowsGap = followsGap;
        IsCut = isCut;
        FailsChecksum = failsChecksum;
        IsSyncSample = other.IsSyncSample;
        IsSyncSampleByDefault = other.IsSyncSampleByDefault;
        RollDistance = other.RollDistance;
    }

    private MappedBytes(ReadOnlyMemory<byte> data, long fileStart, long fileEnd)
    {
        Data = data;
        _starts = [];
        _offsets = [];
        _sourceLength = data.Length;
        FileStart = fileStart;
        FileEnd = fileEnd;
        IsOpaque = true;
    }

    public ReadOnlyMemory<byte> Data { get; }

    // How many bits into its first source byte the data begins, 0 to 7.
    public int BitShift { get; }

    // How many source bytes the map holds: the data's length, or one more for shifted data.
    internal int SourceLength => _sourceLength;

    // For a packet a container hands to a codec parser (AnalysisContext.ParsePackets): the
    // container's position at the end of the packet in the codec's own units, where the container
    // records one, such as the granule position of the Ogg page the packet ends on, which only the
    // last packet that ends there carries; null elsewhere. EndPositionField is the node of the
    // field that holds it, for findings. IsEndOfStream marks the last packet of a stream the
    // container says has ended (an Ogg page with the end-of-stream flag), and FollowsGap the first
    // packet after packets the container lost (a damaged page, a gap in the page sequence), so a
    // codec does not count positions across the gap.
    public long? EndPosition { get; init; }

    public Node? EndPositionField { get; init; }

    public bool IsEndOfStream { get; init; }

    public bool FollowsGap { get; init; }

    // For a packet a container hands to a codec parser: the bytes are not the whole packet, because the file ends inside it, the
    // container's element ends first or its page was cut. Only the container knows, as the packets of most codings (a raw AAC access
    // unit, an ALAC frame, an Opus, Vorbis or Speex packet, a WMA media object) show no cut in their own syntax: a parser that cannot see
    // the cut counts a flagged packet by what its syntax declares and records it as cut; one that can ignores the flag. The members
    // above and this one describe a packet and are not carried by Slice.
    public bool IsCut { get; init; }

    // For a packet a container hands to a codec parser: whether the container marks it as a sync sample, a point a decoder can start at without the packets before it
    // (an MP4 sample listed in the stss box or without the non-sync flag in a track fragment, or any sample of a track without an stss box, where every sample is one:
    // ISO/IEC 14496-12 8.6.2; no other container sets it yet). Null where the container says nothing, as for a track whose stss box cannot be read. A codec whose units say
    // themselves whether they stand alone (USAC's usacIndependencyFlag) compares the two and reports a sync sample that does not. Like IsCut it describes a packet and is
    // not carried by Slice.
    public bool? IsSyncSample { get; init; }

    // Whether IsSyncSample is true only because the track has no stss box, so that a finding can say so. Like IsCut it describes a packet and is not carried by Slice.
    public bool IsSyncSampleByDefault { get; init; }

    // For a packet a container hands to a codec parser: the roll distance the container gives its sample, the number of samples a decoder decodes beside it to have the state it needs
    // (an MP4 sample's roll_distance in the audio pre-roll group `prol`, ISO/IEC 14496-12 10.1; 0 for a sample of a track that has such a group and lies in none of its runs). Null where
    // the container says nothing: a track with no such group states no roll distances. A codec whose units say themselves whether they stand alone (USAC's usacIndependencyFlag) compares
    // the two and reports a sample in the group whose unit does not, or the other way round. Like IsCut it describes a packet and is not carried by Slice.
    public int? RollDistance { get; init; }

    // For a packet a container hands to a codec parser: a byte of the packet lies on an Ogg page whose CRC fails, or inside a Matroska element whose CRC-32 fails (a
    // Cluster, or the Segment), so the container's own check fails over it; a check that covers several packets marks every one. The codec parser passes it on as
    // CodedFrame.FailsChecksum, which keeps the unit's output out of the measurements (docs/design/damaged-units.md, decision 2). It is not a finding of the codec's:
    // the container's tallies stay out of the codec's verification. Like IsCut it describes a packet and is not carried by Slice.
    public bool FailsChecksum { get; init; }

    public ReadOnlySpan<byte> Span => Data.Span;

    public int Length => Data.Length;

    // The file range the bytes come from, from the first to where index Length maps.
    public long FileStart { get; }

    public long FileEnd { get; }

    // True for bytes with no byte-for-byte source in the file, such as decompressed data: every
    // part of them maps to the whole source range.
    public bool IsOpaque { get; }

    public static MappedBytes Opaque(ReadOnlyMemory<byte> data, long fileStart, long fileEnd, bool isCut = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fileStart);
        ArgumentOutOfRangeException.ThrowIfLessThan(fileEnd, fileStart);
        return new MappedBytes(data, fileStart, fileEnd) { IsCut = isCut };
    }

    // The same bytes and packet members, flagged as cut: for a packet a content decoder returns, whose encoded frame was cut.
    public MappedBytes AsCut() => IsCut ? this : new MappedBytes(this, true, FailsChecksum, FollowsGap);

    // The same bytes and packet members, flagged as failing the container's checksum: for a packet a content decoder returns, whose encoded frame lay in a failing element.
    public MappedBytes AsChecksumFailed() => FailsChecksum ? this : new MappedBytes(this, IsCut, true, FollowsGap);

    // The same bytes and packet members, flagged as the first packet after lost ones: for a packet made from another, as by SliceBits.
    public MappedBytes AsFollowingGap() => FollowsGap ? this : new MappedBytes(this, IsCut, FailsChecksum, true);

    // Data that begins bitShift bits into the first of the ranges' bytes: the ranges hold the bytes its bits touch.
    public static MappedBytes Shifted(ReadOnlyMemory<byte> data, IReadOnlyList<ByteRange> ranges, int bitShift)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bitShift);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bitShift, 7);
        return new MappedBytes(data, ranges, null, bitShift);
    }

    // The bits [startBit, startBit + bitLength), most significant first, copied into aligned bytes, the last filled up with zero bits. Each bit keeps its place in
    // the file; a node made from the copy carries that bit position.
    public MappedBytes SliceBits(long startBit, long bitLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startBit);
        ArgumentOutOfRangeException.ThrowIfNegative(bitLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bitLength, (Length * 8L) - startBit);

        var copy = new byte[(bitLength + 7) / 8];
        ReadOnlySpan<byte> data = Span;
        int from = (int)(startBit / 8);
        int skip = (int)(startBit % 8);
        for (int i = 0; i < copy.Length; i++)
        {
            int next = from + i + 1 < data.Length ? data[from + i + 1] : 0;
            copy[i] = (byte)(((data[from + i] << 8) | next) >> (8 - skip));
        }

        if (bitLength % 8 != 0)
        {
            copy[^1] &= (byte)(0xFF00 >> (int)(bitLength % 8));
        }

        if (IsOpaque)
        {
            return new MappedBytes(copy, FileStart, FileEnd);
        }

        if (copy.Length == 0)
        {
            return new MappedBytes(copy, [], OffsetOf(from));
        }

        long sourceBit = BitShift + startBit;
        int first = (int)(sourceBit / 8);
        // A slice of a shifted slice may reach into its zero fill, past the source's last byte: a byte of the copy that no source byte holds is left off.
        int end = (int)Math.Min(_sourceLength, (sourceBit + bitLength + 7) / 8);
        if (end <= first)
        {
            return new MappedBytes(Array.Empty<byte>(), [], FileEnd);
        }

        return new MappedBytes(copy.AsMemory(0, Math.Min(copy.Length, end - first)), SourceRanges(first, end), null, (int)(sourceBit % 8));
    }

    // Reads the ranges, in file order, into one buffer: a packet put together from its pages.
    public static MappedBytes Read(ByteReader reader, IReadOnlyList<ByteRange> ranges, bool isCut = false, bool? isSyncSample = null, bool followsGap = false, int? rollDistance = null,
        bool isSyncSampleByDefault = false)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(ranges);

        // Corrupt sizes must read as truncation, not as a huge allocation.
        long total = 0;
        foreach (ByteRange range in ranges)
        {
            if (range.Offset < reader.Start || range.Length < 0 || range.Length > reader.End - range.Offset)
            {
                throw new EndOfStreamException();
            }

            total += range.Length;
            if (total > reader.Length)
            {
                throw new EndOfStreamException();
            }
        }

        if (total > Array.MaxLength)
        {
            throw new InvalidDataException($"A packet of {Counts.Of(total, "byte", "bytes")} is too large to read.");
        }

        var data = new byte[total];
        int at = 0;
        foreach (ByteRange range in ranges)
        {
            reader.Position = range.Offset;
            reader.Read(data.AsSpan(at, (int)range.Length));
            at += (int)range.Length;
        }

        return new MappedBytes(data, ranges, ranges.Count > 0 ? ranges[^1].End : reader.Start) { IsCut = isCut, IsSyncSample = isSyncSample, IsSyncSampleByDefault = isSyncSampleByDefault, FollowsGap = followsGap, RollDistance = rollDistance };
    }

    // The file offset of the byte at index, for shifted data of the byte its first bit lies in; Length maps to FileEnd.
    public long OffsetOf(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, Length);

        if (IsOpaque)
        {
            return FileStart;
        }

        if (index == Length)
        {
            return FileEnd;
        }

        return SourceOffsetOf(index);
    }

    // The file offset of the source byte at index.
    internal long SourceOffsetOf(int index)
    {
        int segment = SegmentOf(index);
        return _offsets[segment] + index - _starts[segment];
    }

    // How many file bytes lie from the byte at start to the one at end, including bytes the
    // decoding dropped between them; the whole source range for opaque bytes.
    public long FileLength(int start, int end)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);
        if (BitShift != 0)
        {
            IReadOnlyList<ByteRange> ranges = FileRanges(start, end);
            return ranges.Count > 0 ? ranges[^1].End - ranges[0].Offset : 0;
        }

        return IsOpaque ? FileEnd - FileStart : OffsetOf(end) - OffsetOf(start);
    }

    // The file ranges that hold bytes [start, end), in file order; the whole source range for
    // opaque bytes.
    public IReadOnlyList<ByteRange> FileRanges(int start, int end)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, Length);
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);

        if (IsOpaque)
        {
            return [new ByteRange(FileStart, FileEnd - FileStart)];
        }

        return SourceRanges(start, BitShift == 0 || start == end ? end : Math.Min(_sourceLength, end + 1));
    }

    // The file ranges that hold source bytes [start, end), in file order.
    internal IReadOnlyList<ByteRange> SourceRanges(int start, int end)
    {
        var ranges = new List<ByteRange>();
        if (start == end)
        {
            return ranges;
        }

        for (int segment = SegmentOf(start); segment < _starts.Length && _starts[segment] < end; segment++)
        {
            int segmentEnd = segment + 1 < _starts.Length ? _starts[segment + 1] : _sourceLength;
            int from = Math.Max(start, _starts[segment]);
            int to = Math.Min(end, segmentEnd);
            ranges.Add(new ByteRange(_offsets[segment] + from - _starts[segment], to - from));
        }

        return ranges;
    }

    public IReadOnlyList<ByteRange> FileRanges() => FileRanges(0, Length);

    public MappedBytes Slice(int start) => Slice(start, Length - start);

    // The bytes [start, start + length), which map to the file as they did here.
    public MappedBytes Slice(int start, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, Length - start);

        ReadOnlyMemory<byte> data = Data.Slice(start, length);
        if (IsOpaque)
        {
            return new MappedBytes(data, FileStart, FileEnd);
        }

        if (BitShift != 0 && length > 0)
        {
            return new MappedBytes(data, FileRanges(start, start + length), null, BitShift);
        }

        return new MappedBytes(data, FileRanges(start, start + length), OffsetOf(start + length));
    }

    private int SegmentOf(int index)
    {
        int low = 0;
        int high = _starts.Length;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            (low, high) = _starts[middle] <= index ? (middle, high) : (low, middle);
        }

        return low;
    }
}
