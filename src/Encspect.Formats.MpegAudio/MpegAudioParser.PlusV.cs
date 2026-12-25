using System.Globalization;
using Encspect.Core;
using Encspect.Formats.MpegAudio.PlusV;

namespace Encspect.Formats.MpegAudio;

// What an MP3+V stream reports (docs/design/mp3v.md, "Parser"): the "PlusV Frame" nodes, the "PlusV" statistics, the findings and the
// series. The scans are those of the ancillary pass (PlusVScan); a stream without the evidence gets none of this.
public sealed partial class MpegAudioParser
{
    private static class PlusVCategories
    {
        public static readonly Category[] Presence =
        [
            new("With PlusV data", ExplainPlusV.WithData) { Topic = Topics.Mp3V },
            new("Without PlusV data", ExplainPlusV.WithoutData) { Topic = Topics.Mp3V },
        ];

        public static readonly Category[] Decisions =
        [
            new("Decoded", ExplainPlusV.Decoded) { Topic = Topics.Mp3V },
            new("Off", ExplainPlusV.Off) { Topic = Topics.Mp3V },
        ];

        public static readonly Category[] Durations =
        [
            new("576 samples", ExplainPlusV.Long576) { Topic = Topics.Mp3V },
            new("384 samples", ExplainPlusV.Short384) { Topic = Topics.Mp3V },
        ];

        public static readonly Category[] Fat =
        [
            new("With a fat block", ExplainPlusV.MixedFrame) { Topic = Topics.Mp3V },
            new("Lean blocks only", ExplainPlusV.LeanFrame) { Topic = Topics.Mp3V },
        ];

        public static readonly Category[] Sines =
        [
            .. Enumerable.Range(0, 5).Select(n => new Category(n == 1 ? "1 sine" : $"{n} sines", ExplainPlusV.SinesCategory) { Topic = Topics.Mp3V }),
        ];

        public static readonly Category[] Transitions =
        [
            new("Transition block", ExplainPlusV.TransitionBlock) { Topic = Topics.Mp3V },
            new("Normal block", ExplainPlusV.NormalBlock) { Topic = Topics.Mp3V },
        ];
    }

    // The frequency of sine value f at the output rate, in tenths of a hertz: (128 + f) / 512 of it (4.1.1).
    private static double SineHertz(int f, int outputRate) => RoundHalfEven((Int128)(128 + f) * outputRate * 10, 512) / 10.0;

    // The level v of a step of r dB: an amplitude of 2^((v r - 188) / 12) of a quarter of full scale (the specification's 6 dB is a factor of
    // 2), so v r - 212 sixteenths of an octave of amplitude, 20 log10(2) / 12 = 0.50171666 dB, below a full-scale sine. In tenths of a dB.
    // Below 0 for every level (v r is at most 191), so the magnitude is rounded.
    private static long LevelTenths(int v, int step) => -RoundHalfEven((Int128)(212 - v * step) * 501716659, 100000000);

    // The step of the levels (fQuant 0 to 2: the specification's 4, 2 or 1 dB, of which 6 are a factor of 2 in energy) in the dB of the levels shown.
    private static double LevelStep(int quant) => RoundHalfEven((Int128)(4 >> quant) * 501716659, 100000000) / 10.0;

    private static string LevelText(int v, int step) => (LevelTenths(v, step) / 10.0).ToString("0.0", CultureInfo.InvariantCulture);

    private static IReadOnlyList<ByteRange> PlusVRanges(PlusVScan scan, int at)
    {
        PlusVRecord r = scan.Records[at];
        return scan.Ranges.TryGetValue(at, out ByteRange[]? pieces) ? pieces : [new ByteRange(r.Offset, r.DataLength)];
    }

    // The stand-in the findings point to: equal to the "PlusV Frame" node in name, offset and length, or the frame's where it has none.
    private static Node PlusVFindingNode(PlusVScan scan, int at, in Entry frame)
    {
        PlusVRecord r = scan.Records[at];
        if (!r.HasData)
        {
            return FindingNode(frame);
        }

        IReadOnlyList<ByteRange> ranges = PlusVRanges(scan, at);
        if (ranges.Count > 1)
        {
            return new Node("PlusV Frame", ranges[0].Offset, ranges[^1].End - ranges[0].Offset, Bytes(r.DataLength)) { Ranges = ranges, Kind = NodeKind.Detail };
        }

        return new Node("PlusV Frame", r.Offset, r.DataLength, Bytes(r.DataLength));
    }

