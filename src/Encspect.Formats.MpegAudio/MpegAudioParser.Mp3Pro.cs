using System.Globalization;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;

namespace Encspect.Formats.MpegAudio;

// What an mp3PRO stream reports (docs/design/mp3pro.md, "What the parser reports"): the "SBR Element" node of each frame, the "SBR"
// statistics, the findings and the series. The scans are those of the ancillary pass (Mp3ProScan); a stream that fails its evidence test
// gets none of this.
public sealed partial class MpegAudioParser
{
    // The categories of the SBR series, by the codes the scan's figures give.
    private static class SbrCategories
    {
        public static readonly Category[] FrameClasses =
        [
            new("FIXFIX", ExplainSbr.FrameClassFixFix) { Topic = Topics.Sbr },
            new("FIXVAR", ExplainSbr.FrameClassFixVar) { Topic = Topics.Sbr },
            new("VARFIX", ExplainSbr.FrameClassVarFix) { Topic = Topics.Sbr },
            new("VARVAR", ExplainSbr.FrameClassVarVar) { Topic = Topics.Sbr },
        ];

        public static readonly Category[] Envelopes =
        [
            .. Enumerable.Range(1, 4).Select(n => new Category(n == 1 ? "1 envelope" : $"{n} envelopes", ExplainSbr.EnvelopesSeries) { Topic = Topics.Sbr }),
        ];

        public static readonly Category[] Decisions =
        [
            new("Decoded", ExplainSbr.DecisionDecoded) { Topic = Topics.Mp3Pro },
            new("Re-bordered", ExplainSbr.DecisionReBordered) { Topic = Topics.Mp3Pro },
            new("Off", ExplainSbr.DecisionOff) { Topic = Topics.Mp3Pro },
            new("Lost", ExplainSbr.DecisionLost) { Topic = Topics.Mp3Pro },
        ];

        public static readonly Category[] Coupling =
        [
            new("Coupled", ExplainSbr.IsCoupled) { Topic = Topics.Sbr },
            new("Uncoupled", ExplainSbr.StatCoupling) { Topic = Topics.Sbr },
        ];

        public static readonly Category[] InverseFiltering =
        [
            new("Off", ExplainSbr.InverseFiltering) { Topic = Topics.Sbr },
            new("Low", ExplainSbr.InverseFiltering) { Topic = Topics.Sbr },
            new("Intermediate", ExplainSbr.InverseFiltering) { Topic = Topics.Sbr },
            new("Strong", ExplainSbr.InverseFiltering) { Topic = Topics.Sbr },
        ];

        public static readonly Category[] Blocks =
        [
            new("With slot-coded block", ExplainSbr.SlotCodedBlock) { Topic = Topics.SlotCodedBlock },
            new("Without slot-coded block", ExplainSbr.StatBlocks) { Topic = Topics.SlotCodedBlock },
        ];

        // The decision of a record by its code in Decisions: decoded, re-bordered, off, lost.
        public static byte DecisionCode(SbrDecision decision) => decision switch
        {
            SbrDecision.Decoded => 0,
            SbrDecision.ReBordered => 1,
            SbrDecision.Off => 2,
            _ => 3,
        };
    }

    // The scan whose frames include the frame, with the index of its record, or null.
    private static (Mp3ProScan Scan, int Record)? FindSbr(BuildContext build, int frame)
    {
        foreach (Mp3ProScan scan in build.ProScans)
        {
            if (frame >= scan.FirstFrame && frame <= scan.LastFrame && scan.FindRecord(frame) is >= 0 and int at)
            {
                return (scan, at);
            }
        }

        return null;
    }

    // The stand-in the findings point to: equal to the "SBR Element" node in name, offset and length.
    private static Node SbrFindingNode(Mp3ProScan scan, int at, in Entry frame)
    {
        SbrRecord r = scan.Records[at];
        if (!r.HasElement)
        {
            return FindingNode(frame);
        }

        if (scan.Ranges.TryGetValue(at, out ByteRange[]? ranges))
        {
            return new Node("SBR Element", ranges[0].Offset, ranges[^1].End - ranges[0].Offset, Bytes(r.DataLength)) { Ranges = ranges, Kind = NodeKind.Detail };
        }

        return new Node("SBR Element", r.Offset, r.DataLength, Bytes(r.DataLength));
    }

