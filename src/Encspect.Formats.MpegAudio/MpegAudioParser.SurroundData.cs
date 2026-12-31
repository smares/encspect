using System.Globalization;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Formats.MpegAudio;

// The nodes, statistics, series and findings of what MP3 Surround's elements hold (docs/design/mp3-surround.md, "What the report shows").
public sealed partial class MpegAudioParser
{
    private static readonly string[] SurroundChannels = ["Front Left", "Front Right", "Front Center", "LFE", "Back Left", "Back Right"];

    private static class SurroundCategories
    {
        public static readonly Category[] Decisions =
        [
            new("Decoded", ExplainSurround.DecisionDecoded) { Topic = Topics.Mp3Surround },
            new("Off", ExplainSurround.DecisionOff) { Topic = Topics.Mp3Surround },
            new("Lost", ExplainSurround.DecisionLost) { Topic = Topics.Mp3Surround },
        ];

        public static readonly Category[] Independence =
        [
            new("Independent", ExplainSurround.Independent) { Topic = Topics.Mp3Surround },
            new("Dependent", ExplainSurround.Dependent) { Topic = Topics.Mp3Surround },
        ];

        public static readonly Category[] Refinement =
        [
            new("Refined", ExplainSurround.Refined) { Topic = Topics.Mp3Surround },
            new("Not refined", ExplainSurround.NotRefined) { Topic = Topics.Mp3Surround },
        ];

        public static readonly Category[] Activity =
        [
            new("Active", ExplainSurround.Active) { Topic = Topics.Mp3Surround },
            new("Silent", ExplainSurround.Silent) { Topic = Topics.Mp3Surround },
        ];

        // The reasons of an off frame, under "Off".
        public static readonly (SurroundDecision Decision, string Name, string Description)[] Reasons =
        [
            (SurroundDecision.NoElement, "No element", ExplainSurround.StatNoElement),
            (SurroundDecision.CrcFailed, "Checksum failed", ExplainSurround.StatCrcFailed),
            (SurroundDecision.BadLength, "Wrong length", ExplainSurround.StatBadLength),
            (SurroundDecision.DataInvalid, "Data invalid", ExplainSurround.StatDataInvalid),
            (SurroundDecision.NoConfiguration, "No configuration", ExplainSurround.StatNoConfiguration),
            (SurroundDecision.Unsupported, "Configuration not supported", ExplainSurround.StatUnsupported),
            (SurroundDecision.Waits, "Waits for an independent element", ExplainSurround.StatWaits),
            (SurroundDecision.OneChannel, "One channel", ExplainSurround.StatOneChannel),
        ];

        // 0 decoded, 1 off, 2 lost.
        public static byte Code(SurroundDecision decision) => decision switch
        {
            SurroundDecision.Decoded => 0,
            SurroundDecision.Lost => 2,
            _ => 1,
        };
    }

    // The field nodes of one element, which lie inside its bits; a field the element's data do not reach gets no node.
    private readonly struct SurroundFields(MappedBytes mapped, int bits)
    {
        public Node? Add(Node parent, string name, int from, int to, NodeValue? value, string description, string? topic = null)
        {
            to = Math.Min(to, bits);
            if (to <= from)
            {
                return null;
            }

            Node node = Node.FromBits(name, mapped, from, to, value, NodeKind.Detail, description, topic);
            parent.Add(node);
            return node;
        }
    }

    private static string GainText(double gain) => (Math.Round(DetMath.Ln(gain) * 2000 / DetMath.Ln(10)) / 100).ToString("F2", CultureInfo.InvariantCulture) + " dB";

    private static string LayerName(int type) => type switch
    {
        1 => "parameter block",
        2 => "converter flag",
        3 => "coherence",
        _ => $"type {type}",
    };

