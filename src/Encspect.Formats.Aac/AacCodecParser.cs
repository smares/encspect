using System.Runtime.InteropServices;
using Encspect.Core;

namespace Encspect.Formats.Aac;

// AAC handed over by a container (ICodecParser "aac"): the AudioSpecificConfig that the container
// stores apart (CodecContext.Configuration, MP4's DecoderSpecificInfo) and one access unit per
// packet, each a raw_data_block (ISO/IEC 14496-3 4.4.2.1) of 1,024 or 960 samples at the core's
// rate. For AAC Main, LC, SSR and LTP every access unit is read element by element (BlockReader),
// which counts the stream's coding and finds SBR and PS that only the fill elements signal; of the
// other GA types the first element is read. A payload handed over in one piece (ParseStream) is
// read as a raw AAC file: ADTS or ADIF.
public sealed class AacCodecParser : ICodecParser
{
    private const byte IsSplit = 1;
    private const byte IsUsac = 2;
    private const byte IsErrorResilient = 4;
    private const byte IsRead = 8;
    private const byte IsFirstOnly = 16;
    private const byte HasTrailingBytes = 32;
    private const byte IsCutPacket = 64;
    // A shifted unit whose bytes come from no more file bytes than it has: one cut at the end of what holds it, its last byte filled up with zero bits.
    private const byte EndsEarly = 128;

    public string Id => "aac";

    public void Parse(CodecContext context)
    {
        if (context.Payload is { } payload)
        {
            RawAacParser.ParseInto(payload, context.Parent, context, context.EncoderClaims);
            return;
        }

        Node parent = context.Parent;
        var findings = new FindingCollector();
        AacConfig? config = null;
        Node? configNode = null;
        if (context.Configuration is { } configuration)
        {
            configNode = Node.FromMapped("AudioSpecificConfig", configuration.Data, 0, configuration.Data.Length,
                description: Explain.AudioSpecificConfig, topic: Topics.AudioSpecificConfig);
            configuration.Parent.Add(configNode);
            config = AudioSpecificConfig.Parse(configuration.Data, configNode, (severity, code, message, node) => findings.AddNow(severity, code, message, node));
            configNode.Value = config?.Codec ?? "unreadable";
        }
        else
        {
            findings.AddNow(Severity.Warning, "aac.no-configuration",
                "The container hands over AAC without an AudioSpecificConfig, so the object type, sample rate and channels are unknown.", parent);
        }

        ReadUnits(context, config, configNode, "The AudioSpecificConfig", findings, context.Packets!, carriesNoMode: true);
    }

    // The access units of a stream, one raw_data_block per packet, read and reported under the context's node; where names the configuration the
    // findings about its signaling mention.
    internal static void ReadUnits(CodecContext context, AacConfig? config, Node? configNode, string where, FindingCollector findings, IEnumerable<MappedBytes> packets, bool carriesNoMode = false)
    {
        Node parent = context.Parent;
        var records = new ChildrenOf();
        // The stream's node is made first, since the decoding states it as the stream the findings of its decoder point to; its value and children follow the units.
        Node stream = parent.Add(new Node("AAC", parent.Offset, parent.Length, null, () => records.Children)
        {
            Kind = NodeKind.Stream,
            Ranges = parent.Ranges,
            Description = Explain.Stream,
            Topic = config switch { { IsUsac: true } => Topics.Usac, { HasSbr: true } => Topics.Sbr, _ => Topics.ObjectTypes },
        });
        var log = new UnitLog(config, findings);
        DecodeFeed? feed = config is null ? null : BlockLog.CreateFeed(context, stream, config, refusal: context.Configuration is { AreSamplesEncrypted: true } ? "the samples are encrypted, so the container hands over no access unit" : null);
        if (feed is not null)
        {
            if (log.Blocks is { } blockLog)
            {
                blockLog.Feed = feed;
            }

            if (context.Configuration?.DiscardPadding is not null)
            {
                feed.Hold = Math.Max(1, context.Configuration.DiscardPaddingFrames ?? 1);
            }
        }

        int index = 0;
        foreach (MappedBytes packet in packets)
        {
            if (index % 4096 == 0)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
            }

            log.Add(packet);
            index++;
        }

