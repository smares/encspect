using System.Buffers.Binary;
using Encspect.Core;

namespace Encspect.Formats.Vorbis;

// An audio packet: its length, its mode and what the first bits say. 8 bytes; its offset is kept
// apart (Records.OffsetOf).
internal readonly record struct PacketRecord(int Length, byte Mode, PacketFlags Flags)
{
    public bool IsBlock => (Flags & PacketFlags.NoBlock) == 0;

    public bool IsLong => (Flags & PacketFlags.Long) != 0;
}

[Flags]
internal enum PacketFlags : byte
{
    None = 0,
    Long = 1,
    PreviousLong = 2,
    NextLong = 4,

    // Packets that code no block: an empty packet, one whose type bit is 1, one whose mode is
    // missing or undefined, and any packet when the setup header gave no modes.
    Empty = 8,
    NotAudio = 16,
    BadMode = 32,
    Unread = 64,
    NoBlock = Empty | NotAudio | BadMode | Unread,
}

public sealed partial class VorbisParser
{
    private const string TagName = "Vorbis Comment";

    // The records audio packet nodes are built from once the stream is closed.
    private sealed class Records
    {
        private ChunkedList<long>? _offsets = new();
        private double[]? _seriesOffsets;

        public ChunkedList<PacketRecord> Packets { get; } = new();

        // Per audio packet, the end of the highest residue partition it codes in coefficients (NoBandwidth for a packet without a block, or a cut one).
        public ChunkedList<ushort> CodedEnds { get; } = new();

        // Packets that span pages, by index: their file ranges.
        public Dictionary<int, ByteRange[]> Ranges { get; } = [];


        // For packets a container changed (MappedBytes.IsOpaque), whose parts map to the whole range they come from: the length of that
        // range plus one, 0 for the others. A list of its own, filled to the last such packet, because a stream with many of them keeps
        // four bytes for each instead of a dictionary entry.
        private ChunkedList<int>? _spans;

        public void AddOpaque(int packet, long span)
        {
            _spans ??= new ChunkedList<int>();
            while (_spans.Count < packet)
            {
                _spans.Add(0);
            }

            _spans.Add((int)Math.Min(span + 1, int.MaxValue));
        }

        public bool IsOpaque(int packet) => _spans is { } spans && packet < spans.Count && spans[packet] != 0;

        // The length of the file range an opaque packet comes from.
        public long SpanOf(int packet) => _spans![packet] - 1;

        public int ModeBits { get; set; }

        public int Blocksize0 { get; set; }

        public int Blocksize1 { get; set; }

        public long OffsetOf(int packet) => _seriesOffsets is { } offsets ? (long)offsets[packet] : _offsets![packet];

        public void Add(long offset, PacketRecord record)
        {
            _offsets!.Add(offset);
            Packets.Add(record);
        }

        // The offsets as doubles, which hold every file offset exactly, for the bitrate series; the
        // records read them from there from now on.
        public double[] OffsetsForSeries(CancellationToken cancellationToken)
        {
            var offsets = new double[Packets.Count];
            for (int i = 0; i < offsets.Length; i++)
            {
                if (i % 65536 == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                offsets[i] = _offsets![i];
            }

            _seriesOffsets = offsets;
            _offsets = null;
            return offsets;
        }

        public int BlockSize(PacketRecord packet) => packet.IsLong ? Blocksize1 : Blocksize0;
    }

    private sealed partial class StreamState(CodecContext context)
    {
        private readonly Node _parent = context.Parent;
        private readonly FindingCollector _findings = new();
        private readonly Records _records = new();
        private readonly long[] _modeCounts = new long[64];

        // A container that holds the headers apart (CodecContext.Configuration, Matroska's CodecPrivate) and hands them over as the first
        // packets has no Ogg pages, so nothing is said of where they lie on a page.
        private readonly bool _isContained = context.Configuration is not null;

        // The entropy pass and the decoding (docs/design/lossy-decoders.md): the setup header's model and the walker over it exist where libvorbis would accept both headers;
        // the session starts at the first audio packet with the two headers as its configuration.
        private PacketWalker? _walker;
        private SetupModel? _model;
        private byte[]? _identificationBytes;
        private byte[]? _setupBytes;
        private long _setupOffset;
        private IDecodeSession? _session;
        private bool _pendingGap;
        private bool _isCommentAccepted;
        // The ranges the granule positions trim out of the packet being read (the start trimming, Gap Trimming, the end trimming), stated to the decoder before
        // the packet: libvorbis discards them from that packet's own samples.
        private readonly List<(long First, long Samples)> _ranges = [];

        // Matroska's DiscardPadding is the end trimming of the track's last block, known before the first packet but only meaningful against the total, so the
        // feed runs behind by the frames of that block: the last packets are held until the end of the stream, where the trim is stated before the first of them.
        private readonly bool _delaysFeed = context.Configuration?.DiscardPadding is > 0;
        private readonly int _blockFrames = Math.Max(1, context.Configuration?.DiscardPaddingFrames ?? 1);
        private readonly Queue<(MappedBytes Packet, int Index, PacketRecord Record, long First, long Samples, bool FollowsGap)> _held = new();
        private readonly Queue<long> _tail = new();
        private List<(long First, long Samples)>? _heldRanges;
        private long _containerTrim;
        private readonly SortedDictionary<int, long> _bandwidths = [];

