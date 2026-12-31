using Encspect.Core;

namespace Encspect.Formats.Wma;

// Reads the packets of a Professional stream and the frames in them (docs/design/wma-pro-format.md, "Packets" and "Sequence numbers, errors
// and loss"), and keeps what the statistics, the series and the nodes need.
internal sealed class WmaPacketReader
{
    public const int MaxPackets = 262_144;

    // The frames of a Lossless stream that are kept as records, past which they are only counted: a frame can take 7 bits, so a stream's frames
    // are not bounded by its media objects.
    public const int MaxFrames = 524_288;

    // A frame's buffer holds this many bytes, counted from the byte that holds its first bit.
    private const int BufferBytes = 32_768;

    private readonly IStreamParameters _p;
    private readonly CodecContext _context;
    private readonly FindingCollector _findings;
    private readonly IFrameSyntax _reader;

    // Reads a frame to see whether it runs out of bits, without adding to the statistics the reader tallies (a reader with a tally of its own).
    private readonly IFrameSyntax _probe;
    private readonly bool _isLossless;
    private readonly Func<int, string> _reason;
    private readonly int _bufferBytes;
    private bool _isFirstOfRun;
    private bool _isFlush;
    private readonly int _maxPackets;
    private readonly TraceWriter _trace = new();
    private readonly byte[] _packetBuffer;
    private byte[] _savedBuffer = new byte[64];
    private readonly List<FramePart> _saved = [];
    private int _savedBits;

    // The bit offset (0 to 7) of the last saved tail in its first byte: a decoder keeps it, also after the run is dropped, and starts reading
    // the next bits it appends to an empty buffer there. _savedOff is the part of it the current run counts against the buffer.
    private int _savedOff;
    private int _lastOff;
    private int _previousSequence;
    private bool _hasSequence;
    private bool _isLoss = true;
    private bool _isWaitingForSeekable;
    private bool _isRunInvalid;
    private bool _isFailedHeld;

    // Set while the bits held are a run whose frames have been read up to the one that failed: they stay for the buffer rule only and are not read again.
    private bool _isSavedRead;
    private bool _isSeekablePacket;

    // A run was refused for the decoder's buffer: the frames that then run out of bits are the buffer's doing (FFmpeg's rule, kept), not damage.
    private bool _hasRefusal;

    // What the decoder's rule for the sample count reads off the valid frames (SetDecoderRule).
    private long _firstTrimStart;
    private bool _isFirstStartTrimStated;

    // The first packet read states bits that finish a frame before it: the stream starts inside a frame, which a decoder drops without a loss.
    private bool _isFirstPacketContinued;
    private int _firstSize;
    private int _lastSize;
    private int _previousLastSize;
    private long _lastTrimEnd;
    private long _sumTrimStart;
    private long _sumTrimEnd;
    private bool _isFirstSeen;
    private int _currentPacket;
    private long _framesInCall;
    private long _frameNumber;
    private long _lastFrameNumber = -1;
    private bool _isReturnedInCall;
    private readonly List<long> _secondBits = [];
    private readonly List<int> _secondFrames = [];
    private int _lastValidSecond = -1;

    public WmaPacketReader(IStreamParameters parameters, IFrameSyntax syntax, bool isLossless, int channels, Func<int, string> reason, CodecContext context, FindingCollector findings, int maxPackets = MaxPackets, IFrameSyntax? probe = null)
    {
        _probe = probe ?? syntax;
        _maxPackets = maxPackets;
        _p = parameters;
        _context = context;
        _findings = findings;
        _reader = syntax;
        _isLossless = isLossless;
        _reason = reason;
        _bufferBytes = isLossless ? BufferBytes * channels : BufferBytes;
        Data = new StreamData();
        _packetBuffer = new byte[parameters.BlockAlignment + 16];
    }

    public StreamData Data { get; }

    // Where a session decodes: the valid frames and the frames counted as lost are handed to it, in the order of the coded stage.
    public IFrameFeed? Feed { get; init; }

    // The packets the container's own check failed (a Matroska CRC-32 element): the frames that start or end in them are decoded and written, and left out of the measurements.
    private readonly HashSet<int> _failedPackets = [];

    // How many frames are kept as records (Data.Frames and what hangs on them); the figures count the others too.
    public long FrameLimit { get; init; } = long.MaxValue;

    // For a stream of two channels (Lossless): the coding of each frame the series of bitrates has a point for. FrameStereo is called for every
    // frame, in order, and gives the code of the frame (null for a frame without one).
    public UnitCategoryTally? Stereo { get; init; }

    public Func<int?>? FrameStereo { get; init; }

    // Called after every frame, in order, with whether the frame is one the series have a point for (the frames past FrameLimit are not).
    public Action<bool>? FrameRead { get; init; }

    // Called after every frame that is recorded, in order, with its index and whether it is valid, before FrameRead.
    public Action<int, bool>? FrameFigures { get; init; }

    // Called after the bits of a lost frame are read, which are no frame: what they added to the frame series' scratch is dropped.
    public Action? LostRead { get; init; }

    // The frames read, those past FrameLimit included; a lost frame's end (see ReadRun) is no frame.
    public long FramesRead => _frameNumber;

    public long SkippedFrames => Math.Max(0, _frameNumber - Data.Frames.Count);

    private string DroppedFor(int fault)
    {
        if (!_isLossless)
        {
            return "a decoder drops it and the frame that crosses into the next packet";
        }

        if (_p.HasLengthPrefix)
        {
            return "a decoder drops it and the rest of its media object";
        }

        return (LosslessFault)fault switch
        {
            LosslessFault.TrimTooLarge => "a decoder rejects it without a loss and reads on from the bit where its trim ended, as if a frame started there, except in the flush after the last packet, where the reading ends",
            LosslessFault.NeedsMoreBits => "FFmpeg's decoder does not detect it: it reads what lies past the bits it kept, outputs the frame whole and reads no more frames from them, where Microsoft's decoder does not output it",
            _ => "a decoder drops the rest of its run and, where it is not the first frame of the run, the start of the packet that arrived with it",
        };
    }

    private static string Crossing => "the frame that crosses into it";

    private static string DecoderFile => "FFmpeg's decoder";

    // The decoders that refuse a media object shorter than the block alignment (the Windows runs, docs/formats/asf-wma.md, "Damaged input").
    private string ShortRejectedBy => _isLossless ? "Microsoft's decoder does; FFmpeg's reads the bytes it has" : "FFmpeg's and Microsoft's decoders";

    // Set by the node builders, so a finding can point at the node of its first case once the nodes exist.
    public Func<int, Node> PacketNode { get; set; } = _ => throw new InvalidOperationException();

    public Func<int, Node> FrameNode { get; set; } = _ => throw new InvalidOperationException();

    public Func<Node> FramesListNode { get; set; } = () => throw new InvalidOperationException();

    public long Packets { get; private set; }

    public long FullPackets { get; private set; }

    public long Skipped { get; private set; }

    public long InvalidFrames { get; private set; }

    // Those of the invalid frames that were not read rather than broken.
    public long NotReadFrames { get; private set; }

    public long ValidFrames { get; private set; }

    public long SpanningFrames { get; private set; }

    public long MostFramesInPacket { get; private set; }

    // The samples a decoder outputs: Microsoft's rule where the stream allows it (IsDecoderRule), else the frames' (docs/design/wma-pro-format.md,
    // "Samples and duration").
    public long Samples { get; private set; }

    public bool IsDecoderRule { get; private set; }

    // A stream off the rule counts what the decoder writes, which follows Microsoft's decoder in its start cut, its capped end cut and the tail it writes before a gap
    // (docs/design/samples-definition.md, question 9). Only a Professional stream with a valid frame takes it.
    internal void SetDecodedOutput(long positions, long recovered)
    {
        if (!_isLossless && !IsDecoderRule && ValidFrames > 0)
        {
            Samples = positions;
            _recovered = recovered;
        }
    }

    // The samples the decoder writes in the positions of lost frames, the tail of the overlap before a gap: they are no lost samples.
    private long _recovered;

    // Losses a decoder counts (a gap in the sequence numbers, a short packet, a frame or a run it refuses), and packets longer than the block alignment.
    public long Losses { get; private set; }

