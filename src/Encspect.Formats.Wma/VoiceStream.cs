using Encspect.Core;

namespace Encspect.Formats.Wma;

// Reads a Windows Media Audio Voice stream media object by media object, as docs/design/wma-voice-format.md describes: it cuts a media object into
// packets, reads each header, keeps the start of the superframe a packet ends in until the next packet finishes it, reads the superframes and their
// frames, and records what each took, to build the nodes and the figures from. Not thread safe: one instance reads one stream.
internal sealed class VoiceStream
{
    public const int MaxPackets = 262_144;
    public const int MaxSuperframes = 524_288;

    private readonly VoiceParameters _p;
    private readonly FindingCollector _findings;
    private readonly Func<int, Node> _packetNode;
    private readonly Func<int, Node> _superframeNode;
    private readonly CancellationToken _cancellation;

    // State that carries across packets and media objects and is never reset.
    private bool _residual;
    private int _remaining;
    // The start of a superframe that goes on in the next packet, and its spillover bits. FFmpeg keeps 256 bytes of it and reads old bytes where an end is longer;
    // Microsoft's decoder reads the whole end (docs/development.md, "Where our samples differ from Microsoft's", rule 2). It grows to what the packets hold.
    private byte[] _cache = new byte[VoiceParameters.CacheBytes];
    private int _put;
    private int _cached;
    private int _skip;
    private int _pitch = 40;

    // The fixed codebook gain's prediction errors of the six positions before, as the decoder keeps them.
    private readonly float[] _gainErrors = new float[6];
    private int _kind;
    private int _lastSequence = -1;

    // What the cached start is: where it came from.
    private int _tailPacket = -1;
    private int _tailStart;

    // What a packet did that the next header judges: whether the last superframe to fail in a packet since the header before was music.
    private VoiceOutcome _lastFailure = VoiceOutcome.Read;

    // Within a media object.
    private bool _dropped;
    private int _pending = -1;
    private long _calls;

    public VoiceStream(VoiceParameters parameters, FindingCollector findings, Func<int, Node> packetNode, Func<int, Node> superframeNode, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(findings);
        _p = parameters;
        _findings = findings;
        _packetNode = packetNode;
        _superframeNode = superframeNode;
        _cancellation = cancellation;
    }

    public VoiceParameters Parameters => _p;

    // Where a session decodes: the values of the superframe being read, which the walk stores for the decoder, and the feed that hands them over. Null leaves the walk as it was.
    public VoiceDecodeFeed? Feed { get; set; }

    // Whether the media object being read, or the one the cached start came from, failed its container check.
    private bool _objectFails;
    private bool _tailFails;

    public VoiceList<VoicePacket> PacketRecords { get; } = new();

    public VoiceList<VoiceSuperframe> SuperframeRecords { get; } = new();

    public VoiceList<ByteRange> Ranges { get; } = new();

    public int Packets => PacketRecords.Count;

    public int Superframes => SuperframeRecords.Count;

    public VoiceTotals Totals { get; } = new();

    public bool Truncated { get; private set; }

    public string Limit { get; private set; } = "";

    public long LimitCount { get; private set; }

    private sealed class LimitReached : Exception;

    public void Add(MappedBytes mediaObject)
    {
        ArgumentNullException.ThrowIfNull(mediaObject);
        if (Truncated || mediaObject.Length == 0)
        {
            return;
        }

        int length = mediaObject.Length;
        _objectFails = mediaObject.FailsChecksum;
        int align = _p.BlockAlign;
        // An object the container cut has its whole packets first and the cut one last; an uncut object longer than a packet starts with the lead.
        int lead = mediaObject.IsCut ? 0 : length % align;
        int first = PacketRecords.Count;
        if (length < align)
        {
            _findings.Add(Severity.Warning, "wma.packet-short", () => _packetNode(first), count => ShortMessage(align, count));
        }
        else if (lead != 0)
        {
            _findings.Add(Severity.Info, "wma.packet-long", () => _packetNode(first), count => LongMessage(align, lead, count));
        }

        // A media object the file or the container cut is no input for Microsoft's decoder (the Windows run 46788211560: the cut last object gives no samples, where the
        // objects before it give theirs): none of its packets is read, and the superframe in progress is lost with it.
        _dropped = mediaObject.IsCut;
        _pending = -1;
        if (mediaObject.FollowsGap)
        {
            // Media objects lie missing before this one (asf.object-missing and the container's other losses): what the decoder holds is from before the loss.
            Gap();
        }

        try
        {
            int start = 0;
            if (lead > 0)
            {
                ProcessPacket(mediaObject, 0, lead, hasHeader: false);
                start = lead;
            }

            for (; start < length; start += align)
            {
                ProcessPacket(mediaObject, start, Math.Min(align, length - start), hasHeader: true);
            }
        }
        catch (LimitReached)
        {
        }
    }