        private Identification? _identification;
        private Node? _identificationNode;
        private SetupResult? _setup;
        private Node? _comment;
        private int _seen;
        private bool _hasComment;
        private bool _hasSetup;

        // Audio packets: counts, bytes per block size, and the stretch of the file they cover.
        private int _packets;
        private long _bytes;
        private long _longBlocks;
        private long _shortBlocks;
        private readonly long[] _blockBytes = new long[2];
        private readonly int[] _smallest = [int.MaxValue, int.MaxValue];
        private readonly int[] _largest = new int[2];
        private readonly HashSet<int> _sizes = [];
        private long _audioStart = -1;
        private long _audioEnd;

        // The overlap rule (section 4.3.8): a block returns a quarter of the previous block and a
        // quarter of its own, the first block nothing. The granule positions (section A.2) count the
        // samples returned up to a page's last packet; the first audio page's may be offset from
        // that count, and the last page's may be smaller, where the decoder trims the end.
        private int _previousIndex = -1;
        private long _decoded;

        // The audio packets a container cut, by index, and the samples of the others: the bitrate figures cover those.
        private readonly HashSet<int> _cutPackets = [];
        private long _wholeDecoded;
        private readonly long[] _wholeBlocks = new long[2];

        // The samples returned by the blocks of packets a container cut (MappedBytes.IsCut) and whose mode still reads: part of _decoded.
        private long _lost;
        private long _lastReturned;
        private long _firstReturned;
        private long _secondReturned;
        private int _blocks;
        private long? _firstOffset;
        private long _firstTrimOffset;
        private long _firstPositionReturned;

        // The count libvorbis keeps: the granule position it last took (the first one, one after a gap, or the one of a page that
        // disagrees) and the samples decoded when it did; the position the packets give at a later point is the first plus the
        // samples decoded since. Two values and no difference, so that a position of any size cannot overflow.
        private bool _hasAnchor;
        private long _anchorPosition;
        private long _anchorDecoded;
        private bool _afterGap;
        private bool _afterSkipped;
        private long? _countBase;
        private long _endTrim;
        private long _gapTrim;
        private EndCut? _beyondPackets;
        private EndCut? _largeTrim;
        private Node? _firstPositionField;
        private int _firstPositionPacket;

        // Whether a mapping that audio packets use couples the two channels (section 4.2.4); where no audio packet was read, whether any mapping does.
        private bool IsCoupled()
        {
            if (_model is not { } model)
            {
                return false;
            }

            bool anyRead = _modeCounts.Any(count => count > 0);
            IEnumerable<MappingModel> used = anyRead ? model.ModeMapping.Where((_, mode) => _modeCounts[mode] > 0).Select(mapping => model.Mappings[mapping]) : model.Mappings;
            return used.Any(mapping => mapping.CouplingMagnitude.Length > 0);
        }

        // The setup header fails its container's check: every audio packet is decoded with what may be wrong, so each counts as failing. (The identification header cannot:
        // it is alone on its stream's first page, and a stream whose first page fails is not identified.)
        private bool _isSetupFailed;

        private bool HasTime => _identification is { HasTime: true } && _setup is { HasModes: true };

        private long Rate => _identification?.Rate ?? 0;

        public void Add(MappedBytes packet, int index)
        {
            _seen = index + 1;
            if (index == 0)
            {
                AddIdentification(packet);
            }
            else if (index == 1)
            {
                CheckHeaderGranule(packet, "comment");
                if (IsHeader(packet, 3))
                {
                    AddComment(packet);
                }
                else
                {
                    UnexpectedHeader(packet, "comment header (type 3)", "second");
                }
            }
            else if (index == 2)
            {
                CheckHeaderGranule(packet, "setup");
                if (IsHeader(packet, 5))
                {
                    AddSetup(packet);
                }
                else
                {
                    UnexpectedHeader(packet, "setup header (type 5)", "third");
                }
            }
            else
            {
                AddAudio(packet);
            }
        }

        private static bool IsHeader(MappedBytes packet, byte type) =>
            packet.Length >= 7 && packet.Span[0] == type && packet.Span[1..7].SequenceEqual("vorbis"u8);

        private void UnexpectedHeader(MappedBytes packet, string expected, string ordinal)
        {
            Node node = _parent.Add(Node.FromMapped("Unexpected Packet", packet, 0, packet.Length, NodeValue.Integer(packet.Length, "bytes", "byte"), description: Explain.UnexpectedPacket));
            _findings.Add(Severity.Warning, "vorbis.header-missing", node, _ =>
                $"The stream's {ordinal} packet is not the {expected} the Vorbis I specification puts there (section 4.2.1); decoders refuse the stream, and its audio packets are only counted.");
        }

        // Section A.2: pages that hold only headers have the granule position 0.
        private void CheckHeaderGranule(MappedBytes packet, string header)
        {
            if (packet.EndPosition is { } position && position != 0 && packet.EndPositionField is { } field)
            {
                _findings.Add(Severity.Warning, "vorbis.header-granule", field, _ =>
                    $"The page that ends the {header} header has the granule position {Counts.Number(position)}, where pages of headers have 0 (Vorbis I specification, section A.2).");
            }
        }

