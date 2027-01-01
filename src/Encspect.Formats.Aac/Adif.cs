using Encspect.Core;

namespace Encspect.Formats.Aac;

// adif_header (ISO/IEC 14496-3 1.A.3.1, Table 1.A.2; ISO/IEC 13818-7 6.1): one header, then raw data
// blocks with no length or sync between them (raw_data_stream, Table 1.A.3), each byte-aligned after
// its END element. Each block's end is only known once every element, the Huffman-coded spectral
// data included, is read, so a block that cannot be read ends the reading: nothing marks where the
// next one starts.
internal static class Adif
{
    // The header with its program config elements fits in a few hundred bytes; comments make it
    // longer, up to 16 elements of 255 bytes each.
    private const int MaxHeader = 1 << 13;

    // Blocks kept as records, as MP4 caps the samples of a fragmented track; the bytes past the cap are not read. A block can be one
    // byte, so the cap bounds the memory (about 80 bytes a block) whatever the input's size.
    internal const int MaxBlocks = 1 << 21;

    // A header that reads to its end with channels and a sample rate is class 91 (the signature and a header that holds together); a header that is cut or invalid
    // is class 40, below the chains of other formats further in (class 50 and 60) and above the weak class, so the parser reports it with its findings only where no chain
    // is found (the signature alone is four ASCII bytes any file may start with).
    private const int InvalidClass = 40;

    public static int Evidence(ByteReader reader)
    {
        try
        {
            return Read(reader, new Node("ADIF", reader.Start, 1), out _).IsValid ? 91 : InvalidClass;
        }
        catch (EndOfStreamException)
        {
            return InvalidClass;
        }
    }

