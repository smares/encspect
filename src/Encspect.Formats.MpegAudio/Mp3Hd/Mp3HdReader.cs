using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Hd;

// A frame access table as far as it could be read. MpEntries is empty where the table has no MP3 entries.
internal sealed record FrameAccessTable(int LosslessWidth, int Mp3Width, long FramesPerEntry, IReadOnlyList<long> Mp3Entries, IReadOnlyList<long> LosslessEntries, Node Node);

// What the header and the lossless layer's header state, for the checks against the MP3 stream. A value that could not be read is null.
internal sealed class Mp3HdData
{
    public long? SampleCount { get; set; }

    public Node? SampleCountNode { get; set; }

    public long? Mp3Size { get; set; }

    public Node? Mp3SizeNode { get; set; }

    public FrameAccessTable? Table { get; set; }

    // The lossless layer's node, where its frames are read: their place in the payload, the width of the stereo mode field and whether the bits are stuffed.
    public Node? LayerNode { get; set; }

    public long FrameDataStart { get; set; }

    public int StereoModeWidth { get; set; }

    public bool IsStuffed { get; set; }

    // The samples the decoder drops at the start on top of the delay.
    public long StartOffset { get; set; }

    // The bytes of the lossless frames as far as they are there, and whether the data hold all the header states.
    public long FrameDataLength { get; set; }

    public bool IsTruncated { get; set; }
}

// Reads the header, the lossless layer's header and the frame access table of mp3HD's data into nodes under the frame's "Lossless Data" node, as the
// clean-room description lays them out. The lossless frames are read after them (Mp3HdFrameReader). Everything is bounded by the payload's length, never by a size it states.
internal sealed class Mp3HdReader(TagPayload payload, ParseContext context)
{
    private const int MaxSizeWidth = 5;

    // A node over more bytes of the payload than this carries only where it starts and ends: under unsynchronization a stretch can lie in half as many runs of
    // the file as it has bytes.
    private const int MaxRangedLength = 4096;

    private readonly Mp3HdData _data = new();
    private long _position;
    private bool _isRefused;

    // Which fields of the header differ from every file seen.
    private readonly List<string> _unknown = [];

    public static Mp3HdData Read(TagPayload payload, ParseContext context)
    {
        var reader = new Mp3HdReader(payload, context);
        reader.ReadData();
        return reader._data;
    }

    private long Left => payload.Length - _position;

    private void ReadData()
    {
        var fields = new List<Node>();
        bool complete = ReadHeader(fields, out long mainSize, out List<(string Name, string Description, long Size)> extras);
        if (fields.Count == 0)
        {
            return;
        }

        Node header = NewNode("Header", 0, _position, null, ExplainMp3Hd.Header);
        foreach (Node field in fields)
        {
            header.Add(field);
        }

        payload.Node.Add(header);
        ReportUnknown(header);
        if (_isRefused && Left > 0)
        {
            payload.Node.Add(NewNode("Unread Data", _position, Left, NodeValue.Integer(Left, "bytes"), ExplainMp3Hd.Unread));
        }

        if (!complete)
        {
            return;
        }

        ReadLayers(mainSize, extras);
    }

    private void ReportUnknown(Node header)
    {
        if (_unknown.Count > 0)
        {
            context.AddFinding(Severity.Info, "mp3hd.unknown-value",
                $"The mp3HD data have {(_unknown.Count == 1 ? "a field" : "fields")} with a value not seen in the encodes of mp3HD encoder 1.5.0, whose meaning is unknown: {string.Join(", ", _unknown)}.",
                header);
        }
    }