    private static void AddSurroundElementFields(Node element, SurroundFields fields, SurroundData data, SurroundBase basis)
    {
        SurroundConfig? config = data.Config;
        int at = data.ConfigurationFrom;
        string summary = data.IsRepeated ? "repeated" : config is null ? "cut off" : $"version {config.Version}";
        if (fields.Add(element, "Configuration", at, data.ConfigurationTo, summary, ExplainSurround.Configuration, Topics.Mp3Surround) is { } configuration)
        {
            fields.Add(configuration, "IsRepeated", at, at + 1, NodeValue.Boolean(data.IsRepeated), ExplainSurround.IsRepeated);
            at++;
            if (!data.IsRepeated && config is not null)
            {
                AddSurroundConfiguration(configuration, fields, config, at, data.ConfigurationTo);
            }
        }

        if (data.HasBlock)
        {
            AddSurroundBlock(element, fields, data, basis);
        }

        if (data.HasCoherence && fields.Add(element, "Coherence", data.CoherenceCoding.From, data.CoherenceCoding.To, CodingText(data.CoherenceCoding), ExplainSurround.Coherence, Topics.Mp3Surround) is { } coherence)
        {
            bool isKnown = (basis.Known & SurroundBase.CoherenceKnown) != 0;
            for (int set = 0; set < 2; set++)
            {
                string values = string.Join(", ", data.Coherence.Skip(set * SurroundSyntax.Bands).Take(SurroundSyntax.Bands)
                    .Select(v => (Math.Round(v * 100.0 / SurroundSyntax.FullCoherence) / 100).ToString("F2", CultureInfo.InvariantCulture)));
                fields.Add(coherence, $"Set {set + 1}", data.CoherenceCoding.From, data.CoherenceCoding.To, isKnown ? values : "unknown", ExplainSurround.CoherenceValues);
            }
        }

        if (data.ConverterFlag >= 0)
        {
            fields.Add(element, "Converter Flag", data.ConverterFrom, data.ConverterTo, NodeValue.Boolean(data.ConverterFlag != 0), ExplainSurround.ConverterFlag);
        }

        foreach ((int type, int from, int to) in data.Skipped)
        {
            fields.Add(element, "Skipped Layer", from, to, $"{LayerName(type)}, {Counts.Number(to - from)} bits", ExplainSurround.Skipped);
        }

        fields.Add(element, "Padding", data.PaddingFrom, data.PaddingTo, NodeValue.Integer(data.PaddingTo - data.PaddingFrom, "bits", "bit"), ExplainSurround.Padding);
    }

    private static void AddSurroundConfiguration(Node parent, SurroundFields fields, SurroundConfig config, int at, int end)
    {
        int start = at;
        fields.Add(parent, "IsShortForm", at, at + 1, NodeValue.Boolean(config.IsShortForm), ExplainSurround.IsShortForm);
        at++;
        if (!config.IsShortForm)
        {
            fields.Add(parent, "Version", at, at + 3, NodeValue.Integer(config.Version), ExplainSurround.Version);
            fields.Add(parent, "IsSupported", at + 3, at + 4, NodeValue.Boolean(config.IsSupportedBit), ExplainSurround.IsSupported);
            at += 4;
        }

        if (!config.IsAccepted)
        {
            return;
        }

        int gainBits = config.Version == 2 ? (config.GainCode is null ? 1 : 8) : 0;
        // Version 1 writes nothing for the gain, which follows from the bits that state the version.
        (int from, int to) = gainBits > 0 ? (at, at + gainBits) : (start, at);
        fields.Add(parent, "Downmix Gain", from, to, GainText(config.Gain), ExplainSurround.DownmixGain);
        fields.Add(parent, "IsDefaultDownmixGain", from, to, NodeValue.Boolean(config.GainCode is null), ExplainSurround.IsDefaultDownmixGain);
        at += gainBits;
        if (fields.Add(parent, "Layers", at, end, NodeValue.Integer(config.Layers.Length, "layers", "layer"), ExplainSurround.Layers) is not { } layers)
        {
            return;
        }

        at += config.Layers.Length > 1 ? 4 : 1;
        for (int i = 0; i < config.Layers.Length; i++)
        {
            SurroundLayer layer = config.Layers[i];
            int width = i == 0 ? 0 : 6 + (i < config.Layers.Length - 1 ? (layer.SizeBits > 0 ? 5 : 1) : 0);
            string text = layer.SizeBits > 0 ? $"{LayerName(layer.Type)}, size field of {Counts.Number(layer.SizeBits)} bits" : LayerName(layer.Type);
            // The first layer is always the parameter block and takes no bits here.
            fields.Add(layers, $"Layer {i + 1}", i == 0 ? at - 1 : at, i == 0 ? at : at + width, text, ExplainSurround.Layer);
            at += width;
        }
    }

    private static string CodingText(in SurroundCoding coding) => coding.IsPlain ? "plain numbers"
        : coding.TimeDifferenceFirst || coding.TimeDifferenceSecond ? "differences over time" : "differences over frequency";