    // After the last media object: the start that is still cached is read from the cache alone.
    public void Finish()
    {
        if (Truncated || _cached <= 0)
        {
            return;
        }

        try
        {
            ClearAfterPut();
            int count = _cached;
            VoiceSuperframe sf = ReadSuperframe(_cache, 0, count, _residual);
            sf.IsCached = true;
            sf.IsLast = true;
            sf.Packet = _tailPacket;
            sf.Start = _tailStart;
            sf.TailBits = count;
            sf.SpillPacket = -1;
            int index = AddSuperframe(ref sf);
            if (_tailPacket >= 0)
            {
                PacketRecords[_tailPacket].TailSuperframe = index;
            }

            _cached = 0;
            if (sf.Outcome == VoiceOutcome.Read)
            {
                Totals.BitsAfterLast = count - sf.Needed;
            }
            else if (sf.Outcome == VoiceOutcome.Overrun)
            {
                Totals.BitsAfterLast = count;
            }

            if (sf.Outcome == VoiceOutcome.Overrun)
            {
                int available = sf.Available;
                int needed = sf.Needed;
                _findings.Add(Severity.Info, "wma.voice-unfinished", () => _superframeNode(index),
                    _ => $"The last packet ends with {Counts.Of(available, "bit", "bits")} that begin a superframe needing {Counts.Number(needed)} or more, and no packet follows to finish it; a decoder drops them.");
            }
            else if (sf.Outcome != VoiceOutcome.Read)
            {
                ReportFailure(index, sf, Disposition.End);
            }
        }
        catch (LimitReached)
        {
        }
    }

    private enum Disposition
    {
        End,
        Cached,
        Packet,
    }

    private void ProcessPacket(MappedBytes mediaObject, int start, int length, bool hasHeader)
    {
        if ((++_calls & 255) == 0)
        {
            _cancellation.ThrowIfCancellationRequested();
        }

        if (PacketRecords.Count >= MaxPackets)
        {
            Stop("packets", MaxPackets);
        }

        var packet = new VoicePacket
        {
            Length = length,
            RangeStart = Ranges.Count,
            Finished = -1,
            FirstOwn = -1,
            TailSuperframe = -1,
            Kind = VoicePacketKind.NotRead,
        };
        foreach (ByteRange range in mediaObject.FileRanges(start, start + length))
        {
            Ranges.Add(range);
            packet.RangeCount++;
        }

        // The packet a cut object ends in is in no packet count or byte figure (docs/design/samples-definition.md), only in the samples it declares.
        if (!(mediaObject.IsCut && length < _p.BlockAlign))
        {
            Totals.Packets++;
            Totals.PacketBytes += length;
        }

        int index = PacketRecords.Count;
        if (_dropped)
        {
            Gap();
            PacketRecords.Add(packet);
            return;
        }

        try
        {
            ReadPacket(ref packet, index, mediaObject, start, length, hasHeader);
        }
        catch (LimitReached)
        {
            // The packet counts as one that was not read.
            packet.Kind = VoicePacketKind.NotRead;
            packet.Lead = VoiceLead.None;
            packet.Tail = VoiceTail.None;
            packet.OwnCount = 0;
            if (PacketRecords.Count == index)
            {
                PacketRecords.Add(packet);
            }

            throw;
        }
    }

    private void ReadPacket(ref VoicePacket packet, int index, MappedBytes mediaObject, int start, int length, bool hasHeader)
    {
        ReadOnlySpan<byte> data = mediaObject.Span.Slice(start, length);
        int bits = length * 8;
        if (_pending >= 0)
        {
            int at = _pending;
            _pending = -1;
            if (at >= bits)
            {
                // Passed over: the reading that went past the packet before went past this one too.
                Gap();
                PacketRecords.Add(packet);
                PastEnd(at, bits);
                return;
            }

            ReadHeaderless(ref packet, index, data, at, mediaObject, start);
            return;
        }

        if (!hasHeader)
        {
            int at = _skip;
            _skip = 0;
            ReadHeaderless(ref packet, index, data, at, mediaObject, start);
            return;
        }

        ReadHeadered(ref packet, index, data, mediaObject, start);
    }

    private void Stop(string limit, long count)
    {
        Truncated = true;
        Limit = limit;
        LimitCount = count;
        throw new LimitReached();
    }

    private int AddSuperframe(ref VoiceSuperframe sf)
    {
        if (SuperframeRecords.Count >= MaxSuperframes)
        {
            Stop("superframes", MaxSuperframes);
        }

        long first = Totals.Samples;
        int index = SuperframeRecords.Add(sf);
        if (sf.Outcome == VoiceOutcome.Read)
        {
            Count(in sf);
            Feed?.Superframe(first, sf.Samples, _objectFails || (sf.IsCached && _tailFails), (sf.Needed + 7) / 8);
        }
        else
        {
            // A superframe that is cut, breaks the syntax or is dropped declares the samples it states, or 480 where it states none or more
            // than it holds; they count and are lost (docs/design/samples-definition.md).
            int declared = sf.HasSampleCount && sf.SampleCount <= VoiceParameters.SuperframeSamples ? sf.SampleCount : VoiceParameters.SuperframeSamples;
            Totals.Invalid++;
            Totals.Samples += declared;
            Totals.LostSamples += declared;
            Feed?.Lost(first, declared);
        }

        return index;
    }

