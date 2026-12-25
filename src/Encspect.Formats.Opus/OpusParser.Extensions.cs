using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Opus;

public sealed partial class OpusParser
{
    // The extensions a packet's nodes list one by one for a stream's part; the rest are one node.
    private const int MaxListedExtensions = 64;

    // One extension of a packet's part, or (IsRest) the ones after the listed ones together, whose Size is their bytes and DataLength the span they lie in.
    // Offset is relative to the part's padding.
    private readonly record struct ExtensionEntry(int Packet, byte Stream, int Offset, int Size, int DataOffset, int DataLength, byte Id, byte Frame, byte Version, bool IsRepeated, bool IsLFlagSet, bool IsRest, int Count);

    // The kind of an extension: its ID, DRED's 126 only with the payload's own marker ('D'; without it the key is UnmarkedDred).
    private const int UnmarkedDred = 1000 + OpusExtensions.Dred;

    private static int KindOf(int id, bool hasDredMarker) => id == OpusExtensions.Dred && !hasDredMarker ? UnmarkedDred : id;

    private static string KindName(int kind) => kind switch
    {
        OpusExtensions.OpusHd => "Opus HD",
        OpusExtensions.Dred => "DRED",
        UnmarkedDred => "ID 126",
        _ => "ID " + kind.ToString(CultureInfo.InvariantCulture),
    };

    private static string ExtensionLabel(int id, bool hasDredMarker) => KindOf(id, hasDredMarker) switch
    {
        OpusExtensions.OpusHd => "Opus HD (experimental ID 124)",
        OpusExtensions.Dred => "DRED (experimental ID 126)",
        _ => id switch
        {
            < 120 => $"unassigned ID {id}",
            < 127 => $"experimental ID {id}",
            _ => "reserved ID 127",
        },
    };

    private static string ExtensionDescription(int id, bool hasDredMarker) => KindOf(id, hasDredMarker) switch
    {
        OpusExtensions.OpusHd => Explain.ExtensionOpusHd,
        OpusExtensions.Dred => Explain.ExtensionDred,
        _ => id is >= 120 and < 127 ? Explain.ExtensionExperimental : Explain.ExtensionOther,
    };

    private sealed class KindTally
    {
        public long Packets;
        public long Bytes;
        public int LastPacket = -1;
    }

    // Collects the extensions of one part for the packet's nodes and the stream's figures.
    private struct PartExtensions(StreamState state, ReadOnlyMemory<byte> padding, int packet, byte stream, bool isCounted) : IExtensionVisitor
    {
        public long Bytes;

        private int _listed;
        private int _restSize;
        private int _restSpan;
        private int _restCount;
        private int _restOffset;

        public void Visit(in ExtensionItem item)
        {
            bool marked = item.Id == OpusExtensions.Dred && OpusExtensions.IsDredData(padding.Span.Slice(item.DataOffset, item.DataLength));
            Bytes += item.Size;
            if (isCounted)
            {
                state.TallyExtension(KindOf(item.Id, marked), packet, item.Size);
            }

            if (_listed < MaxListedExtensions)
            {
                _listed++;
                state.Records.Extensions.Add(new ExtensionEntry(packet, stream, item.Offset, item.Size, item.DataOffset, item.DataLength, (byte)item.Id, (byte)item.Frame,
                    marked ? padding.Span[item.DataOffset + 1] : (byte)0, item.IsRepeated, !item.IsRepeated && (padding.Span[item.Offset] & 1) != 0, false, 1));
                return;
            }

            if (_restCount == 0)
            {
                _restOffset = item.Offset;
            }

            _restCount++;
            _restSize += item.Size;
            _restSpan = Math.Max(_restSpan, item.Offset + item.Size - _restOffset);
        }

        public readonly void Finish()
        {
            if (_restCount > 0)
            {
                state.Records.Extensions.Add(new ExtensionEntry(packet, stream, _restOffset, _restSize, 0, _restSpan, 0, 0, 0, false, false, true, _restCount));
            }
        }
    }