    private static void AddSurroundBlock(Node element, SurroundFields fields, SurroundData data, SurroundBase basis)
    {
        if (fields.Add(element, "Parameter Block", data.BlockFrom, data.BlockTo, "2 sets", ExplainSurround.Block, Topics.Mp3Surround) is not { } block)
        {
            return;
        }

        for (int set = 0; set < 2; set++)
        {
            int from = data.BlockFrom + (6 * set);
            string active = string.Join(", ", SurroundChannels.Where((_, c) => (data.Active[set] >> (5 - c) & 1) != 0));
            fields.Add(block, $"Active Channels, Set {set + 1}", from, from + 6, active.Length == 0 ? "none" : active, ExplainSurround.ActiveChannels);
        }

        fields.Add(block, "IsIndependent", data.IndependentAt, data.IndependentAt + 1, NodeValue.Boolean(data.IsIndependentStart), ExplainSurround.IsIndependent);
        if (data.Levels.Any(c => !c.IsPlain))
        {
            fields.Add(block, "IsDecodedBackward", data.BackwardAt, data.BackwardAt + 1, NodeValue.Boolean(data.IsBackward), ExplainSurround.IsBackward);
        }

        for (int p = 0; p < SurroundSyntax.LevelParameters; p++)
        {
            SurroundCoding coding = data.Levels[p];
            if (fields.Add(block, $"Level Differences, {SurroundChannels[p + 1]}", coding.From, coding.To, CodingText(coding), ExplainSurround.Levels) is not { } levels
                || !data.HasLevels)
            {
                continue;
            }

            // Without the refinement, which a missing base keeps from being read, no level of the element is known.
            bool isKnown = !data.IsBaseMissing;
            for (int set = 0; set < 2; set++)
            {
                string values = string.Join(", ", data.Indices.Skip(SurroundSyntax.Index(set, p, 0)).Take(SurroundSyntax.BandsOf(p))
                    .Select(q => ((q - 8) * 3).ToString(CultureInfo.InvariantCulture))) + " dB";
                fields.Add(levels, $"Set {set + 1}", coding.From, coding.To, isKnown ? values : "unknown", isKnown ? ExplainSurround.Level : ExplainSurround.UnknownLevels);
            }
        }

        for (int set = 0; !data.IsBaseMissing && set < 2; set++)
        {
            fields.Add(block, $"HasRefinement, Set {set + 1}", data.RefinementFrom[set], data.RefinementTo[set], NodeValue.Boolean(data.IsRefined[set]), ExplainSurround.Refinement);
        }
    }

    // A crafted stream can write thousands of different layer lists, so only the first few are named.
    private const int ListedLayerLists = 4;

    private static string LayerLists(IEnumerable<SurroundConfig> configurations)
    {
        List<string> lists = [.. configurations.Select(c => string.Join(", ", c.Layers.Select(l => LayerName(l.Type)))).Distinct()];
        string named = string.Join("; ", lists.Take(ListedLayerLists));
        return lists.Count > ListedLayerLists ? $"{named}; and {Number(lists.Count - ListedLayerLists)} more" : named;
    }

    private static string SetsText(int sets) => sets == 1 ? "1 set" : $"{Number(sets)} sets";

    // The entries of a tally, named as the categories of its series; one that does not occur is left out.
    private static Node?[] AddSurroundTally(Node parent, Category[] categories, int[] counts, Func<int, string> text, long start, long length)
    {
        int total = counts.Sum();
        return [.. categories.Select((category, i) => counts[i] == 0 ? null : parent.Add(category.Name, start, length, Share(text(counts[i]), counts[i], total), category.Description))];
    }