    private void Count(in VoiceSuperframe sf)
    {
        VoiceTotals t = Totals;
        t.Superframes++;
        t.Samples += sf.Samples;
        t.SuperframeBits += sf.Needed;
        t.SmallestBits = Math.Min(t.SmallestBits, sf.Needed);
        t.LargestBits = Math.Max(t.LargestBits, sf.Needed);
        if (sf.HasSampleCount)
        {
            t.WithSampleCount++;
        }

        if (sf.HasResidualLsps)
        {
            t.WithResidualLsps++;
        }

        if (sf.AdditionalGroups > 0)
        {
            t.WithAdditionalData++;
        }

        for (int i = 0; i < sf.Frames; i++)
        {
            byte[] descriptor = VoiceTables.FrameDescriptors[sf[i].Type];
            t.FrameTypes[sf[i].Type]++;
            t.FixedCodebooks[descriptor[3]]++;
            t.AdaptiveCodebooks[descriptor[2]]++;
            t.BlockCounts[descriptor[1]]++;
            if (sf[i].Gain != VoiceFrame.NoGain)
            {
                t.LowestGain = Math.Min(t.LowestGain, sf[i].Gain);
                t.HighestGain = Math.Max(t.HighestGain, sf[i].Gain);
            }

            if (sf[i].Pitch > 0)
            {
                t.ShortestPitch = Math.Min(t.ShortestPitch, sf[i].Pitch);
                t.LongestPitch = Math.Max(t.LongestPitch, sf[i].Pitch);
            }
        }
    }

    // A reading that began in a packet ended at bit end, counted from the start of the packet whose length is bits.
    private void PastEnd(int end, int bits)
    {
        if (end < bits + 8)
        {
            _skip = end % 8;
        }
        else
        {
            _pending = end - bits;
        }
    }

    private void ReadHeaderless(ref VoicePacket packet, int index, ReadOnlySpan<byte> data, int at, MappedBytes mediaObject, int start)
    {
        packet.Kind = VoicePacketKind.Headerless;
        packet.BodyStart = at;
        _cached = 0;
        int position = at;
        ReadOwn(ref packet, index, data, ref position, mediaObject, start);
        PacketRecords.Add(packet);
    }