    // The stream's "PlusV Frames", one "PlusV Frame" for each frame with data, built on demand (as "SBR Elements").
    private static Node? PlusVFramesNode(StreamState state, PlusVScan scan)
    {
        var listed = new List<int>();
        long start = long.MaxValue;
        long end = 0;
        for (int at = 0; at < scan.Records.Count; at++)
        {
            state.CheckCancellation(at);
            if (!scan.Records[at].HasData)
            {
                continue;
            }

            listed.Add(at);
            IReadOnlyList<ByteRange> ranges = PlusVRanges(scan, at);
            start = Math.Min(start, ranges[0].Offset);
            end = Math.Max(end, ranges[^1].End);
        }

        if (listed.Count == 0)
        {
            return null;
        }

        BuildContext build = state.Build;
        int[] records = [.. listed];
        return new Node("PlusV Frames", start, end - start, NodeValue.Integer(records.Length, "frames", "frame"),
            () => new BlockedChildren([], records.Length, i => PlusVFrame(build, scan, records[i])))
        {
            Description = ExplainPlusV.Frames,
            Topic = Topics.Mp3V,
        };
    }

    private static Node PlusVFrame(BuildContext build, PlusVScan scan, int at)
    {
        PlusVRecord r = scan.Records[at];
        byte[] stored = build.Store.Span(r.Data, PlusVState.SnapshotBytes + r.DataLength).ToArray();
        PlusVState state = PlusVState.Read(stored);
        byte[] data = stored[PlusVState.SnapshotBytes..];
        var mapped = new MappedBytes(data, PlusVRanges(scan, at));
        int totalBits = data.Length * 8;
        Node Field(string name, int start, int end, NodeValue? value, string description) =>
            Node.FromBits(name, mapped, start, Math.Min(end, totalBits), value, NodeKind.Detail, description, Topics.Mp3V);

        Node frame = Node.FromBits("PlusV Frame", mapped, 0, totalBits, Bytes(r.DataLength), NodeKind.FrameExtension, ExplainPlusV.Frame, Topics.Mp3V);
        int offset = 0;
        var trace = new List<PlusVField>();
        for (int b = 0; offset < data.Length; b++)
        {
            trace.Clear();
            bool isFat = PlusVSyntax.StartsWithSync(data.AsSpan(offset));
            PlusVBlock block;
            bool isWhole;
            bool headerOnly = r.Reason == PlusVReason.Waiting;
            if (headerOnly)
            {
                isWhole = PlusVSyntax.ReadLeanHeader(data, data.Length, offset, out block, trace);
            }
            else
            {
                // A Fat Data Block that is not first is read on a copy of the values, to show its header.
                PlusVState copy = state;
                bool isMisplaced = isFat && b > 0;
                isWhole = PlusVSyntax.Read(data, data.Length, offset, ref isMisplaced ? ref copy : ref state, isFat, out block, trace) == PlusVFault.None && !isMisplaced;
            }

            // The values of a failed block are not shown: they are not the stream's.
            int length = isWhole ? block.Length : data.Length - offset;
            Node node = Field(isFat ? "Fat Data Block" : "Lean Data Block", offset * 8, (offset + length) * 8, Bytes(length),
                isFat ? ExplainPlusV.Fat : ExplainPlusV.Lean);
            frame.Add(node);
            AddBlockFields(node, scan, block, state, data, trace, isWhole && !headerOnly, Field);
            if (!isWhole)
            {
                break;
            }

            offset += block.Length;
        }

        Node decision = frame.Add(new Node("PlusV Decision", frame.Offset, frame.Length, PlusVDecisionText(r)) { Description = ExplainPlusV.Decision, Topic = Topics.Mp3V });
        decision.Ranges = frame.Ranges;
        return frame;
    }

    private delegate Node PlusVFieldMaker(string name, int start, int end, NodeValue? value, string description);