    private sealed partial class StreamState
    {
        private readonly SortedDictionary<int, KindTally> _extensionKinds = [];
        private long _extensionBytes;
        private Node? _extensionsNode;
        private int _lastHdPacket = -1;

        internal Records Records => _records;

        // The extensions in the padding of one stream's part, which the figures count apart from the padding. A cut packet's are listed, not counted.
        private long ReadExtensions(MappedBytes packet, int index, int stream, int start, PartRecord part)
        {
            if (part.Status != PartStatus.Valid || part.Padding == 0)
            {
                return 0;
            }

            ReadOnlyMemory<byte> padding = packet.Data.Slice(start + part.Length - part.Padding, part.Padding);
            var visitor = new PartExtensions(this, padding, index, (byte)stream, !packet.IsCut);
            int before = _records.Extensions.Count;
            OpusExtensions.Walk(padding.Span, part.Frames, ref visitor, context.CancellationToken);
            visitor.Finish();
            if (!packet.IsCut && _records.Extensions.Count > before)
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
            if (!_extensionKinds.TryGetValue(kind, out KindTally? tally))
            {
                _extensionKinds[kind] = tally = new KindTally();
            }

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
            ChunkedList<ExtensionEntry> entries = _records.Extensions;
            for (int i = 0; i < entries.Count; i++)
            {
                if (i % 65536 == 0)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                }

                sizes[entries[i].Packet] += entries[i].Size;
            }

            return sizes;
        }
    }

    private static List<Node> ExtensionNodes(Records records, int packet, int stream, Place at, int start, out long bytes)
    {
        var nodes = new List<Node>();
        bytes = 0;
        ChunkedList<ExtensionEntry> entries = records.Extensions;
        int low = 0;
        int high = entries.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (entries[middle].Packet < packet)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        for (int i = low; i < entries.Count && entries[i].Packet == packet; i++)
        {
            ExtensionEntry entry = entries[i];
            if (entry.Stream != stream)
            {
                continue;
            }

            bytes += entry.Size;
            int first = start + entry.Offset;
            if (entry.IsRest)
            {
                nodes.Add(at.Bytes("Further Extensions", first, first + entry.DataLength, Count(entry.Count, "instance", "instances"), Explain.ExtensionRest));
                continue;
            }

            bool marked = entry.Id == OpusExtensions.Dred && entry.Version != 0;
            string label = ExtensionLabel(entry.Id, marked);
            Node node = at.Bytes("Extension", first, first + entry.Size, $"{label}, frame {entry.Frame}, {Count(entry.Size, "byte", "bytes")}", ExtensionDescription(entry.Id, marked),
                Topics.OpusExtensions);
            if (entry.IsRepeated)
            {
                node.Add(at.Bytes("ID", first, first + entry.Size, NodeValue.Integer(entry.Id), Explain.ExtensionRepeatedId));
            }
            else
            {
                long bit = first * 8L;
                node.Add(at.Bits("ID", bit, bit + 7, NodeValue.Integer(entry.Id), Explain.ExtensionId));
                node.Add(at.Bits("IsLengthFlagSet", bit + 7, bit + 8, NodeValue.Boolean(entry.IsLFlagSet), Explain.ExtensionLengthFlag));
            }

            node.Add(at.Bytes("Frame", first, first + entry.Size, NodeValue.Integer(entry.Frame), Explain.ExtensionFrame));
            int data = start + entry.DataOffset;
            int header = entry.IsRepeated ? first : first + 1;
            if (data > header)
            {
                node.Add(at.Bytes("Extension Length", header, data, NodeValue.Integer(entry.DataLength, "bytes", "byte"), Explain.ExtensionLength));
            }

            if (entry.Version != 0)
            {
                node.Add(at.Bytes("DRED Marker", data, data + 2, $"D, version {entry.Version}", Explain.ExtensionDredMarker));
            }

            if (entry.DataLength > 0)
            {
                node.Add(at.Bytes("Data", data, data + entry.DataLength, NodeValue.Integer(entry.DataLength, "bytes", "byte"), Explain.ExtensionData));
            }

            nodes.Add(node);
        }

        return nodes;
    }
}