    // The statistics of what the elements hold, under "Surround".
    private static void AddSurroundDataStatistics(TallyNodes nodes, Node surround, IReadOnlyList<SurroundScan> scans, long start, long length)
    {
        int[] decisions = new int[Enum.GetValues<SurroundDecision>().Length];
        foreach (SurroundScan scan in scans)
        {
            for (int i = 0; i < decisions.Length; i++)
            {
                decisions[i] += scan.Decisions[i];
            }
        }

        int frames = decisions.Sum();
        int decoded = decisions[(int)SurroundDecision.Decoded];
        int lost = decisions[(int)SurroundDecision.Lost];
        Node node = surround.Add("Surround Decisions", start, length, FramesText(frames), ExplainSurround.StatDecisions, Topics.Mp3Surround);
        nodes.SurroundDecisions = node;
        Span<int> byCode = [decoded, frames - decoded - lost, lost];
        for (int i = 0; i < byCode.Length; i++)
        {
            if (byCode[i] == 0)
            {
                continue;
            }

            Category category = SurroundCategories.Decisions[i];
            Node entry = node.Add(category.Name, start, length, Share(FramesText(byCode[i]), byCode[i], frames), category.Description);
            if (i == 1)
            {
                foreach ((SurroundDecision decision, string name, string description) in SurroundCategories.Reasons)
                {
                    int count = decisions[(int)decision];
                    if (count > 0)
                    {
                        entry.Add(name, start, length, FramesText(count), description);
                    }
                }
            }
        }

        int elements = scans.Sum(s => s.LevelElements);
        if (elements > 0)
        {
            int independent = scans.Sum(s => s.Independent);
            Node independence = surround.Add("Independent Surround Frames", start, length, Share(FramesText(independent), independent, elements), ExplainSurround.StatIndependent);
            AddSurroundTally(independence, SurroundCategories.Independence, [independent, elements - independent], FramesText, start, length);
            nodes.SurroundIndependence = independence;
            long overTime = scans.Sum(s => s.OverTime);
            long sets = (long)elements * SurroundFigures.ParameterSets;
            nodes.SurroundDelta = surround.Add("Surround Delta Coding", start, length, Share($"{Number(overTime)} of {Number(sets)} parameter sets", overTime, sets), ExplainSurround.StatDelta);
            int refinementElements = scans.Sum(s => s.RefinementElements);
            if (refinementElements > 0)
            {
                int refined = scans.Sum(s => s.RefinedSets);
                Node refinement = surround.Add("Surround Level Refinement", start, length, Share($"{Number(refined)} of {Number(2L * refinementElements)} sets", refined, 2L * refinementElements), ExplainSurround.StatRefinement);
                AddSurroundTally(refinement, SurroundCategories.Refinement, [refined, (2 * refinementElements) - refined], SetsText, start, length);
                nodes.SurroundRefinement = refinement;
            }

            Node activity = surround.Add("Surround Channel Activity", start, length, $"{Number(2L * elements)} sets", ExplainSurround.StatActivity);
            nodes.SurroundActivity = activity;
            int[] activeSets = [.. Enumerable.Range(0, SurroundChannels.Length).Select(c => scans.Sum(s => s.ActiveSets[c]))];
            int allActive = activeSets.Sum();
            Node?[] entries = AddSurroundTally(activity, SurroundCategories.Activity, [allActive, (2 * elements * SurroundChannels.Length) - allActive], SetsText, start, length);
            for (int channel = 0; entries[0] is { } on && channel < SurroundChannels.Length; channel++)
            {
                on.Add(SurroundChannels[channel], start, length, Share(SetsText(activeSets[channel]), activeSets[channel], 2L * elements), ExplainSurround.StatChannel);
            }
        }

        List<SurroundConfig> accepted = [.. scans.SelectMany(s => s.Configurations).Where(c => c.IsAccepted)];
        if (accepted.Count > 0)
        {
            surround.Add("Downmix Gain", start, length, string.Join(", ", accepted.Select(c => GainText(c.Gain)).Distinct()), ExplainSurround.StatGain);
            surround.Add("Surround Layers", start, length, LayerLists(accepted), ExplainSurround.StatLayers);
        }

        int configurations = scans.Sum(s => s.Configurations.Count);
        if (configurations > 0)
        {
            surround.Add("Surround Configurations", start, length, NodeValue.Integer(configurations, "configurations", "configuration"), ExplainSurround.StatConfigurations);
        }
    }