    public static void Parse(ByteReader reader, Node parent, AnalysisContext context, IReadOnlyList<EncoderClaim> claims)
    {
        var leading = new List<Node>();
        var blocks = new ChunkedList<Block>();
        var kept = new KeptBlocks();
        Node region = parent.Add(RegionNode(reader.Start, reader.Length, leading, blocks, kept));
        Header header;
        try
        {
            header = Read(reader, region, out Node? node);
            if (node is not null)
            {
                leading.Add(node);
            }
        }
        catch (EndOfStreamException)
        {
            context.AddFinding(Severity.Warning, "aac.adif-header-truncated", "The ADIF header ends inside a field.", region);
            return;
        }

        if (!header.IsValid)
        {
            context.AddFinding(Severity.Warning, "aac.adif-header-invalid", header.Channels == 0
                ? "The first program config element of the ADIF header names no channels."
                : $"The first program config element of the ADIF header has the sampling frequency index {header.RateIndex}, which Table 1.22 of ISO/IEC 14496-3 gives no sampling frequency.", region);
            return;
        }

        var config = new AacConfig
        {
            ObjectType = header.ObjectType,
            CoreSampleRate = header.SampleRate,
            ChannelConfiguration = 0,
            Channels = header.Channels,
            Layout = header.Program?.Speakers,
            Elements = header.Program?.Elements,
            CoreFrameLength = 1024,
        };
        long dataStart = reader.Start + header.Length;
        if (!StreamSetup.CanRead(config))
        {
            long length = reader.End - dataStart;
            leading.Add(new Node("Raw Data Blocks", dataStart, length, NodeValue.Integer(length, "bytes")) { Description = Explain.AdifBlocks, Topic = Topics.RawDataBlocks });
            context.AddStream(new StreamInfo
            {
                Nodes = [region],
                Codec = config.Codec,
                SampleRate = config.OutputSampleRate,
                CoreSampleRate = config.ReplicatedCoreSampleRate,
                Channels = header.Channels,
                ChannelMode = config.ChannelMode,
                ChannelLayout = config.OutputLayout,
                IsVbr = header.IsVbr,
                Verification = BlockLog.CreateFeed(context, region, config).Finish([]),
            });
            return;
        }

        var findings = new FindingCollector();
        var log = new BlockLog(new StreamSetup(config), findings) { Feed = BlockLog.CreateFeed(context, region, config) };
        kept.Store = log.Store;
        kept.Setup = log.Setup;
        (string Text, int Index, long Offset)? signature = null;
        var run = new CountedRun();
        long position = ReadBlocks(reader, dataStart, log, blocks, findings, context.CancellationToken, ref signature, run);
        Node? counted = null;
        if (run.Blocks > 0)
        {
            counted = new Node("Counted Blocks", position - run.Bytes, run.Bytes, NodeValue.Integer(run.Blocks, "blocks", "block")) { Description = Explain.CountedBlocks };
            leading.Add(counted);
        }

        if (position < reader.End)
        {
            long rest = reader.End - position;
            var unread = new Node("Unread Bytes", position, rest, NodeValue.Integer(rest, "bytes", "byte")) { Description = run.Blocks > 0 ? Explain.UnreadBlocks : Explain.AdifUnread };
            leading.Add(unread);
            if (run.Blocks > 0)
            {
                findings.AddNow(Severity.Warning, "aac.blocks-limit",
                    $"The stream has more than {Counts.Number(MaxBlocks)} raw data blocks; the {Plural(run.Blocks, "block")} from 0x{position - run.Bytes:X} on are counted in its figures (blocks, samples, duration, bitrates) but have no node, and the graphs and statistics cover the blocks before them; "
                    + $"the {Plural(rest, "byte")} after them cannot be read to the end of a block and are not analyzed.", counted!);
            }
            else
            {
                findings.AddNow(Severity.Warning, "aac.adif-blocks-unread",
                    $"The {Plural(rest, "byte")} from 0x{position:X} are not read: ADIF marks no raw data block's start, so none can be found after one that cannot be read to its end.", unread);
            }
        }
        else if (run.Blocks > 0)
        {
            findings.AddNow(Severity.Warning, "aac.blocks-limit",
                $"The stream has more than {Counts.Number(MaxBlocks)} raw data blocks; the {Plural(run.Blocks, "block")} from 0x{position - run.Bytes:X} on are counted in its figures (blocks, samples, duration, bitrates) but have no node, and the graphs and statistics cover the blocks before them.", counted!);
        }

        config = config with { SbrFound = log.Tally.IsSbrEvident, PsFound = log.Tally.IsPsEvident };
        var figures = new StreamFigures(config.OutputSampleRate) { StatedVariable = header.IsVbr };
        for (int i = 0; i < blocks.Count; i++)
        {
            if (blocks[i].IsRead)
            {
                figures.Add(blocks[i].Offset, blocks[i].Length, config.OutputFrameLength);
            }
            else
            {
                // The block that breaks counts its declared samples all the same and is lost; its extent is not known, so its bytes are not counted.
                figures.AddUnreadable(config.OutputFrameLength);
            }
        }

        if (run.Blocks > 0)
        {
            double rate = 8.0 * figures.SampleRate / config.OutputFrameLength / 1000;
            figures.AddRun(run.Blocks, run.Bytes, run.Blocks * config.OutputFrameLength, run.Smallest, run.Largest, run.Smallest * rate, run.Largest * rate);
        }

        Node FirstBlock() => blocks.Count > 0 ? BlockNode(blocks, 0, null, null) : region;
        log.ReportSignaling(config, FirstBlock(), "ADIF");
        Node Cover(string name, NodeValue? value, NodeKind kind, string description, string? topic = null) =>
            new(name, region.Offset, region.Length, value) { Kind = kind, Description = description, Topic = topic };
        Node? encoder = AacEncoder.Detect(
            signature is { } found ? new AacEncoder.Signature(found.Text, BlockNode(blocks, found.Index, null, null), found.Index) : null,
            claims,
            (name, value, description) => Cover(name, value, NodeKind.Detail, description, ClaimRoles.TopicOf(name)),
            (claim, text, name) => findings.Add(Severity.Info, "aac.encoder-claim-differs", claim.Source, _ =>
                $"The {claim.Description} names \"{text}\", but the stream points to {name}; the tag may have been written by other software, or kept when the audio was re-encoded."),
            tally: log.Tally);
        if (encoder is not null)
        {
            leading.Add(encoder);
        }

        Node? writer = WriterDetection.Detect(claims, (name, value, description) => Cover(name, value, NodeKind.Detail, description, ClaimRoles.TopicOf(name)),
            (claim, text, name) => findings.Add(Severity.Info, "aac.writer-claim-differs", claim.Source, _ => WriterDetection.Disagreement(claim, text, name)),
            AacEncoder.WriterName,
            format: new WriterDetection.StreamFormat(KnownWriters.Aac, "AAC", (claim, message, node) => findings.Add(Severity.Info, "aac.writer-other-format", node, _ => message)));
        if (writer is not null)
        {
            leading.Add(writer);
        }

        ClaimRoles.CompleteVersion(encoder, claims, AacEncoder.WriterName);

        figures.AddLost(log.SbrLostSamples(config));

        Node statistics = figures.Statistics((name, value, kind, description) => Cover(name, value, kind, description), "Block", "Blocks", out Node bitrate);
        CodingNodes nodes = CodingStatistics.Add(statistics, log, config, figures.Bytes, (name, value, description, topic) => Cover(name, value, NodeKind.Detail, description, topic));
        leading.Add(statistics);
        findings.Flush(context);

        (string? encoderName, Confidence? encoderConfidence) = ClaimRoles.Resolved(encoder);
        (string? writerName, Confidence? writerConfidence) = ClaimRoles.Resolved(writer);
        List<Series> series = figures.Series(bitrate, context.CancellationToken);

        // A block that cannot be read ends the stream and is no point of the bitrate series, but its channel streams are in the
        // tally, so the coding series have it as a unit of their own: their x values are then the blocks' offsets.
        Series? shared = series.Count > 0 && series[0].X.Length == log.Recorder.Count ? series[0] : null;
        ReadOnlyMemory<double> offsets = shared?.X ?? Enumerable.Range(0, log.Recorder.Count).Select(i => (double)blocks[i].Offset).ToArray();
        IReadOnlyList<CategorySeries> categories = log.Recorder.Build(offsets, shared, figures.Time, nodes, series, context.CancellationToken);
        context.AddStream(new StreamInfo
        {
            Nodes = [region],
            Codec = config.Codec,
            SampleRate = config.OutputSampleRate,
            CoreSampleRate = config.ReplicatedCoreSampleRate,
            Channels = config.OutputChannels ?? 0,
            ChannelMode = config.ChannelModeOf(log.Tally),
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
            StatedLevels = nodes.Stated.Items,
            StatedLevelsOmitted = nodes.Stated.Omitted,
            Verification = log.Feed?.Finish(BlockLog.StoredChecksums(log.Tally)),
        });
    }