    private void ReadHeadered(ref VoicePacket packet, int index, ReadOnlySpan<byte> data, MappedBytes mediaObject, int start)
    {
        int bits = data.Length * 8;
        int spillBits = _p.SpilloverBits;
        bool previousResidual = _residual;
        var src = new BitSource(data, bits);
        int sequence = (int)src.Read(4);
        _residual = src.Read(1) != 0;
        packet.Sequence = (byte)sequence;
        packet.HasResidualLsps = _residual;
        if (_lastSequence >= 0 && sequence != ((_lastSequence + 1) & 15))
        {
            int expected = (_lastSequence + 1) & 15;
            _findings.Add(Severity.Info, "wma.voice-packet-sequence", () => _packetNode(index),
                count => count == 1
                    ? $"A packet's sequence number does not follow the packet before ({sequence} for {expected}); a packet may be missing. FFmpeg's decoder does not read the number."
                    : $"{Counts.Number(count)} packets' sequence numbers do not follow the packet before (the first is {sequence} for {expected}); a packet may be missing. FFmpeg's decoder does not read the number.");
        }

        _lastSequence = sequence;

        int total = 0;
        int values = 0;
        bool rejected = false;
        while (true)
        {
            if (bits - src.Position < 6 + spillBits)
            {
                rejected = true;
                break;
            }

            int value = (int)src.Read(6);
            values++;
            total += value;
            if (value != 63)
            {
                break;
            }
        }

        if (rejected)
        {
            packet.Kind = VoicePacketKind.InvalidHeader;
            packet.ValueCount = values;
            packet.HeaderBits = 5;
            packet.BodyStart = 5;
            _dropped = true;
            _findings.Add(Severity.Warning, "wma.voice-packet-header", () => _packetNode(index),
                count => count == 1
                    ? "A packet's header runs past the packet; a decoder rejects it and drops the rest of the media object."
                    : $"{Counts.Number(count)} packets' headers run past the packet; a decoder rejects them and drops the rest of the media object.");
            PacketRecords.Add(packet);
            return;
        }

        int spillover = (int)src.Read(spillBits);
        int headerEnd = src.Position;
        packet.Kind = VoicePacketKind.Header;
        packet.ValueCount = values;
        packet.Spillover = spillover;
        packet.HeaderBits = headerEnd;
        packet.Count = total;
        _remaining = total;
        _skip = 0;

        int position = headerEnd;
        bool done = false;
        int objectBits = ((mediaObject.Length - start) * 8) - headerEnd;
        VoiceOutcome failure = _lastFailure;
        _lastFailure = VoiceOutcome.Read;
        int own = 0;
        if (_cached > 0)
        {
            int g = Math.Min(spillover, objectBits);
            bool copy = g <= bits - headerEnd;
            int at = _put;
            if (copy)
            {
                Reserve(_put + g);
                CopyBits(data, headerEnd, _cache, _put, g);
                _put += g;
            }
            else
            {
                Gap();
                _findings.Add(Severity.Info, "wma.voice-cache-overflow", () => _packetNode(index), OverflowMessage);
            }

            ClearAfterPut();
            _cached += g;
            int count = _cached;
            VoiceSuperframe sf = ReadSuperframe(_cache, 0, count, _residual);
            sf.IsCached = true;
            sf.Packet = _tailPacket;
            sf.Start = _tailStart;
            sf.TailBits = _tailPacket >= 0 ? PacketRecords[_tailPacket].TailLength : 0;
            sf.SpillPacket = index;
            sf.SpillStart = headerEnd;
            sf.SpillBits = copy ? g : 0;
            sf.SpillAt = at;
            _cached = 0;
            int finished = AddSuperframe(ref sf);
            packet.Finished = finished;
            if (_tailPacket >= 0)
            {
                PacketRecords[_tailPacket].TailSuperframe = finished;
            }

            if (_residual != previousResidual)
            {
                _findings.Add(Severity.Info, "wma.voice-lsp-flag-changes", () => _packetNode(index),
                    count => count == 1
                        ? "A packet sets the flag for residual LSPs differently from the packet before, and the superframe that goes on into it is read with the later flag, as FFmpeg's decoder reads it."
                        : $"{Counts.Number(count)} packets set the flag for residual LSPs differently from the packet before, and the superframe that goes on into them is read with the later flag, as FFmpeg's decoder reads it.");
            }

            if (sf.Outcome == VoiceOutcome.Read)
            {
                Totals.SpanningPackets++;
                position = headerEnd + g;
                int packet0Tail = _tailPacket >= 0 ? PacketRecords[_tailPacket].TailLength : 0;
                int copied = packet0Tail + (copy ? g : 0);
                int unused = copied - sf.Needed;
                if (unused > 0)
                {
                    Totals.IgnoredBits += unused;
                    _findings.Add(Severity.Info, "wma.voice-superframe-padding", () => _superframeNode(finished),
                        n => n == 1
                            ? $"A superframe ends before the bits the packets give it ({Counts.Number(unused)} bits); the analyzer and FFmpeg's decoder ignore them and go on at the position the next packet's header states."
                            : $"{Counts.Number(n)} superframes end before the bits the packets give them (the first leaves {Counts.Number(unused)} bits); the analyzer and FFmpeg's decoder ignore them and go on at the position the next packet's header states.");
                }

                packet.Lead = copy ? VoiceLead.Finished : VoiceLead.FinishedNotCopied;
                packet.LeadBits = g;
                if (position >= bits)
                {
                    done = true;
                    PastEnd(position, bits);
                }
            }
            else
            {
                int k = copy ? Math.Min(g, (bits - headerEnd) % 8) : 0;
                position = headerEnd + g + (2 * k);
                packet.Lead = copy ? VoiceLead.Finished : VoiceLead.FinishedNotCopied;
                packet.LeadBits = g;
                packet.ResyncBits = 2 * k;
                ReportFailure(finished, sf, Disposition.Cached);
            }

            packet.Spillover = spillover;
            own = 1;
        }
        else if (spillover > 0)
        {
            packet.Lead = VoiceLead.Skipped;
            Gap();
            Totals.SkippedSpilloverBits += spillover;
            position = headerEnd + spillover;
            bool afterMusic = failure == VoiceOutcome.Music;
            if (afterMusic)
            {
                _findings.Add(Severity.Info, "wma.voice-spillover-after-music", () => _packetNode(index),
                    count => count == 1
                        ? $"A packet states spillover bits ({Counts.Number(spillover)}) of a superframe that began in the packet before, and that packet's superframes were lost to a superframe of music, which a decoder cannot read: it drops the rest of the media object, the start of this superframe with it, and skips the bits."
                        : $"{Counts.Number(count)} packets state spillover bits (the first has {Counts.Number(spillover)}) of a superframe that began in the packet before, and that packet's superframes were lost to a superframe of music, which a decoder cannot read: it drops the rest of the media object, the start of this superframe with it, and skips the bits.");
            }
            else
            {
                _findings.Add(Severity.Warning, "wma.voice-spillover-orphan", () => _packetNode(index),
                    count => count == 1
                        ? $"A packet states spillover bits ({Counts.Number(spillover)}) of a superframe that began in the packet before, and no start is left from it (the first packet, a packet that could not be read, a media object with no header, or a superframe that began exactly at its end); a decoder skips them."
                        : $"{Counts.Number(count)} packets state spillover bits (the first has {Counts.Number(spillover)}) of a superframe that began in the packet before, and no start is left from it (the first packet, a packet that could not be read, a media object with no header, or a superframe that began exactly at its end); a decoder skips them.");
            }
        }

        packet.BodyStart = position;
        if (!done)
        {
            ReadOwn(ref packet, index, data, ref position, mediaObject, start);
        }

        Totals.MostInPacket = Math.Max(Totals.MostInPacket, own + packet.OwnRead);
        PacketRecords.Add(packet);
    }