    // The header's fields; false where reading cannot go on.
    private bool ReadHeader(List<Node> fields, out long mainSize, out List<(string Name, string Description, long Size)> extras)
    {
        mainSize = 0;
        extras = [];

        Span<byte> signature = stackalloc byte[3];
        if (payload.Read(0, signature) != 3 || !signature.SequenceEqual("hd3"u8))
        {
            context.AddFinding(Severity.Warning, "mp3hd.header-invalid", "The mp3HD data do not start with the signature \"hd3\", so nothing of them is read.", payload.Node);
            return false;
        }

        fields.Add(Take("Signature", 3, "hd3", ExplainMp3Hd.Signature));
        if (!TryByte("Version", ExplainMp3Hd.Version, fields, out byte version) || !TryBytes("Unknown Byte", 1, ExplainMp3Hd.Unknown, fields, out byte[] first)
            || !TryBytes("Unknown Bytes", 3, ExplainMp3Hd.Unknown, fields, out byte[] second) || !TryFlags1(fields, out byte flags1) || !TryFlags2(fields, out byte flags2))
        {
            return Cut(fields);
        }

        if (version != 0)
        {
            _unknown.Add($"version {version}");
        }

        if (first[0] != 0)
        {
            _unknown.Add($"the byte after the version 0x{first[0]:X2}");
        }

        if (!second.AsSpan().SequenceEqual(new byte[] { 0x00, 0xFF, 0x00 }))
        {
            _unknown.Add($"the three bytes after it 0x{Convert.ToHexString(second)}");
        }

        if ((flags1 & 0x80) == 0)
        {
            _unknown.Add("flags 1 without bit 7");
        }

        if ((flags2 & 0x8B) != 0x08)
        {
            _unknown.Add($"flags 2 0x{flags2:X2}");
        }

        string? refused = version == 255 ? "its version is 255"
            : flags1 == 0 ? "its first flags are all clear"
            : (flags1 & 0x70) != 0 ? "its reserved flags are set (an unsupported version of the bit stream)"
            : (flags1 & 0x08) != 0 ? "it is in a streaming mode"
            : (flags1 & 0x04) != 0 ? "it is a variant marked as not supported"
            : null;
        if (refused is not null)
        {
            // The reason says what is wrong; a list of values not seen would only repeat it.
            _unknown.Clear();
            _isRefused = true;

            context.AddFinding(Severity.Info, "mp3hd.not-decoded", $"The mp3HD data are a variant that no known decoder plays: {refused}. The rest of the header is not read, and the file is analyzed as MP3.", payload.Node);
            return false;
        }

        if (!TryBytes("Unknown Integer", 4, ExplainMp3Hd.Unknown, fields, out byte[] integer) || !TryByte("Size Width", ExplainMp3Hd.SizeWidth, fields, out byte width))
        {
            return Cut(fields);
        }

        if (integer.AsSpan().ContainsAnyExcept((byte)0))
        {
            _unknown.Add($"the 4-byte integer 0x{Convert.ToHexString(integer)}");
        }

        if (width is < 1 or > MaxSizeWidth)
        {
            context.AddFinding(Severity.Warning, "mp3hd.header-invalid", $"The mp3HD header gives its integers a width of {Counts.Number(width)} bytes, which the format does not have (1 to {MaxSizeWidth}).", fields[^1]);
            return false;
        }

        if (!TrySize("Sample Count", width, ExplainMp3Hd.SampleCount, "samples", fields, out long samples)
            || !TrySize("MP3 Size", width, ExplainMp3Hd.Mp3Size, "bytes", fields, out long mp3Size)
            || !TrySize("Lossless Layer Size", width, ExplainMp3Hd.LayerSize, "bytes", fields, out mainSize))
        {
            return false;
        }

        (_data.SampleCount, _data.SampleCountNode) = (samples, fields[^3]);
        (_data.Mp3Size, _data.Mp3SizeNode) = (mp3Size, fields[^2]);

        ReadOnlySpan<(int Flags, int Mask, string Name, string Description)> layers =
        [
            (flags1, 0x02, "High-Resolution Layer", ExplainMp3Hd.HighResolutionLayer),
            (flags1, 0x01, "Surround Layer", ExplainMp3Hd.SurroundLayer),
            (flags2, 0x40, "Extension Layer", ExplainMp3Hd.ExtensionLayer),
            (flags2, 0x20, "Unnamed Layer", ExplainMp3Hd.UnnamedLayer),
        ];
        foreach ((int flags, int mask, string name, string description) in layers)
        {
            if ((flags & mask) != 0)
            {
                if (!TrySize($"{name} Size", width, ExplainMp3Hd.ExtraSize, "bytes", fields, out long size))
                {
                    return false;
                }

                extras.Add((name, description, size));
            }
        }

        if ((flags2 & 0x10) != 0 && !TryBytes("MP3 Data Check", 4, ExplainMp3Hd.Mp3DataCheck, fields, out _))
        {
            return Cut(fields);
        }

        if ((flags2 & 0x04) != 0)
        {
            Span<byte> offset = stackalloc byte[3];
            if (payload.Read(_position, offset) != 3)
            {
                return Cut(fields);
            }

            int frames = (offset[0] << 3) | (offset[1] >> 5);
            int extra = ((offset[1] & 0x0F) << 7) | (offset[2] >> 1);
            _data.StartOffset = (frames * 1152L) + extra;
            Node node = NewNode("Start Offset", _position, 3, NodeValue.Integer(_data.StartOffset, "samples"), ExplainMp3Hd.StartOffset);
            node.Add(NewNode("Frames", _position, 2, NodeValue.Count(frames), ExplainMp3Hd.StartFrames));
            node.Add(NewNode("Samples", _position + 1, 2, NodeValue.Count(extra), ExplainMp3Hd.StartSamples));
            fields.Add(node);
            _position += 3;
        }

        return true;
    }