        private void AddIdentification(MappedBytes packet)
        {
            CheckHeaderGranule(packet, "identification");
            _identification = Identification.Read(packet.Span);
            if (_identification is not { } id)
            {
                Node node = _parent.Add(Node.FromMapped("Identification Header", packet, 0, packet.Length, NodeValue.Integer(packet.Length, "bytes", "byte"),
                    description: Explain.IdentificationShort, topic: Topics.VorbisBlocks));
                _findings.Add(Severity.Warning, "vorbis.header-short", node, _ =>
                    $"The identification header holds {Count(packet.Length, "byte", "bytes")}, fewer than its {Identification.Length}; decoders refuse the stream, and its audio packets are only counted.");
                return;
            }

            if (id.IsUsable && id.HasFraming && id.Channels > 0 && id.Rate is > 0 and <= int.MaxValue && !packet.IsCut && IsHeader(packet, 1))
            {
                _identificationBytes = packet.Span[..Identification.Length].ToArray();
            }

            _identificationNode = _parent.Add(id.ToNode(packet));
            _records.Blocksize0 = id.Blocksize0;
            _records.Blocksize1 = id.Blocksize1;

            // Section A.2: the identification header is alone on the first page.
            if (!_isContained && packet.EndPosition is null)
            {
                _findings.Add(Severity.Warning, "vorbis.page-layout", _identificationNode, _ =>
                    "The identification header shares its page with other packets, where the Vorbis I specification puts it on a page of its own (section A.2).");
            }

            if (packet.Length > Identification.Length)
            {
                Node extra = _parent.Add(Node.FromMapped("Identification Extra Data", packet, Identification.Length, packet.Length,
                    NodeValue.Integer(packet.Length - Identification.Length, "bytes", "byte"), description: Explain.IdentificationExtraData));
                _findings.Add(Severity.Info, "vorbis.header-extra-data", extra, _ =>
                    $"The identification header holds {Count(packet.Length - Identification.Length, "byte", "bytes")} after its framing bit, which decoders ignore.");
            }

            CheckIdentification(id);
        }

        // What libvorbis 1.3.7 checks when it unpacks the header (info.c, _vorbis_unpack_info).
        private void CheckIdentification(Identification id)
        {
            if (id.Version != 0)
            {
                _findings.Add(Severity.Warning, "vorbis.version", Field("Vorbis Version"), _ =>
                    $"The identification header gives the Vorbis version {id.Version}; Vorbis I requires 0, and decoders refuse other versions, so the audio packets are only counted.");
            }

            if (id.Channels == 0)
            {
                _findings.Add(Severity.Warning, "vorbis.channels-invalid", Field("Channels"), _ =>
                    "The identification header gives 0 channels; the Vorbis I specification requires at least one, and decoders refuse the stream.");
            }

            if (id.Rate == 0 || id.Rate > int.MaxValue)
            {
                _findings.Add(Severity.Warning, "vorbis.rate-invalid", Field("Sample Rate"), _ =>
                    $"The identification header gives a sample rate of {Counts.Number(id.Rate)} Hz, which decoders refuse, so the stream has no duration.");
            }

            if (!id.AreBlocksizesValid)
            {
                _findings.Add(Severity.Warning, "vorbis.blocksize-invalid", Field(id.Blocksize0Exponent is >= 6 and <= 13 ? "Blocksize 1" : "Blocksize 0"), _ =>
                    $"The identification header gives the block sizes {Counts.Number(1L << id.Blocksize0Exponent)} and {Counts.Number(1L << id.Blocksize1Exponent)}; the Vorbis I specification allows 64 to 8,192 with the first not larger than the second (section 4.2.2), so decoders refuse the stream and its audio packets are only counted.");
            }

            if (!id.HasFraming)
            {
                _findings.Add(Severity.Warning, "vorbis.framing-missing", Field("Framing Bit"), _ =>
                    "The identification header's framing bit is 0; libvorbis 1.3.7 refuses the header.");
            }
        }

        private Node Field(string name) => _identificationNode!.Children.First(c => c.Name == name);

        // Section 5.2.1: the comment follows "\x03vorbis", and a framing bit follows the comment.
        private void AddComment(MappedBytes packet)
        {
            _hasComment = true;
            _isCommentAccepted = !packet.IsCut && CommentAccepted(packet.Span);
            Node prefix = Node.FromMapped("Comment Header", packet, 0, 7, "\\x03vorbis", description: Explain.CommentPrefix);
            _parent.Add(prefix);
            if (packet.IsCut)
            {
                if (packet.Length > 7)
                {
                    _parent.Add(Node.FromMapped("Cut Comment Data", packet, 7, packet.Length, NodeValue.Integer(packet.Length - 7, "bytes", "byte"), description: Explain.CutCommentData));
                }

                return;
            }

            MappedBytes body = packet.Slice(7);
            _comment = body.Length > 0 ? context.ParseTag(TagName, body, _parent) : null;
            int end = _comment is null ? 7 : 7 + (packet.IsOpaque ? CommentBytes(body.Span) : BytesBefore(body, _comment.End));
            if (end < packet.Length)
            {
                bool framing = (packet.Span[end] & 1) != 0;
                Node node = _parent.Add(Node.FromBits("Framing Bit", packet, end * 8L, (end * 8L) + 1, NodeValue.Boolean(framing), description: Explain.CommentFramingBit,
                    order: BitOrder.LeastSignificantFirst));
                if (!framing)
                {
                    _findings.Add(Severity.Warning, "vorbis.framing-missing", node, _ => "The comment header's framing bit is 0; libvorbis 1.3.7 refuses the header.");
                }

                if (end + 1 < packet.Length)
                {
                    Node trailing = _parent.Add(Node.FromMapped("Comment Trailing Data", packet, end + 1, packet.Length, NodeValue.Integer(packet.Length - end - 1, "bytes", "byte"),
                        description: Explain.CommentTrailingData));
                    _findings.Add(Severity.Info, "vorbis.comment-trailing-data", trailing, _ =>
                        $"The comment header holds {Count(packet.Length - end - 1, "byte", "bytes")} after its framing bit, which readers ignore.");
                }
            }
            else
            {
                _findings.Add(Severity.Warning, "vorbis.framing-missing", _comment ?? prefix, _ =>
                    "The comment header ends without its framing bit; libvorbis 1.3.7 refuses the header.");
            }
        }