    // The superframes the packet counts that begin in it and are read there, from position; then the start of the one the packet ends in.
    private void ReadOwn(ref VoicePacket packet, int index, ReadOnlySpan<byte> data, ref int position, MappedBytes mediaObject, int start)
    {
        int bits = data.Length * 8;
        packet.FirstOwn = SuperframeRecords.Count;
        while (true)
        {
            if (_remaining == 0)
            {
                _remaining = -1;
                break;
            }

            if (_remaining >= 2)
            {
                _remaining--;
                VoiceSuperframe sf = ReadSuperframe(data, position, bits, _residual);
                sf.Packet = index;
                sf.Start = position;
                int added = AddSuperframe(ref sf);
                packet.OwnCount++;
                packet.Begun++;
                if (sf.Outcome != VoiceOutcome.Read)
                {
                    _dropped = true;
                    _lastFailure = sf.Outcome == VoiceOutcome.Music ? VoiceOutcome.Music : VoiceOutcome.Overrun;
                    ReportFailure(added, sf, Disposition.Packet);
                    break;
                }

                packet.OwnRead++;
                position += sf.Needed;
                if (position >= bits)
                {
                    break;
                }

                continue;
            }

            if (_remaining == 1)
            {
                _remaining = 0;
            }

            int length = bits - position;
            if (length > 0)
            {
                _cached = length;
                _put = 0;
                _tailPacket = index;
                _tailFails = _objectFails;
                _tailStart = position;
                packet.TailStart = position;
                packet.TailLength = length;
                packet.Begun++;
                Reserve(length);
                CopyBits(data, position, _cache, 0, length);
                _put = length;
                packet.Tail = VoiceTail.Cached;
            }

            break;
        }
    }

    private static string OverflowMessage(int count) => count == 1
        ? "A packet states more spillover bits than it holds after its header; FFmpeg's decoder copies none of them, so it reads the cache's old bytes in their place."
        : $"{Counts.Number(count)} packets state more spillover bits than they hold after their headers; FFmpeg's decoder copies none of them, so it reads the cache's old bytes in their place.";

    // Makes the cache hold that many bits. A tail and a spillover copied to it each lie in a packet, and the array at least doubles when it grows, so it stays below four packets' size.
    private void Reserve(int bits)
    {
        int bytes = (bits + 7) / 8;
        if (bytes > _cache.Length)
        {
            Array.Resize(ref _cache, Math.Max(bytes, 2 * _cache.Length));
        }
    }

    // The bits of the last byte written to the cache that lie after the put position are cleared.
    private void ClearAfterPut()
    {
        if ((_put & 7) != 0)
        {
            _cache[_put >> 3] &= (byte)(0xFF << (8 - (_put & 7)));
        }
    }

    private static void CopyBits(ReadOnlySpan<byte> source, int sourceBit, byte[] target, int targetBit, int count)
    {
        // Up to 8 bits at a time: they lie in at most two bytes of the source and of the target.
        for (int i = 0; i < count; i += 8)
        {
            int n = Math.Min(8, count - i);
            int from = sourceBit + i;
            int to = targetBit + i;
            int word = source[from >> 3] << 8;
            if ((from & 7) + n > 8)
            {
                word |= source[(from >> 3) + 1];
            }

            int value = (word >> (16 - (from & 7) - n)) & ((1 << n) - 1);
            int shift = 16 - (to & 7) - n;
            int mask = ((1 << n) - 1) << shift;
            target[to >> 3] = (byte)((target[to >> 3] & ~(mask >> 8)) | ((value << shift) >> 8));
            if ((mask & 0xFF) != 0)
            {
                target[(to >> 3) + 1] = (byte)((target[(to >> 3) + 1] & ~mask) | (value << shift));
            }
        }
    }

