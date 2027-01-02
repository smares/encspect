using Encspect.Core;

namespace Encspect.Formats.Aac;

// LOAS, the synchronization layer of LATM (ISO/IEC 14496-3 1.7.2): AudioSyncStream() puts the sync word 0x2B7 and a 13-bit length before each AudioMuxElement.
// A sync word and a length only start a stream when a chain of frames follows them, as for ADTS. The access units of the first layer of the first program are read
// as the packets of "aac" are (AacCodecParser.ReadUnits).
public sealed class LoasParser : IFormatParser
{
    private const int HeaderLength = 3;
    private const int SniffLimit = 1 << 20;
    private const int ChainLength = 3;
    private const int FurtherChainLength = 8;

    // A chain this long at the start counts without a StreamMuxConfig: a recording that starts between two of them.
    private const int UnconfiguredChainLength = 16;

    public string Name => "LOAS";

    // Class 91 at the start of the data, as ADTS, whose first byte differs: three frames or frames to the exact end, one of them with a StreamMuxConfig that reads
    // and whose payloads end within 7 bits of the frame's end. Class 50 further in, with eight frames or frames to the end.
    public SniffResult Sniff(SniffContext context)
    {
        ByteReader reader = context.Reader;
        var cache = new BlockCache(reader);
        long start = cache.ZeroRunEnd(reader.Start, reader.End);
        if (ChainAt(cache, start, reader.End, ChainLength, UnconfiguredChainLength) is { } first)
        {
            return new SniffResult(91, start, first.Frames, End: first.End);
        }

        long limit = Math.Min(reader.End, start + SniffLimit);
        for (long position = cache.IndexOf(0x56, start + 1, limit); position >= 0; position = cache.IndexOf(0x56, position + 1, limit))
        {
            if (ChainAt(cache, position, reader.End, FurtherChainLength, int.MaxValue) is { } found)
            {
                return new SniffResult(50, position, found.Frames, End: found.End);
            }
        }

        return SniffResult.None;
    }

    private static (int Frames, long End)? ChainAt(BlockCache cache, long position, long end, int needed, int unconfigured)
    {
        int frames = 0;
        bool configured = false;
        long at = position;
        while (frames < SniffResult.MaxFrames && LengthAt(cache, at, end) is var length and > 0 && at + HeaderLength + length <= end)
        {
            configured = configured || Fits(cache, at, length);
            frames++;
            at += HeaderLength + length;
        }

        bool isLong = frames >= needed || (frames > 0 && at == end);
        return (isLong && configured) || frames >= unconfigured ? (frames, at) : null;
    }