        // What libvorbis 1.3.7 checks when it unpacks the comment header (lib/info.c, _vorbis_unpack_comment): the lengths of the vendor string and of each comment lie inside the
        // packet, and a framing bit follows. A header it refuses is one it cannot decode the stream after.
        private static bool CommentAccepted(ReadOnlySpan<byte> packet)
        {
            if (packet.Length < 7 + 8)
            {
                return false;
            }

            var bits = new PacketBits(packet[7..]);
            long storage = packet.Length - 7;
            long vendor = bits.Read(32);
            if (vendor < 0 || vendor > storage - 8)
            {
                return false;
            }

            bits.Advance((int)(vendor * 8));
            long comments = bits.Read(32);
            if (comments < 0 || comments > ((storage - (bits.Position / 8)) >> 2))
            {
                return false;
            }

            for (long i = 0; i < comments; i++)
            {
                long length = bits.Read(32);
                if (length < 0 || length > storage - (bits.Position / 8))
                {
                    return false;
                }

                bits.Advance((int)(length * 8));
            }

            return bits.Read(1) == 1;
        }

        // The length of the comment header's comment from its own layout (Vorbis I, section 5.2.1: the vendor string and the user comments, each with
        // a 32-bit length), for a packet put together from other bytes (a CodecPrivate that was inflated), whose bytes have no file offsets to count by.
        private static int CommentBytes(ReadOnlySpan<byte> body)
        {
            if (body.Length < 4)
            {
                return body.Length;
            }

            long position = 4 + (long)BinaryPrimitives.ReadUInt32LittleEndian(body);
            if (position + 4 > body.Length)
            {
                return body.Length;
            }

            long count = BinaryPrimitives.ReadUInt32LittleEndian(body[(int)position..]);
            position += 4;
            for (long i = 0; i < count; i++)
            {
                if (position + 4 > body.Length)
                {
                    return body.Length;
                }

                position += 4 + (long)BinaryPrimitives.ReadUInt32LittleEndian(body[(int)position..]);
                if (position > body.Length)
                {
                    return body.Length;
                }
            }

            return (int)position;
        }

        // How many of the packet's bytes lie before a file offset.
        private static int BytesBefore(MappedBytes packet, long offset)
        {
            int count = 0;
            foreach (ByteRange range in packet.FileRanges())
            {
                if (range.End <= offset)
                {
                    count += (int)range.Length;
                    continue;
                }

                count += (int)Math.Max(0, offset - range.Offset);
                break;
            }

            return count;
        }

        private void AddSetup(MappedBytes packet)
        {
            _hasSetup = true;
            _isSetupFailed = packet.FailsChecksum;
            _setup = SetupDecoder.Decode(packet, _identification?.Channels ?? 0, context.CancellationToken);
            _parent.Add(_setup.Node);
            foreach (Problem problem in _setup.Problems)
            {
                _findings.Add(problem.Severity, problem.Code, problem.Node, count => count == 1 ? problem.Message : $"{problem.Message} ({Counts.Number(count)} such problems in the setup header.)");
            }

            // Section A.2: the setup header ends its page, so the first audio packet starts a new one.
            if (!_isContained && packet.EndPosition is null)
            {
                _findings.Add(Severity.Warning, "vorbis.page-layout", _setup.Node, _ =>
                    "The setup header does not end its page, where the Vorbis I specification starts the audio on a fresh page (section A.2).");
            }

            if (_setup.HasModes)
            {
                _records.ModeBits = _setup.ModeBits;
            }

            // A setup libvorbis refuses (a warning of the walk) is not decoded; one it accepts gives the walker the packets are read with.
            bool exceeds = false;
            if (_identificationBytes is not null && _isCommentAccepted && !packet.IsCut && _setup.Problems.All(p => p.Severity != Severity.Warning)
                && SetupModel.Read(packet.Span, _identification!.Channels, context.CancellationToken, out exceeds) is { } model)
            {
                _model = model;
                _walker = new PacketWalker(model, _identification.Blocksize0, _identification.Blocksize1);
                _setupBytes = packet.Span.ToArray();
                _setupOffset = packet.FileStart;
            }
            else if (exceeds)
            {
                _findings.Add(Severity.Info, "vorbis.setup-too-large", _setup.Node, _ =>
                    "The setup header states more codebook entries than the analyzer takes for its size (4,096 and 64 for each byte of the header, at most 8 Mi in all) or more than 8 Mi lookup values in all, which libvorbis accepts; the stream's packets are not walked, so it has no Coded Bandwidth, and its audio is not decoded.");
            }
        }