    private void ReportFailure(int index, in VoiceSuperframe sf, Disposition disposition)
    {
        string code;
        Severity severity;
        switch (sf.Outcome)
        {
            case VoiceOutcome.Music:
                code = "wma.voice-music";
                severity = Severity.Info;
                break;
            case VoiceOutcome.SampleCount:
                code = "wma.voice-sample-count";
                severity = Severity.Warning;
                break;
            case VoiceOutcome.FrameType:
                code = "wma.voice-frame-type";
                severity = Severity.Warning;
                break;
            default:
                code = "wma.voice-superframe-overrun";
                severity = Severity.Warning;
                break;
        }

        int needed = sf.Needed;
        int available = sf.Available;
        VoiceOutcome outcome = sf.Outcome;
        string Dropped(int count) => count == 1
            ? disposition switch
            {
                Disposition.End => "it",
                Disposition.Cached => "it and goes on with the packet's own superframes",
                _ => "it and the rest of its media object",
            }
            : "each, and with one that lies in a packet the rest of its media object";

        _findings.Add(severity, code, () => _superframeNode(index), count =>
        {
            string x = Dropped(count);
            bool one = count == 1;
            return outcome switch
            {
                VoiceOutcome.Music => one
                    ? $"A superframe's first bit is clear: it holds music, which FFmpeg's decoder takes for Windows Media Audio Professional data and does not decode, and which this analysis does not read; a decoder drops {x}."
                    : $"{Counts.Number(count)} superframes' first bit is clear: they hold music, which FFmpeg's decoder takes for Windows Media Audio Professional data and does not decode, and which this analysis does not read; a decoder drops {x}.",
                VoiceOutcome.SampleCount => one
                    ? $"A superframe states more samples than the 480 it holds; a decoder drops {x}."
                    : $"{Counts.Number(count)} superframes state more samples than the 480 it holds; a decoder drops {x}.",
                VoiceOutcome.FrameType => one
                    ? $"A frame's type code is one that the frame type table gives no type, so the superframe fails; a decoder drops {x}."
                    : $"{Counts.Number(count)} frames' type codes are one that the frame type table gives no type, so the superframes fail; a decoder drops {x}.",
                _ => one
                    ? $"A superframe needs more bits than the packets give it ({Counts.Number(needed)} for {Counts.Number(available)}); a decoder drops {x}."
                    : $"{Counts.Number(count)} superframes need more bits than the packets give them (the first needs {Counts.Number(needed)} for {Counts.Number(available)}); a decoder drops {x}.",
            };
        });
    }

    private static string ShortMessage(int align, int count) => count == 1
        ? $"A unit of the stream's data holds fewer bytes than the block alignment of {Counts.Number(align)}; a decoder takes it for the rest of a packet and reads no header in it: it drops the superframe that goes on from the packet before, and takes a superframe or the start of one from the bytes only where the packet before counted more superframes than it held, or none (FFmpeg's decoder)."
        : $"{Counts.Number(count)} units of the stream's data hold fewer bytes than the block alignment of {Counts.Number(align)}; a decoder takes them for the rest of a packet and reads no header in them: it drops the superframe that goes on from the packet before, and takes a superframe or the start of one from the bytes only where the packet before counted more superframes than it held, or none (FFmpeg's decoder).";

    private static string LongMessage(int align, int lead, int count) => count == 1
        ? $"A media object is not a whole number of blocks of {Counts.Number(align)} bytes ({Counts.Number(lead)} bytes before its whole blocks); a decoder cuts blocks from the end of a media object, so it takes those bytes for the rest of a packet with no header, as for a media object shorter than a block."
        : $"{Counts.Number(count)} media objects are not a whole number of blocks of {Counts.Number(align)} bytes (the first has {Counts.Number(lead)} bytes before them); a decoder cuts blocks from the end of a media object, so it takes those bytes for the rest of a packet with no header, as for a media object shorter than a block.";

    // Reads the bits of the bytes given as the data, up to the bit end; beyond it zeros.
    private ref struct BitSource(ReadOnlySpan<byte> data, int end)
    {
        private readonly ReadOnlySpan<byte> _data = data;

        public int Position { get; private set; }

        public uint Read(int count)
        {
            if (count == 0)
            {
                return 0;
            }

            ulong window = 0;
            int first = Position >> 3;
            for (int i = 0; i < 5; i++)
            {
                int index = first + i;
                window = (window << 8) | (uint)(index < _data.Length && index * 8 < end ? _data[index] : 0);
            }

            ulong value = ((window << (Position & 7)) >> (40 - count)) & ((1UL << count) - 1);
            int over = Position + count - end;
            if (over > 0)
            {
                value &= over >= count ? 0 : ~((1UL << over) - 1);
            }

            Position += count;
            return (uint)value;
        }

        public void Skip(int count) => Position += count;

        public void Seek(int position) => Position = position;
    }

