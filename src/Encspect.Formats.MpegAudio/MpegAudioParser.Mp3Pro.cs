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
            new("Inverse filtering mode 0", ExplainSbr.InverseFiltering) { Topic = Topics.Sbr },
            new("Inverse filtering mode 1", ExplainSbr.InverseFiltering) { Topic = Topics.Sbr },
            new("Inverse filtering mode 2", ExplainSbr.InverseFiltering) { Topic = Topics.Sbr },
            new("Inverse filtering mode 3", ExplainSbr.InverseFiltering) { Topic = Topics.Sbr },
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
            long start = ranges[0].Offset;
            return new Node("SBR Element", start, ranges[^1].End - start, Bytes(r.DataLength)) { Ranges = ranges, Kind = NodeKind.Detail };
        }

        return new Node("SBR Element", r.Offset, r.DataLength, Bytes(r.DataLength));
    }

    // The stream's "SBR Elements": one "SBR Element" for each frame that has one. An element starts after its frame's main data, in the bytes of earlier frames where the reservoir
    // reaches back, so it cannot be a child of its frame (a child lies within its parent); the list lies in the region, which holds them all, and builds its nodes on demand.
    private static Node? SbrElementsNode(StreamState state, Mp3ProScan scan)
    {
        var withElement = new List<int>();
        long start = long.MaxValue;
        long end = 0;
        for (int at = 0; at < scan.Records.Count; at++)
        {
            state.CheckCancellation(at);
            SbrRecord r = scan.Records[at];
            if (!r.HasElement)
            {
                continue;
            }

            withElement.Add(at);
            if (scan.Ranges.TryGetValue(at, out ByteRange[]? ranges))
            {
                start = Math.Min(start, ranges[0].Offset);
                end = Math.Max(end, ranges[^1].End);
            }
            else
            {
                start = Math.Min(start, r.Offset);
                end = Math.Max(end, r.Offset + r.DataLength);
            }
        }

        if (withElement.Count == 0)
        {
            return null;
        }

        BuildContext build = state.Build;
        int[] records = [.. withElement];
        return new Node("SBR Elements", start, end - start, NodeValue.Integer(records.Length, "elements"),
            () => new BlockedChildren([], records.Length, i => SbrElement(build, scan.Records[records[i]].Frame)!))
        {
            Description = ExplainSbr.Elements,
            Topic = Topics.Mp3Pro,
        };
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

        Node element = Node.FromBits("SBR Element", mapped, 0, totalBits, Bytes(r.DataLength), NodeKind.FrameExtension, ExplainSbr.Element, Topics.Mp3Pro);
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
            SbrReason.OtherExtension => "another extension's data",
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

        SbrHeader? inForce = r.Header >= 0 ? scan.Headers[r.Header].Header : null;
        if (header is not null && inForce is null)
        {
            return;
        }

        if (framing.HasHeader && header is not null && r.Header >= 0)
        {
            Mp3ProBands tables = scan.Headers[r.Header].Tables;
            int rate = scan.OutputRate;
            Node range = Node.FromBits("Replicated Range", mapped, position, position, null, NodeKind.Detail, ExplainSbr.ReplicatedRange, Topics.ReplicatedBands);
            range.Value = $"{Number(tables.Kx * rate / 128)} to {Number(tables.K2 * rate / 128)} Hz";
            range.Add("Start Band", range.Offset, range.Length, $"QMF band {tables.Kx}, {Number(tables.Kx * rate / 128)} Hz", ExplainSbr.RangeStart);
            range.Add("Stop Band", range.Offset, range.Length, $"QMF band {tables.K2}, {Number(tables.K2 * rate / 128)} Hz", ExplainSbr.RangeStop);
            element.Add(range);
        }

        if (inForce is null || (r.Flags & SbrFlags.Readable) == 0 && r.Fault == SbrFault.None && r.FindingReason is SbrReason.BeforeHeader or SbrReason.UnderFailedTables)
        {
            return;
        }

        Mp3ProBands used = scan.Headers[r.Header].Tables;
        var trace = new SbrTrace();
        SbrData? data = Mp3ProElement.ReadChannelData(segment, position, framing.IsMono, used, inForce, out _, trace);
        int limit = segment.Length * 8;
        int end = Math.Min(limit, data is null ? (trace.Marks.Count > 0 ? trace.Marks[^1].End : position) : position + data.BitsRead);
        Node dataNode = Node.FromBits("SBR Data", mapped, position, end, NodeValue.Integer(end - position, "bits"), NodeKind.Detail, ExplainSbr.Data, Topics.Sbr);
        element.Add(dataNode);
        foreach (SbrMark mark in trace.Marks)
        {
            if (mark.Start >= limit)
            {
                break;
            }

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
                    value = data is null ? NodeValue.Integer(mark.End - mark.Start, "bits") : data.Channels[mark.Channel].Block.Count == 0 ? "absent" : $"{data.Channels[mark.Channel].Block.Count} components, {Counts.Number(mark.End - mark.Start)} bits";
                    description = ExplainSbr.SlotCodedBlock;
                    topic = Topics.SlotCodedBlock;
                    break;
                default:
                    value = data is null ? NodeValue.Integer(mark.End - mark.Start, "bits") : data.Channels[Math.Min(mark.Channel, data.Channels.Length - 1)].ExtendedBytes is var bytes && bytes <= 0 ? "absent" : NodeValue.Integer(bytes, "bytes", "byte");
                    description = ExplainSbr.ExtendedData;
                    break;
            }

            bool isShared = data?.Coupled == true && mark.Name is "Inverse Filtering" or "Frame Field" or "Patch Field";
            string label = !framing.IsMono && PerChannel(mark.Name) && !isShared ? $"{mark.Name} {mark.Channel + 1}" : mark.Name;
            dataNode.Add(Node.FromBits(label, mapped, mark.Start, Math.Min(mark.End, limit), value, NodeKind.Detail, description, topic));
        }

        if (data is not null && end < limit)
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
        Add("bs_amp_res", 1, h.AmplitudeResolution == 0 ? "0 (1.5 dB)" : "1 (3 dB)", ExplainSbr.AmplitudeResolution, Topics.Sbr);
        Add("bs_start_freq", 4, NodeValue.Integer(h.StartFrequency), ExplainSbr.StartFrequency, Topics.ReplicatedBands);
        Add("bs_stop_freq", 4, NodeValue.Integer(h.StopFrequency), ExplainSbr.StopFrequency, Topics.ReplicatedBands);
        Add("bs_xover_band", 3, NodeValue.Integer(h.CrossoverBand), ExplainSbr.CrossoverBand, Topics.ReplicatedBands);
        Add("bs_reserved", 2, NodeValue.Integer(h.Reserved), ExplainSbr.ReservedBits);
        Add("HasPatchField", 1, NodeValue.Boolean(h.HasPatchField), ExplainSbr.HasPatchField);
        Add("HasHeaderExtra1", 1, NodeValue.Boolean(h.HasExtra1), ExplainSbr.HasHeaderExtra1);
        Add("HasHeaderExtra2", 1, NodeValue.Boolean(h.HasExtra2), ExplainSbr.HasHeaderExtra2);
        if (framing.IsMono)
        {
            Add("Pseudo-Stereo Width", 2, NodeValue.Integer(h.PseudoStereoWidth), ExplainSbr.PseudoStereoWidth, Topics.PseudoStereo);
        }

        if (h.HasExtra1)
        {
            Add("bs_freq_scale", 2, NodeValue.Integer(h.FrequencyScale), ExplainSbr.FrequencyScale, Topics.ReplicatedBands);
            Add("bs_alter_scale", 1, NodeValue.Integer(h.AlterScale), ExplainSbr.AlterScale, Topics.ReplicatedBands);
            Add("bs_noise_bands", 2, NodeValue.Integer(h.NoiseBandsPerOctave), ExplainSbr.NoiseBands);
        }

        if (h.HasExtra2)
        {
            Add("bs_limiter_bands", 2, NodeValue.Integer(h.LimiterBands), ExplainSbr.LimiterBands);
            Add("bs_limiter_gains", 2, NodeValue.Integer(h.LimiterGains), ExplainSbr.LimiterGains);
            Add("bs_interpol_freq", 1, NodeValue.Integer(h.InterpolationFrequency), ExplainSbr.InterpolationFrequency);
            Add("bs_smoothing_mode", 1, NodeValue.Integer(h.SmoothingMode), ExplainSbr.SmoothingMode);
            Add("Header Extra Bit", 1, NodeValue.Integer(h.ExtraBit), ExplainSbr.HeaderExtraBit);
        }

        Node node = Node.FromBits("SBR Header", mapped, position, at, $"start {h.StartFrequency}, stop {h.StopFrequency}, crossover {h.CrossoverBand}", NodeKind.Detail, ExplainSbr.Header, Topics.Sbr);
        foreach (Node child in children)
        {
            node.Add(child);
        }

        return node;
    }

    private static string FaultText(SbrFault fault) => fault switch
    {
        SbrFault.Overrun => "data that ends past the element",
        SbrFault.Grid => "a time grid outside its limits (borders, envelope count or pointer)",
        SbrFault.TooManyValues => "more than 192 envelope values",
        SbrFault.BlockRange => "a slot-coded block with a range code of 0",
        SbrFault.ExtendedData => "extended data that runs past the element",
        SbrFault.Length => "bits that do not end at the element's length",
        SbrFault.Header => "a header that runs past the element",
        SbrFault.Huffman => "a codeword that no table holds",
        _ => "data it cannot read",
    };

    // The findings of an mp3PRO stream, one per code with a count and the first frame (the MPEG parser's per-frame findings); flush frames raise none.
    private static void ReportSbr(StreamState state, Mp3ProScan scan)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        if (scan.IsGated && scan.JudgedFrame >= 0)
        {
            state.Findings.AddNow(Severity.Info, "mpeg-audio.mp3pro-decoded-as-core",
                "The stream carries verified mp3PRO elements, but the first frame whose element lies inside the stream has none that a decoder applies, so MusicMatch Jukebox 10 and the players that behave like it play the MP3 core alone, at the core's sample rate, where other players differ; the analysis decodes it the same way.",
                FindingNode(frames[scan.JudgedFrame]));
        }

        if (scan.ChannelsChangedAt >= 0 && !scan.HasPseudoStereoLatch)
        {
            state.Findings.AddNow(Severity.Info, "mpeg-audio.mp3pro-channels-changed",
                $"The core's channel mode changes at {state.Findings.At(frames[scan.ChannelsChangedAt].Offset)}, where a mono stream turns stereo and an mp3PRO decoder would change its channel count in mid-stream. The decoding keeps the one channel of the first frame and mixes the stereo frames down.",
                FindingNode(frames[scan.ChannelsChangedAt]));
        }

        for (int at = 0; at < scan.Records.Count; at++)
        {
            state.CheckCancellation(at);
            SbrRecord r = scan.Records[at];
            if (r.FindingReason == SbrReason.FlushFrame)
            {
                continue;
            }

            Entry frame = frames[r.Frame];
            long where = r.HasElement ? r.Offset : frame.Offset;
            if (r.FindingReason == SbrReason.NoElement && !scan.IsGated)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-element-missing", FindingNode(frame), count =>
                    $"{Frames(count, "has", "have")} no mp3PRO element after band replication started, the first at {state.Findings.At(frame.Offset)}; {(count == 1 ? "it is" : "they are")} lost.");
            }

            if (!r.HasElement)
            {
                continue;
            }

            SbrRecord record = r;
            int index = at;
            Node Node() => SbrFindingNode(scan, index, frame);
            if ((r.Flags & SbrFlags.CrcFailed) != 0)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-crc-mismatch", Node(), count =>
                    $"{Frames(count, "has", "have")} an mp3PRO element whose 7-bit CRC differs from the one computed over its first bits, the first at {state.Findings.At(where)}; an element without a header is decoded as read and left out of the measurements, and one with a header is not applied: the frames wait for the next header.");
            }

            if (r.FindingReason == SbrReason.ReadFailed)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-data-invalid", Node(), count =>
                    $"{Frames(count, "has", "have")} an mp3PRO element with {FaultText(record.Fault)}, the first at {state.Findings.At(where)}; {(count == 1 ? "the frame is" : "the frames are")} lost.");
            }

            if ((r.Flags & SbrFlags.ContinuityMismatch) != 0)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-continuity-mismatch", Node(), count =>
                    $"{Frames(count, "has", "have")} a continuity bit that differs from the stored one, the first at {state.Findings.At(where)}; {(count == 1 ? "it is" : "they are")} decoded as read.");
            }

            if ((r.Flags & SbrFlags.ContinuityClear) != 0 && r.FindingReason != SbrReason.FlushFrame)
            {
                state.Findings.Add(Severity.Info, "mpeg-audio.mp3pro-continuity-bit-clear", Node(), count =>
                    $"{Frames(count, "has", "have")} an mp3PRO element with a continuity bit of 0 outside the last frames of the stream, the first at {state.Findings.At(where)}; {(count == 1 ? "it is" : "they are")} decoded as read.");
            }

            switch (r.FindingReason)
            {
                case SbrReason.HeaderField1:
                    state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-header-rejected", Node(), count =>
                        $"{Frames(count, "has", "have")} an mp3PRO header whose field 1 differs from the stored header's (only 0 is accepted), the first at {state.Findings.At(where)}; the frame is lost and the stored header stays.");
                    break;
                case SbrReason.TablesNotBuilt:
                    state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-header-invalid", Node(), count =>
                        $"{Frames(count, "has", "have")} an mp3PRO header whose band tables cannot be built ({scan.FirstTableError}), the first at {state.Findings.At(where)}; the frame is lost and the frames up to the next accepted header are decoded without band replication.");
                    break;
                case SbrReason.Range or SbrReason.SecondChannelFailed:
                    state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-envelope-out-of-range", Node(), count =>
                        $"{Frames(count, "has", "have")} a summed envelope level outside the range of 0 to {Counts.Number(scan.Headers.Count > 0 && scan.Headers[Math.Max(0, (int)record.Header)].Header.AmplitudeResolution == 0 ? 70 : 35)} steps, the first at {state.Findings.At(where)}; {(count == 1 ? "the frame is" : "the frames are")} lost.");
                    break;
                case SbrReason.ElementType:
                    state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-element-type-changed", Node(), count =>
                        $"{Frames(count, "has", "have")} an element of the other channel type than the stored header's without a header of its own, the first at {state.Findings.At(where)}; {(count == 1 ? "the frame is" : "the frames are")} lost.");
                    break;
                case SbrReason.BeforeHeader when !scan.IsGated:
                    state.Findings.Add(Severity.Info, "mpeg-audio.mp3pro-before-header", Node(), count =>
                        $"{Frames(count, "has", "have")} an mp3PRO element with no accepted header in force (none yet, or the last one failed its CRC), which decoders cannot apply, the first at {state.Findings.At(where)}; their output is the core upsampled, left out of the measurements.");
                    break;
            }

            if ((r.Flags & SbrFlags.BorderMismatch) != 0)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-border-mismatch", Node(), count =>
                    $"{Frames(count, "has", "have")} a first envelope that starts at another time slot than where the previous frame ended, the first at {state.Findings.At(where)}. Where that envelope is coded across time the frame is lost; where it is coded across frequency it is stretched to the previous border and its levels raised, or, if it ends at or before that border, decoded as read.");
            }

            if ((r.Flags & SbrFlags.Overlaps) != 0)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.mp3pro-element-overlaps-main-data", Node(), count =>
                    $"{Frames(count, "has", "have")} an mp3PRO element that runs into the next frame's main data, the first at {state.Findings.At(where)}.");
            }

            if ((r.Flags & SbrFlags.ReservedBits) != 0)
            {
                state.Findings.Add(Severity.Info, "mpeg-audio.mp3pro-reserved-bits", Node(), count =>
                    $"{Frames(count, "has", "have")} an mp3PRO header whose reserved bits are not 0, the first at {state.Findings.At(where)}.");
            }
        }
    }

    // Whether the scan of an mp3PRO stream decided the frame is lost (docs/design/mp3pro.md, "What is withheld"): its samples are lost ones in the report.
    private static bool IsSbrLost(Mp3ProScan? pro, int frame) =>
        pro is { IsMp3Pro: true } && pro.FindRecord(frame) is >= 0 and int record && pro.Records[record].Decision == SbrDecision.Lost;

    // The scan of a region's evidence-passing mp3PRO stream, or null.
    private static Mp3ProScan? SbrOf(RegionState region) =>
        region.Ancillary?.Streams.Select(s => s.Pro).FirstOrDefault(p => p is { HasEvidence: true });

    private static Node AddSbrCategories(Node parent, string name, int[] counts, Category[] categories, string description, string topic, string unit, long start, long length, int skip = 0)
    {
        long total = counts.Sum();
        Node node = parent.Add(name, start, length, NodeValue.Integer(total, unit, unit), description, topic);
        for (int i = 0; i < categories.Length; i++)
        {
            if (counts[i + skip] > 0)
            {
                node.Add(categories[i].Name, start, length, Share($"{Number(counts[i + skip])}", counts[i + skip], total), categories[i].Description);
            }
        }

        return node;
    }

    private static void AddPatches(Node range, string name, Mp3ProBands bands, long start, long length)
    {
        Node patches = range.Add(name, start, length, NodeValue.Integer(bands.Patches.Length, "patches", "patch"), ExplainSbr.StatPatches, Topics.ReplicatedBands);
        for (int i = 0; i < bands.Patches.Length; i++)
        {
            (int source, int count) = bands.Patches[i];
            Node patch = patches.Add($"Patch {i + 1}", start, length, NodeValue.Integer(count, "bands", "band"), ExplainSbr.StatPatch);
            patch.Add("Source QMF Band", start, length, NodeValue.Integer(source, "QMF band", "QMF band"), ExplainSbr.StatPatchSource);
        }
    }

    // The "SBR" statistics of a region (docs/design/mp3pro.md, "Per stream").
    private static void AddSbrStatistics(Node statistics, RegionState region, Mp3ProScan scan, long start, long length, long ticks, long bits)
    {
        SbrTally t = scan.Tally;
        Node sbr = statistics.Add("SBR", start, length, $"{FramesText(t.Elements)}", ExplainSbr.StatSbr, Topics.Mp3Pro);
        region.Nodes.Sbr = sbr;
        sbr.Add("SBR Frames", start, length, NodeValue.Integer(t.Elements, "frames", "frame"), ExplainSbr.StatFrames);
        sbr.Add("SBR Headers", start, length, NodeValue.Integer(t.Headers, "headers", "header"), ExplainSbr.StatHeaders);
        if (t.Unread > 0)
        {
            sbr.Add("Unread SBR Data", start, length, NodeValue.Integer(t.Unread, "elements", "element"), ExplainSbr.StatUnread);
        }

        if (t.CrcStored > 0)
        {
            sbr.Add("Verified SBR Checksums", start, length, NodeValue.Integer(t.CrcStored - t.CrcFailed, "elements", "element"), ExplainSbr.StatChecksums, Topics.Crc);
            if (t.CrcFailed > 0)
            {
                sbr.Add("Failed SBR Checksums", start, length, NodeValue.Integer(t.CrcFailed, "elements", "element"), ExplainSbr.StatChecksumsFailed, Topics.Crc);
            }
        }

        if (t.FlushFrames > 0)
        {
            sbr.Add("Flush Frames", start, length, NodeValue.Integer(t.FlushFrames, "frames", "frame"), ExplainSbr.StatFlush);
        }

        if (ticks > 0 && t.ElementBytes > 0)
        {
            long rate = RoundHalfEven((Int128)t.ElementBytes * 8 * Clock, ticks);
            sbr.Add("SBR Data Rate", start, length, $"{Number(rate)} bit/s ({TenthsText(RoundHalfEven((Int128)t.ElementBytes * 8 * 1000, Math.Max(1, bits)))}% of the stream's bits)", ExplainSbr.StatDataRate);
        }

        if (t.Sizes.Count > 0)
        {
            Node size = sbr.Add("SBR Data Size", start, length, null, ExplainSbr.StatDataSize);
            size.Add("Smallest", start, length, NodeValue.Integer(t.Sizes.Keys.Min(), "bytes"), ExplainSbr.StatDataSize);
            size.Add("Most Common", start, length, NodeValue.Integer(t.Sizes.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key, "bytes"), ExplainSbr.StatDataSize);
            size.Add("Largest", start, length, NodeValue.Integer(t.Sizes.Keys.Max(), "bytes"), ExplainSbr.StatDataSize);
            region.Nodes.SbrDataSize = size;
        }

        sbr.Add("Core Sample Rate", start, length, NodeValue.Integer(scan.OutputRate / 2, "Hz"), ExplainSbr.StatCoreRate);
        if (scan.Headers.Count > 0)
        {
            SbrHeader h = scan.Headers[0].Header;
            Mp3ProBands b = scan.Headers[0].Tables;
            int rate = scan.OutputRate;
            sbr.Add("Start Frequency", start, length, $"{h.StartFrequency} (QMF band {b.Kx}, {Number(b.Kx * rate / 128)} Hz)", ExplainSbr.StatStart);
            sbr.Add("Stop Frequency", start, length, $"{h.StopFrequency} (QMF band {b.K2}, {Number(b.K2 * rate / 128)} Hz)", ExplainSbr.StatStop);
            sbr.Add("Crossover Band", start, length, NodeValue.Integer(h.CrossoverBand), ExplainSbr.StatCrossover);
            sbr.Add("Amplitude Resolution", start, length, h.AmplitudeResolution == 0 ? "1.5 dB" : "3 dB", ExplainSbr.StatAmplitude);
            Node range = sbr.Add("Replicated Range", start, length, $"{Number(b.Kx * rate / 128)} to {Number(b.K2 * rate / 128)} Hz", ExplainSbr.StatRange, Topics.ReplicatedBands);
            region.Nodes.SbrRange = range;
            AddPatches(range, "Patches", b, start, length);
            if (scan.UsesPatchField && Mp3ProBands.Build(h, rate, 1, out _) is { } alternate)
            {
                AddPatches(range, "Patches with Patch Field", alternate, start, length);
            }
            sbr.Add("HasHeaderChanges", start, length, NodeValue.Boolean(scan.Headers.Any(x => !x.Header.SameTables(h))), ExplainSbr.StatHeaderChanges);
        }

        int channelsCount = t.FrameClasses.Sum();
        if (channelsCount > 0)
        {
            region.Nodes.SbrFrameClasses = AddSbrCategories(sbr, "SBR Frame Classes", t.FrameClasses, SbrCategories.FrameClasses, ExplainSbr.StatFrameClasses, Topics.Sbr, "SBR channel", start, length);
            region.Nodes.SbrEnvelopes = AddSbrCategories(sbr, "SBR Envelopes", t.EnvelopeCounts, SbrCategories.Envelopes, ExplainSbr.StatEnvelopes, Topics.Sbr, "SBR channel", start, length, 1);
            region.Nodes.SbrInverseFiltering = AddSbrCategories(sbr, "SBR Inverse Filtering", t.InverseFiltering, SbrCategories.InverseFiltering, ExplainSbr.StatInverseFiltering, Topics.Sbr, "SBR channel", start, length);
            region.Nodes.SbrBlocks = AddSbrCategories(sbr, "Slot-Coded Blocks", [t.Blocks, channelsCount - t.Blocks], SbrCategories.Blocks, ExplainSbr.StatBlocks, Topics.SlotCodedBlock, "SBR channel", start, length);
            if (t.StereoElements > 0)
            {
                region.Nodes.SbrCoupling = AddSbrCategories(sbr, "SBR Coupling", [t.CoupledElements, t.StereoElements - t.CoupledElements], SbrCategories.Coupling, ExplainSbr.StatCoupling, Topics.Sbr, "SBR frame", start, length);
            }

            if (t.EnvelopesTotal > 0)
            {
                region.Nodes.SbrDelta = sbr.Add("SBR Delta Coding", start, length,
                    Share($"{Number(t.EnvelopesTimeCoded)} of {Number(t.EnvelopesTotal)} envelope{(t.EnvelopesTotal == 1 ? string.Empty : "s")}", t.EnvelopesTimeCoded, t.EnvelopesTotal), ExplainSbr.StatDelta, Topics.Sbr);
            }

            if (t.PseudoOn + t.PseudoOff > 0)
            {
                Node pseudo = sbr.Add("Pseudo-Stereo", start, length, t.PseudoOn > 0 ? "on" : "off", ExplainSbr.StatPseudoStereo, Topics.PseudoStereo);
                region.Nodes.SbrPseudoStereo = pseudo;
                foreach ((int width, int count) in t.Widths)
                {
                    pseudo.Add($"Width {width}", start, length, FramesText(count), ExplainSbr.StatPseudoStereo);
                }
            }
        }

        Node decisions = sbr.Add("SBR Decisions", start, length, FramesText(scan.Records.Count), ExplainSbr.StatDecisions, Topics.Mp3Pro);
        region.Nodes.SbrDecisions = decisions;
        for (int i = 0; i < SbrCategories.Decisions.Length; i++)
        {
            int count = t.Decisions[i + 1];
            if (count > 0)
            {
                decisions.Add(SbrCategories.Decisions[i].Name, start, length, Share(FramesText(count), count, scan.Records.Count), SbrCategories.Decisions[i].Description);
            }
        }

        if (scan.IsMp3Pro)
        {
            sbr.Add("SBR Delay", start, length, NodeValue.Integer(962, "samples"), ExplainSbr.StatDelay);
        }
    }

    // The SBR series of a stream: one unit per audio frame, filled in the Series pass from the scan's records.
    private sealed class SbrSeriesSet
    {
        private readonly Mp3ProScan _scan;
        private readonly CategorySeriesBuilder _decisions = new("SBR Decisions", SbrCategories.Decisions, "frame", 1);
        private readonly CategorySeriesBuilder _classes = new("SBR Frame Classes", SbrCategories.FrameClasses, "SBR channel");
        private readonly CategorySeriesBuilder _envelopes = new("SBR Envelopes", SbrCategories.Envelopes, "SBR channel");
        private readonly CategorySeriesBuilder _inverse = new("SBR Inverse Filtering", SbrCategories.InverseFiltering, "SBR channel");
        private readonly CategorySeriesBuilder _blocks = new("Slot-Coded Blocks", SbrCategories.Blocks, "SBR channel");
        private readonly CategorySeriesBuilder _coupling = new("SBR Coupling", SbrCategories.Coupling, "frame", 1);
        private readonly Numeric _size;
        private readonly Numeric _crossover;
        private readonly Numeric _upper;
        private readonly Numeric _delta;
        private readonly Numeric _width;
        private int _next;
        private int _unit;
        private bool _hasData;

        public SbrSeriesSet(Mp3ProScan scan, double[] offsets, int count)
        {
            _scan = scan;
            _size = new Numeric(count, offsets);
            _crossover = new Numeric(count, offsets, keepSeconds: false);
            _upper = new Numeric(count, offsets, keepSeconds: false);
            _delta = new Numeric(count, offsets);
            _width = new Numeric(count, offsets, keepSeconds: false);
        }

        public void Add(int frame, int second)
        {
            while (_next < _scan.Records.Count && _scan.Records[_next].Frame < frame)
            {
                _next++;
            }

            if (_next >= _scan.Records.Count || _scan.Records[_next].Frame != frame)
            {
                AddNone(second);
                return;
            }

            SbrRecord r = _scan.Records[_next];
            _decisions.Add(SbrCategories.DecisionCode(r.Decision));
            _hasData = true;
            if (!SbrFigures.Has(r.Figures))
            {
                _classes.Add([]);
                _envelopes.Add([]);
                _inverse.Add([]);
                _blocks.Add([]);
                _coupling.Add(CategorySeries.None);
                _delta.Add(_unit, second, null, 0);
            }
            else
            {
                int channels = SbrFigures.Channels(r.Figures);
                Span<byte> codes = stackalloc byte[2];
                for (int c = 0; c < channels; c++)
                {
                    codes[c] = (byte)SbrFigures.FrameClass(r.Figures, c);
                }

                _classes.Add(codes[..channels]);
                for (int c = 0; c < channels; c++)
                {
                    codes[c] = (byte)(SbrFigures.Envelopes(r.Figures, c) - 1);
                }

                _envelopes.Add(codes[..channels]);
                for (int c = 0; c < channels; c++)
                {
                    codes[c] = (byte)SbrFigures.InverseFiltering(r.Figures, c);
                }

                _inverse.Add(codes[..channels]);
                for (int c = 0; c < channels; c++)
                {
                    codes[c] = SbrFigures.HasBlock(r.Figures, c) ? (byte)0 : (byte)1;
                }

                _blocks.Add(codes[..channels]);
                _coupling.Add(channels == 2 ? (SbrFigures.IsCoupled(r.Figures) ? (byte)0 : (byte)1) : CategorySeries.None);
                int total = SbrFigures.TotalEnvelopes(r.Figures);
                _delta.Add(_unit, second, total > 0 ? ShareTenths(SbrFigures.TimeCoded(r.Figures), total) / 10.0 : null, 0);
            }

            _size.Add(_unit, second, r.HasElement ? r.DataLength : null, 0);
            if (r.Header >= 0)
            {
                Mp3ProBands tables = _scan.Headers[r.Header].Tables;
                _crossover.Add(_unit, second, tables.Kx * _scan.OutputRate / 128, 0);
                _upper.Add(_unit, second, tables.K2 * _scan.OutputRate / 128, 0);
                _width.Add(_unit, second, r.IsMono ? _scan.Headers[r.Header].Header.PseudoStereoWidth : null, 0);
            }
            else
            {
                _crossover.Add(_unit, second, null, 0);
                _upper.Add(_unit, second, null, 0);
                _width.Add(_unit, second, null, 0);
            }

            _unit++;
        }

        private void AddNone(int second)
        {
            _decisions.Add(CategorySeries.None);
            _classes.Add([]);
            _envelopes.Add([]);
            _inverse.Add([]);
            _blocks.Add([]);
            _coupling.Add(CategorySeries.None);
            foreach (Numeric n in (Numeric[])[_size, _crossover, _upper, _delta, _width])
            {
                n.Add(_unit, second, null, 0);
            }

            _unit++;
        }

        public void Build(ReadOnlyMemory<double> x, Series bitrate, TimeIndex time, double[] secondStarts, List<Series> series, List<CategorySeries> categories, Func<Func<RegionState, Node?>, Node?> anchor)
        {
            if (!_hasData)
            {
                return;
            }

            categories.Add(_decisions.Build(x, bitrate, anchor(r => r.Nodes.SbrDecisions), ExplainSbr.DecisionsSeries, Topics.Mp3Pro, time));
            categories.Add(_classes.Build(x, bitrate, anchor(r => r.Nodes.SbrFrameClasses), ExplainSbr.FrameClassesSeries, Topics.Sbr, time));
            categories.Add(_envelopes.Build(x, bitrate, anchor(r => r.Nodes.SbrEnvelopes), ExplainSbr.EnvelopesSeries, Topics.Sbr, time));
            categories.Add(_inverse.Build(x, bitrate, anchor(r => r.Nodes.SbrInverseFiltering), ExplainSbr.InverseFilteringSeries, Topics.Sbr, time));
            categories.Add(_blocks.Build(x, bitrate, anchor(r => r.Nodes.SbrBlocks), ExplainSbr.BlocksSeries, Topics.SlotCodedBlock, time));
            if (_scan.Tally.StereoElements > 0)
            {
                categories.Add(_coupling.Build(x, bitrate, anchor(r => r.Nodes.SbrCoupling), ExplainSbr.CouplingSeries, Topics.Sbr, time));
            }

            Node? sbr = anchor(r => r.Nodes.Sbr);
            if (_size.Count > 0)
            {
                series.Add(_size.PerFrame("SBR Data Size", "bytes", ExplainSbr.DataSizeSeries, GraphConcept.BitDistribution, "SBR Data Size", anchor(r => r.Nodes.SbrDataSize) ?? sbr, _size.X));
                series.Add(_size.PerSecond("SBR Data Size Over Time", "bytes", ExplainSbr.DataSizeSeries, GraphConcept.BitDistribution, "SBR Data Size", secondStarts, anchor(r => r.Nodes.SbrDataSize) ?? sbr, share: false));
            }

            if (_crossover.Count > 0)
            {
                series.Add(_crossover.PerFrame(SeriesQuantities.SbrCrossover, "Hz", ExplainSbr.CrossoverSeries, GraphConcept.CodedBandwidth, SeriesQuantities.SbrCrossover, anchor(r => r.Nodes.SbrRange) ?? sbr, _crossover.X));
                series.Add(_upper.PerFrame("SBR Upper Edge", "Hz", ExplainSbr.UpperEdgeSeries, GraphConcept.CodedBandwidth, "SBR Upper Edge", anchor(r => r.Nodes.SbrRange) ?? sbr, _upper.X));
            }

            if (_delta.Count > 0)
            {
                series.Add(_delta.PerFrame("SBR Delta Coding", "%", ExplainSbr.DeltaSeries, GraphConcept.None, "SBR Delta Coding", anchor(r => r.Nodes.SbrDelta) ?? sbr, _delta.X, ValueRange.Between(0, 100)));
            }

            if (_width.Count > 0)
            {
                series.Add(_width.PerFrame("Pseudo-Stereo Width", "steps", ExplainSbr.PseudoStereoSeries, GraphConcept.StereoCoding, "Pseudo-Stereo Width", anchor(r => r.Nodes.SbrPseudoStereo) ?? sbr, _width.X, ValueRange.Between(0, 3)));
            }
        }
    }
}