        private void AddAudio(MappedBytes packet)
        {
            int index = _records.Packets.Count;
            PacketRecord record = Read(packet);
            _records.Add(packet.FileStart, record);
            if (packet.IsOpaque)
            {
                _records.AddOpaque(index, packet.FileEnd - packet.FileStart);
            }
            else if (packet.FileEnd - packet.FileStart != packet.Length)
            {
                _records.Ranges[index] = [.. packet.FileRanges()];
            }

            _packets++;
            _pendingGap |= packet.FollowsGap;

            // The sizes and bitrates cover the packets the container hands over whole, as the other formats' do: a cut packet counts in the samples only.
            if (packet.IsCut)
            {
                _cutPackets.Add(index);
            }
            else
            {
                _bytes += packet.Length;
                _sizes.Add(packet.Length);
            }

            _audioStart = _audioStart < 0 ? packet.FileStart : Math.Min(_audioStart, packet.FileStart);
            _audioEnd = Math.Max(_audioEnd, packet.FileEnd);
            _afterGap |= packet.FollowsGap;

            // A damaged packet that reads as none with a block leaves a gap: the next block's overlap is not the undamaged one (docs/design/damaged-units.md).
            _pendingGap |= packet.FailsChecksum && (record.Flags & PacketFlags.NoBlock) != PacketFlags.None;

            // libvorbis loses its count at the packet after one it refuses (the sequence numbers are not consecutive).
            _afterSkipped |= (record.Flags & PacketFlags.NoBlock) != PacketFlags.None;
            switch (record.Flags & PacketFlags.NoBlock)
            {
                case PacketFlags.Empty:
                    _findings.Add(Severity.Warning, "vorbis.empty-packet", PacketNode(_records, index), count =>
                        $"{Count(count, "audio packet is", "audio packets are")} empty; decoders skip {(count == 1 ? "it" : "them")}. The first at 0x{packet.FileStart:X}.");
                    break;
                case PacketFlags.NotAudio:
                    _findings.Add(Severity.Warning, "vorbis.not-audio", PacketNode(_records, index), count =>
                        $"{Count(count, "packet", "packets")} after the headers {(count == 1 ? "has" : "have")} the packet type bit set, so {(count == 1 ? "it is" : "they are")} not audio; decoders skip {(count == 1 ? "it" : "them")} (section 4.3.1). The first at 0x{packet.FileStart:X}.");
                    break;
                case PacketFlags.BadMode:
                    _findings.Add(Severity.Warning, "vorbis.mode-invalid", PacketNode(_records, index), count =>
                        $"{Count(count, "audio packet names", "audio packets name")} a mode the setup header does not define, or end{(count == 1 ? "s" : string.Empty)} before the mode and window flags; decoders skip {(count == 1 ? "it" : "them")} (section 4.3.1). The first at 0x{packet.FileStart:X}.");
                    break;
                case PacketFlags.None:
                    AddBlock(index, record, packet.IsCut);

                    // libvorbis is given a granule position only with a packet it accepts as audio, so a position on an empty, a
                    // not-audio or an invalid packet is not taken.
                    TrackPosition(packet);
                    NoteTail(_lastReturned);
                    if (_delaysFeed && _walker is not null)
                    {
                        if (packet.IsCut)
                        {
                            // A cut packet is lost whatever the padding says: what is held goes first, in order.
                            FlushHeld();
                        }
                        else
                        {
                            _held.Enqueue((packet, index, record, _decoded - _lastReturned, _lastReturned, _pendingGap));
                            _pendingGap = false;
                            _records.CodedEnds.Add(NoBandwidth);
                            while (_held.Count > _blockFrames)
                            {
                                WalkOldest();
                            }

                            return;
                        }
                    }

                    Walk(packet, index, record);
                    return;
            }

            NoteTail(0);
            _records.CodedEnds.Add(NoBandwidth);
        }

        // Section 4.3.1: the packet type bit, the mode number in ilog(modes - 1) bits, and for a
        // long block the previous and next window flags.
        private PacketRecord Read(MappedBytes packet)
        {
            if (packet.Length == 0)
            {
                return new PacketRecord(0, 0, PacketFlags.Empty);
            }

            ReadOnlySpan<byte> data = packet.Span;
            if ((data[0] & 1) != 0)
            {
                return new PacketRecord(packet.Length, 0, PacketFlags.NotAudio);
            }

            if (_setup is not { HasModes: true } setup || _identification is not { IsUsable: true })
            {
                return new PacketRecord(packet.Length, 0, PacketFlags.Unread);
            }

            var bits = new BitReader(packet.Data, BitOrder.LeastSignificantFirst);
            bits.Read(1);
            int mode = bits.Read(setup.ModeBits);
            if (bits.IsOverrun || mode >= setup.ModeIsLong!.Length)
            {
                return new PacketRecord(packet.Length, (byte)Math.Min(mode, 255), PacketFlags.BadMode);
            }

            if (!setup.ModeIsLong[mode])
            {
                return new PacketRecord(packet.Length, (byte)mode, PacketFlags.None);
            }

            int previous = bits.Read(1);
            int next = bits.Read(1);
            if (bits.IsOverrun)
            {
                return new PacketRecord(packet.Length, (byte)mode, PacketFlags.BadMode | PacketFlags.Long);
            }

            return new PacketRecord(packet.Length, (byte)mode, PacketFlags.Long | (previous == 1 ? PacketFlags.PreviousLong : 0) | (next == 1 ? PacketFlags.NextLong : 0));
        }