    // What the elements with a right CRC hold that cannot be applied.
    private static void ReportSurroundData(StreamState state, SurroundScan scan, bool isDecodedAsMp3Hd)
    {
        for (int at = 0; at < scan.Records.Count; at++)
        {
            state.CheckCancellation(at);
            SurroundRecord r = scan.Records[at];
            if (r.Decision is SurroundDecision.Decoded or SurroundDecision.CrcFailed or SurroundDecision.BadLength or SurroundDecision.OneChannel && !r.IsCoherenceInvalid)
            {
                continue;
            }

            int index = at;
            long where = r.Offset;
            string At() => state.Findings.At(where);
            switch (r.Decision)
            {
                case SurroundDecision.DataInvalid:
                    string rule = r.Error switch
                    {
                        SurroundError.LevelOutOfRange => "a level outside its 17 steps",
                        SurroundError.FillingBits => "filling bits that are not 0",
                        _ => "data that end early",
                    };
                    state.Findings.Add(Severity.Warning, "mpeg-audio.mp3-surround-data-invalid", SurroundFindingNode(scan, index), count =>
                        $"{Frames(count, "has", "have")} an MP3 Surround element with a right CRC-12 that breaks a rule of its syntax, the first at {At()}, which has {rule}{(isDecodedAsMp3Hd ? "" : "; such a frame is written as the stereo downmix")}.");
                    break;
                case SurroundDecision.NoConfiguration:
                case SurroundDecision.Unsupported:
                    state.Findings.Add(Severity.Warning, "mpeg-audio.mp3-surround-configuration", SurroundFindingNode(scan, index), count =>
                        $"{Frames(count, "has", "have")} an MP3 Surround element under a configuration that is missing or not supported, the first at {At()}{(isDecodedAsMp3Hd ? "" : "; such a frame is written as the stereo downmix")}.");
                    break;
                case SurroundDecision.Waits:
                    state.Findings.Add(Severity.Warning, "mpeg-audio.mp3-surround-waits", SurroundFindingNode(scan, index), count =>
                        $"{Frames(count, "has", "have")} an MP3 Surround element with differences over time to an element that is missing or invalid, the first at {At()}{(isDecodedAsMp3Hd ? "" : "; such a frame is written as the stereo downmix until every level is known again")}.");
                    break;
            }

            if (r.IsCoherenceInvalid)
            {
                state.Findings.Add(Severity.Info, "mpeg-audio.mp3-surround-coherence-invalid", SurroundFindingNode(scan, index), count =>
                    $"{Frames(count, "has", "have")} an MP3 Surround element whose coherence data do not read whole or have a value above 7, the first at {At()}; no decoder the project knows uses them.");
            }
        }

        ReportSurroundLateStart(state, scan);
    }

    private static void ReportSurroundLateStart(StreamState state, SurroundScan scan)
    {
        int first = scan.FirstFrame;
        if (first < 0 || scan.Decisions[(int)SurroundDecision.Decoded] == 0)
        {
            return;
        }

        for (int at = 0; at < scan.Records.Count && scan.Records[at].Frame <= first; at++)
        {
            if (scan.Records[at].Frame == first && scan.Records[at].Decision == SurroundDecision.Decoded)
            {
                return;
            }
        }

        Entry frame = state.Build.Frames[first];
        state.Findings.AddNow(Severity.Info, "mpeg-audio.mp3-surround-late-start",
            $"The first audio frame, at {state.Findings.At(frame.Offset)}, has no MP3 Surround element that can be applied; programs that decide by the first frame play the file as stereo.", FindingNode(frame));
    }