    public long LongPackets { get; private set; }

    // The declared samples, at the coded stage, of the frames that are lost (docs/design/samples-definition.md). Professional: each invalid frame and
    // the frame the last packet starts and no packet finishes (wma.frame-unfinished) count a frame length. Lossless: each invalid frame that starts at
    // a declared frame start counts a frame length; bits read after a loss before the next declared start, which include the bits that finish a lost
    // frame, count nothing.
    public long LostSamples => _isLossless ? (DeclaredInvalidFrames + DroppedFrames + CutFrames) * _p.FrameLength : ((InvalidFrames + UnfinishedFrames + CutFrames + DroppedFrames) * _p.FrameLength) - _recovered;

    // The frames that start at a declared start and are in the file, but that a loss throws away unread (a sequence gap, a refused run, a short or
    // cut packet): they count a frame length and are lost (docs/design/samples-definition.md, rule 1).
    public long DroppedFrames { get; private set; }

    // The invalid Lossless frames that start where a packet's header points or right after a frame of the same run.
    public long DeclaredInvalidFrames { get; private set; }

    // Whether the frame being read starts at a declared frame start (Lossless).
    private bool _isDeclaredStart;

    // Whether the bits kept for the next run begin where a packet's header points (its count of bits that finish the frame before was passed on).
    private bool _isSavedDeclared;

    // Whether the saved run is a frame that goes on past a whole packet.
    private bool _isHeld;
    private bool _isCarried;

    // The frame that the last packet starts and no packet finishes, in a stream that has one.
    public long UnfinishedFrames => !_isLossless && UnfinishedBits > 0 && ValidFrames > 0 ? 1 : 0;

    // The frames' declared samples before any trim: every valid frame counts a frame length, and in a Professional stream so does every invalid
    // one and the unfinished one.
    public long CodedSamples => _isLossless ? (ValidFrames + DeclaredInvalidFrames + DroppedFrames + CutFrames) * _p.FrameLength : (ValidFrames + InvalidFrames + UnfinishedFrames + CutFrames + DroppedFrames) * _p.FrameLength;

    public long TrimmedSamples { get; private set; }

    public long TrimmedFrames { get; private set; }

    public long PostprocessingFrames { get; private set; }

    public long DynamicRangeFrames { get; private set; }

    public BitrateDistribution Distribution { get; } = new();

    public long SmallestBits { get; private set; } = long.MaxValue;

    public long LargestBits { get; private set; }

    public List<double> BitrateX { get; } = [];

    public List<double> BitrateY { get; } = [];

    // The tail of the last packet: the bits that start a frame no packet finishes.
    public int UnfinishedBits { get; private set; }

    public IReadOnlyList<long> SecondBits => _secondBits;

    public IReadOnlyList<int> SecondFrames => _secondFrames;

    public int LastValidSecond => _lastValidSecond;

    public void Run(IEnumerable<MappedBytes> packets)
    {
        long index = 0;
        foreach (MappedBytes packet in packets)
        {
            if (index++ % 1024 == 0)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
            }

            if (Data.Packets.Count >= _maxPackets)
            {
                Skipped++;
                continue;
            }

            ReadPacket(packet);
        }

        if (_isLossless && !_p.HasLengthPrefix && !_isSavedRead)
        {
            DecodeRun(true, false, false);
        }

        if (!_isLossless)
        {
            FlushHeld();
        }

        if (!_isLossless && !_p.HasLengthPrefix && Data.Packets.Count > 0)
        {
            FlushWithoutPrefix();
        }