        private void AddBlock(int index, PacketRecord record, bool isCut)
        {
            int kind = record.IsLong ? 1 : 0;

            // The block counts and sizes cover the packets handed over whole.
            if (!isCut)
            {
                _modeCounts[record.Mode]++;
                if (record.IsLong)
                {
                    _longBlocks++;
                }
                else
                {
                    _shortBlocks++;
                }

                _wholeBlocks[kind]++;
                if (HasTime)
                {
                    _distribution.Add(PacketBitrate(record));
                }

                _blockBytes[kind] += record.Length;
                _smallest[kind] = Math.Min(_smallest[kind], record.Length);
                _largest[kind] = Math.Max(_largest[kind], record.Length);
            }

            int size = _records.BlockSize(record);
            long returned = 0;
            if (_previousIndex >= 0)
            {
                PacketRecord previous = _records.Packets[_previousIndex];
                returned = (_records.BlockSize(previous) / 4) + (size / 4);
                CheckWindows(index, record, _previousIndex, previous);
            }

            _blocks++;
            if (_blocks == 2)
            {
                _secondReturned = returned;
            }

            _firstReturned = _blocks == 1 ? returned : _firstReturned;
            _lastReturned = returned;
            _decoded += returned;
            if (isCut)
            {
                _lost += returned;
            }
            else
            {
                _wholeDecoded += returned;
            }

            if (_afterGap || _afterSkipped)
            {
                // libvorbis counts the samples of a page from the first block after a gap, which it does not count itself.
                _countBase ??= _decoded;
            }

            _previousIndex = index;
        }

        // The window flags of a long block say what size its neighbors are, and decoders shape the
        // window's halves by them (section 4.3.1), so a flag that does not match the neighbor
        // shapes the overlapping halves differently.
        private void CheckWindows(int index, PacketRecord current, int previousIndex, PacketRecord previous)
        {
            if (_afterGap)
            {
                return;
            }

            bool previousSaysLong = (current.Flags & PacketFlags.PreviousLong) != 0;
            bool nextSaysLong = (previous.Flags & PacketFlags.NextLong) != 0;
            if (current.IsLong && previousSaysLong != previous.IsLong)
            {
                WindowMismatch(index, "previous", previous.IsLong);
            }

            if (previous.IsLong && nextSaysLong != current.IsLong)
            {
                WindowMismatch(previousIndex, "next", current.IsLong);
            }
        }

        private void WindowMismatch(int index, string which, bool isLong)
        {
            _findings.Add(Severity.Warning, "vorbis.window-flag-mismatch", PacketNode(_records, index), count =>
                $"{Count(count, "window flag does", "window flags do")} not match the size of the neighboring block: the first, in the packet at 0x{_records.OffsetOf(index):X}, gives a {(isLong ? "short" : "long")} {which} block where it is {(isLong ? "long" : "short")}. Decoders shape the window by the flag (section 4.3.1), so the overlapping halves differ.");
        }

        // Section A.2: a page's granule position is the number of the last sample its last packet
        // returns. The first audio page's may differ from the count of returned samples: a larger
        // one starts the stream later in a longer program, a smaller one discards samples at the
        // start; the last page's may be smaller, which trims the end.
        private void TrackPosition(MappedBytes packet)
        {
            if (packet.EndPosition is not { } position || !HasTime)
            {
                return;
            }

            bool isEnd = packet.IsEndOfStream;

            // libvorbis loses its count at a gap and at the packet after a refused one, and counts again from the first block after it
            // (the first block of the stream is the same case). The first position taken is then measured by those samples.
            bool lost = !_hasAnchor || _afterGap || _afterSkipped;
            Int128 counted = _decoded - (_countBase ?? (_hasAnchor ? _decoded : 0));
            if (!_hasAnchor)
            {
                // A stream whose only position is the last one: a smaller position trims the end.
                // The offset is measured from the start of the stream; what libvorbis trims by it is measured from where its count
                // began, which is later after a refused packet.
                Int128 offset = (Int128)position - _decoded;
                _firstOffset = ClampOffset(isEnd ? Int128.Max(0, offset) : offset);
                _firstTrimOffset = ClampOffset((Int128)position - counted);
                _firstPositionReturned = _lastReturned;
                _hasAnchor = true;
                _firstPositionField = packet.EndPositionField;
                _firstPositionPacket = _packets - 1;

                // The start trimming is the first samples of the packet that carries the position, as libvorbis discards them (block.c, "trim the beginning").
                if (StartTrimming(report: false) is > 0 and long start)
                {
                    _ranges.Add((_decoded - _lastReturned, start));
                }
            }
            else if (lost)
            {
                // A position below the samples counted since the count was lost discards samples at the start of the page, at most
                // what the packet returns (block.c, "trim the beginning").
                if (!isEnd && counted > position)
                {
                    long gap = (long)Int128.Min(counted - position, _lastReturned);
                    _gapTrim += gap;

                    // The samples libvorbis discards (block.c, "trim the beginning") are the first ones of this packet's output.
                    _ranges.Add((_decoded - _lastReturned, gap));
                }
            }
            else if (!isEnd && Expected() != position)
            {
                // The count continues from the page's position (libvorbis takes every position it is given), so that the surplus
                // or the shortfall of a repeated, missing or miscounted packet is not charged to the end trimming.
                Int128 expected = Expected();
                Node field = packet.EndPositionField ?? _parent;
                _findings.Add(Severity.Warning, "vorbis.granule-inconsistent", field, count =>
                    $"{Count(count, "granule position does", "granule positions do")} not match the samples the packets before {(count == 1 ? "it" : "them")} return: the first, at 0x{field.Offset:X}, is {Counts.Number(position)} where the packets give {expected.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}. Only the last page may end the stream early (section A.2). Each later page is compared with the count continued from the position before it.");
            }

            if (isEnd)
            {
                TrimEnd(packet, position, lost, lost ? counted : Expected());
            }

            // libvorbis takes the position of every page, the end-of-stream page included, as its count.
            SetAnchor(position);
            _afterGap = false;
            _afterSkipped = false;
            _countBase = null;
        }