    // The "SBR Element" node of a frame, or null where it has none.
    private static Node? SbrElement(BuildContext build, int frame)
    {
        if (FindSbr(build, frame) is not { } found || !found.Scan.Records[found.Record].HasElement)
        {
            return null;
        }

        (Mp3ProScan scan, int at) = found;
        SbrRecord r = scan.Records[at];
        byte[] segment = build.Store.Span(r.Data, r.DataLength).ToArray();
        IReadOnlyList<ByteRange> ranges = scan.Ranges.TryGetValue(at, out ByteRange[]? pieces) ? pieces : [new ByteRange(r.Offset, r.DataLength)];
        var mapped = new MappedBytes(segment, ranges);
        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, r.IsMono);
        int totalBits = segment.Length * 8;
        Node Field(string name, int start, int end, NodeValue? value, string description, string? topic = null) =>
            Node.FromBits(name, mapped, start, end, value, NodeKind.Detail, description, topic);

        Node element = Node.FromBits("SBR Element", mapped, 0, totalBits, Bytes(r.DataLength), NodeKind.Detail, ExplainSbr.Element, Topics.Mp3Pro);
        element.Add(Field("HasSbrHeader", 2, 3, NodeValue.Boolean((segment[0] & 0x20) != 0), ExplainSbr.HasSbrHeader, Topics.Mp3Pro));
        element.Add(Field("IsMonoElement", 3, 4, NodeValue.Boolean((segment[0] & 0x10) != 0), ExplainSbr.IsMonoElement, Topics.Mp3Pro));
        int bodyBit = framing.HasElement ? framing.BodyBit : 12;
        element.Add(Field("Element Length", 4, bodyBit, NodeValue.Integer(framing.HasElement ? framing.SegmentBytes : r.DataLength, "bytes"), ExplainSbr.ElementLength));
        if (framing.HasElement && framing.Reason == SbrNoElement.None)
        {
            (int stored, int computed) = Mp3ProElement.Crc(segment, framing);
            element.Add(Field("SBR CRC", bodyBit + 1, bodyBit + 8, NodeValue.Hex(stored, 2), stored == computed ? ExplainSbr.CrcVerified : ExplainSbr.CrcFailed, Topics.Crc));
            AddSbrBody(element, scan, r, segment, framing, Field, mapped);
        }

