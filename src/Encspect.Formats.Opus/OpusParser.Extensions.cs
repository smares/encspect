using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Opus;

public sealed partial class OpusParser
{
    // The extensions a packet's nodes list one by one for a stream's part; the rest are one node.
    private const int MaxListedExtensions = 64;

    // A stream's part of a packet that has extensions: their bytes and the part of the padding they lie in, from which the packet's nodes read them again, so that what is kept
    // does not grow with the number of extensions, which one repeat indicator multiplies (section 4).
    private readonly record struct ExtensionPart(int Packet, byte Stream, int Bytes, int Length, int Position, bool IsLarge, int FirstLeftOut, int LeftOutCount);

    // Data longer than this is not kept past its first bytes, the DRED marker's.
    private const int LongData = 16;
    private const int KeptData = 2;

    // The kind of an extension: its ID; 124 is Opus HD only in a packet with a CELT layer, which alone can carry it, and 126 is DRED only with the payload's own marker.
    private const int UnnamedOpusHd = 1000 + OpusExtensions.OpusHd;
    private const int UnmarkedDred = 1000 + OpusExtensions.Dred;

    private static int KindOf(int id, ReadOnlySpan<byte> data, bool hasCelt) => id switch
    {
        OpusExtensions.OpusHd when !hasCelt => UnnamedOpusHd,
        OpusExtensions.Dred when !OpusExtensions.IsDredData(data) => UnmarkedDred,
        _ => id,
    };

    // TOC configurations from 12 on are hybrid and CELT-only (RFC 6716, section 3.1).
    private static bool HasCelt(byte toc) => toc >> 3 >= 12;

    private static string KindName(int kind) => kind switch
    {
        OpusExtensions.OpusHd => "Opus HD",
        OpusExtensions.Dred => "DRED",
        UnnamedOpusHd => "ID 124",
        UnmarkedDred => "ID 126",
        _ => "ID " + kind.ToString(CultureInfo.InvariantCulture),
    };

    private static string ExtensionLabel(int kind) => kind switch
    {
        OpusExtensions.OpusHd => "Opus HD (experimental ID 124)",
        OpusExtensions.Dred => "DRED (experimental ID 126)",
        UnnamedOpusHd => "experimental ID 124",
        UnmarkedDred => "experimental ID 126",
        < 120 => $"unassigned ID {kind}",
        < 127 => $"experimental ID {kind}",
        _ => "reserved ID 127",
    };

    private static string ExtensionDescription(int kind) => kind switch
    {
        OpusExtensions.OpusHd => Explain.ExtensionOpusHd,
        OpusExtensions.Dred => Explain.ExtensionDred,
        UnnamedOpusHd or UnmarkedDred or (>= 120 and < 127) => Explain.ExtensionExperimental,
        127 => Explain.ExtensionReserved,
        _ => Explain.ExtensionOther,
    };

    private sealed class KindTally
    {
        public long Packets;
        public long Bytes;
        public int LastPacket = -1;
    }

    // The figures of one part's extensions, and how far into the padding they reach.
    private struct PartExtensions(StreamState state, int packet, bool hasCelt, bool isCounted, List<(int Offset, int Count)> leftOut) : IExtensionVisitor
    {
        public int Bytes;
        public int Length;

        public void Visit(ReadOnlySpan<byte> padding, in ExtensionItem item)
        {
            Bytes += item.Size;
            Length = Math.Max(Length, item.Offset + item.Size);
            if (item.DataLength > LongData)
            {
                leftOut.Add((item.DataOffset + KeptData, item.DataLength - KeptData));
            }

            if (isCounted)
            {
                state.TallyExtension(KindOf(item.Id, padding.Slice(item.DataOffset, item.DataLength), hasCelt), packet, item.Size);
            }
        }
    }

    // The nodes of one part's extensions: the first ones one by one, the rest as one node that covers their span.
    private struct ExtensionNodeBuilder(List<Node> nodes, Place at, int start, bool hasCelt) : IExtensionVisitor
    {
        private int _restOffset;
        private int _restEnd;
        private int _restCount;

        public void Visit(ReadOnlySpan<byte> padding, in ExtensionItem item)
        {
            if (nodes.Count < MaxListedExtensions)
            {
                nodes.Add(ExtensionNode(at, start, padding, item, hasCelt));
                return;
            }

            if (_restCount == 0)
            {
                _restOffset = item.Offset;
            }

            _restCount++;
            _restEnd = Math.Max(_restEnd, item.Offset + item.Size);
        }

        public readonly void Finish()
        {
            if (_restCount > 0)
            {
                nodes.Add(at.Bytes("Further Extensions", start + _restOffset, start + _restEnd, Count(_restCount, "instance", "instances"), Explain.ExtensionRest));
            }
        }
    }

    private sealed partial class StreamState
    {
        private readonly SortedDictionary<int, KindTally> _extensionKinds = [];
        private long _extensionBytes;
        private Node? _extensionsNode;
        private int _lastKind = -1;
        private KindTally? _lastTally;
        private int _lastHdPacket = -1;
        private readonly List<(int Offset, int Count)> _leftOutData = [];

        internal Records Records => _records;