    // Reads raw data blocks one after another from start; returns where the reading ended. The data
    // is read through a window twice the longest block, moved on once the next block could run past it.
    private static long ReadBlocks(ByteReader reader, long start, BlockLog log, ChunkedList<Block> blocks, FindingCollector findings, CancellationToken cancellation,
        ref (string Text, int Index, long Offset)? signature, CountedRun run)
    {
        BlockReader? scanner = null;
        long scanned = 0;
        var cache = new BlockCache(reader);
        var window = new byte[2 * BlockLog.MaxBlockBytes];
        long windowStart = start;
        int windowLength = 0;
        long position = start;
        while (position < reader.End)
        {
            if ((blocks.Count + scanned) % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (position + BlockLog.MaxBlockBytes > windowStart + windowLength && windowStart + windowLength < reader.End)
            {
                windowStart = position;
                windowLength = cache.Read(position, window);
            }

            int at = (int)(position - windowStart);
            ReadOnlySpan<byte> data = window.AsSpan(at, Math.Min(windowLength - at, BlockLog.MaxBlockBytes));
            var where = new UnitBytes(position, data.Length, null);
            if (blocks.Count >= MaxBlocks)
            {
                // Past the limit on records a block is read only for its length, by a reader that keeps and counts nothing.
                scanner ??= new BlockReader(log.Setup, null);
                BlockResult scan = scanner.Read(data, 0, data.Length * 8, (int)Math.Min(scanned, int.MaxValue), where);
                if (!scan.Ok)
                {
                    return position;
                }

                int scannedLength = (scan.End + 7) / 8;
                run.Add(scannedLength);
                scanned++;
                position += scannedLength;
                continue;
            }

            int index = blocks.Count;
            long blockStart = position;
            int available = data.Length;
            (long skeleton, BlockResult read) = log.Read(data, 0, available * 8, where,
                () => new Node("Raw Data Block", blockStart, available) { Kind = NodeKind.Frame, Description = Explain.RawDataBlock, Topic = Topics.RawDataBlocks });
            log.AddEvidence(read, log.Count - 1);
            log.EndUnit();
            if (!read.Ok)
            {
                // The block that breaks reaches as far as a block can, where its finding places it.
                blocks.Add(new Block(position, available, read.Elements, skeleton, false));
                log.Feed?.Lost(new MappedBytes(ReadOnlyMemory<byte>.Empty, position), "Raw Data Block", null);
                return position + available;
            }

            int length = (read.End + 7) / 8;
            log.Feed?.Decode(new MappedBytes(window.AsMemory(at, length), position), "Raw Data Block", null, read.HasSbrCrcFailure);
            blocks.Add(new Block(position, length, read.Elements, skeleton, true));
            if (signature is null && log.Tally.FirstText is { } text)
            {
                signature = (text, index, position);
            }

            position += length;
        }

        return position;
    }

    private static string Plural(long count, string noun) => count == 1 ? $"1 {noun}" : $"{Counts.Number(count)} {noun}s";

    // The blocks past MaxBlocks, which are only measured.
    private sealed class CountedRun
    {
        public long Blocks { get; private set; }

        public long Bytes { get; private set; }

        public int Smallest { get; private set; } = int.MaxValue;

        public int Largest { get; private set; }

        public void Add(int length)
        {
            Blocks++;
            Bytes += length;
            Smallest = Math.Min(Smallest, length);
            Largest = Math.Max(Largest, length);
        }
    }

    // Built in a method of its own so that the node's factory captures these arguments and not the
    // locals of Parse, whose block reader, findings and reader would stay alive with the report, and
    // with them the input.
    private static Node RegionNode(long offset, long length, List<Node> leading, ChunkedList<Block> blocks, KeptBlocks kept) =>
        new("ADIF", offset, length, null, () => new BlockedChildren(leading, blocks.Count, i => BlockNode(blocks, i, kept.Store, kept.Setup)))
        {
            Kind = NodeKind.Stream,
            Description = Explain.Adif,
            Topic = Topics.Adts,
        };

    // What the blocks' nodes are rebuilt from, set once the blocks are read.
    private sealed class KeptBlocks
    {
        public UnitStore? Store { get; set; }

        public StreamSetup? Setup { get; set; }
    }

    private static Node BlockNode(ChunkedList<Block> blocks, int index, UnitStore? store, StreamSetup? setup)
    {
        Block block = blocks[index];
        return new Node("Raw Data Block", block.Offset, block.Length, BlockLog.ElementList(block.Elements),
            store is null || setup is null ? null : () => BlockLog.Nodes(store, setup, block.Skeleton, new UnitBytes(block.Offset, block.Length, null)))
        {
            Kind = NodeKind.Frame,
            Description = Explain.RawDataBlock,
            Topic = Topics.RawDataBlocks,
        };
    }

    private readonly record struct Block(long Offset, int Length, int Elements, long Skeleton, bool IsRead);

    private static Header Read(ByteReader reader, Node parent, out Node? node)
    {
        int length = (int)Math.Min(MaxHeader, reader.Length);
        byte[] bytes = reader.ReadBytesAt(reader.Start, length);
        var fields = new BitFields(new MappedBytes(bytes, reader.Start));
        var header = new Node("ADIF Header", reader.Start, 1);
        fields.Read(header, "ADIF ID", 32, Explain.AdifId, _ => "ADIF");
        if (fields.Flag(header, "HasCopyrightId", Explain.HasCopyrightId))
        {
            fields.Read(header, "Copyright ID", 72 - 63, Explain.CopyrightId, v => NodeValue.Integer(v));
            fields.Read(header, "Copyright ID (continued)", 63, Explain.CopyrightId, v => NodeValue.Hex(v, 16));
        }

        fields.Flag(header, "IsOriginal", Explain.AdifOriginal);
        fields.Flag(header, "IsHome", Explain.AdifHome);
        bool isVbr = fields.Read(header, "Bitstream Type", 1, Explain.BitstreamType, topic: Topics.BitrateModes, describe: v => v == 0 ? "0 (constant bitrate)" : "1 (variable bitrate)") != 0;
        long bitrate = fields.Read(header, "Bitrate", 23, Explain.AdifBitrate, v => NodeValue.Integer(v, "bit/s"));
        int count = (int)fields.Read(header, "Program Config Elements", 4, Explain.PceCount, v => NodeValue.Integer(v + 1)) + 1;
        int? channels = null;
        PceChannels? program = null;
        int objectType = 2;
        int sampleRate = 0;
        int firstRateIndex = 0;
        for (int i = 0; i < count; i++)
        {
            if (!isVbr)
            {
                fields.Read(header, "Buffer Fullness", 20, Explain.AdifBufferFullness);
            }

            int start = fields.Position;
            var pce = new Node("PCE", 0, 0);
            int profile = (int)((fields.Look(6) >> 0) & 3);
            int rateIndex = (int)(fields.Look(10) & 0xF);
            int elementChannels = ProgramConfigElement.Read(fields, pce, 0, (_, _, _, _) => { }, out PceChannels channelMap);
            header.Add(fields.Span("Program Config Element", start, NodeValue.Integer(elementChannels, "channels"), Explain.ProgramConfigElement, pce, Topics.ChannelLayouts));
            if (channels is null)
            {
                channels = elementChannels;
                program = channelMap;
                objectType = profile + 1;
                firstRateIndex = rateIndex;
                sampleRate = AacTables.SampleRate(rateIndex) ?? 0;
            }
        }

        fields.Align(0);
        node = fields.Span("ADIF Header", 0, null, Explain.AdifHeader, header);
        return new Header(fields.Position / 8, objectType, sampleRate, channels ?? 0, program, isVbr, bitrate, firstRateIndex);
    }

    private sealed record Header(int Length, int ObjectType, int SampleRate, int Channels, PceChannels? Program, bool IsVbr, long Bitrate, int RateIndex)
    {
        public bool IsValid => Channels > 0 && SampleRate > 0;
    }
}