    private static void AddBlockFields(Node node, PlusVScan scan, in PlusVBlock block, in PlusVState state, byte[] data, List<PlusVField> trace, bool showValues, PlusVFieldMaker field)
    {
        int Value(in PlusVField f)
        {
            int value = 0;
            for (int i = f.Start; i < f.End && i < data.Length * 8; i++)
            {
                value = (value << 1) | ((data[i >> 3] >> (7 - (i & 7))) & 1);
            }

            return value;
        }

        foreach (PlusVField f in trace)
        {
            int channels = state.Channels;
            string channel = channels == 2 ? $" {f.Channel + 1}" : string.Empty;
            switch (f.Kind)
            {
                case PlusVFieldKind.Sync:
                    node.Add(field("Sync Word", f.Start, f.End, NodeValue.Hex(0xD653D6FD, 8), ExplainPlusV.Sync));
                    break;
                case PlusVFieldKind.BadLevel:
                    node.Add(field("Level Value", f.Start, f.End, NodeValue.Integer(Value(f)), ExplainPlusV.BadLevel));
                    break;
                case PlusVFieldKind.Version:
                    node.Add(field("Version", f.Start, f.End, NodeValue.Integer(Value(f)), ExplainPlusV.Version));
                    break;
                case PlusVFieldKind.Counter:
                    node.Add(field("Block Counter", f.Start, f.End, NodeValue.Integer(Value(f)), ExplainPlusV.Counter));
                    break;
                case PlusVFieldKind.Length:
                    node.Add(field("Block Length", f.Start, f.End, NodeValue.Integer(Value(f), "bytes"), ExplainPlusV.Length));
                    break;
                case PlusVFieldKind.Bands:
                    node.Add(field("Noise Bands", f.Start, f.End, NodeValue.Integer(Value(f), "bands", "band"), ExplainPlusV.Bands));
                    break;
                case PlusVFieldKind.Step:
                    node.Add(field("Level Step", f.Start, f.End, Value(f) < 3 ? NodeValue.Decimal(LevelStep(Value(f)), 1, "dB") : "reserved", ExplainPlusV.Step));
                    break;
                case PlusVFieldKind.Channels:
                    node.Add(field("Channels", f.Start, f.End, NodeValue.Integer(Value(f)), ExplainPlusV.Channels));
                    break;
                case PlusVFieldKind.Private:
                    node.Add(field("Private Bits", f.Start, f.End, NodeValue.Integer(Value(f)), ExplainPlusV.Private));
                    node.Add(field("Block Duration", f.End - 1, f.End, NodeValue.Integer((Value(f) & 1) != 0 ? 384 : 576, "samples"), ExplainPlusV.Duration));
                    break;
                case PlusVFieldKind.Transition:
                    node.Add(field("IsTransition", f.Start, f.End, NodeValue.Boolean(Value(f) == 1), ExplainPlusV.IsTransition));
                    break;
                case PlusVFieldKind.TransitionQuarter:
                    node.Add(field("Transition Quarter", f.Start, f.End, NodeValue.Integer(Value(f)), ExplainPlusV.TransitionQuarter));
                    break;
                case PlusVFieldKind.Sines:
                    int sines = Value(f);
                    node.Add(field("Active Sines", f.Start, f.End, sines == 0 ? "none" : string.Join(", ", Enumerable.Range(0, 4).Reverse().Where(s => ((sines >> s) & 1) != 0).Select(s => $"sine {s}")), ExplainPlusV.ActiveSines));
                    break;
                case PlusVFieldKind.Frequency when showValues:
                    node.Add(field($"Sine {f.Sine} Frequency", f.Start, f.End, NodeValue.Decimal(SineHertz(state.Frequency[f.Sine], scan.OutputRate), 1, "Hz"),
                        block.IsFat ? ExplainPlusV.SineFrequency : ExplainPlusV.SineFrequencyLean));
                    break;
                case PlusVFieldKind.SineLevels when showValues:
                    {
                        var levels = new List<string>();
                        for (int s = 3; s >= 0; s--)
                        {
                            if (((block.Sines >> s) & 1) != 0)
                            {
                                levels.Add($"sine {s}: {LevelText(state.Sine[(f.Channel * 4) + s], state.StepDecibels)} dB");
                            }
                        }

                        node.Add(field("Sine Levels" + channel, f.Start, f.End, string.Join(", ", levels), block.IsFat ? ExplainPlusV.SineLevels : ExplainPlusV.SineLevelsLean));
                        break;
                    }

                case PlusVFieldKind.NoiseLevels when showValues:
                    {
                        var levels = new List<string>();
                        for (int band = 0; band < state.Bands; band++)
                        {
                            int v = state.Noise[(f.Channel * 7) + band];
                            levels.Add(v == 0 ? "mute" : LevelText(v, state.StepDecibels));
                        }

                        node.Add(field("Noise Levels" + channel, f.Start, f.End, string.Join(", ", levels) + " dB", block.IsFat ? ExplainPlusV.NoiseLevels : ExplainPlusV.NoiseLevelsLean));
                        break;
                    }

                case PlusVFieldKind.Padding:
                    node.Add(field("Padding", f.Start, f.End, NodeValue.Integer(f.End - f.Start, "bits"), ExplainPlusV.Padding));
                    break;
            }
        }
    }