    // Reads a superframe from the bits [start, end) of the data. The frames update the pitch state, as they are read, also past the end.
    private VoiceSuperframe ReadSuperframe(ReadOnlySpan<byte> data, int start, int end, bool residual)
    {
        var sf = new VoiceSuperframe { Available = Math.Max(0, end - start), HasResidualLsps = residual, SpillPacket = -1, Samples = 0, Packet = -1 };
        var src = new BitSource(data, end);
        src.Seek(start);
        VoiceRecordWriter? w = Feed?.Writer;
        w?.Clear();

        if (src.Read(1) == 0)
        {
            sf.Needed = src.Position - start;
            sf.Outcome = src.Position > end ? VoiceOutcome.Overrun : VoiceOutcome.Music;
            return sf;
        }

        int samples = VoiceParameters.SuperframeSamples;
        if (src.Read(1) != 0)
        {
            sf.HasSampleCount = true;
            samples = (int)src.Read(12);
            sf.SampleCount = (ushort)samples;
            if (samples > VoiceParameters.SuperframeSamples)
            {
                sf.Needed = src.Position - start;
                sf.Outcome = src.Position > end ? VoiceOutcome.Overrun : VoiceOutcome.SampleCount;
                return sf;
            }
        }

        w?.Add(samples);
        w?.Add(residual ? 1 : 0);
        if (residual)
        {
            ReadStages(ref src, w, independent: true);
            ReadStages(ref src, w, independent: false);
        }

        for (int i = 0; i < VoiceParameters.FramesPerSuperframe; i++)
        {
            VoiceFrame frame = default;
            if (!ReadFrame(ref src, residual, ref frame, w))
            {
                sf.Needed = src.Position - start;
                sf.Outcome = src.Position > end ? VoiceOutcome.Overrun : VoiceOutcome.FrameType;
                return sf;
            }

            switch (i)
            {
                case 0: sf.Frame0 = frame; break;
                case 1: sf.Frame1 = frame; break;
                default: sf.Frame2 = frame; break;
            }

            sf.Frames++;
        }

        if (src.Read(1) != 0)
        {
            int groups = (int)src.Read(4) + 1;
            sf.AdditionalGroups = (byte)groups;
            src.Skip(10 * groups);
        }

        sf.Needed = src.Position - start;
        if (src.Position > end)
        {
            sf.Outcome = VoiceOutcome.Overrun;
            return sf;
        }

        sf.Outcome = VoiceOutcome.Read;
        sf.Samples = (ushort)samples;
        return sf;
    }

    // Reads the stage indexes of a set of LSPs (independent: 4 stages for 10 LSPs, 5 for 16; the residual part: the interpolation index and 3 stages), keeping them for the decoder.
    private void ReadStages(ref BitSource src, VoiceRecordWriter? w, bool independent)
    {
        ReadOnlySpan<int> widths = independent
            ? (_p.LspCount == 16 ? [8, 6, 7, 6, 7] : [8, 6, 5, 5])
            : (_p.LspCount == 16 ? [5, 7, 7, 7] : [5, 7, 6, 6]);
        foreach (int width in widths)
        {
            int value = (int)src.Read(width);
            w?.Add(value);
        }
    }