        // The extensions in the padding of one stream's part, which the figures count apart from the padding. A cut packet's are listed, not counted.
        private long ReadExtensions(MappedBytes packet, int index, int stream, int start, PartRecord part)
        {
            if (part.Status != PartStatus.Valid || part.Padding == 0)
            {
                return 0;
            }

            ReadOnlySpan<byte> padding = packet.Span.Slice(start + part.Length - part.Padding, part.Padding);
            _leftOutData.Clear();
            var visitor = new PartExtensions(this, index, HasCelt(part.TocByte), !packet.IsCut, _leftOutData);
            OpusExtensions.Walk(padding, part.Frames, ref visitor, context.CancellationToken);
            if (visitor.Length == 0)
            {
                return 0;
            }

            _records.AddExtensions(index, (byte)stream, visitor.Bytes, padding[..visitor.Length], _leftOutData);
            if (!packet.IsCut)
            {
                _extensionBytes += visitor.Bytes;
            }

            return visitor.Bytes;
        }

        // Once the packet's parts are all read, as the finding's node needs them.
        private void ReportOpusHd(int packet)
        {
            if (_lastHdPacket == packet || !_extensionKinds.TryGetValue(OpusExtensions.OpusHd, out KindTally? hd) || hd.LastPacket != packet)
            {
                return;
            }

            _lastHdPacket = packet;
            _findings.Add(Severity.Info, "opus.hd-not-decoded", () => PacketNode(_records, packet), count =>
                $"{Count(count, "packet carries", "packets carry")} extension 124, the experimental ID that the Opus HD draft (draft-ietf-mlcodec-opus-scalable-quality-extension-02) and libopus 1.6 use for a layer of higher resolution; Encspect does not decode it, so its decoded audio is that of standard Opus.");
        }

        internal void TallyExtension(int kind, int packet, int size)
        {
            // Repeats bring the same kind many times in a row, for which the tally is kept.
            if (kind != _lastKind)
            {
                _lastKind = kind;
                if (!_extensionKinds.TryGetValue(kind, out _lastTally))
                {
                    _extensionKinds[kind] = _lastTally = new KindTally();
                }
            }

            KindTally tally = _lastTally!;
            if (tally.LastPacket != packet)
            {
                tally.LastPacket = packet;
                tally.Packets++;
            }

            tally.Bytes += size;
        }

        // The extension bytes of each packet, in packet order.
        private int[] ExtensionBytesPerPacket()
        {
            var sizes = new int[_records.Count];
            ChunkedList<ExtensionPart> parts = _records.Extensions;
            for (int i = 0; i < parts.Count; i++)
            {
                if (i % 65536 == 0)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                }

                sizes[parts[i].Packet] += parts[i].Bytes;
            }

            return sizes;
        }
    }

    private static List<Node> ExtensionNodes(Records records, int packet, int stream, PartRecord part, Place at, int start, out long bytes)
    {
        var nodes = new List<Node>();
        bytes = 0;
        ChunkedList<ExtensionPart> parts = records.Extensions;
        int low = 0;
        int high = parts.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (parts[middle].Packet < packet)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        for (int i = low; i < parts.Count && parts[i].Packet == packet; i++)
        {
            ExtensionPart entry = parts[i];
            if (entry.Stream != stream)
            {
                continue;
            }

            bytes = entry.Bytes;
            var builder = new ExtensionNodeBuilder(nodes, at, start, HasCelt(part.TocByte));
            OpusExtensions.Walk(records.PaddingOf(entry), part.Frames, ref builder, CancellationToken.None);
            builder.Finish();
        }

        return nodes;
    }

    private static Node ExtensionNode(Place at, int start, ReadOnlySpan<byte> padding, in ExtensionItem item, bool hasCelt)
    {
        ReadOnlySpan<byte> payload = padding.Slice(item.DataOffset, item.DataLength);
        int kind = KindOf(item.Id, payload, hasCelt);
        int first = start + item.Offset;
        int end = first + item.Size;
        Node node = at.Bytes("Extension", first, end, $"{ExtensionLabel(kind)}, frame {Counts.Number(item.Frame)}, {Count(item.Size, "byte", "bytes")}", ExtensionDescription(kind), Topics.OpusExtensions);
        if (item.IsRepeated)
        {
            node.Add(at.Bytes("ID", first, end, NodeValue.Integer(item.Id), Explain.ExtensionRepeatedId));
        }
        else
        {
            long bit = first * 8L;
            node.Add(at.Bits("ID", bit, bit + 7, NodeValue.Integer(item.Id), Explain.ExtensionId));
            node.Add(at.Bits("IsLengthFlagSet", bit + 7, bit + 8, NodeValue.Boolean((padding[item.Offset] & 1) != 0), Explain.ExtensionLengthFlag));
        }

        node.Add(at.Bytes("Frame", first, end, NodeValue.Integer(item.Frame), Explain.ExtensionFrame));
        int data = start + item.DataOffset;
        int header = item.IsRepeated ? first : first + 1;
        if (data > header)
        {
            node.Add(at.Bytes("Extension Length", header, data, NodeValue.Integer(item.DataLength, "bytes", "byte"), Explain.ExtensionLength));
        }

        if (kind == OpusExtensions.Dred)
        {
            node.Add(at.Bytes("DRED Marker", data, data + 2, $"D, version {payload[1]}", Explain.ExtensionDredMarker));
        }

        if (item.DataLength > 0)
        {
            node.Add(at.Bytes("Data", data, data + item.DataLength, NodeValue.Integer(item.DataLength, "bytes", "byte"), Explain.ExtensionData));
        }

        return node;
    }
}