    private static string PlusVDecisionText(in PlusVRecord r) => r.Reason switch
    {
        PlusVReason.None => (r.Flags & PlusVFlags.FewerBlocks) != 0 ? "Decoded: fewer blocks than the frame has" : "Decoded",
        PlusVReason.NoData => "Off: no data",
        PlusVReason.DataInvalid => $"Off: data invalid, {PlusVFaultText(r.Fault)}",
        PlusVReason.ChannelsDiffer => "Off: channels differ",
        PlusVReason.OtherExtension => "Off: another extension's data",
        _ => "Off: waiting for a fat block",
    };

    private static string PlusVFaultText(PlusVFault fault) => fault switch
    {
        PlusVFault.Version => "a version other than 0",
        PlusVFault.Step => "the reserved level step 3",
        PlusVFault.Channels => "a channel count other than 1 or 2",
        PlusVFault.PrivateBit => "private bit 1 set",
        PlusVFault.Level => "a level outside the step's range",
        PlusVFault.Counter => "a block counter out of turn",
        PlusVFault.FatPlace => "a fat block that is not first",
        PlusVFault.Length => "a block length below 3",
        PlusVFault.TooShort => "a block length too short for its fields",
        PlusVFault.PastSegment => "a block that ends past the frame's ancillary bytes",
        PlusVFault.Padding => "padding that is not zero",
        PlusVFault.Missing => "a block fewer than the frame has",
        _ => "a block that does not read whole",
    };

    // The findings of an MP3+V stream, one per code with a count and the first frames.
    private static void ReportPlusV(StreamState state, PlusVScan scan)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        PlusVTally t = scan.Tally;
        Node At(int frame) => PlusVFindingNode(scan, scan.FindRecord(frame), frames[frame]);
        string Where(int frame) => state.Findings.At(frames[frame].Offset);

        if (t.Invalid > 0)
        {
            PlusVRecord first = scan.Records[scan.FirstInvalidRecord];
            Node node = PlusVFindingNode(scan, scan.FirstInvalidRecord, frames[first.Frame]);
            state.Findings.AddNow(Severity.Warning, "mpeg-audio.mp3v-data-invalid",
                $"{Frames(t.Invalid, "has", "have")} PlusV data that do not read whole, the first at {Where(first.Frame)} with {PlusVFaultText(first.Fault)}; {(t.Invalid == 1 ? "its blocks are" : "their blocks are")} not used, and the core plays alone until the next Fat Data Block.",
                node);
        }

        if (t.Missing > 0)
        {
            string waiting = t.WaitingForMissing > 0 ? $" {Counts.Of(t.WaitingForMissing, "frame waits", "frames wait")} for a Fat Data Block because of them." : string.Empty;
            state.Findings.AddNow(Severity.Warning, "mpeg-audio.mp3v-data-missing",
                $"{Frames(t.Missing, "between frames with PlusV data has", "between frames with PlusV data have")} no PlusV data, the first at {Where(scan.FirstMissingFrame)}; the core plays alone there.{waiting}",
                At(scan.FirstMissingFrame));
        }

        if (t.BeforeFirstFat > 0)
        {
            state.Findings.AddNow(Severity.Info, "mpeg-audio.mp3v-before-fat-block",
                $"The PlusV data start with lean blocks, as in a file cut from a longer one: {Counts.Of(t.BeforeFirstFat, "frame", "frames")} before the first Fat Data Block, the first at {Where(scan.FirstBeforeFatFrame)}, play the core alone.",
                At(scan.FirstBeforeFatFrame));
        }