    // The header ends inside a field.
    private bool Cut(List<Node> fields)
    {
        _data.IsTruncated = true;
        context.AddFinding(Severity.Warning, "mp3hd.data-truncated", "The mp3HD data end inside their header.", payload.Node);
        return false;
    }

    private bool TryFlags1(List<Node> fields, out byte value)
    {
        if (!TryByte("Flags 1", ExplainMp3Hd.Flags1, fields, out value, hex: true))
        {
            return false;
        }

        long at = _position - 1;
        Node node = fields[^1];
        AddFlag(node, "IsBit7Set", at, value, 0x80, ExplainMp3Hd.IsVersionFlag);
        AddFlag(node, "HasReservedFlags", at, value, 0x70, ExplainMp3Hd.ReservedFlags);
        AddFlag(node, "IsStreaming", at, value, 0x08, ExplainMp3Hd.IsStreaming);
        AddFlag(node, "IsOtherVariant", at, value, 0x04, ExplainMp3Hd.IsOtherVariant);
        AddFlag(node, "HasHighResolutionLayer", at, value, 0x02, ExplainMp3Hd.HasHighResolutionLayer);
        AddFlag(node, "HasSurroundLayer", at, value, 0x01, ExplainMp3Hd.HasSurroundLayer);
        return true;
    }

    private bool TryFlags2(List<Node> fields, out byte value)
    {
        if (!TryByte("Flags 2", ExplainMp3Hd.Flags2, fields, out value, hex: true))
        {
            return false;
        }

        long at = _position - 1;
        Node node = fields[^1];
        AddFlag(node, "HasExtensionLayer", at, value, 0x40, ExplainMp3Hd.HasExtensionLayer);
        AddFlag(node, "HasUnnamedLayer", at, value, 0x20, ExplainMp3Hd.HasUnnamedLayer);
        AddFlag(node, "HasMp3DataCheck", at, value, 0x10, ExplainMp3Hd.HasMp3DataCheck);
        AddFlag(node, "HasStartOffset", at, value, 0x04, ExplainMp3Hd.HasStartOffset);
        return true;
    }

    private void AddFlag(Node parent, string name, long position, int flags, int mask, string description) =>
        parent.Add(NewNode(name, position, 1, NodeValue.Boolean((flags & mask) != 0), description));

    // Layers follow each other in the order of their sizes; a size that runs past the data is cut there.
    private void ReadLayers(long mainSize, List<(string Name, string Description, long Size)> extras)
    {
        long total = mainSize;
        foreach ((_, _, long size) in extras)
        {
            total += size;
        }

        long there = Left;
        if (total > there)
        {
            _data.IsTruncated = true;
            context.AddFinding(Severity.Warning, "mp3hd.data-truncated",
                $"The mp3HD header states {Counts.Of(total, "byte", "bytes")} of layers after it, but {Counts.Of(there, "byte", "bytes")} {Counts.Agree(there, "is", "are")} there.", payload.Node);
        }
        else if (total < there)
        {
            context.AddFinding(Severity.Warning, "mp3hd.size-mismatch",
                $"The mp3HD header states {Counts.Of(total, "byte", "bytes")} of layers after it, but {Counts.Of(there, "byte", "bytes")} are there.", payload.Node);
        }

        long start = _position;
        long mainThere = Math.Min(mainSize, there);
        if (mainSize == 0)
        {
            context.AddFinding(Severity.Info, "mp3hd.not-decoded", "The mp3HD header states a lossless layer of no bytes, so the file is analyzed as MP3.", payload.Node);
        }
        else if (mainThere > 0)
        {
            ReadLosslessLayer(start, mainThere);
        }

        long at = start + mainThere;
        foreach ((string name, string description, long size) in extras)
        {
            long length = Math.Max(0, Math.Min(size, payload.Length - at));
            if (size > 0)
            {
                Node node = payload.Node.Add(NewNode(name, at, length, NodeValue.Integer(size, "bytes"), description));
                context.AddFinding(Severity.Info, "mp3hd.extra-layer", $"The mp3HD header states an extra layer of {Counts.Of(size, "byte", "bytes")} ({name.Replace(" Layer", string.Empty, StringComparison.Ordinal).ToLowerInvariant()}), which is not read.", node);
            }

            at += length;
        }
    }