        if (config is not null && log.Blocks is { } blocks && !config.IsUsac)
        {
            config = config with { SbrFound = blocks.Tally.IsSbrEvident, PsFound = blocks.Tally.IsPsEvident };
            blocks.ReportSignaling(config, configNode ?? parent, where);
            if (configNode is not null)
            {
                configNode.Value = config.Codec;
            }
        }

        Report(context, parent, config, configNode, log, findings, stream, records, feed, carriesNoMode);
        findings.Flush(context);
    }

    // The children of a stream node whose units are read after the node is made.
    private sealed class ChildrenOf
    {
        public IReadOnlyList<Node> Children { get; set; } = [];
    }

    // Fewer access units than this say little: the decoder's buffer is large against them, and a variable encode's sizes often fit a constant rate too
    // (docs/formats/aac.md, "Constant or variable where no mode is stated").
    internal const int UnitsForConstantRate = 200;

    // The object types whose input buffer is the one of 14496-3 4.5.3.1: AAC Main, LC, SSR and LTP, ER AAC LC, LTP, LD and ELD, SBR and parametric stereo on them.
    private static bool HasKnownBuffer(int objectType) => objectType is 1 or 2 or 3 or 4 or 17 or 19 or 23 or 39;

    // The channels whose bits the decoder's input buffer holds: the core's but the LFE, one where parametric stereo makes two of a mono core; null where the configuration
    // does not say which channels are which.
    internal static int? BufferChannels(AacConfig config)
    {
        if (config.HasPs)
        {
            return 1;
        }

        if (config.Channels is not { } channels || (config.OutputLayout is null && channels > 2))
        {
            return null;
        }

        int counted = channels - (config.OutputLayout?.Count(s => s is Speaker.LowFrequency or Speaker.LowFrequency2) ?? 0);
        return counted > 0 ? counted : null;
    }

    internal static bool FitsConstantRate(AacConfig config, int units, Func<int, int> bytes, CancellationToken cancellation) =>
        units >= UnitsForConstantRate && HasKnownBuffer(config.ObjectType) && BufferChannels(config) is { } channels
        && ConstantRate.Fits(units, i => 8L * bytes(i), 6144L * channels, cancellation);

    // A method of its own, so that the lambda does not share a closure with Report's, which live as long as the report does and must not hold the input.
    private static bool SizesFit(AacConfig config, ChunkedList<Unit> units, CancellationToken cancellation) => FitsConstantRate(config, units.Count, i => units[i].Length, cancellation);

    private static void Report(CodecContext context, Node parent, AacConfig? config, Node? configNode, UnitLog log, FindingCollector findings, Node stream, ChildrenOf holder, DecodeFeed? feed, bool carriesNoMode)
    {
        Node Cover(string name, NodeValue? value, string description, NodeKind kind = NodeKind.Detail, string? topic = null) =>
            new(name, parent.Offset, parent.Length, value) { Kind = kind, Ranges = parent.Ranges, Description = description, Topic = topic };

        int rate = config?.OutputSampleRate ?? 0;
        int frame = config?.OutputFrameLength ?? 1024;
        var figures = new StreamFigures(rate) { StatedVariable = context.Configuration?.IsVbr };
        for (int i = 0; i < log.Units.Count; i++)
        {
            if (i % 4096 == 0)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
            }

            // An access unit with no byte declares nothing (aac.empty-access-units); it is no unit to count.
            ref readonly Unit unit = ref log.Units[i];
            if ((unit.Flags & IsCutPacket) != 0)
            {
                figures.AddSamples(frame);
            }
            else
            {
                figures.Add(unit.Offset, unit.Length, unit.Length > 0 ? frame : 0);
            }
        }

        if (!(context.Configuration is { AreSamplesEncrypted: true }))
        {
            figures.AddLost(log.Lost * frame);
        }

        // The padding at the end of the last block that the container states (Matroska's DiscardPadding) is what a decoder drops.
        // (capped at the samples of that block's frames, as for every codec).
        if (context.Configuration?.DiscardPadding is { } padding && rate > 0)
        {
            int frames = Math.Max(1, context.Configuration.DiscardPaddingFrames ?? 1);
            long samples = ContainerPadding.ToSamples(padding, rate);
            long held = Math.Min((long)frames * frame, figures.Samples);
            if (samples > held)
            {
                findings.AddNow(Severity.Warning, "aac.discard-padding-large", ContainerPadding.LargeMessage(samples, held, frames), parent);
            }

            figures.TrimEnd(Math.Min(samples, held));
            feed?.Trim(figures.Samples);
        }

        StreamVerification? verification = feed?.Finish(BlockLog.StoredChecksums(log.Blocks?.Tally));

        var leading = new List<Node>();
        bool encrypted = context.Configuration is { AreSamplesEncrypted: true };
        if (config is { ImplicitPossible: true } && !encrypted)
        {
            findings.AddNow(Severity.Info, "aac.implicit-signaling-not-checked",
                config.Sbr is null
                    ? "No SBR is signaled in the AudioSpecificConfig. SBR and PS can also be signaled implicitly, in the fill elements of the access units, which are not read for this object type; the stream may be HE-AAC or HE-AAC v2."
                    : "No PS is signaled in the AudioSpecificConfig. PS can also be signaled implicitly, in the fill elements of the access units, which are not read for this object type; the stream may be HE-AAC v2.",
                configNode ?? parent);
        }

        if (config is { IsUsac: true } && log.Blocks is null)
        {
            findings.AddNow(Severity.Info, "aac.usac-units-not-read",
                "The access units of this USAC stream are read only up to their usacIndependencyFlag: its configuration gives no core frame length, rate or element list that their syntax can be read with.", configNode ?? parent);
        }

        if (log.Empty > 0)
        {
            findings.AddNow(Severity.Warning, "aac.empty-access-units", $"{Counts.Number(log.Empty)} access units hold no bytes.", parent);
        }

        (string Text, int Index)? signature = log.Blocks is { Tally.FirstText: { } text } blocks ? (text, blocks.Tally.FirstTextBlock) : log.Signature;
        Node? signatureNode = signature is { } found ? UnitNode(log.Records, found.Index, withChildren: false) : null;
        Node? encoder = AacEncoder.Detect(
            signature is { } named ? new AacEncoder.Signature(named.Text, signatureNode!, named.Index) : null,
            context.EncoderClaims,
            (name, value, description) => Cover(name, value, description, topic: ClaimRoles.TopicOf(name)),
            (claim, text, name) => findings.Add(Severity.Info, "aac.encoder-claim-differs", claim.Source, _ =>
                AacEncoder.Disagreement(claim, text, name, "the file may have been written by other software, or kept its metadata when the audio was re-encoded.")),
            config?.UsacLayout,
            log.Blocks?.Tally);
        if (encoder is not null)
        {
            leading.Add(encoder);
        }

        Node? writer = WriterDetection.Detect(context.EncoderClaims, (name, value, description) => Cover(name, value, description, topic: ClaimRoles.TopicOf(name)),
            (claim, text, name) => findings.Add(Severity.Info, "aac.writer-claim-differs", claim.Source, _ => WriterDetection.Disagreement(claim, text, name)),
            AacEncoder.WriterName,
            format: config is { IsUsac: true }
                ? new WriterDetection.StreamFormat(KnownWriters.Usac, "Extended HE-AAC (USAC)", (claim, message, node) => findings.Add(Severity.Info, "aac.writer-other-format", node, _ => message))
                : new WriterDetection.StreamFormat(KnownWriters.Aac, "AAC", (claim, message, node) => findings.Add(Severity.Info, "aac.writer-other-format", node, _ => message)));
        if (writer is not null)
        {
            leading.Add(writer);
        }

        ClaimRoles.CompleteVersion(encoder, context.EncoderClaims, AacEncoder.WriterName);

        if (config is not null && !encrypted && log.Blocks is { } lostBlocks)
        {
            figures.AddLost(lostBlocks.SbrLostSamples(config));
        }

        if (carriesNoMode && figures.StatedVariable is null && config is not null && HasKnownBuffer(config.ObjectType) && BufferChannels(config) is not null && !encrypted && !log.HasGap && log.Lost == 0)
        {
            if (SizesFit(config, log.Units, context.CancellationToken))
            {
                figures.StatedVariable = false;
                figures.ModeBasis = Explain.BitrateModeFitsConstantRate;
            }
            else if (figures.IsVariable)
            {
                figures.ModeBasis = log.Units.Count < UnitsForConstantRate ? Explain.BitrateModeTooFewUnits : Explain.BitrateModeFitsNoConstantRate;
            }
        }

        Node statistics = figures.Statistics((name, value, kind, description) => Cover(name, value, description, kind), "Access Unit", "Access Units", out Node bitrate);
        if (log.HasElements)
        {
            Node elements = statistics.Add(Cover("First Elements", null, Explain.FirstElements, topic: Topics.RawDataBlocks));
            for (int id = 0; id < log.ElementCounts.Length; id++)
            {
                if (log.ElementCounts[id] > 0)
                {
                    string name = id < 8 ? AacTables.ElementName(id) : "None";
                    elements.Add(Cover(name, NodeValue.Integer(log.ElementCounts[id], "access units", "access unit"), Explain.FirstElementCount));
                }
            }
        }

        CodingNodes? nodes = null;
        if (log.Blocks is { } read)
        {
            nodes = CodingStatistics.Add(statistics, read, config, figures.Bytes, (name, value, description, topic) => Cover(name, value, description, topic: topic));
        }

        if (config is { IsUsac: true } && log.Blocks is null)
        {
            statistics.Add(Cover("Independent Access Units", NodeValue.Integer(log.Independent, "access units", "access unit"), Explain.IndependentUnits, topic: Topics.Usac));
        }

        if (!encrypted)
        {
            leading.Add(statistics);
        }

        UnitRecords records = log.Records;
        holder.Children = new BlockedChildren(leading, records.Units.Count, i => UnitNode(records, i, withChildren: true));
        stream.Value = encrypted ? NodeValue.Text("frames not read: encrypted") : NodeValue.Integer(log.Units.Count, "access units", "access unit");

        if (config is null)
        {
            return;
        }

        (string? encoderName, Confidence? encoderConfidence) = ClaimRoles.Resolved(encoder);
        (string? writerName, Confidence? writerConfidence) = ClaimRoles.Resolved(writer);
        List<Series> series = figures.Series(bitrate, context.CancellationToken);
        IReadOnlyList<CategorySeries> categories = log.Blocks is { } coded && nodes is not null && !encrypted
            ? coded.Recorder.Build(series.Count > 0 ? series[0].X : Array.Empty<double>(), series.Count > 0 ? series[0] : null, figures.Time, nodes, series, context.CancellationToken)
            : [];
        context.AddStream(new StreamInfo
        {
            Nodes = [stream],
            Codec = config.Codec,
            SampleRate = rate,
            CoreSampleRate = config.ReplicatedCoreSampleRate,
            Channels = config.OutputChannels ?? 0,
            ChannelMode = config.ChannelModeOf(log.Blocks?.Tally),
            ChannelLayout = config.OutputLayout,
            Samples = figures.Samples,
            LostSamples = figures.Lost,
            CodedSamples = figures.CodedSamples,
            Duration = figures.Duration,
            AverageBitrate = figures.AverageBitrate,
            IsVbr = figures.IsVariable,
            Encoder = encoderName,
            EncoderConfidence = encoderConfidence,
            Writer = writerName,
            WriterConfidence = writerConfidence,
            Series = series,
            CategorySeries = categories,
            StatedLevels = nodes?.Stated.Items ?? [],
            StatedLevelsOmitted = nodes?.Stated.Omitted ?? 0,
            Verification = verification,
        });
    }

    private static Node UnitNode(UnitRecords log, int index, bool withChildren)
    {
        Unit unit = log.Units[index];
        IReadOnlyList<ByteRange>? ranges = (unit.Flags & IsSplit) != 0 ? log.Splits[index] : null;
        string summary;
        if ((unit.Flags & IsRead) != 0)
        {
            summary = $"{Counts.Of(unit.Length, "byte", "bytes")}, {BlockLog.ElementList(unit.Elements, (unit.Flags & IsUsac) != 0)}{((unit.Flags & IsUsac) != 0 ? (unit.Tag != 0 ? ", independent" : ", dependent") : string.Empty)}";
        }
        else if ((unit.Flags & IsUsac) != 0)
        {
            summary = $"{Counts.Of(unit.Length, "byte", "bytes")}, {(unit.Tag != 0 ? "independent" : "dependent")}";
        }
        else if ((unit.Flags & IsFirstOnly) != 0 && unit.Elements >= 0)
        {
            summary = $"{Counts.Of(unit.Length, "byte", "bytes")}, {AacTables.ElementName(unit.Elements)}";
        }
        else
        {
            summary = unit.Length == 1 ? "1 byte" : $"{Counts.Number(unit.Length)} bytes";
        }

        bool usac = (unit.Flags & IsUsac) != 0;
        int sourceLength = SourceLength(unit);
        Node node = Node.FromShifted("Access Unit", unit.Offset, ranges is null ? sourceLength : ranges[^1].End - ranges[0].Offset, unit.Shift, BitWidth(unit.Length, unit.Shift, sourceLength), summary,
            withChildren ? () => UnitChildren(log, index, unit, ranges) : null, NodeKind.Frame,
            usac ? Explain.UsacAccessUnit : Explain.AccessUnit, usac ? Topics.Usac : Topics.RawDataBlocks);
        node.Ranges = ranges;
        return node;
    }

    private static List<Node> UnitChildren(UnitRecords log, int index, Unit unit, IReadOnlyList<ByteRange>? ranges)
    {
        var bytes = new UnitBytes(unit.Offset, unit.Length, ranges, unit.Shift, SourceLength(unit));
        if ((unit.Flags & IsUsac) != 0 && (unit.Flags & IsRead) == 0)
        {
            return unit.Length > 0 ? [bytes.Bits("IsIndependent", 0, 1, NodeValue.Boolean(unit.Tag != 0), Explain.IsIndependent)] : [];
        }

        if ((unit.Flags & IsRead) != 0)
        {
            List<Node> nodes = BlockLog.Nodes(log.Store!, log.Setup!, unit.Skeleton, bytes);
            long end = nodes.Count > 0 ? nodes.Max(n => n.End) - unit.Offset : 0;
            // A block read to its END owns the rest of its unit as trailing bytes, however long the
            // unit, since the aac.unit-trailing-bytes finding points to that node.
            if ((unit.Flags & HasTrailingBytes) != 0)
            {
                nodes.Add(TrailingNode(bytes, UnitStore.BlockBits(log.Store!.Read(unit.Skeleton)), unit.Length));
            }
            else if (unit.Length > BlockLog.MaxBlockBytes && end < unit.Length)
            {
                nodes.Add(bytes.Bits("Unread Bytes", BlockLog.MaxBlockBytes * 8, unit.Length * 8, NodeValue.Integer(unit.Length - BlockLog.MaxBlockBytes, "bytes"), Explain.UnreadUnitBytes));
            }

            return nodes;
        }

        if ((unit.Flags & IsFirstOnly) == 0 || unit.Elements < 0)
        {
            return [];
        }

        FirstElement element = log.Payloads.TryGetValue(index, out FirstElement stored)
            ? stored
            : FirstElement.Empty with { Id = unit.Elements, Tag = unit.Tag };
        log.Texts.TryGetValue(index, out string? text);
        return [.. element.Nodes(bytes, 0, text)];
    }

    // The file bytes that hold the bits of a unit: one more than its length where it does not begin on a byte.
    private static int SourceLength(in Unit unit) => unit.Length + (unit.Shift != 0 && unit.Length > 0 && (unit.Flags & EndsEarly) == 0 ? 1 : 0);

    private static long BitWidth(int length, int shift, long sourceLength) => Math.Min(length * 8L, (sourceLength * 8) - shift);

    private static Node TrailingNode(UnitBytes bytes, int blockEnd, int length) =>
        bytes.Bits("Trailing Bytes", blockEnd, length * 8, NodeValue.Integer(length - (blockEnd / 8), "bytes"), Explain.TrailingUnitBytes);

    // The records an access unit's node is built from, and nothing else: node factories capture this
    // and not the UnitLog, whose block reader and findings would stay alive with the report, and with
    // them the input.
    private sealed class UnitRecords(StreamSetup? setup, UnitStore? store)
    {
        public StreamSetup? Setup => setup;

        public UnitStore? Store => store;

        public ChunkedList<Unit> Units { get; } = new();

        public Dictionary<int, IReadOnlyList<ByteRange>> Splits { get; } = [];

        public Dictionary<int, FirstElement> Payloads { get; } = [];

        public Dictionary<int, string> Texts { get; } = [];
    }

    // What the access units of a stream come to while they are read: a 24-byte record each, the
    // coding statistics and what their nodes are rebuilt from (BlockLog); split units, and for the
    // types whose first element alone is read their fill and data stream elements and texts, which
    // are rare, are kept on the side.
    private sealed class UnitLog
    {
        private readonly AacConfig? _config;
        private readonly FindingCollector _findings;

        public UnitLog(AacConfig? config, FindingCollector findings)
        {
            _config = config;
            _findings = findings;
            if (config is not null && StreamSetup.CanRead(config))
            {
                Blocks = new BlockLog(new StreamSetup(config), findings);
            }

            Records = new UnitRecords(Blocks?.Setup, Blocks?.Store);
        }

        // What the access units' nodes are built from; the log keeps the rest.
        public UnitRecords Records { get; }

        public ChunkedList<Unit> Units => Records.Units;

        // A packet the container lost, cut or left empty: the units are not the stream's sizes in one piece.
        public bool HasGap { get; private set; }

        public BlockLog? Blocks { get; }

        public Dictionary<int, IReadOnlyList<ByteRange>> Splits => Records.Splits;

        public Dictionary<int, FirstElement> Payloads => Records.Payloads;

        public Dictionary<int, string> Texts => Records.Texts;

        // Per element ID, and at 8 the access units whose first element could not be read.
        public long[] ElementCounts { get; } = new long[9];

        public bool HasElements { get; private set; }

        public long Independent { get; private set; }

        public int Empty { get; private set; }

        // The access units that were cut by the data or whose syntax breaks.
        public long Lost { get; private set; }

        public (string Text, int Index)? Signature { get; private set; }

        // A sample the container puts in an audio pre-roll group (MappedBytes.RollDistance, ISO/IEC 14496-12 10.1) is one a decoder can start at, and a unit of that kind states
        // usacIndependencyFlag 1. The group need not hold every independent unit: ISO/IEC 23003-3's conformance streams leave out those that carry their own audio pre-roll element.
        private void CheckPreRollGroup(MappedBytes packet, IReadOnlyList<ByteRange> ranges, byte independent)
        {
            if (packet.RollDistance is not { } distance || distance == 0 || independent != 0)
            {
                return;
            }

            Node unit = UnitNodeAt(packet, ranges);
            long offset = unit.Offset;
            _findings.Add(Severity.Warning, "aac.usac-preroll-group-differs", unit, n => n == 1
                ? $"The access unit at 0x{offset:X} is dependent (usacIndependencyFlag 0) and its sample is in the audio pre-roll group of roll distance {Counts.Number(distance)}, which holds samples a decoder can start at."
                : $"{Counts.Number(n)} access units are dependent (usacIndependencyFlag 0) and their samples are in the audio pre-roll group, which holds samples a decoder can start at; the first is the one at 0x{offset:X}.");
        }

        // A sample the container takes as one a decoder can start at (MappedBytes.IsSyncSample) must stand alone: usacIndependencyFlag 1 (ISO/IEC 23003-3 6.2).
        private void CheckSyncSample(MappedBytes packet, IReadOnlyList<ByteRange> ranges, byte independent)
        {
            if (packet.IsSyncSample != true || independent != 0)
            {
                return;
            }

            Node unit = UnitNodeAt(packet, ranges);
            long offset = unit.Offset;
            bool isByDefault = packet.IsSyncSampleByDefault;
            _findings.Add(Severity.Warning, "aac.usac-sync-sample-dependent", unit, n => n == 1
                ? $"The access unit at 0x{offset:X} {(isByDefault ? "is a sync sample, as every sample of a track without an stss box is," : "is marked as a sync sample by the container")} but its usacIndependencyFlag is 0, so a decoder that starts there lacks the context it needs."
                : $"{Counts.Number(n)} access units {(isByDefault ? "are sync samples, as every sample of a track without an stss box is," : "are marked as sync samples by the container")} but have usacIndependencyFlag 0, first the one at 0x{offset:X}, so a decoder that starts there lacks the context it needs.");
        }

        public void Add(MappedBytes packet)
        {
            int index = Units.Count;
            IReadOnlyList<ByteRange> ranges = packet.FileRanges();
            byte flags = 0;
            if (ranges.Count > 1)
            {
                Splits[index] = ranges;
                flags |= IsSplit;
            }

            if (packet.Length == 0)
            {
                Empty++;
            }

            // Packets the container lost before this one (MappedBytes.FollowsGap), or a packet it cut, leave what the next unit depends on out of reach.
            HasGap |= packet.FollowsGap || packet.Length == 0 || (packet.IsCut && packet.Length > 0);
            if (packet.FollowsGap)
            {
                Blocks?.Gap();
                Blocks?.Feed?.Gap();
            }

            // The container says the packet is cut by the data (MappedBytes.IsCut), and the reading says its syntax breaks.
            bool isLost = packet.IsCut && packet.Length > 0;
            int elements = -1;
            byte tag = 0;
            long skeleton = -1;
            if (packet.IsCut && packet.Length > 0)
            {
                // A packet the container cut: its bytes are no access unit's, so it is neither read nor counted in the unit figures; its declared samples are
                // counted and lost.
                flags |= IsCutPacket;
                Blocks?.Gap();
                Blocks?.Skip();
                Blocks?.Feed?.Lost(packet, "Access Unit", null);
            }
            else if (_config is { IsUsac: true } && Blocks is null)
            {
                flags |= IsUsac;
                if (packet.Length > 0)
                {
                    tag = (byte)(packet.Span[0] >> 7);
                    Independent += tag;
                    CheckSyncSample(packet, ranges, tag);
                    CheckPreRollGroup(packet, ranges, tag);
                }
            }
            else if (_config is not null && AacTables.IsErrorResilient(_config.ObjectType) && Blocks is null)
            {
                flags |= IsErrorResilient;
            }
            else if (Blocks is not null)
            {
                flags |= IsRead;
                if (_config is { IsUsac: true })
                {
                    flags |= IsUsac;
                    if (packet.Length > 0)
                    {
                        tag = (byte)(packet.Span[0] >> 7);
                        Independent += tag;
                        CheckSyncSample(packet, ranges, tag);
                        CheckPreRollGroup(packet, ranges, tag);
                    }
                }

                int sourceLength = (int)ranges.Sum(r => r.Length);
                if (packet.BitShift != 0 && sourceLength == packet.Length)
                {
                    flags |= EndsEarly;
                }

                var where = new UnitBytes(packet.FileStart, packet.Length, ranges.Count > 1 ? ranges : null, packet.BitShift, sourceLength);
                Blocks.IsFailedUnit = packet.FailsChecksum;
                (skeleton, BlockResult result) = Blocks.Read(packet.Span, 0, packet.Length * 8, where, () => UnitNodeAt(packet, ranges), report: !packet.IsCut);
                if (Blocks.Feed is { } feed && packet.Length > 0)
                {
                    if (result.Ok)
                    {
                        bool isWhole = result.End >= packet.Length * 8 && !Blocks.HasSoftFindings;
                        feed.Decode(packet, "Access Unit", null, packet.FailsChecksum || result.HasSbrCrcFailure, reading: isWhole ? UnitReading.Whole : UnitReading.Flawed);
                    }
                    else
                    {
                        feed.Lost(packet, "Access Unit", null, result.Error?.Code is null or "aac.usac-dependent-without-context" ? UnitReading.WithoutContext : UnitReading.Broken);
                    }
                }

                isLost |= !result.Ok && packet.Length > 0;

                Blocks.EndUnit();
                elements = result.Elements;
                if (_config is not { IsUsac: true })
                {
                    Blocks.AddEvidence(result, Blocks.Count - 1);
                    int first = BlockLog.FirstElement(elements);
                    ElementCounts[(elements >> 24) == 0 && !result.Ok ? 8 : first]++;
                    HasElements = true;
                }
                if (result.Ok)
                {
                    if (result.End < packet.Length * 8)
                    {
                        flags |= HasTrailingBytes;
                        Node unit = UnitNodeAt(packet, ranges);
                        Node trailing = TrailingNode(where, result.End, packet.Length);
                        long offset = unit.Offset;
                        int count = packet.Length - (result.End / 8);
                        string after = _config is { IsUsac: true } ? "the last element of their unit"
                            : _config is not null && AacTables.IsErrorResilient(_config.ObjectType) ? "the last element of their raw data block" : "the END element of their raw data block";
                        _findings.Add(Severity.Warning, "aac.unit-trailing-bytes", trailing, n => n == 1
                            ? $"The access unit at 0x{offset:X} holds {Counts.Of(count, "byte", "bytes")} after {after.Replace("their", "its")}."
                            : $"{Counts.Number(n)} access units hold bytes after {after}, first the one at 0x{offset:X}.");
                    }
                }
            }
            else if (_config is { HasRawDataBlocks: true })
            {
                flags |= IsFirstOnly;
                FirstElement first = FirstElement.Read(packet.Span, 0);
                elements = first.Id;
                tag = (byte)Math.Max(0, first.Tag);
                ElementCounts[first.Id >= 0 ? first.Id : 8]++;
                HasElements = true;
                if (first.Id is 4 or 6)
                {
                    Payloads[index] = first;
                }

                if (first.Text(packet.Span) is { } text)
                {
                    Texts[index] = text;
                    Signature ??= (text, index);
                }
            }

            Lost += isLost ? 1 : 0;
            Units.Add(new Unit(packet.FileStart, packet.Length, elements, skeleton, flags, tag, packet.BitShift));
        }

        private static Node UnitNodeAt(MappedBytes packet, IReadOnlyList<ByteRange> ranges)
        {
            long span = ranges.Count > 0 ? ranges[^1].End - ranges[0].Offset : 0;
            Node unit = Node.FromShifted("Access Unit", packet.FileStart, span, packet.BitShift, BitWidth(packet.Length, packet.BitShift, ranges.Sum(r => r.Length)), kind: NodeKind.Frame);
            unit.Ranges = ranges.Count > 1 ? ranges : null;
            return unit;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Unit(long offset, int length, int elements, long skeleton, byte flags, byte tag, int shift)
    {
        // Where the store keeps the unit's block, plus one, above the bit shift (3 bits), the flags and the tag: 24 bytes in all.
        private readonly long _packed = ((skeleton + 1) << 19) | ((long)shift << 16) | ((long)flags << 8) | tag;

        public long Offset => offset;

        public int Length => length;

        // The packed element IDs of a read unit (BlockResult.Elements), or the first element's ID.
        public int Elements => elements;

        // Where the store keeps the unit's block, or -1.
        public long Skeleton => (_packed >> 19) - 1;

        // How many bits into its first byte the unit begins.
        public int Shift => (int)(_packed >> 16) & 7;

        public byte Flags => (byte)(_packed >> 8);

        // The first element's instance tag or count, or usacIndependencyFlag.
        public byte Tag => (byte)_packed;
    }
}