        if (t.LateFatBlocks > 0)
        {
            state.Findings.AddNow(Severity.Info, "mpeg-audio.mp3v-fat-block-late",
                $"{Counts.Of(t.LateFatBlocks, "Fat Data Block comes", "Fat Data Blocks come")} more than 66 blocks after the one before (PlusV Specification 1.1, 7.5), the first at {Where(scan.FirstLateFrame)}; a decoder that starts there waits longer.",
                At(scan.FirstLateFrame));
        }

        if (t.ChannelMismatches > 0)
        {
            state.Findings.AddNow(Severity.Warning, "mpeg-audio.mp3v-channels-mismatch",
                $"The PlusV data declare a different channel count than the {Counts.Of(t.MismatchedChannels, "channel", "channels")} of the MP3 core ({Counts.Of(t.ChannelMismatches, "Fat Data Block", "Fat Data Blocks")}, the first at {Where(scan.FirstMismatchFrame)}), which the specification forbids (4.1.1); the stream plays the core alone.",
                At(scan.FirstMismatchFrame));
        }
    }

    private static Node AddPlusVCounts(Node parent, string name, int[] counts, Category[] categories, string description, long start, long length)
    {
        long total = counts.Sum();
        Node node = parent.Add(name, start, length, NodeValue.Integer(total, "blocks", "block"), description, Topics.Mp3V);
        for (int i = 0; i < categories.Length; i++)
        {
            if (counts[i] > 0)
            {
                node.Add(categories[i].Name, start, length, Share(Number(counts[i]), counts[i], total), categories[i].Description);
            }
        }

        return node;
    }

    private static Node AddPlusVFrameCounts(Node parent, string name, int[] counts, Category[] categories, string description, long start, long length)
    {
        long total = counts.Sum();
        Node node = parent.Add(name, start, length, NodeValue.Integer(total, "frames", "frame"), description, Topics.Mp3V);
        for (int i = 0; i < categories.Length; i++)
        {
            if (counts[i] > 0)
            {
                node.Add(categories[i].Name, start, length, Share(FramesText(counts[i]), counts[i], total), categories[i].Description);
            }
        }

        return node;
    }

    // The "PlusV" statistics of a region.
    private static void AddPlusVStatistics(Node statistics, RegionState region, PlusVScan scan, long start, long length, long ticks, long bits)
    {
        PlusVTally t = scan.Tally;
        Node node = statistics.Add("PlusV", start, length, FramesText(t.Frames), ExplainPlusV.Statistics, Topics.Mp3V);
        region.Nodes.PlusV = node;
        node.Add("PlusV Frames", start, length, NodeValue.Integer(t.Frames, "frames", "frame"), ExplainPlusV.StatFrames);
        node.Add("With PlusV data", start, length, Share(FramesText(t.Frames), t.Frames, t.Records), ExplainPlusV.WithData);
        if (t.Frames < t.Records)
        {
            node.Add("Without PlusV data", start, length, Share(FramesText(t.Records - t.Frames), t.Records - t.Frames, t.Records), ExplainPlusV.WithoutData);
        }

        node.Add("Fat Data Blocks", start, length, NodeValue.Integer(t.FatBlocks, "blocks", "block"), ExplainPlusV.StatFat);
        node.Add("Lean Data Blocks", start, length, NodeValue.Integer(t.LeanBlocks, "blocks", "block"), ExplainPlusV.StatLean);
        if (t.FatBlocks > 1)
        {
            node.Add("Longest Fat Block Distance", start, length, NodeValue.Integer(t.LongestFatDistance, "blocks", "block"), ExplainPlusV.StatDistance);
        }

        if (ticks > 0 && t.DataBytes > 0)
        {
            long rate = RoundHalfEven((Int128)t.DataBytes * 8 * Clock, ticks);
            node.Add("PlusV Data Rate", start, length, $"{Number(rate)} bit/s ({TenthsText(RoundHalfEven((Int128)t.DataBytes * 8 * 1000, Math.Max(1, bits)))}% of the stream's bits)", ExplainPlusV.StatDataRate);
        }

        if (t.Sizes.Count > 0)
        {
            Node size = node.Add("PlusV Data Size", start, length, null, ExplainPlusV.StatDataSize);
            size.Add("Smallest", start, length, NodeValue.Integer(t.Sizes.Keys.Min(), "bytes"), ExplainPlusV.StatDataSize);
            size.Add("Most Common", start, length, NodeValue.Integer(t.Sizes.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key, "bytes"), ExplainPlusV.StatDataSize);
            size.Add("Largest", start, length, NodeValue.Integer(t.Sizes.Keys.Max(), "bytes"), ExplainPlusV.StatDataSize);
            region.Nodes.PlusVDataSize = size;
        }

        node.Add("Core Sample Rate", start, length, NodeValue.Integer(scan.CoreRate, "Hz"), ExplainPlusV.StatCoreRate);
        if (t.HighestBand >= t.LowestBand)
        {
            // Band n spans (n + 8) to (n + 9) thirty-seconds of the output rate (4.1.1).
            long low = (long)scan.OutputRate * (8 + t.LowestBand) / 32;
            long high = (long)scan.OutputRate * (9 + t.HighestBand) / 32;
            region.Nodes.PlusVRange = node.Add("PlusV Range", start, length, $"{Number(low)} to {Number(high)} Hz", ExplainPlusV.StatRange);
        }

        region.Nodes.PlusVDurations = AddPlusVFrameCounts(node, "PlusV Block Durations", [t.LongFrames, t.ShortFrames], PlusVCategories.Durations, ExplainPlusV.StatDuration, start, length);
        if (t.Steps != 0)
        {
            node.Add("Level Step", start, length, string.Join(", ", Enumerable.Range(0, 3).Where(s => (t.Steps & (1 << s)) != 0).Select(s => LevelStep(s).ToString("0.0", CultureInfo.InvariantCulture) + " dB")), ExplainPlusV.StatStep);
        }

        region.Nodes.PlusVFat = AddPlusVFrameCounts(node, "PlusV Fat Blocks", [t.WithFat, t.Decoded + t.ChannelsDiffer - t.WithFat], PlusVCategories.Fat, ExplainPlusV.StatFatFrames, start, length);
        if (t.Blocks > 0)
        {
            region.Nodes.PlusVSines = AddPlusVCounts(node, "PlusV Sines", t.Sines, PlusVCategories.Sines, ExplainPlusV.StatSines, start, length);
            region.Nodes.PlusVTransitions = AddPlusVCounts(node, "PlusV Transitions", [t.Transitions, t.Blocks - t.Transitions], PlusVCategories.Transitions, ExplainPlusV.StatTransitions, start, length);
        }

        Node decisions = node.Add("PlusV Decisions", start, length, FramesText(t.Records), ExplainPlusV.StatDecisions, Topics.Mp3V);
        region.Nodes.PlusVDecisions = decisions;
        if (t.Decoded > 0)
        {
            decisions.Add("Decoded", start, length, Share(FramesText(t.Decoded), t.Decoded, t.Records), ExplainPlusV.Decoded);
        }

        int off = t.Records - t.Decoded;
        if (off > 0)
        {
            Node offNode = decisions.Add("Off", start, length, Share(FramesText(off), off, t.Records), ExplainPlusV.Off);
            if (t.NoData > 0)
            {
                offNode.Add("No data", start, length, FramesText(t.NoData), ExplainPlusV.OffNoData);
            }

            if (t.Invalid > 0)
            {
                offNode.Add("Data invalid", start, length, FramesText(t.Invalid), ExplainPlusV.OffInvalid);
            }

            if (t.ChannelsDiffer > 0)
            {
                offNode.Add("Channels differ", start, length, FramesText(t.ChannelsDiffer), ExplainPlusV.OffChannels);
            }

            if (t.Waiting > 0)
            {
                offNode.Add("Waiting for a fat block", start, length, FramesText(t.Waiting), ExplainPlusV.OffWaiting);
            }

            if (t.OtherExtension > 0)
            {
                offNode.Add("Another extension's data", start, length, FramesText(t.OtherExtension), ExplainPlusV.OffOtherExtension);
            }
        }
    }

    // The scan of a region's evidence-passing MP3+V stream, or null.
    private static PlusVScan? PlusVOf(RegionState region) =>
        region.Ancillary?.Streams.Select(s => s.PlusV).FirstOrDefault(p => p is { HasEvidence: true });

    // The PlusV series of a stream: one unit per audio frame, filled from the scan's records, and the noise levels per block.
    private sealed class PlusVSeriesSet
    {
        private readonly PlusVScan _scan;
        private readonly ByteStore _store;
        private readonly CategorySeriesBuilder _presence = new("PlusV", PlusVCategories.Presence, "frame", 1);
        private readonly CategorySeriesBuilder _decisions = new("PlusV Decisions", PlusVCategories.Decisions, "frame", 1);
        private readonly CategorySeriesBuilder _durations = new("PlusV Block Durations", PlusVCategories.Durations, "frame", 1, concept: GraphConcept.BlockSwitching);
        private readonly CategorySeriesBuilder _fat = new("PlusV Fat Blocks", PlusVCategories.Fat, "frame", 1);
        private readonly CategorySeriesBuilder _sines = new("PlusV Sines", PlusVCategories.Sines, "block", isOrdered: true);
        private readonly CategorySeriesBuilder _transitions = new("PlusV Transitions", PlusVCategories.Transitions, "block", concept: GraphConcept.BlockSwitching);
        private readonly Numeric _size;
        private readonly Numeric _crossover;
        private readonly Numeric _upper;
        private readonly List<double>[] _noiseX = [[], []];
        private readonly List<double>[] _noise = [[], []];
        private int _next;
        private int _unit;
        private bool _hasData;

        public PlusVSeriesSet(PlusVScan scan, ByteStore store, double[] offsets, int count)
        {
            (_scan, _store) = (scan, store);
            _size = new Numeric(count, offsets);
            _crossover = new Numeric(count, offsets, keepSeconds: false);
            _upper = new Numeric(count, offsets, keepSeconds: false);
        }

        public void Add(int frame, int second)
        {
            while (_next < _scan.Records.Count && _scan.Records[_next].Frame < frame)
            {
                _next++;
            }

            if (_next >= _scan.Records.Count || _scan.Records[_next].Frame != frame)
            {
                _presence.Add(CategorySeries.None);
                _decisions.Add(CategorySeries.None);
                _durations.Add(CategorySeries.None);
                _fat.Add(CategorySeries.None);
                _sines.Add([]);
                _transitions.Add([]);
                _size.Add(_unit, second, null, 0);
                _crossover.Add(_unit, second, null, 0);
                _upper.Add(_unit, second, null, 0);
                _unit++;
                return;
            }

            PlusVRecord r = _scan.Records[_next];
            _hasData = true;
            _presence.Add(r.HasData ? (byte)0 : (byte)1);
            _decisions.Add(r.IsDecoded ? (byte)0 : (byte)1);
            _size.Add(_unit, second, r.HasData ? r.DataLength : null, 0);
            double? crossover = null;
            double? upper = null;
            Span<byte> sines = stackalloc byte[3];
            Span<byte> transitions = stackalloc byte[3];
            int blocks = 0;
            if (r.IsRead)
            {
                _durations.Add((r.Flags & PlusVFlags.Short) != 0 ? (byte)1 : (byte)0);
                _fat.Add((r.Flags & PlusVFlags.Fat) != 0 ? (byte)0 : (byte)1);
                PlusVState state = PlusVState.Read(_store.Span(r.Data, PlusVState.SnapshotBytes));
                ReadOnlySpan<byte> bytes = _store.Span(r.Data, PlusVState.SnapshotBytes + r.DataLength)[PlusVState.SnapshotBytes..];
                int at = 0;
                bool[] used = new bool[7];
                for (int b = 0; b < r.Blocks; b++)
                {
                    bool isFat = b == 0 && (r.Flags & PlusVFlags.Fat) != 0;
                    if (PlusVSyntax.Read(bytes, bytes.Length, at, ref state, isFat, out PlusVBlock block) != PlusVFault.None)
                    {
                        break;
                    }

                    double x = BlockOffset(at);
                    at += block.Length;
                    sines[blocks] = (byte)System.Numerics.BitOperations.PopCount((uint)block.Sines);
                    transitions[blocks] = block.IsTransition ? (byte)0 : (byte)1;
                    blocks++;
                    for (int c = 0; c < state.Channels; c++)
                    {
                        double power = 0;
                        for (int band = 0; band < state.Bands; band++)
                        {
                            int v = state.Noise[(c * 7) + band];
                            if (v != 0)
                            {
                                used[band] = true;
                                power += DetMath.Exp((v * state.StepDecibels - 212) * (0.6931471805599453 / 6));
                            }
                        }

                        if (power > 0)
                        {
                            _noiseX[c].Add(x);
                            _noise[c].Add(Math.Floor((DetMath.Decibels(power) * 10) + 0.5) / 10.0);
                        }
                    }
                }

                // Band n spans (n + 8) to (n + 9) thirty-seconds of the output rate (4.1.1).
                if (_scan.IsHalfRate)
                {
                    crossover = _scan.OutputRate / 4;
                    upper = state.Bands > 0 ? (long)_scan.OutputRate * (8 + state.Bands) / 32 : null;
                }
                else
                {
                    int lowest = Array.IndexOf(used, true);
                    crossover = lowest >= 0 ? (long)_scan.OutputRate * (8 + lowest) / 32 : null;
                    upper = state.Bands > 0 ? (long)_scan.OutputRate * (8 + state.Bands) / 32 : null;
                }
            }
            else
            {
                _durations.Add(CategorySeries.None);
                _fat.Add(CategorySeries.None);
            }

            _sines.Add(sines[..blocks]);
            _transitions.Add(transitions[..blocks]);
            _crossover.Add(_unit, second, crossover, 0);
            _upper.Add(_unit, second, upper, 0);
            _unit++;

            double BlockOffset(int at)
            {
                long position = at;
                foreach (ByteRange range in PlusVRanges(_scan, _next))
                {
                    if (position < range.Length)
                    {
                        return range.Offset + position;
                    }

                    position -= range.Length;
                }

                return r.Offset;
            }
        }

        public void Build(ReadOnlyMemory<double> x, Series bitrate, TimeIndex time, double[] secondStarts, List<Series> series, List<CategorySeries> categories, Func<Func<RegionState, Node?>, Node?> anchor)
        {
            if (!_hasData)
            {
                return;
            }

            Node? node = anchor(r => r.Nodes.PlusV);
            categories.Add(_presence.Build(x, bitrate, node, ExplainPlusV.PresenceSeries, Topics.Mp3V, time));
            categories.Add(_decisions.Build(x, bitrate, anchor(r => r.Nodes.PlusVDecisions), ExplainPlusV.DecisionsSeries, Topics.Mp3V, time));
            categories.Add(_durations.Build(x, bitrate, anchor(r => r.Nodes.PlusVDurations), ExplainPlusV.DurationsSeries, Topics.Mp3V, time));
            categories.Add(_fat.Build(x, bitrate, anchor(r => r.Nodes.PlusVFat), ExplainPlusV.FatSeries, Topics.Mp3V, time));
            categories.Add(_sines.Build(x, bitrate, anchor(r => r.Nodes.PlusVSines), ExplainPlusV.SinesSeries, Topics.Mp3V, time));
            categories.Add(_transitions.Build(x, bitrate, anchor(r => r.Nodes.PlusVTransitions), ExplainPlusV.TransitionsSeries, Topics.Mp3V, time));
            Node? size = anchor(r => r.Nodes.PlusVDataSize) ?? node;
            if (_size.Count > 0)
            {
                series.Add(_size.PerFrame("PlusV Data Size", "bytes", ExplainPlusV.DataSizeSeries, GraphConcept.BitDistribution, "PlusV Data Size", size, _size.X));
                series.Add(_size.PerSecond("PlusV Data Size Over Time", "bytes", ExplainPlusV.DataSizeSeries, GraphConcept.BitDistribution, "PlusV Data Size", secondStarts, size, share: false));
            }

            Node? range = anchor(r => r.Nodes.PlusVRange) ?? node;
            if (_crossover.Count > 0)
            {
                series.Add(_crossover.PerFrame("PlusV Crossover", "Hz", ExplainPlusV.CrossoverSeries, GraphConcept.CodedBandwidth, "PlusV Crossover", range, _crossover.X));
            }

            if (_upper.Count > 0)
            {
                series.Add(_upper.PerFrame("PlusV Upper Edge", "Hz", ExplainPlusV.UpperEdgeSeries, GraphConcept.CodedBandwidth, "PlusV Upper Edge", range, _upper.X));
            }

            bool isStereo = _noise[1].Count > 0;
            for (int c = 0; c < 2; c++)
            {
                if (_noise[c].Count > 0)
                {
                    string name = isStereo ? $"PlusV Noise Level Channel {c + 1}" : "PlusV Noise Level";
                    series.Add(new Series(name, "dB", SeriesAxis.FrameOffset, _noiseX[c].ToArray(), _noise[c].ToArray(), node)
                    {
                        Description = ExplainPlusV.NoiseSeries,
                        Concept = GraphConcept.None,
                        Quantity = "PlusV Noise Level",
                    });
                }
            }
        }
    }
}