    private void ReadLosslessLayer(long start, long length)
    {
        long end = start + length;
        _position = start;
        var layer = NewNode("Lossless Layer", start, length, null, ExplainMp3Hd.Layer);
        payload.Node.Add(layer);

        Span<byte> head = stackalloc byte[3];
        if (payload.Read(start, head[..(int)Math.Min(3, length)]) < 2 || !head[..2].SequenceEqual("cd"u8))
        {
            context.AddFinding(Severity.Warning, "mp3hd.header-invalid", "The lossless layer does not start with the signature \"cd\", so it is not read.", layer);
            return;
        }

        if (length < 3)
        {
            LayerCut(layer);
            return;
        }

        byte flags = head[2];
        long headerLength = 3;
        byte[] extensionLength = new byte[1];
        if ((flags & 0x20) != 0)
        {
            if (length < 4 || payload.Read(start + 3, extensionLength) != 1 || length < 4 + extensionLength[0])
            {
                LayerCut(layer);
                return;
            }

            headerLength = 4 + extensionLength[0];
        }

        Node header = layer.Add(NewNode("Header", start, headerLength, null, ExplainMp3Hd.LayerHeader));
        header.Add(NewNode("Signature", start, 2, "cd", ExplainMp3Hd.LayerSignature));
        Node flagsNode = header.Add(NewNode("Flags", start + 2, 1, NodeValue.Hex(flags, 2), ExplainMp3Hd.LayerFlags));
        flagsNode.Add(NewNode("Stereo Mode Width", start + 2, 1, NodeValue.Integer(flags >> 6, "bits"), ExplainMp3Hd.StereoModeWidth));
        AddFlag(flagsNode, "HasExtension", start + 2, flags, 0x20, ExplainMp3Hd.HasExtension);
        AddFlag(flagsNode, "HasFrameAccessTable", start + 2, flags, 0x10, ExplainMp3Hd.HasTable);
        AddFlag(flagsNode, "UsesBitStuffing", start + 2, flags, 0x08, ExplainMp3Hd.UsesBitStuffing);
        AddFlag(flagsNode, "HasReservedFlags", start + 2, flags, 0x07, ExplainMp3Hd.ReservedLayerFlags);
        if ((flags & 0x20) != 0)
        {
            header.Add(NewNode("Extension Length", start + 3, 1, NodeValue.Integer(extensionLength[0], "bytes"), ExplainMp3Hd.ExtensionLength));
            if (extensionLength[0] > 0)
            {
                header.Add(NewNode("Extension", start + 4, extensionLength[0], NodeValue.Integer(extensionLength[0], "bytes"), ExplainMp3Hd.Extension));
            }
        }

        var unknown = new List<string>();
        if ((flags & 0x07) != 0)
        {
            unknown.Add($"the lossless layer's flags 0x{flags:X2}");
        }

        if ((flags & 0x20) != 0)
        {
            unknown.Add($"an extension of {Counts.Of(extensionLength[0], "byte", "bytes")}");
        }

        if (unknown.Count > 0)
        {
            context.AddFinding(Severity.Info, "mp3hd.unknown-value", $"The mp3HD data have values not seen in the encodes of mp3HD encoder 1.5.0, whose meaning is unknown: {string.Join(", ", unknown)}.", header);
        }

        if (flags >> 6 == 3)
        {
            context.AddFinding(Severity.Warning, "mp3hd.header-invalid", "The lossless layer gives its stereo mode a width of 3, which the format does not have.", header);
        }

        _position = start + headerLength;
        if ((flags & 0x10) != 0 && !ReadTable(layer, end))
        {
            return;
        }

        _data.FrameDataStart = _position;
        _data.FrameDataLength = end - _position;
        if (_position < end && flags >> 6 != 3)
        {
            (_data.LayerNode, _data.StereoModeWidth, _data.IsStuffed) = (layer, flags >> 6, (flags & 0x08) != 0);
        }
        else if (_position < end)
        {
            layer.Add(NewNode("Frame Data", _position, end - _position, NodeValue.Integer(end - _position, "bytes"), ExplainMp3Hd.FrameData));
        }
    }