        Node decision = element.Add(new Node("SBR Decision", element.Offset, element.Length, DecisionText(r))
        {
            Description = r.Decision switch
            {
                SbrDecision.Decoded => ExplainSbr.DecisionDecoded,
                SbrDecision.ReBordered => ExplainSbr.DecisionReBordered,
                SbrDecision.Off => ExplainSbr.DecisionOff,
                _ => ExplainSbr.DecisionLost,
            },
            Topic = Topics.Mp3Pro,
        });
        decision.Ranges = element.Ranges;
        return element;
    }

    private static string DecisionText(in SbrRecord r)
    {
        string decision = r.Decision switch { SbrDecision.Decoded => "Decoded", SbrDecision.ReBordered => "Re-bordered", SbrDecision.Off => "Off", _ => "Lost" };
        string? reason = r.Reason switch
        {
            SbrReason.CrcFailed => "CRC failed, decoded as read",
            SbrReason.ContinuityBit => "continuity bit differs, decoded as read",
            SbrReason.BeforeHeader => "before the first header",
            SbrReason.FlushFrame => "flush frame",
            SbrReason.NoElement => "no element",
            SbrReason.ReadFailed => "read failed",
            SbrReason.HeaderField1 => "header field 1 differs",
            SbrReason.TablesNotBuilt => "tables not built",
            SbrReason.UnderFailedTables => "under tables that failed",
            SbrReason.Border => "border differs",
            SbrReason.Range => "level out of range",
            SbrReason.SecondChannelFailed => "second channel failed",
            SbrReason.ElementType => "element type changed",
            SbrReason.FirstFrameGate => "first-frame gate",
            _ => null,
        };
        return reason is null ? decision : $"{decision}: {reason}";
    }

    private delegate Node FieldMaker(string name, int start, int end, NodeValue? value, string description, string? topic = null);

    private static void AddSbrBody(Node element, Mp3ProScan scan, in SbrRecord r, byte[] segment, in SbrFraming framing, FieldMaker field, MappedBytes mapped)
    {
        int position = framing.BodyBit + 8;
        SbrHeader? header = null;
        if (framing.HasHeader)
        {
            var bits = new SbrBits(segment, position);
            header = Mp3ProElement.ReadHeader(ref bits, framing.IsMono);
            if (bits.Position <= framing.SegmentBits)
            {
                element.Add(HeaderNode(header, position, framing, field, mapped));
            }
            else
            {
                header = null;
            }

            position += header?.Bits ?? 0;
        }

        SbrHeader? inForce = r.Header >= 0 ? scan.Headers[r.Header] : null;
        if (header is not null && inForce is null)
        {
            return;
        }

        if (framing.HasHeader && header is not null && r.Header >= 0)
        {
            Mp3ProBands tables = scan.Tables[r.Header];
            int rate = scan.OutputRate;
            Node range = Node.FromBits("Replicated Range", mapped, position, position, null, NodeKind.Detail, ExplainSbr.ReplicatedRange, Topics.ReplicatedBands);
            range.Value = $"{Number(tables.Kx * rate / 128)} to {Number(tables.K2 * rate / 128)} Hz";
            range.Add("Start Band", range.Offset, range.Length, $"QMF band {tables.Kx}, {Number(tables.Kx * rate / 128)} Hz", ExplainSbr.RangeStart);
            range.Add("Stop Band", range.Offset, range.Length, $"QMF band {tables.K2}, {Number(tables.K2 * rate / 128)} Hz", ExplainSbr.RangeStop);
            element.Add(range);
        }

        if (inForce is null || (r.Flags & SbrFlags.Readable) == 0 && r.Fault == SbrFault.None && r.Reason is SbrReason.BeforeHeader or SbrReason.UnderFailedTables)
        {
            return;
        }

        Mp3ProBands used = scan.Tables[r.Header];
        var trace = new SbrTrace();
        SbrData? data = Mp3ProElement.ReadChannelData(segment, position, framing.IsMono, used, inForce, out _, trace);
        int end = data is null ? (trace.Marks.Count > 0 ? trace.Marks[^1].End : position) : position + data.BitsRead;
        Node dataNode = Node.FromBits("SBR Data", mapped, position, end, NodeValue.Integer(end - position, "bits"), NodeKind.Detail, ExplainSbr.Data, Topics.Sbr);
        element.Add(dataNode);
        foreach (SbrMark mark in trace.Marks)
        {
            NodeValue? value = null;
            string description;
            string? topic = Topics.Sbr;
            switch (mark.Name)
            {
                case "Continuity Bit":
                    value = NodeValue.Boolean(data?.Continuity ?? ((segment[mark.Start >> 3] >> (7 - (mark.Start & 7))) & 1) == 1);
                    description = ExplainSbr.ContinuityBit;
                    topic = Topics.Mp3Pro;
                    break;
                case "IsCoupled":
                    value = NodeValue.Boolean(((segment[mark.Start >> 3] >> (7 - (mark.Start & 7))) & 1) == 1);
                    description = ExplainSbr.IsCoupled;
                    break;
                case "HasPseudoStereo":
                    value = NodeValue.Boolean(((segment[mark.Start >> 3] >> (7 - (mark.Start & 7))) & 1) == 1);
                    description = ExplainSbr.HasPseudoStereo;
                    topic = Topics.PseudoStereo;
                    break;
                case "SBR Grid":
                    value = GridText(data, mark);
                    description = ExplainSbr.Grid;
                    break;
                case "Delta Coding Directions":
                    value = NodeValue.Integer(mark.End - mark.Start, "bits");
                    description = ExplainSbr.DeltaDirections;
                    break;
                case "Inverse Filtering":
                    value = data is null ? null : SbrCategories.InverseFiltering[Math.Min(3, data.Channels[Math.Min(mark.Channel, data.Channels.Length - 1)].InverseFiltering)].Name;
                    description = ExplainSbr.InverseFiltering;
                    break;
                case "Frame Field":
                    value = data is null ? null : NodeValue.Integer(data.Channels[Math.Min(mark.Channel, data.Channels.Length - 1)].FrameField);
                    description = ExplainSbr.FrameField;
                    topic = null;
                    break;
                case "Patch Field":
                    value = data is null ? null : NodeValue.Integer(data.PatchFields[mark.Channel]);
                    description = ExplainSbr.PatchField;
                    break;
                case "Envelope Data":
                    value = NodeValue.Integer(mark.End - mark.Start, "bits");
                    description = ExplainSbr.EnvelopeData;
                    break;
                case "Noise Floor Data":
                    value = NodeValue.Integer(mark.End - mark.Start, "bits");
                    description = ExplainSbr.NoiseFloorData;
                    break;
                case "Slot-Coded Block":
                    value = data is null ? NodeValue.Integer(mark.End - mark.Start, "bits") : data.Channels[mark.Channel].Block.Count == 0 ? "absent" : $"{data.Channels[mark.Channel].Block.Count} components, {mark.End - mark.Start} bits";
                    description = ExplainSbr.SlotCodedBlock;
                    topic = Topics.SlotCodedBlock;
                    break;
                default:
                    value = data is null ? NodeValue.Integer(mark.End - mark.Start, "bits") : data.Channels[Math.Min(mark.Channel, data.Channels.Length - 1)].ExtendedBytes is var bytes && bytes <= 0 ? "absent" : $"{bytes} bytes";
                    description = ExplainSbr.ExtendedData;
                    break;
            }

            bool isShared = data?.Coupled == true && mark.Name is "Inverse Filtering" or "Frame Field" or "Patch Field";
            string label = !framing.IsMono && PerChannel(mark.Name) && !isShared ? $"{mark.Name} {mark.Channel + 1}" : mark.Name;
            dataNode.Add(Node.FromBits(label, mapped, mark.Start, mark.End, value, NodeKind.Detail, description, topic));
        }

        if (data is not null && end < segment.Length * 8)
        {
            element.Add(Node.FromBits("Padding", mapped, end, segment.Length * 8, NodeValue.Integer((segment.Length * 8) - end, "bits"), NodeKind.Detail, ExplainSbr.Padding));
        }
    }

    private static bool PerChannel(string name) => name is "SBR Grid" or "Inverse Filtering" or "Frame Field" or "Patch Field" or "Envelope Data" or "Noise Floor Data" or "Slot-Coded Block" or "Extended Data";

    private static NodeValue? GridText(SbrData? data, SbrMark mark)
    {
        if (data is null || data.Channels.Length <= mark.Channel)
        {
            return null;
        }

        SbrGrid grid = data.Channels[mark.Channel].Grid;
        string classes = SbrCategories.FrameClasses[(int)grid.Class].Name;
        return $"{classes}, {(grid.Envelopes == 1 ? "1 envelope" : $"{grid.Envelopes} envelopes")}, borders {string.Join(' ', grid.Borders.Select(b => Number(2 * b)))} (QMF slots), pointer {grid.Pointer}";
    }

    private static Node HeaderNode(SbrHeader h, int position, in SbrFraming framing, FieldMaker field, MappedBytes mapped)
    {
        int at = position;
        var children = new List<Node>();
        void Add(string name, int width, NodeValue value, string description, string? topic = null)
        {
            children.Add(field(name, at, at + width, value, description, topic));
            at += width;
        }

        Add("Header Field 1", 2, NodeValue.Integer(h.Field1), ExplainSbr.HeaderField1);
        Add("Amplitude Resolution", 1, h.AmplitudeResolution == 0 ? "1.5 dB" : "3 dB", ExplainSbr.AmplitudeResolution, Topics.Sbr);
        Add("Start Frequency", 4, NodeValue.Integer(h.StartFrequency), ExplainSbr.StartFrequency, Topics.ReplicatedBands);
        Add("Stop Frequency", 4, NodeValue.Integer(h.StopFrequency), ExplainSbr.StopFrequency, Topics.ReplicatedBands);
        Add("Crossover Band", 3, NodeValue.Integer(h.CrossoverBand), ExplainSbr.CrossoverBand, Topics.ReplicatedBands);
        Add("Reserved Bits", 2, NodeValue.Integer(h.Reserved), ExplainSbr.ReservedBits);
        Add("HasPatchField", 1, NodeValue.Boolean(h.HasPatchField), ExplainSbr.HasPatchField);
        Add("HasHeaderExtra1", 1, NodeValue.Boolean(h.HasExtra1), ExplainSbr.HasHeaderExtra1);
        Add("HasHeaderExtra2", 1, NodeValue.Boolean(h.HasExtra2), ExplainSbr.HasHeaderExtra2);
        if (framing.IsMono)
        {
            Add("Pseudo-Stereo Width", 2, NodeValue.Integer(h.PseudoStereoWidth), ExplainSbr.PseudoStereoWidth, Topics.PseudoStereo);
        }

        if (h.HasExtra1)
        {
            Add("Frequency Scale", 2, NodeValue.Integer(h.FrequencyScale), ExplainSbr.FrequencyScale, Topics.ReplicatedBands);
            Add("Alter Scale", 1, NodeValue.Integer(h.AlterScale), ExplainSbr.AlterScale, Topics.ReplicatedBands);
            Add("Noise Bands", 2, NodeValue.Integer(h.NoiseBandsPerOctave), ExplainSbr.NoiseBands);
        }

        if (h.HasExtra2)
        {
            Add("Limiter Bands", 2, NodeValue.Integer(h.LimiterBands), ExplainSbr.LimiterBands);
            Add("Limiter Gains", 2, NodeValue.Integer(h.LimiterGains), ExplainSbr.LimiterGains);
            Add("Interpolation Frequency", 1, NodeValue.Integer(h.InterpolationFrequency), ExplainSbr.InterpolationFrequency);
            Add("Smoothing Mode", 1, NodeValue.Integer(h.SmoothingMode), ExplainSbr.SmoothingMode);
            Add("Header Extra Bit", 1, NodeValue.Integer(h.ExtraBit), ExplainSbr.HeaderExtraBit);
        }

        Node node = Node.FromBits("SBR Header", mapped, position, at, $"start {h.StartFrequency}, stop {h.StopFrequency}, crossover {h.CrossoverBand}", NodeKind.Detail, ExplainSbr.Header, Topics.Sbr);
        foreach (Node child in children)
        {
            node.Add(child);
        }

        return node;
    }
}