        private Int128 Expected() => (Int128)_anchorPosition + (_decoded - _anchorDecoded);

        private void SetAnchor(long position)
        {
            _anchorPosition = position;
            _anchorDecoded = _decoded;
        }

        private static long Clamp(Int128 value) => (long)Int128.Clamp(value, long.MinValue, long.MaxValue);

        // Clamped so that its negation cannot overflow.
        private static long ClampOffset(Int128 value) => (long)Int128.Clamp(value, -long.MaxValue, long.MaxValue);

        // A figure at the clamp is a lower bound.
        private static string Samples(long count) => count == long.MaxValue ? $"at least {Count(count, "sample", "samples")}" : Count(count, "sample", "samples");

        // What an end-of-stream page's position cuts from the last packet, at the first such page and at any later one (a repeated
        // page follows a gap, and libvorbis then counts from the first block after it).
        private void TrimEnd(MappedBytes packet, long position, bool lost, Int128 reached)
        {
            Int128 trim = reached - position;
            Node field = packet.EndPositionField ?? _parent;
            if (trim < 0 && !lost)
            {
                _beyondPackets ??= new EndCut(position, field, Clamp(-trim), 0);
            }

            // Section A.2 lets the granule position indicate "less audio data than the final packet would normally return", so at
            // most the samples of the last packet; libvorbis strips no more than it has buffered for it (vorbis_synthesis_blockin),
            // which oggdec's output confirms.
            if (trim > _lastReturned)
            {
                _largeTrim ??= new EndCut(position, field, Clamp(trim), _lastReturned);
                trim = _lastReturned;
            }

            _endTrim += trim > 0 ? (long)trim : 0;
            if (trim > 0)
            {
                // The samples are the last ones of this packet's output (the packet that carries the position is the last of its page).
                _ranges.Add((_decoded - (long)trim, (long)trim));
            }
        }

        private sealed record EndCut(long Position, Node Field, long Trim, long Limit);

        public void Finish()
        {
            if (_seen == 0)
            {
                return;
            }

            _containerTrim = Math.Min(PaddingSamples(), _tail.Sum());
            if (_held.Count > 0 && _containerTrim > 0)
            {
                // The padding is stated before the first packet that is still held: the last ones, which it takes samples from.
                _heldRanges = [(_decoded - _containerTrim, _containerTrim)];
            }

            FlushHeld();

            StreamVerification? verification = _session?.Finish([]);

            CheckPackets();
            long startTrim = StartTrimming();
            long trim = EndTrimming();
            long samples = HasTime ? Math.Clamp(_decoded - startTrim - trim - _gapTrim, 0, _decoded) : 0;
            Node? encoder = AddEncoder();
            Node? writer = AddWriter();
            ClaimRoles.CompleteVersion(encoder, CommentClaims());
            Node? anchor = AddStatistics(samples, startTrim, trim);
            Node? packets = AddPackets();

            if (_identification is { } id)
            {
                var built = Series(anchor, packets);
                context.AddStream(new StreamInfo
                {
                    Nodes = [_parent],
                    Codec = "Vorbis",
                    SampleRate = (int)Math.Min(id.Rate, int.MaxValue),
                    Channels = id.Channels,
                    ChannelMode = id.Channels == 2 && IsCoupled() ? "Joint stereo" : id.Channels > 0 ? ChannelMode(id.Channels) : null,
                    ChannelLayout = VorbisParser.Speakers(id.Channels),
                    Samples = samples,
                    LostSamples = HasTime ? _lost : 0,
                    CodedSamples = HasTime ? _decoded : 0,
                    StartOffset = _firstOffset,
                    Duration = HasTime ? samples / (double)Rate : 0,
                    AverageBitrate = HasTime && _wholeDecoded > 0 ? _bytes * 8.0 * Rate / _wholeDecoded / 1000 : null,
                    IsVbr = _isVariable,
                    Encoder = ClaimRoles.Resolved(encoder).Name,
                    EncoderConfidence = ClaimRoles.Resolved(encoder).Confidence,
                    Writer = ClaimRoles.Resolved(writer).Name,
                    WriterConfidence = ClaimRoles.Resolved(writer).Confidence,
                    Series = built.Series,
                    CategorySeries = built.Categories,
                    Verification = verification,
                });
            }

            _findings.Flush(context);
        }