    // The element sizes per frame and per second, and what each frame's element holds. offsets are those of the stream's audio frames.
    private static void AddSurroundSeries(StreamState state, int start, int end, double[] offsets, double[] secondStarts, IReadOnlyList<RegionState> regions,
        List<SurroundScan> scans, Series bitrate, TimeIndex timeIndex, List<Series> series, List<CategorySeries> categories)
    {
        if (scans.Count == 0)
        {
            return;
        }

        ChunkedList<Entry> frames = state.Build.Frames;
        var size = new Numeric(offsets.Length, offsets);
        var delta = new Numeric(offsets.Length, offsets, keepSeconds: false);
        var decisions = new CategorySeriesBuilder("Surround Decisions", SurroundCategories.Decisions, "frame", 1);
        var independent = new CategorySeriesBuilder("Independent Surround Frames", SurroundCategories.Independence, "frame", 1);
        var refinement = new CategorySeriesBuilder("Surround Level Refinement", SurroundCategories.Refinement, "set", 2, ["Set 1", "Set 2"]);
        var activity = new CategorySeriesBuilder("Surround Channel Activity", SurroundCategories.Activity, "set and channel", 2 * SurroundChannels.Length,
            [.. from set in Enumerable.Range(1, 2) from channel in SurroundChannels select $"Set {set}, {channel}"]);
        Span<byte> codes = stackalloc byte[2 * 6];
        long time = 0;
        int unit = 0;
        // Scans, their records and their lost frames are in frame order, as the frames are: one pass over all.
        int scan = 0;
        int record = 0;
        int lost = 0;
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            ref readonly Entry frame = ref frames[i];
            if (!IsAudio(frame))
            {
                continue;
            }

            while (scan < scans.Count && scans[scan].LastFrame < i)
            {
                scan++;
                record = 0;
                lost = 0;
            }

            SurroundScan? current = scan < scans.Count && scans[scan].FirstFrame <= i ? scans[scan] : null;
            SurroundRecord? found = null;
            bool isLost = false;
            if (current is not null)
            {
                while (record < current.Records.Count && current.Records[record].Frame < i)
                {
                    record++;
                }

                if (record < current.Records.Count && current.Records[record].Frame == i)
                {
                    found = current.Records[record];
                }

                while (lost < current.Lost.Count && current.Lost[lost] < i)
                {
                    lost++;
                }

                isLost = lost < current.Lost.Count && current.Lost[lost] == i;
            }

            int second = (int)(time / Clock);
            size.Add(unit, second, found is { Status: not SurroundStatus.BadLength } sized ? sized.Bytes : null, 0);
            decisions.Add(current is null ? CategorySeries.None
                : SurroundCategories.Code(found?.Decision ?? (isLost ? SurroundDecision.Lost : SurroundDecision.NoElement)));
            uint figures = found?.Figures ?? 0;
            bool hasLevels = SurroundFigures.HasLevels(figures);
            independent.Add(hasLevels ? (SurroundFigures.IsIndependent(figures) ? (byte)0 : (byte)1) : CategorySeries.None);
            delta.Add(unit, second, hasLevels ? ShareTenths(SurroundFigures.OverTime(figures), SurroundFigures.ParameterSets) / 10.0 : null, 0);
            for (int set = 0; set < 2; set++)
            {
                codes[set] = SurroundFigures.HasRefinement(figures) ? (SurroundFigures.IsRefined(figures, set) ? (byte)0 : (byte)1) : CategorySeries.None;
            }

            refinement.Add(codes[..2]);
            for (int k = 0; k < codes.Length; k++)
            {
                codes[k] = hasLevels ? (SurroundFigures.IsActive(figures, k / 6, k % 6) ? (byte)0 : (byte)1) : CategorySeries.None;
            }

            activity.Add(codes);
            unit++;
            time += Ticks(frame);
        }

        Node? Anchor(Func<RegionState, Node?> node) => regions.Select(node).FirstOrDefault(n => n is not null) is { } found ? regions[0].Map?.PlacedOf(found) ?? found : null;

        Node? surround = Anchor(r => r.Nodes.Surround);
        if (size.Count > 0)
        {
            Node? anchor = Anchor(r => r.Nodes.SurroundDataSize) ?? surround;
            series.Add(size.PerFrame("Surround Data Size", "bytes", Explain.SurroundSizeSeries, GraphConcept.BitDistribution, "Surround Data Size", anchor, size.X));
            series.Add(size.PerSecond("Surround Data Size Over Time", "bytes", Explain.SurroundSizeSeries, GraphConcept.BitDistribution, "Surround Data Size", secondStarts, anchor, share: false));
        }

        categories.Add(decisions.Build(offsets, bitrate, Anchor(r => r.Nodes.SurroundDecisions), ExplainSurround.DecisionsSeries, Topics.Mp3Surround, timeIndex));
        if (delta.Count > 0)
        {
            categories.Add(independent.Build(offsets, bitrate, Anchor(r => r.Nodes.SurroundIndependence), ExplainSurround.IndependentSeries, Topics.Mp3Surround, timeIndex));
            series.Add(delta.PerFrame("Surround Delta Coding", "%", ExplainSurround.DeltaSeries, GraphConcept.None, "Surround Delta Coding", Anchor(r => r.Nodes.SurroundDelta) ?? surround, delta.X, ValueRange.Between(0, 100)));
            // Where every element waits, no refinement was read.
            if (Anchor(r => r.Nodes.SurroundRefinement) is { } refined)
            {
                categories.Add(refinement.Build(offsets, bitrate, refined, ExplainSurround.RefinementSeries, Topics.Mp3Surround, timeIndex));
            }

            categories.Add(activity.Build(offsets, bitrate, Anchor(r => r.Nodes.SurroundActivity), ExplainSurround.ActivitySeries, Topics.Mp3Surround, timeIndex));
        }
    }
}