    // Said once, where the layer sizes have not said it already.
    private void LayerCut(Node node)
    {
        if (_data.IsTruncated)
        {
            return;
        }

        _data.IsTruncated = true;
        context.AddFinding(Severity.Warning, "mp3hd.data-truncated", "The mp3HD data end inside the header or the frame access table of the lossless layer.", node);
    }

    // The table: a byte of widths, the number of entries, two words for the frames per entry, the MP3 entries and the lossless entries. False where the layer's frames cannot be found after it.
    private bool ReadTable(Node layer, long end)
    {
        long start = _position;
        Span<byte> head = stackalloc byte[7];
        if (end - start < head.Length || payload.Read(start, head) != head.Length)
        {
            LayerCut(layer);
            return false;
        }

        int losslessWidth = (head[0] & 3) + 1;
        int mp3Width = ((head[0] >> 2) & 3) + 1;
        if (losslessWidth == 1)
        {
            context.AddFinding(Severity.Warning, "mp3hd.header-invalid", "The frame access table gives its lossless entries a width of 1 byte, which the format does not have, so it is not read.", layer);
            return false;
        }

        // The top bit is no part of the count: with it set the table is not used, but its length still says where the frames start.
        int count = ((head[1] & 0x7F) << 8) | head[2];
        long perEntry = ((long)((head[3] << 8) | head[4]) << 15) | (uint)(((head[5] << 8) | head[6]) & 0x7FFF);
        int entryBytes = losslessWidth + (mp3Width > 1 ? mp3Width : 0);
        long tableLength = head.Length + ((long)count * entryBytes);
        if (tableLength > end - start)
        {
            LayerCut(layer);
            return false;
        }

        var bytes = new byte[tableLength - head.Length];
        payload.Read(start + head.Length, bytes);
        int mp3Bytes = mp3Width > 1 ? count * mp3Width : 0;
        if ((head[1] & 0x80) != 0)
        {
            context.AddFinding(Severity.Warning, "mp3hd.header-invalid", "The frame access table gives a number of entries with its top bit set, so the table is not used.", layer);
            _position = start + tableLength;
            return true;
        }

        if (!TryEntries(bytes.AsSpan(0, mp3Bytes), mp3Width > 1 ? mp3Width : 1, out long[] mp3Entries)
            || !TryEntries(bytes.AsSpan(mp3Bytes), losslessWidth, out long[] losslessEntries))
        {
            context.AddFinding(Severity.Warning, "mp3hd.header-invalid", "An entry of the frame access table has a top bit set that the format keeps clear, so the table is not used.", layer);
            _position = start + tableLength;
            return true;
        }

        Node table = layer.Add(NewNode("Frame Access Table", start, tableLength,
            string.Create(CultureInfo.InvariantCulture, $"{Counts.Of(count, "entry", "entries")} of {Counts.Of(perEntry, "frame", "frames")} each"), ExplainMp3Hd.Table));
        table.Add(NewNode("Entry Widths", start, 1, $"lossless {Counts.Of(losslessWidth, "byte", "bytes")}, {(mp3Width > 1 ? $"MP3 {Counts.Of(mp3Width, "byte", "bytes")}" : "no MP3 entries")}", ExplainMp3Hd.EntryWidths));
        table.Add(NewNode("Entry Count", start + 1, 2, NodeValue.Count(count), ExplainMp3Hd.EntryCount));
        table.Add(NewNode("Frames per Entry", start + 3, 4, NodeValue.Count(perEntry), ExplainMp3Hd.FramesPerEntry));
        if (mp3Bytes > 0)
        {
            table.Add(NewNode("MP3 Entries", start + head.Length, mp3Bytes, NodeValue.Integer(mp3Bytes, "bytes"), ExplainMp3Hd.Mp3Entries));
        }

        if (count > 0)
        {
            table.Add(NewNode("Lossless Entries", start + head.Length + mp3Bytes, (long)count * losslessWidth, NodeValue.Integer((long)count * losslessWidth, "bytes"), ExplainMp3Hd.LosslessEntries));
        }

        if (perEntry == 0 && count > 0)
        {
            context.AddFinding(Severity.Warning, "mp3hd.header-invalid", "The frame access table gives its entries no frames.", table);
        }
        else
        {
            _data.Table = new FrameAccessTable(losslessWidth, mp3Width, perEntry, mp3Entries, losslessEntries, table);
        }

        _position = start + tableLength;
        return true;
    }

