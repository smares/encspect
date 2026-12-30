using Encspect.Core;

namespace Encspect.Formats.Flac;

// FLAC in Ogg (RFC 9639, section 10.1): the first packet is 0x7F, "FLAC", the mapping's version, the number of header packets that follow
// and then "fLaC" with the STREAMINFO block; each further header packet is one metadata block, and each audio packet one frame. The frames
// are read as native FLAC's are, from the packet's bytes, and handed to the decoder the same way.
public sealed class FlacCodecParser : ICodecParser
{
    public const string CodecId = "flac";

    private const int MappingLength = 13;

    public string Id => CodecId;

    public void Parse(CodecContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Packets is not { } packets)
        {
            context.AddFinding(Severity.Info, "flac.payload-not-analyzed", "FLAC handed over as one payload is not analyzed; only Ogg packets are.", context.Parent);
            return;
        }

        var state = new State(context, isContained: true) { Stream = context.Parent, HeaderParent = context.Configuration?.Parent, IsStatedForPart = context.Configuration?.IsStatedForPart == true };
        // A container with a configuration (Matroska's CodecPrivate: the "fLaC" marker and the metadata blocks) hands the blocks over as the header packets,
        // with no Ogg mapping header before them.
        bool isMapped = context.Configuration is null;
        if (context.Configuration is { Data.Length: >= 4 } configuration && configuration.Data.Span[..4].SequenceEqual("fLaC"u8))
        {
            state.AddLeading(Node.FromMapped("Stream Marker", configuration.Data, 0, 4, "fLaC", description: Explain.Marker, topic: Topics.Stream));
        }

        var reader = new PacketReader(state, isMapped);
        int index = 0;
        foreach (MappedBytes packet in packets)
        {
            if (index % 4096 == 0)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
            }