        private void CheckPackets()
        {
            Node anchor = _identificationNode ?? _parent;
            if (!_hasComment && _seen < 2)
            {
                _findings.Add(Severity.Warning, "vorbis.header-missing", anchor, _ =>
                    "The stream ends after its identification header, without the comment and setup headers Vorbis requires; decoders refuse it.");
            }
            else if (!_hasSetup && _seen < 3)
            {
                _findings.Add(Severity.Warning, "vorbis.header-missing", anchor, _ =>
                    "The stream ends before its setup header, which Vorbis requires; decoders refuse it.");
            }

            // A container that knows the samples are encrypted hands over the headers and no packet.
            if (_packets == 0 && context.Configuration is not { AreSamplesEncrypted: true })
            {
                _findings.Add(Severity.Info, "vorbis.no-audio", anchor, _ => "The stream holds no audio packets.");
            }
        }

        // A first granule position below the samples returned discards samples at the start, at
        // most what the first two blocks return (section A.2); a larger one starts the stream later.
        private long StartTrimming(bool report = true)
        {
            if (_firstOffset is not { } offset || offset == 0)
            {
                return 0;
            }

            Node field = _firstPositionField ?? _parent;

            // Section A.2: with a start offset, the second audio packet ends its page, so a decoder
            // adjusts positions before it returns samples.
            if (_firstPositionPacket != 1 && report)
            {
                _findings.Add(Severity.Warning, "vorbis.start-page-layout", field, _ =>
                    $"The first audio page with a granule position ends after audio packet {Counts.Number(_firstPositionPacket + 1)}, where a stream that does not start at sample 0 ends it after the second (section A.2); decoders may report wrong positions at the start.");
            }

            if (offset > 0)
            {
                if (report)
                {
                    _findings.Add(Severity.Info, "vorbis.start-offset", field, _ =>
                        $"The first granule position, {Count(offset, "sample", "samples")} beyond what the packets before it return, starts the stream at a later time, as in a stream cut from a longer one (section A.2).");
                }

                return 0;
            }

            // libvorbis trims the start in the branch of vorbis_synthesis_blockin that takes the first position, no more than it has
            // buffered, which is what the packet carrying the position returns (oggdec's output confirms it). After a refused packet
            // before the first position it measures the position by the samples since, which can leave nothing to discard.
            long discarded = _firstTrimOffset;
            if (discarded >= 0)
            {
                return 0;
            }

            long trim = Math.Min(Math.Min(-discarded, _firstPositionReturned), _decoded);
            long limit = _firstReturned + _secondReturned;
            if (-discarded > limit && report)
            {
                _findings.Add(Severity.Warning, "vorbis.start-trimming-large", field, _ =>
                    $"The first granule position discards {Samples(-discarded)} at the start, more than the {Counts.Number(limit)} the first two audio packets return, which the Vorbis I specification allows at most (section A.2); the packet that carries the position returns {Counts.Number(_firstPositionReturned)}, and the start trimming is taken as {Counts.Number(trim)}.");
            }

            return trim;
        }

        // The DiscardPadding of the track's last block in samples at the stream's rate, rounded to the nearest, halves up.
        private long PaddingSamples() => Core.ContainerPadding.ToSamples(context.Configuration?.DiscardPadding ?? 0, (int)Math.Min(Rate, int.MaxValue));

        // The samples of the last frames of the track, the most the block that carries the padding can hold.
        private void NoteTail(long returned)
        {
            if (!_delaysFeed)
            {
                return;
            }

            _tail.Enqueue(returned);
            while (_tail.Count > _blockFrames)
            {
                _tail.Dequeue();
            }
        }

        private void WalkOldest()
        {
            (MappedBytes packet, int index, PacketRecord record, long first, long samples, bool followsGap) = _held.Dequeue();
            Walk(packet, index, record, isHeld: true, first, samples, followsGap);
        }

        private void FlushHeld()
        {
            while (_held.Count > 0)
            {
                WalkOldest();
            }
        }

        // What the end-of-stream positions cut from the end: the end trimming.
        private long EndTrimming()
        {
            // A container that has no granule positions states the padding itself (Matroska's DiscardPadding), capped at the samples decoded.
            if (_isContained && context.Configuration?.DiscardPadding is not null)
            {
                long padding = PaddingSamples();
                long held = _tail.Sum();
                if (padding > held)
                {
                    _findings.Add(Severity.Warning, "vorbis.discard-padding-large", _parent, _ =>
                        ContainerPadding.LargeMessage(padding, held, _blockFrames));
                }

                return _containerTrim;
            }

            if (_beyondPackets is { } beyond)
            {
                _findings.Add(Severity.Warning, "vorbis.granule-beyond-packets", beyond.Field, _ =>
                    $"The last granule position, {Counts.Number(beyond.Position)} at 0x{beyond.Field.Offset:X}, is {Samples(beyond.Trim)} beyond the count continued from the granule position before it; the packets end before it, so nothing is trimmed.");
            }

            if (_largeTrim is { } large)
            {
                _findings.Add(Severity.Warning, "vorbis.end-trimming-large", large.Field, _ =>
                    $"The last granule position, {Counts.Number(large.Position)} at 0x{large.Field.Offset:X}, trims {Samples(large.Trim)} from the end, more than the {Counts.Number(large.Limit)} the last audio packet returns, which the Vorbis I specification allows at most (section A.2); the end trimming is taken as {Counts.Number(large.Limit)}.");
            }

            return _endTrim;
        }
    }
}