    private static bool TryEntries(ReadOnlySpan<byte> bytes, int width, out long[] entries)
    {
        entries = new long[bytes.Length / width];
        for (int i = 0; i < entries.Length; i++)
        {
            if (!TryInteger(bytes.Slice(i * width, width), out entries[i]))
            {
                return false;
            }
        }

        return true;
    }

    // Big endian in groups of two bytes of 15 bits, after a single byte of 7 bits where the width is odd; the top bit of each group is clear.
    internal static bool TryInteger(ReadOnlySpan<byte> bytes, out long value)
    {
        value = 0;
        int i = 0;
        if (bytes.Length % 2 != 0)
        {
            if ((bytes[0] & 0x80) != 0)
            {
                return false;
            }

            value = bytes[0];
            i = 1;
        }

        for (; i < bytes.Length; i += 2)
        {
            if ((bytes[i] & 0x80) != 0)
            {
                return false;
            }

            value = (value << 15) | (uint)((bytes[i] << 8) | bytes[i + 1]);
        }

        return true;
    }

    private bool TrySize(string name, int width, string description, string unit, List<Node> fields, out long value)
    {
        value = 0;
        Span<byte> bytes = stackalloc byte[MaxSizeWidth];
        if (Left < width || payload.Read(_position, bytes[..width]) != width)
        {
            return Cut(fields);
        }

        if (!TryInteger(bytes[..width], out value))
        {
            fields.Add(Take(name, width, NodeValue.Integer(width, "bytes"), description));
            context.AddFinding(Severity.Warning, "mp3hd.header-invalid", $"The {name.ToLowerInvariant()} in the mp3HD header has a top bit set that the format keeps clear.", payload.Node);
            return false;
        }

        fields.Add(Take(name, width, NodeValue.Integer(value, unit), description));
        return true;
    }

    private bool TryByte(string name, string description, List<Node> fields, out byte value, bool hex = false)
    {
        Span<byte> one = stackalloc byte[1];
        value = 0;
        if (payload.Read(_position, one) != 1)
        {
            return false;
        }

        value = one[0];
        fields.Add(Take(name, 1, hex ? NodeValue.Hex(value, 2) : NodeValue.Integer(value), description));
        return true;
    }

    private bool TryBytes(string name, int length, string description, List<Node> fields, out byte[] value)
    {
        value = new byte[length];
        if (payload.Read(_position, value) != length)
        {
            return false;
        }

        ulong number = 0;
        foreach (byte b in value)
        {
            number = (number << 8) | b;
        }

        fields.Add(Take(name, length, NodeValue.Hex(number, length * 2), description));
        return true;
    }

    private Node Take(string name, long length, NodeValue value, string description)
    {
        Node node = NewNode(name, _position, length, value, description);
        _position += length;
        return node;
    }

    private Node NewNode(string name, long position, long length, NodeValue? value, string description)
    {
        IReadOnlyList<ByteRange> ranges = length <= MaxRangedLength ? payload.RangesOf(position, length)
            : payload.SpanOf(position, length) is { Length: > 0 } span ? [span] : [];

        // Something of no bytes lies where the data end.
        long offset = ranges.Count > 0 ? ranges[0].Offset : payload.Node.End;
        long extent = ranges.Count > 0 ? ranges[^1].End - offset : 0;
        return new Node(name, offset, extent, value) { Description = description, Topic = Topics.Mp3Hd, Ranges = ranges.Count > 1 ? ranges : null };
    }
}