        Packets = Data.Packets.Count;
        if (!_isLossless)
        {
            if (_cutPacket >= 0 && _cutPacket == Data.Packets.Count - 1)
            {
                Losses = _lossesBeforeCut;
            }

            SetDecoderRule();
            if (!IsDecoderRule)
            {
                Samples += CutFrames * _p.FrameLength;
            }
        }
    }

    // The count of the rule: the end of the output, less the start cut and the end cut. The sizes are the largest over the channels of the first
    // subframe of the first frame and of the last subframe of the last and of the frame before it.
    internal static long DecoderRule(long frames, long frame, int firstSize, int lastSize, int previousLastSize, bool hasStartTrim, long startTrim, long endTrim)
    {
        long end = (frames * frame) + ((frame - lastSize) / 2);
        long previousEnd = ((frames - 1) * frame) + ((frame - previousLastSize) / 2);
        long startCut = hasStartTrim ? startTrim : (frame / 2) + (firstSize / 2);
        long endCut = frames < 2 ? endTrim : Math.Min(endTrim, end - previousEnd);
        return Math.Max(0, end - startCut - endCut);
    }

    // Microsoft's decoder outputs every sample the transform has completed (docs/design/wma-pro-format.md, "What Microsoft's decoder outputs").
    // The rule is applied to streams without damage: no loss, no invalid frame, no long packet, nothing skipped, the first packet starting at a
    // frame, for a stream of one frame no end trim, and trims only where the files had them (a start trim in the first frame, an end trim in the
    // last). A short packet, a refused run and a gap are all counted in Losses. A stream with the length prefix that ends in an unfinished frame
    // (wma.frame-unfinished) and one without the length prefix, whose last packet's frames are read, are counted by it too. Any other stream with a valid
    // frame is counted by what the decoder writes (SetDecodedOutput); the frames' count is left to a stream with no valid frame.
    private void SetDecoderRule()
    {
        IStreamParameters p = _p;
        if (Losses > 0 || InvalidFrames > 0 || LongPackets > 0 || Skipped > 0 || ValidFrames < 1 || _isFirstPacketContinued
            || (ValidFrames == 1 && _lastTrimEnd != 0) || _sumTrimStart != _firstTrimStart || _sumTrimEnd != _lastTrimEnd)
        {
            return;
        }

        Samples = DecoderRule(ValidFrames, p.FrameLength, _firstSize, _lastSize, _previousLastSize, _isFirstStartTrimStated, _firstTrimStart, _lastTrimEnd);
        IsDecoderRule = true;
    }

    // The run kept from the packets before a loss: the frames it holds whole are read and decoded, the one it cannot finish is lost.
    private void FlushRunAtLoss()
    {
        if (_savedBits > 0)
        {
            // Zero bits are the padding after the last frame of a packet, not a frame.
            if (!_isSavedRead && !IsZero(new Bits(_savedBuffer, _savedBits), _savedBits))
            {
                DecodeRun(true, false, false);
            }

            ClearSaved();
        }
    }

    private void MarkLoss()
    {
        _isLoss = true;
        Losses++;
        _reader.Lose();
    }

    private void ReadPacket(MappedBytes packet)
    {
        IStreamParameters p = _p;
        int index = Data.Packets.Count;
        _currentPacket = index;
        if (packet.FailsChecksum)
        {
            _failedPackets.Add(index);
        }

        int length = Math.Min(packet.Length, p.BlockAlignment);
        Data.Table.Add(packet.FileRanges(0, length), packet.FileStart);
        var record = new PacketRecord();
        _framesInCall = 0;
        _isReturnedInCall = false;
        record.FirstFrame = (int)Data.Frames.Count;
        int packetBits = length * 8;

        if (packet.Length < p.BlockAlignment)
        {
            // Microsoft's decoder takes a media object shorter than the block alignment as no input at all (nothing of it is decoded, and the frame
            // that goes on in it is lost), where FFmpeg's Professional decoder rejects it too and its Lossless decoder reads the bytes it has.
            long firstOffset = packet.FileStart;
            record.Kind = PacketKind.Short;
            record.HasHeader = packet.Length * 8 >= p.HeaderBits;
            Data.Packets.Add(record);
            _findings.Add(Severity.Warning, "wma.packet-short", () => PacketNode(index), count =>
                count == 1
                    ? $"A unit of the stream's data holds fewer bytes than the block alignment of {Counts.Number(p.BlockAlignment)}, which a decoder rejects ({ShortRejectedBy}); the first is at 0x{WmaText.Hex(firstOffset)}."
                    : $"{Counts.Number(count)} units of the stream's data hold fewer bytes than the block alignment of {Counts.Number(p.BlockAlignment)}, which a decoder rejects ({ShortRejectedBy}); the first is at 0x{WmaText.Hex(firstOffset)}.");
            if (_isLossless)
            {
                FlushRunAtLoss();
            }

            if (packet.IsCut && record.HasHeader)
            {
                CountCutFrames(packet.Span, length * 8);
            }

            _lossesBeforeCut = Losses;
            MarkLoss();
            if (!_isLossless)
            {
                Feed?.Gap();
            }

            _cutPacket = packet.IsCut ? index : -1;
            return;
        }

        if (packet.Length > p.BlockAlignment)
        {
            LongPackets++;
            _findings.Add(Severity.Info, "wma.packet-long", () => PacketNode(index), count =>
                count == 1
                    ? $"A media object holds more bytes than the block alignment of {Counts.Number(p.BlockAlignment)}; a decoder reads them as further packets of {Counts.Number(p.BlockAlignment)} bytes, which this parser does not."
                    : $"{Counts.Number(count)} media objects hold more bytes than the block alignment of {Counts.Number(p.BlockAlignment)}; a decoder reads them as further packets of {Counts.Number(p.BlockAlignment)} bytes, which this parser does not.");
        }

        if (_isLossless && packetBits < p.HeaderBits)
        {
            long overreadOffset = packet.FileStart;
            record.Kind = PacketKind.Short;
            Data.Packets.Add(record);
            // The run it does not touch stays held where its count reads as 0; a count above 0 saves a negative length, which empties the buffer.
            packet.Span[..length].CopyTo(_packetBuffer);
            Array.Clear(_packetBuffer, length, _packetBuffer.Length - length);
            var header = new Bits(_packetBuffer, p.HeaderBits) { Position = 6 };
            if (header.Read(p.CountWidth) > 0)
            {
                ClearSaved();
            }

            _findings.Add(Severity.Warning, "wma.packet-overread", () => PacketNode(index), count =>
                count == 1
                    ? $"A unit of the stream's data holds fewer bits than the {p.HeaderBits} of a packet's header; a decoder reads past its end and counts a loss ({DecoderFile}). It is at 0x{WmaText.Hex(overreadOffset)}."
                    : $"{Counts.Number(count)} units of the stream's data hold fewer bits than the {p.HeaderBits} of a packet's header; a decoder reads past their ends and counts a loss ({DecoderFile}). The first is at 0x{WmaText.Hex(overreadOffset)}.");
            MarkLoss();
            return;
        }

        if (length == p.BlockAlignment)
        {
            FullPackets++;
        }

        packet.Span[..length].CopyTo(_packetBuffer);
        Array.Clear(_packetBuffer, length, _packetBuffer.Length - length);
        var bits = new Bits(_packetBuffer, packetBits);

        int sequence = (int)bits.Read(4);
        bool isSeekable = false;
        bool isSpliced = false;
        if (_isLossless)
        {
            isSeekable = bits.ReadBit() != 0;
            isSpliced = bits.ReadBit() != 0;
        }
        else
        {
            bits.Skip(2);
        }

        int stated = (int)bits.Read(p.CountWidth);
        int payloadStart = p.HeaderBits;
        int payloadBits = Math.Max(0, packetBits - payloadStart);
        int count = Math.Min(stated, payloadBits);
        if (!_hasSequence && stated > 0)
        {
            _isFirstPacketContinued = true;
        }

        // A stream that does not begin at its start: the frames before are not there.
        if (!_hasSequence && (stated > 0 || sequence != 0))
        {
            _reader.Lose();
        }

        bool isListed = p.HasLengthPrefix || _isLossless;
        record.Kind = isListed ? PacketKind.Read : PacketKind.HeaderOnly;
        record.HasHeader = true;
        record.Sequence = (byte)sequence;
        record.IsSeekable = isSeekable;
        record.IsSpliced = isSpliced;
        record.Count = isListed ? count : 0;

        // Objects the container says lie missing before this one (asf.object-missing) are a loss even where the sequence numbers still line up (a loss of a multiple of 16 packets).
        bool isSequenceGap = !_isLoss && _hasSequence && sequence != ((_previousSequence + 1) & 15);
        bool isGap = isSequenceGap || (!_isLoss && _hasSequence && packet.FollowsGap);
        if (isSequenceGap)
        {
            Losses++;
            int found = sequence;
            int expected = (_previousSequence + 1) & 15;
            _findings.Add(Severity.Warning, "wma.packet-sequence", () => PacketNode(index), n =>
                n == 1
                    ? $"A packet's sequence number does not follow the packet before ({found} for {expected}); a decoder takes packets to be lost and drops {Crossing}."
                    : $"{Counts.Number(n)} packets' sequence numbers do not follow the packet before (the first is {found} for {expected}); a decoder takes packets to be lost and drops {Crossing}.");
        }

        if (isGap && !isSequenceGap)
        {
            Losses++;
        }

        _previousSequence = sequence;
        _hasSequence = true;
        _isSeekablePacket = isSeekable;
        bool isDropped = _isLoss || isGap;
        _isLoss = false;
        if (_isWaitingForSeekable && _isLossless)
        {
            isDropped = true;
            if (isSeekable)
            {
                _isWaitingForSeekable = false;
            }
            else
            {
                _isLoss = true;
            }
        }
        if (isGap && _isLossless)
        {
            // Microsoft's decoder has decoded the frames the packets before the gap finished; only the frame that goes on across the gap is lost.
            FlushRunAtLoss();
        }

        if (isGap)
        {
            // What a parser keeps from earlier frames is that of the frames before the gap.
            _reader.Lose();
            Feed?.Gap();
        }

        if (isSpliced)
        {
            _findings.Add(Severity.Info, "wma.lossless-spliced", () => PacketNode(index), n =>
                n == 1
                    ? "A packet sets the spliced bit of its header, which a decoder does not support (it asks for a sample file); Encspect reads the packet as it does the others."
                    : $"{Counts.Number(n)} packets set the spliced bit of their headers, which a decoder does not support (it asks for a sample file); Encspect reads them as it does the others.");
        }

        Data.Packets.Add(record);
        if (p.HasLengthPrefix)
        {
            ReadWithPrefix(bits, index, packetBits, payloadStart, count, isDropped, stated);
        }
        else if (_isLossless)
        {
            ReadRun(index, packetBits, payloadStart, count, stated >= payloadBits, isDropped);
        }
        else
        {
            ReadWithoutPrefix(index, packetBits, payloadStart, count, isDropped);
        }

        MostFramesInPacket = Math.Max(MostFramesInPacket, _framesInCall);
        // A damaged Professional packet that starts no frame may state too few: the frames it held are missing without being counted, so the next one follows a gap.
        // One that lies wholly inside a frame longer than a packet (_isHeld) loses nothing unless that frame proves invalid (ReadOne). Lossless gains nothing from a gap
        // here and would write no sound packet's frames until the next seekable packet.
        if (packet.FailsChecksum && _framesInCall == 0 && !_isLossless && !_isHeld)
        {
            _reader.Lose();
            Feed?.Gap();
        }
    }

    // The frames a cut object declares: the packet's header points to the first frame, and with the length prefix each frame states the bits to the
    // next. A frame counts where its start is in the bytes present; it is lost, and counts a frame length in the samples (docs/design/samples-definition.md).
    private void CountCutFrames(ReadOnlySpan<byte> bytes, int packetBits)
    {
        IStreamParameters p = _p;
        bytes.CopyTo(_packetBuffer);
        Array.Clear(_packetBuffer, bytes.Length, _packetBuffer.Length - bytes.Length);
        var bits = new Bits(_packetBuffer, packetBits) { Position = 6 };
        int stated = (int)bits.Read(p.CountWidth);
        int position = p.HeaderBits + Math.Min(stated, Math.Max(0, packetBits - p.HeaderBits));
        long frames = 0;
        if (!p.HasLengthPrefix)
        {
            // Each frame's end is found by reading it; the one the bytes end inside counts too.
            var cut = new Bits(_packetBuffer, packetBits);
            while (position < packetBits)
            {
                FrameOutcome probe = _probe.Read(cut, position, packetBits, 0, _trace);
                frames++;
                position += Math.Max(probe.Bits, 1);
                if (!probe.IsValid || !probe.Trailer)
                {
                    break;
                }
            }
        }
        else
        {
            while (position + p.CountWidth <= packetBits)
            {
                bits.Position = position;
                int declared = (int)bits.Peek(p.CountWidth);
                if (declared == 0)
                {
                    break;
                }

                frames++;
                // The last bit of a frame says whether another follows in the packet; once the end of the frame is among the bytes present, the
                // padding after the last frame is no frame.
                if (position + declared <= packetBits)
                {
                    bits.Position = position + declared - 1;
                    if (bits.ReadBit() == 0)
                    {
                        break;
                    }
                }

                position += declared;
            }
        }

        CutFrames += frames;
        if (_isLossless)
        {
            Samples += frames * p.FrameLength;
        }

        // A cut object is the end of the file: the frames it declares follow the last frame that was read without taking away what its overlap completes, as the unfinished one.
        Feed?.Lost(frames, isUnfinished: true);
    }

    // The loss the packet a cut media object ends in counts, and the packet's index: where it is the last packet, the stream stays under Microsoft's
    // rule (the cut object's frames count in the coded and lost samples only); else the rule is off and they count in the samples too.
    private long _lossesBeforeCut;
    private int _cutPacket = -1;

    // The frames that cut media objects declare (Professional and Lossless): counted in the samples and lost.
    public long CutFrames { get; private set; }

    private ref PacketRecord Record(int packet) => ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Data.Packets)[packet];

    private void ReadWithPrefix(Bits bits, int packet, int end, int payloadStart, int count, bool isDropped, int stated = 0)
    {
        IStreamParameters p = _p;
        int position = payloadStart;
        bool isCrossingInvalid = false;
        // A count of the packet's whole payload or more (Professional): no frame starts in the packet.
        bool isWholeCount = !_isLossless && stated >= end - payloadStart;
        bool isCarried = _isCarried;
        _isCarried = false;
        if (isDropped || (isCarried && _savedBits == 0))
        {
            // Where the frame that was lost goes on into the packet after this one, that packet's count finishes it too.
            DropSaved();
            position += count;
            _isCarried = isWholeCount;
        }
        else if (count == 0 && !_isHeld)
        {
            // The run dropped holds a frame only where the trailer bit before it announced one, and is padding otherwise.
            long before = DroppedFrames;
            DropSaved();
            if (DroppedFrames > before)
            {
                Losses++;
                _reader.Lose();
                _findings.Add(Severity.Warning, "wma.frame-dropped", () => PacketNode(packet), n =>
                    n == 1
                        ? "A packet states that none of its bits finish the frame before, but the packet before ends in the start of a frame; a decoder drops that frame."
                        : $"{Counts.Number(n)} packets state that none of their bits finish the frame before, but the packets before them end in the start of a frame; a decoder drops these frames.");
            }
        }
        else
        {
            int total = _savedBits + count;
            if (((total + 7) / 8) > _bufferBytes)
            {
                DropSaved();
                RefuseRun(packet);
                MarkLoss();
            }
            else
            {
                int declared = total > p.CountWidth ? PeekRun(payloadStart, count, p.CountWidth) : 0;
                // A count of the packet's whole payload that does not end the frame: it goes on into the packet after (docs/design/wma-pro-format.md, "Frames longer than their length
                // prefix"). Where the prefix states the packet's size, that does not bound the frame.
                bool isLongest = !_isLossless && declared == p.BlockAlignment * 8;
                // The run is only appended to here, never copied: a frame can go on over many packets.
                if (isWholeCount && (isLongest || declared > total))
                {
                    if (!Append(packet, payloadStart, count))
                    {
                        MarkLoss();
                    }

                    _isHeld = _savedBits > 0;
                    Record(packet).TailStart = end;
                    UnfinishedBits = 0;
                    return;
                }

                var parts = new List<FramePart>(_saved) { new(packet, payloadStart, count) };
                byte[] buffer = new byte[((total + 7) / 8) + 8];
                BitCopy.Copy(_savedBuffer, 0, buffer, 0, _savedBits);
                BitCopy.Copy(_packetBuffer, payloadStart, buffer, _savedBits, count);
                var joined = new Bits(buffer, total);

                // A frame that states the packet's size and is longer ends where the count says.
                int extent = declared > 0 && declared < total && !isLongest ? declared : total;
                // Microsoft's decoder drops the whole media object after an invalid frame that goes on in it, where FFmpeg reads the frames that start in it.
                isCrossingInvalid = !ReadOne(joined, 0, extent, declared, extent < total ? new PartRun(parts).Slice(0, extent) : parts).IsValid;
            }

            ClearSaved();
            position += count;
        }

        bool isTrailerOne = false;
        bool isError = false;
        if (isCrossingInvalid)
        {
            isError = true;
            MarkLoss();
            CountFramesAfterInvalid(bits, position, end);
        }

        int read = 0;
        bool isAnyRead = false;
        while (!isError)
        {
            if (++read % 1024 == 0)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
            }

            int left = end - position;
            if (left <= p.CountWidth)
            {
                break;
            }

            bits.Position = position;
            int declared = (int)bits.Peek(p.CountWidth);
            if (declared == 0 || declared > left)
            {
                break;
            }

            if ((((position & 7) + declared + 7) / 8) > _bufferBytes)
            {
                RefuseRun(packet);
                MarkLoss();
                break;
            }

            FrameOutcome result = ReadOne(bits, position, position + declared, declared, [new FramePart(packet, position, declared)]);
            position += declared;
            isAnyRead = true;
            if (!result.IsValid)
            {
                isError = true;
                MarkLoss();
                isTrailerOne = false;
                CountFramesAfterInvalid(bits, position, end);
                break;
            }

            isTrailerOne = result.Trailer;
            if (!result.Trailer)
            {
                break;
            }
        }

        int tail = Math.Max(0, end - position);
        // Where no frame of this packet was read, no trailer bit says whether the bits left are one: the crossing frame's decides nothing (wma-pro-format.md,
        // "Frames in packets"). A length prefix past the packet's end does, and so does any bit set where the prefix itself crosses.
        if (!isError && !isAnyRead && tail > 0)
        {
            bits.Position = position;
            isTrailerOne = tail > p.CountWidth ? (int)bits.Peek(p.CountWidth) > tail : !IsZeroFrom(bits, position, end);
        }

        ref PacketRecord own = ref Record(packet);
        own.TailStart = position;
        own.TailBits = tail;
        own.IsTailUnfinished = isTrailerOne;
        if (!isError && tail > 0)
        {
            Save(packet, position, tail, isTrailerOne);
        }
        else
        {
            ClearSaved();
        }

        UnfinishedBits = isTrailerOne && !_isLoss ? tail : 0;
    }

    // An invalid frame drops the rest of its media object unread. With the length prefix the invalid frame's prefix still says where the next frame
    // starts, so the frames after it in the packet, and the one its last frame announces into the next packet, are declared and in the file: each
    // counts a frame length and is lost (docs/design/samples-definition.md, rule 1). position is the end of the invalid frame.
    private void CountFramesAfterInvalid(Bits bits, int position, int end)
    {
        IStreamParameters p = _p;
        bits.Position = position - 1;
        bool isFollowed = bits.ReadBit() != 0;
        while (isFollowed && position < end)
        {
            int left = end - position;
            int declared = left > p.CountWidth ? (int)bits.Peek(p.CountWidth) : 0;
            DroppedFrames++;
            if (_isLossless)
            {
                // A Lossless frame counts its length less its end trim, which the frame states.
                FrameOutcome probe = _probe.Read(bits, position, declared > 0 && declared <= left ? position + declared : end, declared, _trace);
                LoseLossless(probe.TrimEnd);
            }
            else
            {
                Feed?.Lost(1);
                Samples += p.FrameLength;
            }

            if (declared == 0 || declared > left)
            {
                break;
            }

            position += declared;
            bits.Position = position - 1;
            isFollowed = bits.ReadBit() != 0;
        }
    }

    // The last packet's count covered its padding: the held frame is read as far as its prefix says. Where the prefix states the packet's size, the frame may be longer, and is read
    // over all the bits held, as Microsoft's decoder does (docs/design/wma-pro-format.md, "Frames longer than their length prefix").
    private void FlushHeld()
    {
        IStreamParameters p = _p;
        if (_savedBits == 0 || !_isHeld)
        {
            return;
        }

        if (_isLoss)
        {
            // A short last packet leaves the run before it unfinished (as FlushWithoutPrefix does).
            DropSaved();
            return;
        }

        int declared = (int)new Bits(_savedBuffer, _savedBits).Peek(p.CountWidth);
        bool isRead = false;
        if (declared > 0 && declared <= _savedBits)
        {
            byte[] buffer = new byte[((_savedBits + 7) / 8) + 8];
            BitCopy.Copy(_savedBuffer, 0, buffer, 0, _savedBits);
            var joined = new Bits(buffer, _savedBits);
            bool isOpen = declared == p.BlockAlignment * 8 && _savedBits > declared && _reader is ProFrameReader && _probe is ProFrameReader;
            if (!isOpen)
            {
                ReadOne(joined, 0, declared, declared, new PartRun(_saved).Slice(0, declared));
                isRead = true;
            }
            else
            {
                var reader = (ProFrameReader)_reader;
                var probe = (ProFrameReader)_probe;
                reader.IsEndOpen = probe.IsEndOpen = true;
                // Bits that end inside the frame leave it unfinished, as a frame cut in any other way.
                if (probe.Read(joined, 0, _savedBits, declared, _trace).Fault != (int)ProFault.NeedsMoreBits)
                {
                    ReadOne(joined, 0, _savedBits, declared, [], new PartRun(_saved));
                    isRead = true;
                }

                reader.IsEndOpen = probe.IsEndOpen = false;
            }
        }

        if (!isRead)
        {
            UnfinishedBits = _savedBits;
        }

        ClearSaved();
    }

    // The frames that start in the last packet: no packet follows to supply their last bits, but the saved run holds whole frames and is read
    // as every other run is (docs/design/wma-pro-format.md, "Frames without the length prefix"). A run is dropped where a loss is pending or a
    // packet was skipped (its last frame goes on in a packet nobody read). A frame the run cannot finish, which includes the zero padding after a frame
    // that says another follows (read from zeros, a frame runs out of bits), is an unfinished frame as with the length prefix, not an invalid one. FFmpeg never reads these frames, so they stay
    // out of the count it gives (the fallback).
    private void FlushWithoutPrefix()
    {
        _framesInCall = 0;
        _isReturnedInCall = false;
        int total = _savedBits;
        if (Skipped > 0 || total == 0)
        {
            ClearSaved();
            return;
        }

        if (_isLoss)
        {
            // A short last packet leaves the run before it unread, but its frames start where a header points and are in the file.
            DropSaved();
            return;
        }

        byte[] buffer = new byte[((total + 7) / 8) + 8];
        BitCopy.Copy(_savedBuffer, 0, buffer, 0, total);
        var run = new PartRun([.. _saved]);
        var joined = new Bits(buffer, total);
        int position = 0;
        int unfinished = 0;
        _isFlush = true;
        while (position < total)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            FrameOutcome probe = _probe.Read(joined, position, total, 0, _trace);
            if (probe.Fault != 0 && position + probe.Bits >= total)
            {
                // A run that is only zero bits (no frame starts in the last packet; the frame that ends in it is followed by padding) is nothing.
                unfinished = position == 0 && IsZero(joined, total) ? 0 : total - position;
                break;
            }

            FrameOutcome result = ReadOne(joined, position, total, 0, [], run, position);
            position += Math.Max(result.Bits, 1);
            if (!result.IsValid)
            {
                MarkLoss();
                break;
            }

            if (!result.Trailer)
            {
                break;
            }

        }

        _isFlush = false;
        ClearSaved();
        UnfinishedBits = _isLoss ? 0 : unfinished;
        MostFramesInPacket = Math.Max(MostFramesInPacket, _framesInCall);
    }

    private static bool IsZeroFrom(Bits bits, int from, int total)
    {
        bits.Position = from;
        while (bits.Position < total)
        {
            if (bits.ReadBit() != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsZero(Bits bits, int total)
    {
        bits.Position = 0;
        while (bits.Position < total)
        {
            if (bits.ReadBit() != 0)
            {
                return false;
            }
        }

        return true;
    }

    private void ReadWithoutPrefix(int packet, int end, int payloadStart, int count, bool isDropped)
    {
        if (isDropped)
        {
            DropSaved();
        }

        int total = _savedBits + (isDropped ? 0 : count);
        bool isError = false;
        if (total > 0)
        {
            var parts = new List<FramePart>(_saved);
            if (!isDropped && count > 0)
            {
                parts.Add(new FramePart(packet, payloadStart, count));
            }

            byte[] buffer = new byte[((total + 7) / 8) + 8];
            BitCopy.Copy(_savedBuffer, 0, buffer, 0, _savedBits);
            if (!isDropped && count > 0)
            {
                BitCopy.Copy(_packetBuffer, payloadStart, buffer, _savedBits, count);
            }

            var joined = new Bits(buffer, total);
            var run = new PartRun(parts);
            int position = 0;
            while (position < total)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                FrameOutcome result = ReadOne(joined, position, total, 0, [], run, position);
                position += Math.Max(result.Bits, 1);
                if (!result.IsValid)
                {
                    isError = true;
                    MarkLoss();
                    CountUnreadRun(joined, position, total);
                    break;
                }

                if (!result.Trailer)
                {
                    break;
                }
            }
        }

        ClearSaved();
        int position2 = payloadStart + count;
        int tail = Math.Max(0, end - position2);
        if (tail > 0)
        {
            Save(packet, position2, tail, true);
            if (isError)
            {
                // The packet's own frames start where its header points and are in the file; the loss throws them away unread.
                DropSaved();
            }
        }
    }

    // Lossless without the length prefix: the bits from the first frame that starts in a packet to the end of its payload are kept as a run,
    // joined by the first bits of the next packets, and the frames in the run are read when a packet arrives that does not only continue it.
    private void ReadRun(int packet, int end, int payloadStart, int count, bool isCovering, bool isDropped)
    {
        // Bits that finish a frame when no run is kept for it (its start was lost, or no frame was started) are read as a frame all the same,
        // from the bit offset the last save left.
        bool isLostStart = !isDropped && count > 0 && _savedBits == 0;
        int taken = 0;
        bool isRefused = false;
        if (isDropped)
        {
            // A loss is pending (a later frame failed, a sequence gap, a packet shorter than its header): the bits held from before stay held
            // and the count bits are still appended to them under the buffer rule. They are passed and the run thrown away with the loss, or
            // refused, which is the same as a refused append without a loss.
            if (count > 0 && _savedBits > 0)
            {
                if (Append(packet, payloadStart, count))
                {
                    taken = count;
                    DropSaved();
                }
                else
                {
                    isRefused = true;
                }
            }
            else
            {
                DropSaved();
                taken = count;
            }
        }
        else if (count > 0)
        {
            // A refused append drops the run and clears the loss in the same header handling, but the count bits are not passed: the packet's
            // payload is saved from its first bit as the next run, and the next packet's header call reads it.
            if (Append(packet, payloadStart, count))
            {
                taken = count;
            }
            else
            {
                isRefused = true;
            }
        }

        if (isCovering && !isRefused)
        {
            ref PacketRecord own = ref Record(packet);
            own.TailStart = 0;
            own.TailBits = 0;
            return;
        }

        _isRunInvalid = false;
        bool wasFailedHeld = _isFailedHeld;
        bool isRestDropped = !isCovering && !DecodeRun(false, taken > 0 && !isDropped, isLostStart);
        if (!isRestDropped)
        {
            ClearSaved();
        }

        int start = payloadStart + taken;
        int tail = Math.Max(0, end - start);
        ref PacketRecord record = ref Record(packet);
        record.TailStart = start;
        record.TailBits = tail;
        record.IsTailUnfinished = true;
        _isFailedHeld = isDropped;
        if (isRestDropped && !(_isSeekablePacket && wasFailedHeld))
        {
            _isFailedHeld = true;
            // The failed run's bits stay held, and count against the buffer at the next header step.
            _isSavedRead = true;
            MarkLoss();
        }
        else if (tail > 0)
        {
            // A seekable packet after a failed run starts over: the bits the run before the loss left are let go and its own run is kept, which Microsoft's decoder
            // decodes from the seekable frame on.
            if (isRestDropped)
            {
                ClearSaved();
            }

            Save(packet, start, tail, taken == count);
        }

        // Microsoft's decoder restarts at the next packet whose seekable bit is set: the packets before it are thrown away, whose frame starts would otherwise be read from
        // bits that are no frame start.
        _isWaitingForSeekable |= _isRunInvalid && !_hasRefusal && !_isSeekablePacket;
    }

    // Reads the frames of the run (docs/design/wma-lossless-format.md, "Which frames of a run are decoded"). The first frame is the one a decoder
    // reads in the call that reads the packet's header (isHeaderCall), where the packet states a count of bits that finish the frame before: its
    // trailer bit is ignored, bits left after it are read as further frames, and an error in it is cleared in the same call. Each further frame is
    // read while bits of the run are left, until a trailer bit of 0; an error in one drops the rest of the packet that arrived, which is the
    // false this returns. A frame that runs past the kept bits, and one whose end trim is F or more, are no errors; in the flush after the last
    // packet the second ends the run. isLostStart: the first frame is the end of one whose start was lost.
    private bool DecodeRun(bool isFlush, bool isHeaderCall, bool isLostStart)
    {
        int total = _savedBits;
        if (total <= 0)
        {
            return true;
        }

        var parts = new List<FramePart>(_saved);
        var run = new PartRun(parts);
        var joined = new Bits(_savedBuffer, total);
        bool isRunDeclared = _isSavedDeclared;
        int position = isLostStart ? Math.Min(_lastOff, total) : 0;
        bool isFirst = true;
        bool isPreviousValid = false;
        bool isOk = true;
        bool isTrailerOne = false;
        bool isTrailerSet = false;
        bool isTrimRejected = false;
        int gap = 0;
        long gapFrame = -1;
        int gapStart = 0;
        bool isGapUnread = false;
        while (position < total)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            bool isInHeaderCall = isFirst && isHeaderCall;
            _isFirstOfRun = isInHeaderCall;
            _isDeclaredStart = isFirst ? isRunDeclared && !isLostStart : isPreviousValid;
            FrameOutcome result = ReadOne(joined, position, total, 0, [], run, position, isFirst && isLostStart);
            _isDeclaredStart = false;
            isPreviousValid = result.IsValid;
            isFirst = false;
            if (!isFlush && result.Fault == (int)LosslessFault.NeedsMoreBits && !_hasRefusal && !_isLoss && !_isWaitingForSeekable && !isTrimRejected)
            {
                // The bits that finish the last frame of a run came with the packet that is read: a frame that still runs out of them is damaged, and Microsoft's decoder
                // restarts at the next packet whose seekable bit is set.
                _isRunInvalid = true;
            }

            if (!result.IsValid && result.Fault is not ((int)LosslessFault.NeedsMoreBits or (int)LosslessFault.TrimTooLarge))
            {
                isOk = isInHeaderCall;
                position = total;
                isTrailerOne = false;
                isTrailerSet = false;
                if (!isFlush)
                {
                    Feed?.Unread();
                }

                break;
            }

            position += Math.Max(result.Bits, 1);
            // A frame rejected for its end trim stops before its trailer bit, and the next frame is read from there, except in the flush.
            isTrailerSet = result.Trailer;
            isTrimRejected |= result.Fault == (int)LosslessFault.TrimTooLarge;
            isTrailerOne = result.Trailer || (result.Fault == (int)LosslessFault.TrimTooLarge && !isFlush);
            if (!isTrailerOne && position < total && result.IsValid && gap == 0)
            {
                gap = total - position;
                gapFrame = _lastFrameNumber;
                gapStart = position;
                // Where the next packet states a count of 0 there is no call that reads its header: the run stops at a trailer bit of 0 and these bits are never read as frames.
                isGapUnread = !isHeaderCall;
            }

            if (!isTrailerOne && !isInHeaderCall)
            {
                // The next packet's count places the end of the run's last frame at the end of these bits: where bits are left here, frames are not read.
                if (isHeaderCall && position < total && result.IsValid)
                {
                    Feed?.Unread();
                }

                break;
            }
        }

        if (!isFlush && isOk && gap > 0 && isGapUnread)
        {
            long frame = gapFrame;
            int before = gap;
            bool isStuffing = IsZeroFrom(new Bits(_savedBuffer, total), gapStart, total);
            string kind = isStuffing ? "zero bits" : "bits that are not zero";
            _findings.Add(Severity.Info, isStuffing ? "wma.frame-stuffing" : "wma.frame-filler", () => NodeOfFrame(frame), n =>
                n == 1
                    ? $"A frame that starts in a packet says that no frame follows it and is followed by {Counts.Bits(before)}, {kind}, up to the place the next packet's count of bits that finish the frame before gives; a decoder skips them."
                    : $"{Counts.Number(n)} frames that start in packets say that no frame follows them and are followed by {kind} up to the place the next packet's count of bits that finish the frame before gives (the first {Counts.Bits(before)}); a decoder skips them.");
        }

        if (!isFlush && isOk && gap > 0 && !isGapUnread)
        {
            long frame = gapFrame;
            int before = gap;
            _findings.Add(Severity.Warning, "wma.frame-boundary", () => NodeOfFrame(frame), n =>
                n == 1
                    ? $"A frame that starts in a packet says that no frame follows it, but {Counts.Bits(before)} lie between its end and the place the next packet's count of bits that finish the frame before gives. A decoder reads the bits left after the first frame of a packet's frames as further frames, whatever its trailer bit says, and leaves those after a later frame unread."
                    : $"{Counts.Number(n)} packets have frames that say that no frame follows them, but bits lie between their ends and the place the next packet's count of bits that finish the frame before gives (the first {Counts.Bits(before)}). A decoder reads the bits left after the first frame of a packet's frames as further frames, whatever its trailer bit says, and leaves those after a later frame unread.");
        }

        if (isOk && isTrailerSet && position >= total)
        {
            long frame = _lastFrameNumber;
            _findings.Add(Severity.Info, "wma.trailer-without-frame", () => NodeOfFrame(frame), n =>
                n == 1
                    ? "A frame says that another frame follows it in its packet, but no bits are left for one; a decoder reads nothing there."
                    : $"{Counts.Number(n)} frames say that another frame follows them in their packets, but no bits are left for one; a decoder reads nothing there.");
        }

        FramePart owner = parts[0];
        ref PacketRecord record = ref Record(owner.Packet);
        if (isOk && position < owner.Bits)
        {
            record.TailStart = owner.StartBit + position;
            record.TailBits = owner.Bits - position;
            record.IsTailUnfinished = isTrailerOne;
        }
        else if (isOk)
        {
            record.TailBits = 0;
        }

        return isOk;
    }

    private Node NodeOfFrame(long number) => number >= 0 && number < Data.Frames.Count ? FrameNode((int)number) : FramesListNode();

    // A save of bits to the buffer; false where the buffer is too small for them: the run is dropped, which counts as a loss only where the
    // bits are a packet's own tail (Save), not the next packet's bits that finish the frame (the loss set here is cleared in the same header
    // handling).
    // The first bits of the saved run joined with the packet's: the length prefix of the frame that goes on.
    private int PeekRun(int payloadStart, int count, int width)
    {
        if (_savedBits >= width)
        {
            return (int)new Bits(_savedBuffer, _savedBits).Peek(width);
        }

        byte[] head = new byte[16];
        BitCopy.Copy(_savedBuffer, 0, head, 0, _savedBits);
        BitCopy.Copy(_packetBuffer, payloadStart, head, _savedBits, Math.Min(count, width - _savedBits));
        return (int)new Bits(head, width).Peek(width);
    }

    private bool Append(int packet, int startBit, int bits)
    {
        int total = _savedBits + bits;
        if ((((_isLossless ? _savedOff : 0) + total + 8) / 8) > _bufferBytes)
        {
            DropSaved();
            RefuseRun(packet);
            return false;
        }

        int bytes = ((total + 7) / 8) + 16;
        if (_savedBuffer.Length < bytes)
        {
            // Doubled, so that a long run is copied a number of times that does not grow with its packets.
            Array.Resize(ref _savedBuffer, Math.Max(bytes, 2 * _savedBuffer.Length));
        }

        BitCopy.Copy(_packetBuffer, startBit, _savedBuffer, _savedBits, bits);
        _saved.Add(new FramePart(packet, startBit, bits));
        _savedBits = total;
        return true;
    }

    private void RefuseRun(int packet)
    {
        _hasRefusal = true;
        if (!_isLossless)
        {
            return;
        }

        int limit = _bufferBytes;
        _findings.Add(Severity.Warning, "wma.run-too-long", () => PacketNode(packet), n =>
            n == 1
                ? $"The bits a decoder keeps for the frames that start in a packet, with the bits that finish the last of them, do not fit its buffer of {Counts.Bytes(limit)} ({DecoderFile}); it drops them and the frames in them. Encspect does not walk those frames."
                : $"The bits a decoder keeps for the frames that start in {Counts.Number(n)} packets, with the bits that finish the last of them, do not fit its buffer of {Counts.Bytes(limit)} ({DecoderFile}); it drops them and the frames in them. Encspect does not walk those frames.");
    }

    // Throws the saved run away because of a loss. Its frames start at a declared start (the packet's header points to the first, each further one
    // follows a valid frame) and are in the file: each counts a frame length and is lost. With the length prefix the run is the one frame the packet
    // starts; otherwise its frames are walked with the probe reader, which keeps no figures.
    private void DropSaved()
    {
        if (_savedBits > 0 && _isSavedDeclared)
        {
            CountDropped();
        }

        ClearSaved();
    }

    // The frames of a run after an invalid frame, thrown away unread: each is read to find its end and counts a frame length, as in a dropped run.
    private void CountUnreadRun(Bits joined, int position, int total)
    {
        while (position < total)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            FrameOutcome result = _probe.Read(joined, position, total, 0, _trace);
            DroppedFrames++;
            Feed?.Lost(1);
            Samples += _p.FrameLength;
            position += Math.Max(result.Bits, 1);
            if (!result.IsValid || !result.Trailer)
            {
                break;
            }
        }
    }

    private void CountDropped()
    {
        int total = _savedBits;
        IStreamParameters p = _p;
        if (p.HasLengthPrefix && !_isLossless)
        {
            DroppedFrames++;
            Feed?.Lost(1);
            Samples += p.FrameLength;
            return;
        }

        var joined = new Bits(_savedBuffer, total);
        if (IsZero(joined, total))
        {
            return;
        }

        int position = 0;
        bool isFirst = true;
        while (position < total)
        {
            FrameOutcome result = _probe.Read(joined, position, total, 0, _trace);
            DroppedFrames++;
            if (_isLossless)
            {
                LoseLossless(result.TrimEnd);
            }
            else
            {
                Feed?.Lost(1);
                Samples += p.FrameLength;
            }

            position += Math.Max(result.Bits, 1);
            if (!result.IsValid || (!result.Trailer && !(isFirst && _isLossless)))
            {
                break;
            }

            isFirst = false;
        }
    }

    private void ClearSaved()
    {
        if (_savedBits > 0)
        {
            Array.Clear(_savedBuffer, 0, Math.Min(_savedBuffer.Length, ((_savedBits + 7) / 8) + 16));
        }

        _saved.Clear();
        _isHeld = false;
        _savedBits = 0;
        _savedOff = 0;
        _isSavedDeclared = false;
        _isSavedRead = false;
    }

    private void Save(int packet, int startBit, int bits, bool isDeclared = false)
    {
        ClearSaved();
        _isSavedDeclared = isDeclared;
        if (_isLossless)
        {
            _lastOff = startBit & 7;
        }

        if ((((startBit & 7) + bits + (_isLossless ? 8 : 7)) / 8) > _bufferBytes)
        {
            RefuseRun(packet);
            MarkLoss();
            return;
        }

        _savedOff = _isLossless ? startBit & 7 : 0;

        int bytes = ((bits + 7) / 8) + 16;
        if (_savedBuffer.Length < bytes)
        {
            _savedBuffer = new byte[bytes];
        }

        BitCopy.Copy(_packetBuffer, startBit, _savedBuffer, 0, bits);
        _saved.Add(new FramePart(packet, startBit, bits));
        _savedBits = bits;
    }

    // Reads one frame whose bits are parts, one after another, and records it. startPacket is the packet the frame is listed under. For
    // frames read from a joined buffer of several frames, run holds the parts of the whole buffer and the frame starts at position. A frame
    // past FrameLimit is read and counted but not recorded. isLost: the bits are the end of a frame whose start was lost; they are read as a
    // frame, as a decoder does, but they start at no declared frame start, so they are no frame of the list and count nothing.
    private FrameOutcome ReadOne(Bits bits, int start, int limit, int declared, IReadOnlyList<FramePart> parts, PartRun? run = null, int position = 0, bool isLost = false)
    {
        FrameOutcome result = _reader.Read(bits, start, limit, declared, _trace);
        if (isLost)
        {
            _reader.Lose();
            _lastFrameNumber = -1;
            LostRead?.Invoke();
            return result;
        }

        long number = _frameNumber++;
        _lastFrameNumber = number;
        bool isRecorded = number < FrameLimit;
        if (run is not null)
        {
            parts = run.Slice(position, Math.Max(result.Bits, 1));
        }

        int index = (int)Math.Min(number, int.MaxValue);
        if (isRecorded)
        {
            uint trace = Data.Traces.Add(_trace.Span);
            int firstPart = (int)Data.Parts.Count;
            foreach (FramePart part in parts)
            {
                Data.Parts.Add(part);
            }

            Data.Frames.Add(new FrameRecord
            {
                FirstPart = firstPart,
                PartCount = parts.Count,
                Trace = trace,
                TraceLength = _trace.Length,
                Bits = result.Bits,
                Fault = result.Fault,
                Subframes = _reader.SubframesRead,
            });

            if ((_p.HasLengthPrefix || _isLossless) && parts.Count > 0)
            {
                ref PacketRecord owner = ref Record(parts[0].Packet);
                if (owner.FrameCount == 0)
                {
                    owner.FirstFrame = index;
                }

                owner.FrameCount++;
                if (_p.HasLengthPrefix && parts[0].Packet != _currentPacket)
                {
                    // The bits left at the end of that packet were the start of this frame.
                    owner.TailBits = 0;
                }
            }
        }

        _framesInCall++;
        Account(result, index, isRecorded, parts);
        if (Feed is { } feed)
        {
            if (!result.IsValid)
            {
                if (!_isLossless)
                {
                    feed.Lost(1);
                    // A frame longer than a packet that proves invalid: a damaged packet it was put together from may have held further frames.
                    if (_isHeld && parts.Any(part => _failedPackets.Contains(part.Packet)))
                    {
                        feed.Gap();
                    }
                }
            }
            else
            {
                feed.StartsInSeekablePacket(_isLossless && parts.Count > 0 && Record(parts[0].Packet).IsSeekable);
                feed.Frame(bits.Data, start, result.Bits, feed.IsDecoding ? BitNodes.OffsetOf(Data.Table, parts.ToArray(), 0) : 0, result, parts.Any(part => _failedPackets.Contains(part.Packet)));
            }
        }

        return result;
    }

    public static double RateOf(long bits, IStreamParameters p) => bits * (p.SampleRate / 1000.0) / p.FrameLength;

    // The parts that hold a run's bits, sliced frame by frame. A run can have tens of thousands of parts and more frames than parts, so the part a slice begins in is kept:
    // each slice begins at or after the one before.
    private sealed class PartRun(List<FramePart> parts)
    {
        private int _part;
        private int _partStart;

        public List<FramePart> Slice(int from, int bits)
        {
            while (_part < parts.Count && _partStart + parts[_part].Bits <= from)
            {
                _partStart += parts[_part++].Bits;
            }

            var result = new List<FramePart>(2);
            int to = from + bits;
            int position = _partStart;
            for (int i = _part; i < parts.Count && position < to; i++)
            {
                FramePart part = parts[i];
                int a = Math.Max(from, position);
                int b = Math.Min(to, position + part.Bits);
                if (b > a)
                {
                    result.Add(new FramePart(part.Packet, part.StartBit + (a - position), b - a));
                }

                position += part.Bits;
            }

            if (result.Count == 0 && parts.Count > 0)
            {
                result.Add(new FramePart(parts[^1].Packet, parts[^1].StartBit, 0));
            }

            return result;
        }
    }

    // A lost Lossless frame counts its length less its end trim, and the trim counts with those of the frames that were read.
    private void LoseLossless(int endTrim)
    {
        Samples += Math.Max(0, _p.FrameLength - endTrim);
        CountTrim(endTrim);
        Feed?.Lost(1, endTrim: endTrim);
    }

    private void CountTrim(int endTrim)
    {
        if (endTrim != 0)
        {
            TrimmedFrames++;
            TrimmedSamples += Math.Min(endTrim, _p.FrameLength);
        }
    }

    // The samples a decoder outputs for a Lossless frame.
    private long OutputOf(in FrameOutcome result)
    {
        IStreamParameters p = _p;
        long whole = result.TrimEnd >= p.FrameLength ? 0 : p.FrameLength - result.TrimEnd;
        if (result.IsValid)
        {
            return whole;
        }

        if (p.HasLengthPrefix)
        {
            // Both ways the length check fails count F less the end trim, and only the first frame of a call returns anything.
            if (_framesInCall > 1)
            {
                return 0;
            }

            return result.Fault is (int)LosslessFault.NeedsMoreBits or (int)LosslessFault.LengthPrefix ? whole : result.CompletedSamples;
        }

        if (result.Fault == (int)LosslessFault.NeedsMoreBits)
        {
            return whole;
        }

        return _isFirstOfRun ? result.CompletedSamples : 0;
    }

    private void Account(FrameOutcome result, int index, bool isRecorded, IReadOnlyList<FramePart> parts)
    {
        IStreamParameters p = _p;
        double rate = 0;
        if (parts.Count > 1 && parts[0].Packet != parts[^1].Packet)
        {
            SpanningFrames++;
        }

        long offset = 0;
        if (isRecorded || !result.IsValid)
        {
            offset = BitNodes.OffsetOf(Data.Table, parts.ToArray(), 0);
        }

        // A frame with a lossless subframe in a form that is not known may be sound: it is lost like an invalid one, but not called that.
        bool isNotRead = !_isLossless && !result.IsValid && result.Fault == (int)ProFault.LosslessForm;
        if (isNotRead)
        {
            InvalidFrames++;
            NotReadFrames++;
            _findings.Add(Severity.Warning, "wma.lossless-subframe-not-read", () => isRecorded ? FrameNode(index) : FramesListNode(), count =>
                count == 1
                    ? $"A frame has a lossless subframe in a form that Encspect does not read (other than 16-bit stereo without an extended header, or with another head), or the frame is damaged; Encspect drops it and the frame that crosses into the next packet. It is at 0x{WmaText.Hex(offset)}."
                    : $"{Counts.Number(count)} frames have a lossless subframe in a form that Encspect does not read (other than 16-bit stereo without an extended header, or with another head), or are damaged; Encspect drops each and the frame that crosses into the next packet. The first is at 0x{WmaText.Hex(offset)}.");
        }
        else if (!result.IsValid)
        {
            InvalidFrames++;
            int fault = result.Fault;
            _findings.Add(Severity.Warning, "wma.frame-invalid", () => isRecorded ? FrameNode(index) : FramesListNode(), count =>
                count == 1
                    ? $"A frame is invalid: {_reason(fault)}; {DroppedFor(fault)}. The first is at 0x{WmaText.Hex(offset)}."
                    : $"{Counts.Number(count)} frames are invalid: {_reason(fault)}; {DroppedFor(fault)}. The first is at 0x{WmaText.Hex(offset)}.");
        }
        else
        {
            rate = RateOf(result.Bits, p);
        }

        int? stereo = FrameStereo?.Invoke();
        if (isRecorded)
        {
            FrameFigures?.Invoke(index, result.IsValid);
        }

        FrameRead?.Invoke(isRecorded);
        if (isRecorded)
        {
            BitrateX.Add(offset);
            BitrateY.Add(rate);
            Stereo?.Add(result.IsValid ? stereo : null);
        }

        long before = Samples;
        if (_isLossless)
        {
            Samples += OutputOf(result);
        }
        else if (!_isFlush && (result.AreSubframesRead || result.Fault == (int)ProFault.NeedsMoreBits))
        {
            // A decoder reads on to the end of the subframes past the bits a frame has, so a frame that reads past its end got there too. A frame
            // that fails only the check of its length, or reads past its end, is output where a decoder returns it from the call that
            // reads the packet's header: with its trims where it is the frame that crosses into the packet, without them where it is the
            // first whole frame (docs/design/wma-pro-format.md, "What FFmpeg outputs").
            bool isCrossing = p.HasLengthPrefix && parts.Count > 0 && parts[0].Packet != _currentPacket;
            bool isLengthOnly = result.Fault is (int)ProFault.LengthPrefix or (int)ProFault.NeedsMoreBits;
            if (!_isFirstSeen)
            {
                _isFirstSeen = true;
            }
            else if (result.IsValid || (isLengthOnly && p.HasLengthPrefix && !_isReturnedInCall))
            {
                long output = p.FrameLength;
                if (result.IsValid || isCrossing)
                {
                    output = result.TrimStart >= output ? 0 : output - result.TrimStart;
                    output = result.TrimEnd >= output ? 0 : output - result.TrimEnd;
                }

                Samples += output;
                _isReturnedInCall = true;
            }
        }

        if (!result.IsValid)
        {
            // An invalid Professional frame declares a frame length whatever a decoder outputs for it.
            long declared = _isLossless ? Math.Max(0, p.FrameLength - result.TrimEnd) : p.FrameLength;
            if ((!_isLossless || _isDeclaredStart) && Samples - before < declared)
            {
                Samples += declared - (Samples - before);
            }

            if (_isLossless && _isDeclaredStart)
            {
                DeclaredInvalidFrames++;
                CountTrim(result.TrimEnd);
                Feed?.Lost(1, endTrim: result.TrimEnd);
            }

            return;
        }

        if (!_isLossless)
        {
            if (ValidFrames == 0)
            {
                _firstTrimStart = result.TrimStart;
                _isFirstStartTrimStated = result.HasStartTrim;
                _firstSize = result.FirstSize;
            }

            _previousLastSize = _lastSize;
            _lastSize = result.LastSize;
            _lastTrimEnd = result.TrimEnd;
            _sumTrimStart += result.TrimStart;
            _sumTrimEnd += result.TrimEnd;
        }

        ValidFrames++;
        SmallestBits = Math.Min(SmallestBits, result.Bits);
        LargestBits = Math.Max(LargestBits, result.Bits);
        Distribution.Add(RateOf(result.Bits, p));
        if (_isLossless)
        {
            CountTrim(result.TrimEnd);
        }
        else if (result.TrimStart != 0 || result.TrimEnd != 0)
        {
            TrimmedFrames++;
            TrimmedSamples += result.TrimStart + (long)result.TrimEnd;
        }

        if (result.HasPostprocessing)
        {
            PostprocessingFrames++;
        }

        if (p.HasDynamicRange)
        {
            DynamicRangeFrames++;
        }

        if (!isRecorded)
        {
            return;
        }

        int second = (int)(index * (long)p.FrameLength / p.SampleRate);
        while (_secondBits.Count <= second)
        {
            _secondBits.Add(0);
            _secondFrames.Add(0);
        }

        _secondBits[second] += result.Bits;
        _secondFrames[second]++;
        _lastValidSecond = Math.Max(_lastValidSecond, second);
    }
}
