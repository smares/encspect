using Encspect.Core;

namespace Encspect.Host;

// One line about a file, for batch output and file lists, read from the streams the format parser
// reports and the tags' node kinds, never from node names. Codec, sample rate, channel mode,
// channel layout and encoder are the first audio stream's that has one, and empty where there is none; the writer and the processor are the first stream's that has one, since each is a fact about
// the file; the duration and samples add up over the audio streams, except that the streams of one playback group (StreamInfo.PlaybackGroup), which play at the same
// time, count their longest once, and the average bitrate is weighted by their durations. Object audio is whether any stream has it, with the
// most JOC objects one reconstructs. Protection is whether any stream is protected, with the schemes
// and DRM systems the protected streams name, without repeats, in stream order. Tags are the file's, those its container holds in its chunks and
// those held by the node a stream starts at (Ogg's Logical Stream, FLAC's metadata blocks), a format's own metadata counting too
// (TagNames). Each entry is listed once however many nodes give it, in the order of their first in the tree.
public sealed record ReportSummary(
    string Source,
    string? Format,
    int Streams,
    string? Codec,
    double? Duration,
    long? Samples,
    double? AverageBitrate,
    int? SampleRate,
    string? ChannelMode,
    IReadOnlyList<Speaker>? ChannelLayout,
    string? Encoder,
    Confidence? EncoderConfidence,
    string? Writer,
    Confidence? WriterConfidence,
    IReadOnlyList<string> Tags,
    int Errors,
    int Warnings,
    int Infos,
    bool HasObjectAudio = false,
    int? JocObjectCount = null,
    bool IsProtected = false,
    IReadOnlyList<string>? ProtectionSchemes = null,
    IReadOnlyList<string>? DrmSystems = null)
{
    // The verdict over the audio streams' verification: false where one stream's is false, true where every audio stream has
    // a verification and each is true, null otherwise (including a file without audio streams). Verification is a
    // property of the analysis, not of the file: the CSV writes it only for an analysis that asked for decoding.
    public bool? IsVerified { get; init; }

    // The software that changed the audio before it was encoded (lossyWAV), with the confidence in it: the first stream's that has one.
    public string? Processor { get; init; }

    public Confidence? ProcessorConfidence { get; init; }

    // What the first stream with a claim of being the lossy part of a pair is the lossy part of ("DualStream"), and the confidence in it.
    public string? LossyPart { get; init; }

    public Confidence? LossyPartConfidence { get; init; }

    // How the first audio stream stands with its correction file (StreamInfo.Correction); null for a stream without the concept.
    public CorrectionStatus? Correction { get; init; }

    // How the first audio stream stands with its extension bitstream (StreamInfo.Extension); null for a stream that announces none.
    public ExtensionStatus? Extension { get; init; }

    // The lost samples of the streams Samples adds up (StreamInfo.LostSamples), counted the same way: the longest stream of a playback group once.
    public long LostSamples { get; init; }

    // The spectral cutoff in hertz of the first audio stream's combined spectrum, where measurements found one; null otherwise.
    public int? SpectralCutoff { get; init; }

    // The spectral bandwidth and the partial cutoff in hertz of the same stream, where measurements found one; null otherwise.
    public int? SpectralBandwidth { get; init; }

    // The lower rate in hertz of the highest Nyquist edge of the same stream, where one was found; null otherwise.
    public int? NyquistEdgeRate { get; init; }

    public int? PartialCutoff { get; init; }

    // The spectral slope in tenths of a dB per kilohertz of the same stream, where measurements found one; null otherwise.
    public int? SpectralSlopeTenths { get; init; }

    // The spectral cutoff in hertz of the side spectrum of the same stream (null without a pair of channels or where none was found), and the
    // share of the cells with signal that are spectral holes, in tenths of a percent (null where there are none with signal).
    public int? SideCutoff { get; init; }

    // The frequency in hertz from which the inter-channel coherence of the pair stays at 85 % or more, where one was found.
    public int? CoherenceFrom { get; init; }

    // The frequency in hertz from which the combined spectrum's fine structure repeats that of the band an offset lower, up to the top of the content, where found.
    public int? ReplicatedBandsFrom { get; init; }

    public int? SpectralHolesTenths { get; init; }

    // The sample peak in tenths of a dB relative to full scale, the highest over the channels of the first audio stream, where
    // measurements found one (a stream whose samples are all 0 has none); null otherwise.
    public int? SamplePeakTenths { get; init; }

    // The clipping runs and the digital silence stretches of the first audio stream, where measurements have levels (the stretches are null for a stream
    // that states no sample rate).
    public long? ClippingRuns { get; init; }

    public long? SilentStretches { get; init; }

    // The changes of Low Bits Unused between spans of the first audio stream (integers only, where measurements have them), and the grid of the
    // changes in samples, null where none is found.
    public long? LowBitsChanges { get; init; }

    public int? LowBitsGrid { get; init; }

    // The highest true peak over the channels of the first audio stream in tenths of a dBTP, the stream's integrated loudness in tenths of a
    // LUFS and its loudness range in tenths of a LU, where measurements have them (none for silence, a stream too short or one not measured).
    public int? TruePeakTenths { get; init; }

    public int? IntegratedLoudnessTenths { get; init; }

    public int? LoudnessRangeTenths { get; init; }

    // What the first audio stream states about its gain and loudness; null without an audio stream.
    public StatedSummary? Stated { get; init; }

    // The size of the file in bytes; null for a file that was not analyzed.
    public long? Length { get; init; }

    // The file's last-write time, which a front end that read it sets; From leaves it null, since a report does not hold it.
    public DateTime? LastModified { get; init; }

    // The bit depth the first audio stream states; null where it states none.
    public int? BitsPerSample { get; init; }

    // The compression ratio of the first audio stream as the report's statistics state it ("Overall"), in percent; null where they state none.
    public double? CompressionRatio { get; init; }

    // The title, artist and other fields of the file's tags, one entry a field in the order of TagFieldKind (TagMerge).
    public IReadOnlyList<MergedTag> MergedTags { get; init; } = [];

    // The schemes and systems as lists even for a summary made without them.
    public IReadOnlyList<string> ProtectionSchemes { get; init; } = ProtectionSchemes ?? [];

    public IReadOnlyList<string> DrmSystems { get; init; } = DrmSystems ?? [];

    // The first audio stream's coding class, null where it has none.
    public CodingClass? CodingClass { get; init; }

    // The layout's common name, such as "5.1", or null.
    public string? ChannelLayoutName => ChannelLayout is { } layout ? ChannelLayouts.CommonName(layout) : null;

    // The layout as the CSV writes it: "5.1 (front left, front right, front center, LFE, back left,
    // back right)", or the speakers alone where the layout has no common name.
    public string? ChannelLayoutText => ChannelLayout is { } layout ? ChannelLayouts.Describe(layout) : null;

    public static ReportSummary From(Report report)
    {
        ArgumentNullException.ThrowIfNull(report);

        IReadOnlyList<StreamInfo> streams = report.Streams;

        // The counts include the findings of the companion files, which belong to the file's report as its correction file does.
        List<Finding> findings = [.. report.Findings, .. report.Companions.SelectMany(c => c.Report.Findings)];
        List<StreamInfo> audio = [.. streams.Where(s => s.Kind == StreamKind.Audio)];
        StreamInfo? first = audio.Count > 0 ? audio[0] : null;
        StreamInfo? encoded = audio.FirstOrDefault(s => s.Encoder is not null);
        StreamInfo? written = streams.FirstOrDefault(s => s.Writer is not null);
        StreamInfo? processed = streams.FirstOrDefault(s => s.Processor is not null);
        StreamClaim? lossyPart = streams.SelectMany(s => s.Claims).FirstOrDefault(c => c.Kind == StreamClaim.LossyPart);
        List<StreamInfo> timed = audio.Where(s => s.AverageBitrate is not null && s.Duration > 0).ToList();
        double timedDuration = timed.Sum(s => s.Duration);
        List<StreamInfo> counted = [.. audio.Where(s => s.PlaybackGroup is null),
            .. audio.Where(s => s.PlaybackGroup is not null).GroupBy(s => s.PlaybackGroup).Select(g => g.MaxBy(s => s.Duration)!)];
        double duration = counted.Sum(s => s.Duration);
        long samples = counted.Sum(s => s.Samples);
        long lost = counted.Sum(s => s.LostSamples);

        bool? verified = audio.Any(s => s.Verification?.IsVerified == false) ? false
            : audio.Count > 0 && audio.All(s => s.Verification?.IsVerified == true) ? true
            : null;

        return new ReportSummary(
            report.Source,
            report.Root.Value?.ToString(),
            streams.Count,
            first?.Codec,
            first is null ? null : duration,
            first is null ? null : samples,
            timedDuration > 0 ? timed.Sum(s => s.AverageBitrate!.Value * s.Duration) / timedDuration : null,
            first?.SampleRate,
            first?.ChannelMode,
            first?.ChannelLayout,
            encoded?.Encoder,
            encoded?.EncoderConfidence,
            written?.Writer,
            written?.WriterConfidence,
            CollectTagNames(report.Root),
            findings.Count(f => f.Severity == Severity.Error),
            findings.Count(f => f.Severity == Severity.Warning),
            findings.Count(f => f.Severity == Severity.Info),
            streams.Any(s => s.HasObjectAudio),
            streams.Where(s => s.JocObjectCount is not null).Select(s => s.JocObjectCount).Max(),
            streams.Any(s => s.IsProtected),
            [.. streams.Select(s => s.Protection?.Scheme).OfType<string>().Distinct()],
            [.. streams.SelectMany(s => s.Protection?.Systems ?? []).Distinct()])
        {
            IsVerified = verified,
            MergedTags = TagMerge.Merge(report.TagFields, report.Root.Value?.ToString()),
            Length = FileReports.IsNotAnalyzed(report) ? null : report.Root.Length,
            BitsPerSample = first?.BitsPerSample,
            CompressionRatio = first is null ? null : StatedRatio(first),
            Stated = first is null ? null : StatedSummary.From(first),
            Processor = processed?.Processor,
            ProcessorConfidence = processed?.ProcessorConfidence,
            LossyPart = lossyPart?.Value,
            LossyPartConfidence = lossyPart?.Confidence,
            CodingClass = first?.CodingClass,
            Correction = first?.Correction?.Status,
            Extension = first?.Extension?.Status,
            LostSamples = lost,
            SpectralCutoff = first?.Measurements?.Spectrum?.Cutoff is { IsFound: true } cutoff ? cutoff.Frequency : null,
            SpectralBandwidth = first?.Measurements?.Spectrum?.Bandwidth is { IsFound: true } bandwidth ? bandwidth.Frequency : null,
            NyquistEdgeRate = first?.Measurements?.Spectrum?.NyquistEdges is { Count: > 0 } edges ? edges[0].LowerRate : null,
            SpectralSlopeTenths = first?.Measurements?.Spectrum?.Slope is { IsFound: true } slope ? slope.TenthsOfDbPerKilohertz : null,
            PartialCutoff = first?.Measurements?.Spectrum?.PartialCutoff is { IsFound: true } partial ? partial.Frequency : null,
            SideCutoff = first?.Measurements?.Spectrum?.MidSide?.SideCutoff is { IsFound: true } side ? side.Frequency : null,
            CoherenceFrom = first?.Measurements?.Spectrum?.Coherence is { IsFound: true } coherence ? coherence.FromFrequency : null,
            ReplicatedBandsFrom = first?.Measurements?.Spectrum?.ReplicatedBands is { IsFound: true } replicated ? replicated.FromFrequency : null,
            SpectralHolesTenths = first?.Measurements?.Spectrum?.Holes is { CellsWithSignal: > 0 } holes ? holes.ShareTenths : null,
            SamplePeakTenths = first?.Measurements?.Levels?.Stream.SamplePeakTenths is { } peak && peak != MeasurementLimits.NoLevel ? peak : null,
            ClippingRuns = first?.Measurements?.Levels is { HasBitDepthAndClipping: true } clipped ? clipped.Stream.ClippingRuns : null,
            SilentStretches = first?.Measurements?.Levels is { MinimumSilentStretch: > 0 } silence ? silence.Stream.SilentStretches : null,
            LowBitsChanges = first?.Measurements?.Levels?.Spans?.Changes,
            LowBitsGrid = first?.Measurements?.Levels?.Spans is { Grid: > 0 } spans ? spans.Grid : null,
            TruePeakTenths = first?.Measurements?.TruePeak is { NotMeasured: null, StreamTenths: var truePeak } && truePeak != MeasurementLimits.NoLevel ? truePeak : null,
            IntegratedLoudnessTenths = first?.Measurements?.Loudness is { NotMeasured: null, IntegratedAbsence: LoudnessAbsence.None, IntegratedTenths: var integrated } && integrated != MeasurementLimits.NoLevel ? integrated : null,
            LoudnessRangeTenths = first?.Measurements?.Loudness is { NotMeasured: null, RangeAbsence: LoudnessAbsence.None, RangeTenths: var range } ? range : null,
        };
    }

    private static double? StatedRatio(StreamInfo stream) => stream.Nodes
        .SelectMany(n => n.Children)
        .Where(c => c.Kind == NodeKind.Statistics)
        .SelectMany(c => c.Children)
        .FirstOrDefault(c => c.Name == Core.CompressionRatio.Name)?
        .Children.FirstOrDefault(c => c.Name == "Overall")?.Value?.AsDouble();

    // Only plain details are searched below, as a container's chunks are, and a stream node: its children where they are held in memory (a
    // container's stream start holds its tags: Ogg's Logical Stream), and of children built on demand only those held ahead of the records
    // (FLAC's metadata blocks), never frames or other sections that parsers build by the thousand. Below those, and inside a tag, only what is
    // held in memory is searched; children that are built on demand never are.
    private static List<string> CollectTagNames(Node root)
    {
        var names = new List<string>();
        var pending = new Stack<(Node Node, int Depth, bool InTag, bool IsHeldOnly, bool IsChunkHolder)>();
        pending.Push((root, 0, false, false, false));
        while (pending.Count > 0)
        {
            (Node node, int depth, bool inTag, bool isHeldOnly, bool isChunkHolder) = pending.Pop();
            bool isTag = node.Kind == NodeKind.Tag;
            if (isTag)
            {
                Add(TagNames.Of(node.Name, node));
            }

            // A tag may hold another (QuickTime's user data holds an item list or an ID3v2 tag): in and below a tag, the tags and plain
            // details whose children are held in memory are looked into, and the nodes whose children are built on demand never are.
            bool within = inTag || isTag;
            bool isStreamOnDemand = node.Kind == NodeKind.Stream && node.AreChildrenBuiltOnDemand;
            bool isSearched = node == root || (within ? node.Kind is NodeKind.Tag or NodeKind.Detail : node.Kind is NodeKind.Detail or NodeKind.Stream);
            if (!isSearched || ((within || isHeldOnly) && node.AreChildrenBuiltOnDemand) || depth >= Node.MaxDepth || !node.HasChildren)
            {
                continue;
            }

            // Making the list of a stream's children builds none of its records.
            IReadOnlyList<Node>? children = isStreamOnDemand ? (node.Children as BlockedChildren)?.Leading : node.Children;
            for (int i = (children?.Count ?? 0) - 1; i >= 0; i--)
            {
                Node child = children![i];
                if (isChunkHolder && TagNames.OfChunk(child) is { } chunk)
                {
                    Add(chunk);
                }

                pending.Push((child, depth + 1, within, isHeldOnly || isStreamOnDemand, TagNames.HoldsChunks(child, depth + 1, isChunkHolder)));
            }
        }

        return names;

        void Add(string name)
        {
            if (!names.Contains(name))
            {
                names.Add(name);
            }
        }
    }
}