    // Whether the frame states a StreamMuxConfig that reads and payloads that fill it.
    private static bool Fits(BlockCache cache, long position, int length)
    {
        var frame = new byte[HeaderLength + length];
        cache.Read(position, frame);
        var f = new BitFields(new MappedBytes(frame, position), HeaderLength * 8);
        try
        {
            if (f.Take(1) != 0 || LatmReader.ReadConfig(f, new Node("StreamMuxConfig", position, frame.Length), (_, _, _, _) => { }, out _) is not { HasSameTiming: true } config)
            {
                return false;
            }

            for (int i = 0; i < config.SubFrames; i++)
            {
                if (!LatmReader.ReadSubFrame(f, config, out _))
                {
                    return false;
                }
            }

            f.Skip(config.OtherDataBits);
            return f.Remaining < 8;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }

    // The audioMuxLengthBytes of the sync word at position, or 0 where there is none.
    private static int LengthAt(BlockCache cache, long position, long end)
    {
        if (position + HeaderLength > end || cache.ByteAt(position) != 0x56)
        {
            return 0;
        }

        int second = cache.ByteAt(position + 1);
        return (second & 0xE0) == 0xE0 ? ((second & 0x1F) << 8) | cache.ByteAt(position + 2) : 0;
    }

    // The first position from from on where a chain of three frames, or frames to the end, starts; -1 for none.
    private static long FindChain(BlockCache cache, long from, long end, CancellationToken cancellation)
    {
        int tried = 0;
        for (long position = cache.IndexOf(0x56, from, end); position >= 0; position = cache.IndexOf(0x56, position + 1, end))
        {
            if (++tried % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            long at = position;
            int frames = 0;
            while (frames < ChainLength && LengthAt(cache, at, end) is var length and > 0 && at + HeaderLength + length <= end)
            {
                frames++;
                at += HeaderLength + length;
            }

            if (frames == ChainLength || (frames > 0 && at == end))
            {
                return position;
            }
        }

        return -1;
    }

    public void Parse(ParseContext context)
    {
        ByteReader reader = context.Reader;
        var records = new Records();
        var walk = new Walk(new BlockCache(reader), records, context.CancellationToken);
        // The frames and the stream of their access units lie over the same bytes, so one region holds both.
        Node region = context.Root.Add(new Node("LOAS", reader.Start, reader.Length) { Description = Explain.Loas, Topic = Topics.Loas });
        region.Add(new Node("Frames", reader.Start, reader.Length, null, () => records.Children()) { Description = Explain.LoasFrames, Topic = Topics.Loas });

        using IEnumerator<MappedBytes> units = walk.Units(reader.Start, reader.End).GetEnumerator();
        if (units.MoveNext())
        {
            StreamMuxConfig config = walk.Stream!;
            if (config.Programs > 1 || config.Layers.Count > 1)
            {
                walk.Findings.AddNow(Severity.Info, "aac.loas-layers-ignored",
                    $"The StreamMuxConfig multiplexes {Counts.Of(config.Programs, "program", "programs")} with {Counts.Of(config.Layers.Count, "layer", "layers")} in all; the first layer of the first program is the stream that is read.",
                    config.ConfigNode);
            }

            AacCodecParser.ReadUnits(context, region, null, config.Config, config.ConfigNode, "The AudioSpecificConfig", walk.Findings, Rest(units), carriesNoMode: true);
            return;
        }

        walk.Findings.AddNow(Severity.Warning, "aac.no-configuration", "No frame holds a StreamMuxConfig that reads, so the object type, sample rate and channels are unknown.", region);
        walk.Findings.Flush(context);
    }

    private static IEnumerable<MappedBytes> Rest(IEnumerator<MappedBytes> units)
    {
        do
        {
            yield return units.Current;
        }
        while (units.MoveNext());
    }

    private enum FrameKind : byte
    {
        Frame,
        Gap,
    }

    // A frame, or bytes between frames. ConfigBits is the length of its StreamMuxConfig (0 where it has none), Config the index of that configuration's bits where
    // they differ from the ones in force before (-1 otherwise).
    private readonly record struct Record(long Offset, int Length, FrameKind Kind, int Config, int ConfigBits, int PayloadBit, int PayloadBytes, bool HasElement);

    // What frame nodes are built from, and nothing else: node factories capture this and not the walk, whose reader and findings would stay alive with the report.
    private sealed class Records
    {
        public ChunkedList<Record> Frames { get; } = new();

        // The bits of the StreamMuxConfigs, each different one once; their nodes are read again from them.
        public List<byte[]> Configs { get; } = [];

        public BlockedChildren Children()
        {
            ChunkedList<Record> frames = Frames;
            List<byte[]> configs = Configs;
            return new BlockedChildren([], frames.Count, i => FrameNode(frames[i], configs, withChildren: true));
        }

        public static Node FrameNode(Record record, List<byte[]> configs, bool withChildren) => record.Kind == FrameKind.Gap
            ? new Node("Gap", record.Offset, record.Length, NodeValue.Integer(record.Length, "bytes")) { Description = Explain.LoasGap }
            : new Node("Frame", record.Offset, record.Length, NodeValue.Integer(record.Length, "bytes"), withChildren ? () => Fields(record, configs) : null)
            {
                Kind = NodeKind.Frame,
                Description = Explain.LoasFrame,
            };

        // The StreamMuxConfig at bit 25 of a frame, read again from its bits.
        private static Node ConfigNode(long offset, byte[] bits)
        {
            int count = (bits[0] << 24) | (bits[1] << 16) | (bits[2] << 8) | bits[3];
            MappedBytes bytes = MappedBytes.Shifted(bits.AsMemory(4), [new ByteRange(offset + HeaderLength, (count + 8) / 8)], 1);
            var f = new BitFields(bytes);
            var read = new Node("StreamMuxConfig", 0, 1);
            LatmReader.ReadConfig(f, read, (_, _, _, _) => { }, out _);
            return f.Span("StreamMuxConfig", 0, null, Explain.StreamMuxConfig, read, Topics.Loas);
        }

        private static List<Node> Fields(Record record, List<byte[]> configs)
        {
            long offset = record.Offset;
            List<Node> fields = [];
            if (record.Length < HeaderLength)
            {
                return fields;
            }

            fields.Add(Node.FromBits("Syncword", offset, 0, 11, NodeValue.Hex(0x2B7, 3), description: Explain.LoasSyncword));
            fields.Add(Node.FromBits("audioMuxLengthBytes", offset, 11, 24, NodeValue.Integer(record.Length - HeaderLength, "bytes"), description: Explain.LoasLength));
            if (!record.HasElement)
            {
                return fields;
            }

            fields.Add(Node.FromBits("useSameStreamMux", offset, 24, 25, NodeValue.Boolean(record.ConfigBits == 0), description: Explain.UseSameStreamMux));
            if (record.Config >= 0)
            {
                fields.Add(ConfigNode(offset, configs[record.Config]));
            }
            else if (record.ConfigBits > 0)
            {
                fields.Add(Node.FromBits("StreamMuxConfig", offset, 25, 25 + record.ConfigBits, record.Config == -1 ? "as before" : "not shown", description: Explain.RepeatedStreamMuxConfig, topic: Topics.Loas));
            }

            if (record.PayloadBytes > 0)
            {
                fields.Add(Node.FromBits("Payload", offset, record.PayloadBit, record.PayloadBit + (8L * record.PayloadBytes), NodeValue.Integer(record.PayloadBytes, "bytes"),
                    description: Explain.LatmPayload));
            }

            return fields;
        }
    }

    // The walk over the frames, which yields the access units and records the frames as it goes.
    private sealed class Walk(BlockCache cache, Records records, CancellationToken cancellation)
    {
        // Frames and gaps kept as records, as for ADTS. The bytes past the cap are not read.
        private const int MaxRecords = RawAacParser.MaxFrames;

        // StreamMuxConfigs that differ and are kept to be shown; the buffer fullness alone gives up to 256 of one layout.
        private const int MaxConfigurations = 4096;

        private readonly Dictionary<string, int> _configurations = [];

        private StreamMuxConfig? _current;
        private byte[] _currentBits = [];
        private bool _followsGap;
        private bool _changed;

        public FindingCollector Findings { get; } = new();

        // The configuration the stream is read with: that of the first unit.
        public StreamMuxConfig? Stream { get; private set; }

        public IEnumerable<MappedBytes> Units(long start, long end)
        {
            long position = start;
            bool synced = false;
            while (position < end)
            {
                if (records.Frames.Count % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                if (records.Frames.Count >= MaxRecords)
                {
                    Node rest = new("Unread Bytes", position, end - position, NodeValue.Integer(end - position, "bytes")) { Description = Explain.UnreadFrames };
                    Findings.AddNow(Severity.Warning, "aac.frames-limit", $"The file has more than {Counts.Number(MaxRecords)} LOAS frames and gaps; the bytes from 0x{position:X} on are not analyzed.", rest);
                    yield break;
                }

                int length = LengthAt(cache, position, end);

                // Out of sync, a frame counts only with a chain behind it; in sync, as long as its sync word is there.
                if (length == 0 || (!synced && FindChain(cache, position, Math.Min(end, position + 1), cancellation) != position && FindChain(cache, position, end, cancellation) != position))
                {
                    long found = FindChain(cache, position + 1, end, cancellation);
                    AddGap(position, found < 0 ? end : found, leading: records.Frames.Count == 0, trailing: found < 0);
                    position = found < 0 ? end : found;
                    synced = found >= 0;
                    continue;
                }

                synced = true;
                int available = (int)Math.Min(HeaderLength + length, end - position);
                var frame = new byte[available];
                cache.Read(position, frame);
                foreach (MappedBytes unit in Element(new MappedBytes(frame, position), HeaderLength + length))
                {
                    yield return unit;
                }

                position += available;
            }
        }

        private void AddGap(long start, long end, bool leading, bool trailing)
        {
            long length = end - start;
            foreach ((long offset, int piece) in RunSplitter.Pieces(start, length))
            {
                records.Frames.Add(new Record(offset, piece, FrameKind.Gap, -1, 0, 0, 0, false));
            }

            var node = new Node("Gap", start, length, NodeValue.Integer(length, "bytes")) { Description = Explain.LoasGap };
            if (leading)
            {
                Findings.AddNow(Severity.Warning, "aac.leading-junk", $"{Counts.Of(length, "byte", "bytes")} before the first LOAS frame {Counts.Agree(length, "is", "are")} not audio.", node);
            }
            else if (trailing)
            {
                Findings.AddNow(Severity.Warning, "aac.trailing-data", $"{Counts.Of(length, "byte", "bytes")} after the last LOAS frame at 0x{start:X} {Counts.Agree(length, "is", "are")} not a frame.", node);
            }
            else
            {
                Findings.Add(Severity.Warning, "aac.sync-lost", node, count => count == 1
                    ? $"LOAS sync is lost for {Counts.Of(length, "byte", "bytes")} at 0x{start:X}."
                    : $"LOAS sync is lost {Counts.Number(count)} times, first for {Counts.Of(length, "byte", "bytes")} at 0x{start:X}.");
                _followsGap = true;
            }
        }

        // One AudioMuxElement (Table 1.48); declared is the frame's length by its header, more than the data holds for a cut one.
        private List<MappedBytes> Element(MappedBytes frame, int declared)
        {
            var units = new List<MappedBytes>(1);
            long offset = frame.FileStart;
            var record = new Record(offset, frame.Length, FrameKind.Frame, -1, 0, 0, 0, frame.Length > HeaderLength);
            bool cut = frame.Length < declared;
            Node Here() => Records.FrameNode(record, records.Configs, withChildren: false);
            if (cut)
            {
                Findings.AddNow(Severity.Warning, "aac.frame-truncated", $"The last LOAS frame at 0x{offset:X} has {Counts.Number(frame.Length)} of its {Counts.Of(declared, "byte", "bytes")}.", Here());
            }

            var f = new BitFields(frame, Math.Min(frame.Length, HeaderLength) * 8);
            int unitStart = f.Position;
            try
            {
                bool hasConfig = f.Take(1) == 0;
                if (hasConfig && !ReadConfig(f, ref record, Here))
                {
                    Lose();
                }
                else if (_changed)
                {
                    // Frames after a change of configuration are not read.
                }
                else if (_current is null)
                {
                    Findings.Add(Severity.Info, "aac.loas-before-configuration", Here(), count =>
                        $"{(count == 1 ? "A frame comes" : $"{Counts.Number(count)} frames come")} before the first StreamMuxConfig and cannot be read.");
                }
                else if (!ReadFrames(f, ref unitStart, ref record, Here, units))
                {
                    Findings.Add(Severity.Warning, "aac.loas-framing-not-read", Here(), count =>
                        $"{(count == 1 ? "A frame's payloads are" : $"The payloads of {Counts.Number(count)} frames are")} not read: the StreamMuxConfig sends access units in chunks, or with a frame length type of a speech coder or a reserved one.");
                }
            }
            catch (EndOfStreamException)
            {
                if (!cut)
                {
                    Findings.Add(Severity.Warning, "aac.frame-damaged", Here(), count =>
                        $"{(count == 1 ? "A LOAS frame ends" : $"{Counts.Number(count)} LOAS frames end")} before the payloads it declares, first at 0x{offset:X}.");
                }

                Lose();
            }

            records.Frames.Add(record);
            return units;

            // The frame's unit is lost: what is left of it stands for it, marked as cut.
            void Lose()
            {
                if (Stream is not null && !_changed && unitStart < frame.Length * 8)
                {
                    units.Add(Marked(frame.SliceBits(unitStart, (frame.Length * 8) - unitStart).AsCut()));
                }
            }
        }

        private MappedBytes Marked(MappedBytes unit)
        {
            if (!_followsGap)
            {
                return unit;
            }

            _followsGap = false;
            return unit.AsFollowingGap();
        }

        // The StreamMuxConfig of a frame, which replaces the one in force where it differs; false where it cannot be used.
        private bool ReadConfig(BitFields f, ref Record record, Func<Node> here)
        {
            int start = f.Position;
            if (_current is not null && Repeats(f))
            {
                record = record with { ConfigBits = f.Position - start };
                return true;
            }

            var node = new Node("StreamMuxConfig", f.Bytes.FileStart, f.Bytes.Length);
            // The findings on its fields wait until it is known whether the frame shows them: where it does not, they point at the frame.
            var found = new List<(Severity Severity, string Code, string Message, Node At)>();
            StreamMuxConfig? config = null;
            string? problem = null;
            bool shown = false;
            void Flush()
            {
                foreach ((Severity severity, string code, string message, Node at) in found)
                {
                    Findings.Add(severity, code, shown ? at : here(), _ => message);
                }
            }

            try
            {
                config = LatmReader.ReadConfig(f, node, (severity, code, message, at) => found.Add((severity, code, message, at)), out problem);
            }
            finally
            {
                // A configuration that ends early throws, and is not shown.
                if (config is null)
                {
                    Flush();
                }
            }

            if (config is null)
            {
                Findings.Add(Severity.Warning, "aac.loas-config-unreadable", here(), count => count == 1
                    ? $"The StreamMuxConfig {problem}."
                    : $"{Counts.Number(count)} StreamMuxConfigs cannot be used; the first {problem}.");
                return false;
            }

            record = record with { ConfigBits = f.Position - start };
            if (Stream is { } stream && !config.ConfigBits.AsSpan().SequenceEqual(stream.ConfigBits))
            {
                Findings.Add(Severity.Warning, "aac.loas-config-changed", here(), count =>
                    $"The AudioSpecificConfig changes{(count == 1 ? string.Empty : $" {Counts.Number(count)} times")}; only the access units of the first configuration are read.");
                _changed = true;
                Flush();
                return true;
            }

            _current = config;
            _currentBits = f.Copy(start, f.Position);
            string key = Convert.ToBase64String(_currentBits);
            if (!_configurations.TryGetValue(key, out int index))
            {
                index = records.Configs.Count < MaxConfigurations ? records.Configs.Count : -2;
                if (index >= 0)
                {
                    _configurations[key] = index;
                    records.Configs.Add(_currentBits);
                }
            }

            record = record with { Config = index };
            shown = index >= 0;
            Flush();
            return true;
        }

        // Whether the configuration at the position of fields has the bits of the one in force, and if so moves past it.
        private bool Repeats(BitFields f)
        {
            int count = (_currentBits[0] << 24) | (_currentBits[1] << 16) | (_currentBits[2] << 8) | _currentBits[3];
            if (count > f.Remaining || !f.Copy(f.Position, f.Position + count).AsSpan().SequenceEqual(_currentBits))
            {
                return false;
            }

            f.Skip(count);
            return true;
        }

        // The subframes, other data and what is left of the element; false where the payloads' framing is not read.
        private bool ReadFrames(BitFields f, ref int unitStart, ref Record record, Func<Node> here, List<MappedBytes> units)
        {
            StreamMuxConfig config = _current!;
            if (!config.HasSameTiming)
            {
                return false;
            }

            for (int i = 0; i < config.SubFrames; i++)
            {
                unitStart = f.Position;
                if (!LatmReader.ReadSubFrame(f, config, out (int Start, int Bytes) first))
                {
                    return false;
                }

                if (i == 0)
                {
                    record = record with { PayloadBit = first.Start, PayloadBytes = first.Bytes };
                }

                Stream ??= config;
                units.Add(Marked(f.Bytes.SliceBits(first.Start, 8L * first.Bytes)));
            }

            unitStart = f.Length;
            f.Skip(config.OtherDataBits);
            if (f.Remaining >= 8)
            {
                int left = f.Remaining / 8;
                Findings.Add(Severity.Warning, "aac.loas-leftover", here(), count => count == 1
                    ? $"A LOAS frame holds {Counts.Of(left, "byte", "bytes")} after its payloads."
                    : $"{Counts.Number(count)} LOAS frames hold bytes after their payloads.");
            }

            return true;
        }
    }
}