    // Reads one frame; false where its type code has no type (the position is then after the code).
    private bool ReadFrame(ref BitSource src, bool residual, ref VoiceFrame frame, VoiceRecordWriter? w)
    {
        int frameStart = src.Position;
        if (!residual)
        {
            ReadStages(ref src, w, independent: true);
        }

        int slot;
        int units = 0;
        while (true)
        {
            int unit = (int)src.Read(2);
            if (unit < 3)
            {
                slot = (3 * units) + unit;
                break;
            }

            if (++units == 6)
            {
                slot = 18 + (int)src.Read(2);
                break;
            }
        }

        int type = _p.TypeOfSlot[slot];
        if (type < 0)
        {
            return false;
        }

        w?.Add(type);
        byte[] descriptor = VoiceTables.FrameDescriptors[type];
        int blocks = descriptor[0];
        int adaptive = descriptor[2];
        int fixedKind = descriptor[3];
        int pairs = descriptor[4];
        frame.Type = (byte)type;
        int pitch = _pitch;
        int framePitch = 0;
        int gainHundredths = VoiceFrame.NoGain;
        if (adaptive == 1)
        {
            int field = (int)src.Read(_p.PitchBits);
            framePitch = Math.Min(_p.MinPitch + field, _p.MaxPitch - 1);
            if (_kind == 0 || 20 * Math.Abs(framePitch - pitch) > framePitch + pitch)
            {
                pitch = framePitch;
            }

            frame.Pitch = (ushort)framePitch;
            w?.Add(framePitch);
            w?.Add(pitch);
        }

        if (fixedKind == 0)
        {
            int gain = (int)src.Read(8);
            frame.Parameter = (ushort)gain;
            w?.Add(gain);
            gainHundredths = Decibels(VoiceTables.GainSilence[gain]);
            Array.Clear(_gainErrors);
        }

        if (fixedKind == 2)
        {
            int value = (int)src.Read(6);
            int index = value;
            bool extended = false;
            if (value >= 54)
            {
                extended = true;
                index = 54 + (4 * (value - 54)) + (int)src.Read(2);
            }

            // The first block has pulses at the pitch lag when its first pulse lies in the first half of the frame.
            int first = (framePitch + (((2 * blocks) - 1) * pitch) + blocks) / (2 * blocks);
            int offset = VoiceTables.StartOffsets[index];
            while (offset < 0)
            {
                offset += first;
            }

            bool lag = offset < VoiceParameters.FrameSamples / 2;
            frame.Parameter = (ushort)index;
            frame.Flags = (byte)((extended ? 1 : 0) | (lag ? 2 : 0));
            w?.Add(index);
            int set = (int)src.Read(extended ? 10 : 12);
            int pulse = (int)src.Read(lag ? 5 : 4);
            int sign = (int)src.Read(1);
            int gain0 = (int)src.Read(7);
            gainHundredths = Math.Max(gainHundredths, Hundredths(PredictedGain(gain0, blocks)));
            int set1 = (int)src.Read(12);
            int pulse1 = (int)src.Read(lag ? 3 : 4);
            int sign1 = (int)src.Read(1);
            int gain1 = (int)src.Read(7);
            gainHundredths = Math.Max(gainHundredths, Hundredths(PredictedGain(gain1, blocks)));
            if (w is not null)
            {
                foreach (int v in new[] { set, pulse, sign, gain0, set1, pulse1, sign1, gain1 })
                {
                    w.Add(v);
                }
            }
        }
        else
        {
            int q = 5 - descriptor[1];
            int blockPitch = 0;
            int value = 0;
            for (int n = 0; n < blocks; n++)
            {
                if (adaptive == 2)
                {
                    if (n == 0)
                    {
                        value = (int)src.Read(_p.BlockPitchBits);
                    }
                    else
                    {
                        int limited = Math.Min(Math.Max(value, _p.HalfStep), _p.BlockPitchRange - _p.HalfStep);
                        value = limited - _p.HalfStep + (int)src.Read(_p.BlockDeltaPitchBits);
                    }

                    blockPitch = BlockPitch(value);
                    w?.Add(value);
                }

                if (fixedKind == 1)
                {
                    int start = (int)src.Read(8);
                    int gain = (int)src.Read(6);
                    w?.Add(start);
                    w?.Add(gain);
                    gainHundredths = Math.Max(gainHundredths, Decibels(VoiceTables.GainUniversal[gain]));
                    Array.Clear(_gainErrors);
                }
                else if (fixedKind == 3)
                {
                    for (int m = 0; m < 5; m++)
                    {
                        int sign = (int)src.Read(1);
                        int first = (int)src.Read(q);
                        w?.Add(sign);
                        w?.Add(first);
                        if (m < pairs)
                        {
                            int second = (int)src.Read(q);
                            w?.Add(second);
                        }
                    }

                    int gain = (int)src.Read(7);
                    w?.Add(gain);
                    gainHundredths = Math.Max(gainHundredths, Hundredths(PredictedGain(gain, blocks)));
                }
            }

            if (adaptive == 2)
            {
                pitch = blockPitch;
                frame.Pitch = (ushort)blockPitch;
            }
        }

        _pitch = adaptive == 1 ? framePitch : adaptive == 2 ? pitch : 0;
        _kind = adaptive;
        frame.Gain = (short)gainHundredths;
        frame.Bits = (ushort)Math.Min(src.Position - frameStart, ushort.MaxValue);
        return true;
    }

    private static int Hundredths(double decibels) => (int)Math.Floor((decibels * 100) + 0.5);

    // A gain of the tables in hundredths of a dB; a gain of 0 (the first two of the hardcoded codebook's) has none.
    private static int Decibels(float gain) => gain > 0 ? Hundredths(20 * DetMath.Log10(gain)) : VoiceFrame.NoGain;

    // Lost or unreadable audio: the decoder clears the prediction errors, and so does the walk.
    private void Gap()
    {
        Array.Clear(_gainErrors);
        Feed?.Gap();
    }

    // The fixed codebook gain of a block of blocks per frame in dB, from its index and the prediction errors, which it then takes part in: the decoder's
    // exp(prediction + F) in single precision, as 20 log10 of it without the exponential.
    private double PredictedGain(int index, int blocks)
    {
        float sum = _gainErrors[0] * VoiceTables.GainPredictionWeights[0];
        for (int m = 1; m < 6; m++)
        {
            sum += _gainErrors[m] * VoiceTables.GainPredictionWeights[m];
        }

        float log = (float)((sum - 5.2409161640f) + VoiceTables.GainFixedLog[index]);
        int shift = 8 / blocks;
        for (int m = 5; m >= shift; m--)
        {
            _gainErrors[m] = _gainErrors[m - shift];
        }

        float value = Math.Clamp(VoiceTables.GainFixedLog[index], -2.9957322736f, 1.6094379124f);
        for (int m = 0; m < shift; m++)
        {
            _gainErrors[m] = value;
        }

        return log * 8.685889638065037;
    }

    private int BlockPitch(int value)
    {
        int a0 = _p.MinPitch;
        int a1 = _p.Anchor1;
        int a2 = _p.Anchor2;
        int a3 = _p.MaxPitch - 1;
        int s1 = 4 * (a1 - a0);
        int s2 = 2 * (a2 - a1);
        int s3 = a3 - a2 + 1;
        if (value < s1)
        {
            return a0 + (value / 4);
        }

        value -= s1;
        if (value < s2)
        {
            return a1 + (value / 2);
        }

        value -= s2;
        return value < s3 ? a2 + value : a3;
    }
}