            reader.Add(packet, index++);
        }

        reader.Finish();
    }

    private struct GranuleTally
    {
        private long? _base;

        public long Mismatches { get; private set; }

        public Node? First { get; private set; }

        public long FirstGranule { get; private set; }

        public long FirstCounted { get; private set; }

        // counted: the samples of the stream up to the end of the packet's frame.
        public void Check(MappedBytes packet, long counted, State s)
        {
            if (packet.EndPosition is not { } granule)
            {
                return;
            }

            // RFC 9639, section 10.1: the first audio page of a stream that is joined mid-way may state more than the samples counted;
            // that excess is the base the other pages count from.
            _base ??= Math.Max(0, granule - counted);
            if (granule - _base != counted)
            {
                Mismatches++;
                if (First is null)
                {
                    First = packet.EndPositionField ?? s.Stream;
                    FirstGranule = granule;
                    FirstCounted = counted;
                }
            }
        }
    }

    private sealed class PacketReader(State s, bool isMapped)
    {
        private readonly SubframeFacts[] _facts = new SubframeFacts[8];
        private readonly PartitionLog[] _logs = [new(), new(), new(), new(), new(), new(), new(), new()];
        private int _expectedHeaders = -1;
        private int _headerPackets;
        private bool _inHeaders = true;
        private bool _isBroken;
        private int _blocks;
        private Node? _firstTrailingFrame;
        private Node? _firstTrailingBlock;
        private long _moreStart = -1;
        private long _moreEnd;
        private int _more;
        private Node? _further;
        // The page granule positions against the frames' positions. While what the frame numbers count is open (State.IsNumberingOpen), the pages are checked
        // under both readings, sample numbers in _granules and frame numbers in _asFrames, and the settled one is kept: two tallies, whatever the stream's length.
        private GranuleTally _granules;
        private GranuleTally _asFrames;
        private bool _isGranuleReadingOpen;
        private long _start = -1;
        private long _end;

        public void Add(MappedBytes packet, int index)
        {
            _start = _start < 0 ? packet.FileStart : Math.Min(_start, packet.FileStart);
            _end = Math.Max(_end, packet.FileEnd);
            if (_isBroken)
            {
                return;
            }

            if (index == 0 && isMapped)
            {
                Mapping(packet);
            }
            else if (_inHeaders)
            {
                if (FrameHeader.HasSync(packet.Span))
                {
                    s.Findings.Add(Severity.Warning, "flac.metadata-no-last-block", s.Stream, _ => $"A frame begins at 0x{packet.FileStart:X} but no metadata block has the last-block flag; the metadata ends there.");
                    _inHeaders = false;
                    AddFurther();
                    Frame(packet);
                }
                else
                {
                    Metadata(packet, index);
                }
            }
            else
            {
                Frame(packet);
            }
        }

        public void Finish()
        {
            AddFurther();
            s.FinishNumbering();
            SettleGranules();
            if (_inHeaders && _blocks > 0 && !_isBroken)
            {
                s.Findings.Add(Severity.Warning, "flac.metadata-no-last-block", s.Stream, _ => "The stream's header packets end without a metadata block that has the last-block flag.");
            }

            if (_expectedHeaders > 0 && _headerPackets != _expectedHeaders && !_inHeaders)
            {
                int expected = _expectedHeaders;
                int found = _headerPackets;
                s.Findings.Add(Severity.Warning, "flac.ogg-header-count", s.Stream, _ =>
                    $"The mapping header says {Counts.Of(expected, "header packet", "header packets")} follow the first, but {Counts.Number(found)} hold metadata blocks.");
            }

            if (_granules.Mismatches > 0 && _granules.First is { } at)
            {
                long mismatches = _granules.Mismatches;
                long granule = _granules.FirstGranule;
                long counted = _granules.FirstCounted;
                s.Findings.Add(Severity.Warning, "flac.ogg-granule-mismatch", at, _ =>
                    $"A page's granule position is {Counts.Number(granule)}, but the frames up to its last packet hold {Counts.Of(counted, "sample", "samples")}{(mismatches > 1 ? $"; {Counts.Number(mismatches - 1)} more pages differ" : string.Empty)}.");
            }

            if (_start >= 0)
            {
                // Blocks that lie outside the stream's node (MP4's dfLa box) are no part of its extent, and a node that has the ranges of several stretches (MP4's samples)
                // is the stream's extent whole.
                bool isApart = _start < s.Stream.Offset || _end > s.Stream.End || s.Stream.Ranges is not null;
                Summary.Finish(s, isApart ? s.Stream.Offset : _start, isApart ? s.Stream.End : _end);
            }
        }

        private void Mapping(MappedBytes packet)
        {
            ReadOnlySpan<byte> data = packet.Span;
            FieldMap map = FieldMap.Of(packet);
            if (data.Length < MappingLength + 4 + StreamInfoBlock.Length || !data[..5].SequenceEqual((ReadOnlySpan<byte>)[0x7F, (byte)'F', (byte)'L', (byte)'A', (byte)'C']) || !data[9..13].SequenceEqual("fLaC"u8))
            {
                Node bad = s.Stream.Add(map.Bytes("Mapping Header", 0, packet.Length, NodeValue.Integer(packet.Length, "bytes"), Explain.MappingHeader, Topics.Ogg));
                s.Findings.Add(Severity.Warning, "flac.ogg-header-invalid", bad, _ =>
                    $"The first packet of the FLAC stream is {Counts.Of(packet.Length, "byte", "bytes")} long and does not hold the mapping header with the \"fLaC\" marker and a STREAMINFO block.");
                _isBroken = true;
                return;
            }

            int major = data[5];
            int minor = data[6];
            _expectedHeaders = (data[7] << 8) | data[8];
            Node header = s.Stream.Add(map.Bytes("Mapping Header", 0, MappingLength, null, Explain.MappingHeader, Topics.Ogg));
            header.Add(map.Bytes("Packet Type", 0, 1, NodeValue.Hex(0x7F, 2), Explain.OggPacketType, Topics.Ogg));
            header.Add(map.Bytes("Signature", 1, 4, "FLAC", Explain.OggSignature, Topics.Ogg));
            header.Add(map.Bytes("Major Version", 5, 1, NodeValue.Integer(major), Explain.OggMajorVersion, Topics.Ogg));
            header.Add(map.Bytes("Minor Version", 6, 1, NodeValue.Integer(minor), Explain.OggMinorVersion, Topics.Ogg));
            header.Add(map.Bytes("Header Packet Count", 7, 2, _expectedHeaders == 0 ? "unknown" : NodeValue.Integer(_expectedHeaders, "packets"), _expectedHeaders == 0 ? Explain.OggHeaderCountUnknown : Explain.OggHeaderCount, Topics.Ogg));
            header.Add(map.Bytes("Stream Marker", 9, 4, "fLaC", Explain.Marker, Topics.Stream));
            if (major != 1)
            {
                s.Findings.Add(Severity.Warning, "flac.ogg-version", header, _ => $"The mapping header gives the version {major}.{minor}; only version 1.0 of the mapping is defined.");
            }

            MappedBytes block = packet.Slice(MappingLength);
            ReadBlock(block, 0, packet.Length - MappingLength - 4);
        }

        private void Metadata(MappedBytes packet, int index)
        {
            if (packet.Length < 4)
            {
                s.Findings.Add(Severity.Warning, "flac.metadata-truncated", s.Stream, _ => $"The header packet at 0x{packet.FileStart:X} is {Counts.Of(packet.Length, "byte", "bytes")} long, too short for a metadata block header.");
                _headerPackets++;
                return;
            }

            _headerPackets++;
            ReadBlock(packet, index, packet.Length - 4);
        }

        // block holds a metadata block's header and as much of its data as the packet has.
        private void ReadBlock(MappedBytes block, int index, int available)
        {
            ReadOnlySpan<byte> header = block.Span;
            bool isLast = (header[0] & 0x80) != 0;
            int type = header[0] & 0x7F;
            int length = (header[1] << 16) | (header[2] << 8) | header[3];
            bool isTruncated = length > available;
            int present = Math.Min(available, length);
            MappedBytes whole = block.Slice(0, 4 + Math.Min(present, Encspect.Formats.Flac.Metadata.MaxBodyBytes));
            IReadOnlyList<ByteRange> ranges = block.FileRanges(0, 4 + present);
            bool paddingIsZero = type != BlockTypes.Padding || !block.Span[4..(4 + present)].ContainsAnyExcept((byte)0);
            bool isListed = index < Encspect.Formats.Flac.Metadata.MaxListedBlocks;
            s.Findings.Redirect = isListed ? null : () => _further!;
            Func<Node, Node?>? comment = type == BlockTypes.VorbisComment && !isTruncated && isListed
                ? parent => s.Context.ParseTag("Vorbis Comment", block.Slice(4, length), parent)
                : null;
            Node node = Encspect.Formats.Flac.Metadata.Read(s, whole, isLast, type, length, present, index, paddingIsZero, comment, ranges);
            s.MetadataBlocks++;
            _blocks++;
            if (isListed)
            {
                s.AddLeading(node);
            }
            else
            {
                _moreStart = _moreStart < 0 ? node.Offset : _moreStart;
                _moreEnd = node.Offset + node.Length;
                _more++;
            }

            if (isTruncated)
            {
                int declared = length;
                s.Findings.Add(Severity.Warning, "flac.metadata-truncated", node, _ => $"The packet ends inside the metadata block at 0x{block.FileStart:X}, which states {Counts.Of(declared, "byte", "bytes")}.");
            }
            else if (available > length)
            {
                Trailing(block, 4 + length, "metadata block", ref _firstTrailingBlock);
            }

            if (type is BlockTypes.SeekTable or BlockTypes.VorbisComment or BlockTypes.CueSheet && s.Seen(type) > 1)
            {
                string name = BlockTypes.Name(type);
                s.Findings.Add(Severity.Warning, "flac.metadata-block-repeated", node, _ => $"The stream has more than one {name} block; the specification allows one.", name);
            }

            s.Findings.Redirect = null;
            if (isLast)
            {
                _inHeaders = false;
                AddFurther();
                if (s.Info is null)
                {
                    s.Findings.Add(Severity.Warning, "flac.no-streaminfo", s.Stream, _ => "The stream has no STREAMINFO block as its first metadata block, so the sample rate, bit depth and the MD5 of the audio are not known.");
                }
            }
        }

        // The blocks past the listed ones are counted, as in a native file, and their findings point to the node that stands for them.
        private void AddFurther()
        {
            if (_more == 0 || _further is not null)
            {
                return;
            }

            _further = new Node("Further Metadata Blocks", _moreStart, _moreEnd - _moreStart, NodeValue.Integer(_more, "blocks", "block")) { Description = Explain.FurtherMetadataBlocks, Topic = Topics.MetadataBlocks };
            s.AddLeading(_further);
            int count = _more;
            s.Findings.Add(Severity.Info, "flac.metadata-blocks-not-listed", s.Stream, _ => $"The report lists the first {Counts.Number(Encspect.Formats.Flac.Metadata.MaxListedBlocks)} metadata blocks; {Counts.Of(count, "more", "more")} {Counts.Agree(count, "is", "are")} read but not listed.");
        }

        // Bytes in a packet after the frame or metadata block it carries: the first case gets a node, the rest are counted in the finding.
        private void Trailing(MappedBytes packet, int from, string what, ref Node? first)
        {
            int rest = packet.Length - from;
            s.UnreadBytes += rest;
            if (first is null)
            {
                first = Node.FromMapped("Trailing Data", packet, from, packet.Length, NodeValue.Integer(rest, "bytes"), description: Explain.TrailingPacketData);
                s.AddLeading(first);
            }

            long at = packet.FileStart;
            Node node = first;
            s.Findings.Add(Severity.Warning, "flac.ogg-packet-trailing", node, count =>
                $"The {what} in the packet at 0x{at:X} ends {Counts.Of(rest, "byte", "bytes")} before the packet does{(count > 1 ? $"; {Counts.Of(count - 1, "more packet", "more packets")} {Counts.Agree(count - 1, "has", "have")} bytes after {(what == "frame" ? (count == 2 ? "its frame" : "their frames") : (count == 2 ? "its metadata block" : "their metadata blocks"))}" : string.Empty)}.", what);
        }

        private void Frame(MappedBytes packet)
        {
            ReadOnlySpan<byte> data = packet.Span;
            HeaderFault fault = FrameHeader.TryRead(data, out FrameHeader header, FrameScanner.MayCountSamples(s.Info));
            if (fault is not (HeaderFault.None or HeaderFault.Crc8))
            {
                Invalid(packet, "does not start with a frame header", FrameHeader.DescribeInvalidCode(data));
                return;
            }

            header = FrameScanner.Resolve(header, s.Info);
            if (header.BitsPerSample == 0)
            {
                Invalid(packet, "leaves the sample size to a STREAMINFO block the stream does not have");
                return;
            }

            // As in RawReader: started before the walk where the header and STREAMINFO give the same layout.
            if (!s.IsHoldingFrames && s.Info is { } info && header.Channels == info.Channels && header.BitsPerSample == info.BitsPerSample)
            {
                s.StartSession();
            }

            IDecodeSession? session = s.Session is { IsDecoding: true } active ? active : null;
            FrameWalk walk = FrameWalker.Walk(data, header, _facts, session, _logs);
            EntryStatus status = EntryStatus.None;
            MappedBytes bytes = packet;
            if (packet.IsCut)
            {
                // The container cut the packet: the frame is cut as a file's last frame is (flac.frame-cut), and its CRC-16 is not compared.
                status = EntryStatus.Cut;
            }
            else if (walk.IsComplete)
            {
                if (walk.Length < data.Length)
                {
                    bytes = packet.Slice(0, walk.Length);
                    Trailing(packet, walk.Length, "frame", ref _firstTrailingFrame);
                }
            }
            else
            {
                status = EntryStatus.Unreadable | EntryStatus.ExtentFound;
            }

            s.AddFrame(bytes, header, walk, _facts, status, _logs, packet.FollowsGap, packet.FailsChecksum);
            if (s.IsNumberingOpen)
            {
                _isGranuleReadingOpen = true;
                _granules.Check(packet, header.Number + header.BlockSize, s);
                _asFrames.Check(packet, (header.IsVariable ? header.Number : header.Number * s.FixedBlockSize) + header.BlockSize, s);
            }
            else
            {
                SettleGranules();
                _granules.Check(packet, s.NextSample, s);
            }
        }

        private void SettleGranules()
        {
            if (_isGranuleReadingOpen && !s.Records.IsNumberedBySample)
            {
                _granules = _asFrames;
            }

            _isGranuleReadingOpen = false;
        }

        private void Invalid(MappedBytes packet, string reason, string? detail = null)
        {
            s.AddSkipped(packet.FileStart, packet.FileEnd - packet.FileStart, detail);
            s.Findings.Add(Severity.Warning, "flac.ogg-packet-invalid", s.Stream, _ => $"The packet at 0x{packet.FileStart:X} {reason}, so it is not read as a frame.");
        }
    }
}
