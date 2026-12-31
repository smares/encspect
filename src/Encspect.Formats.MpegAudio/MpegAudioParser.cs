using System.Globalization;
using System.Runtime.InteropServices;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Extension;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Formats.MpegAudio.PlusV;

namespace Encspect.Formats.MpegAudio;

// MPEG-1, 2 and 2.5 audio, Layers I to III, at frame-header level. A header starts a stream only
// when two more frames of the same stream follow at the positions its length predicts, or when
// its one or two frames end exactly at the end of the data and each holds what its header
// promises (docs/formats/mpeg-audio.md, "Frames and sync"). Once in sync, frames are followed by their lengths and
// never searched inside; anything that is not a frame is a gap.
public sealed partial class MpegAudioParser : IFormatParser, ICodecParser
{
    private const int SniffLimit = 1 << 20;

    // The most chains the sniff judges not credible one offset after the other. Data full of header-like words has one at nearly every
    // offset (262,144 in 1 MiB, minutes of work), where a program file has a few thousand: past this many, the search goes on from
    // where each further one ends.
    private const int MaxRejectedChains = 4096;

    // Free-format frames are found from the next matching header; 640 kbps at 32000 Hz is the
    // largest frame LAME writes, and this leaves room for Layer I.
    private const int MaxFreeFormatLength = 8192;

    // The streams of a file; the frames from the one that would start the next stream on are in no stream.
    public const int MaxStreams = 64;

    // The frames the mp3PRO scan decides are lost reach the decoder as unreadable; set, they are fed as the core's frames, for the cross-check dump that plays the core alone (tests/Encspect.PcmDump).
    public bool FeedsLostFramesAsCore { get; init; }

    // Set, an MP3 Surround stream is decoded as its stereo downmix alone, by the plain decoder, for the same dump.
    public bool DecodesSurroundAsCore { get; init; }

    public string Name => "MPEG Audio";

    public string Id => CodecId;

    // The codec ID of the parser and of its decoder.
    internal const string CodecId = "mpeg-audio";

    // A chain of frames anywhere in the first MiB is class 90, with where it starts and how many of its frames are whole and pass
    // the CRC their header gives (ISO/IEC 11172-3 2.4.1.4; unprotected frames have none). Other data holds headers that chain: a chain
    // further in than the start of the data is class 90 only where it is credible, a protected one with a frame whose CRC holds (an
    // AC-3 frame of 768 bytes holds the bytes of a protected MPEG-2.5 Layer I header of 768 bytes; junk passes a CRC once in 65,536
    // frames), an unprotected one with well-formed frames (HoldsWellFormedFrames). A free-format chain is credible on its own test
    // wherever it starts. Other chains are class 30 (SniffResult.WeakClass): they identify no file, and the host reports them in a
    // finding, so a genuine but damaged stream is still pointed out.
    public SniffResult Sniff(SniffContext context) => FindChain(new BlockReader(context.Reader), context.Reader.Start, context.Reader.End);

    // The first credible chain of the data [from, end) within SniffLimit; without one, the first other chain as class 30.
    private static SniffResult FindChain(BlockReader blocks, long from, long end)
    {
        // Zero bytes before the audio are common padding and cheap to skip.
        long start = ZeroRunEnd(blocks, from, end);
        long limit = Math.Min(end, start + SniffLimit);
        SniffResult? incredible = null;
        int rejected = 0;
        int tableFrames = MaxTableFrames;
        for (long at = from; at < limit; rejected++)
        {
            long position = FindStreamStart(blocks, at, limit, end, out int freeLength);
            if (position < 0)
            {
                break;
            }

            blocks.TryReadUInt32(position, out uint raw);
            var header = new MpegHeader(raw);
            (int frames, int verified, long chainEnd) = CountChain(blocks, position, header, freeLength, end, ref tableFrames);
            bool credible = header.IsFreeFormat
                ? IsCredibleFreeFormat(blocks, position, header, freeLength, end, ref tableFrames)
                : position == start || (header.IsProtected
                    ? verified > 0
                    : HoldsWellFormedFrames(blocks, position, header, frames, FramesNeeded(blocks, header, frames, chainEnd, end), end));
            if (credible)
            {
                return new SniffResult(90, position, frames, verified, End: chainEnd);
            }

            string reason = header.IsFreeFormat ? "free format" : header.IsProtected ? "protected, no CRC holds" : "frames not well-formed";
            incredible ??= new SniffResult(SniffResult.WeakClass, position, frames, verified, reason, chainEnd);
            at = rejected < MaxRejectedChains ? position + 1 : Math.Max(chainEnd, position + 1);
        }

        return incredible ?? SniffResult.None;
    }

    // The whole frames of the chain at position, at most SniffResult.MaxFrames, how many of them hold
    // their CRC, and where the last one ends.
    private static (int Frames, int Verified, long End) CountChain(BlockReader blocks, long position, MpegHeader first, int freeLength, long end, ref int tableFrames)
    {
        int frames = 0;
        int verified = 0;
        int verifiedAsReal = 0;
        bool hasTwoTables = first is { IsFreeFormat: true, Layer: 2 };
        long next = position;
        MpegHeader header = first;
        while (frames < SniffResult.MaxFrames)
        {
            int length = header.FrameLength(freeLength);
            if (next + length > end)
            {
                break;
            }

            frames++;
            if (header.IsProtected)
            {
                verified += FrameCrcHolds(blocks, next, header, length, isReal: false) ? 1 : 0;
                verifiedAsReal += hasTwoTables && FrameCrcHolds(blocks, next, header, length, isReal: true) ? 1 : 0;
            }

            next += length;
            long afterFrame = next;
            next += ZeroBytesBefore(blocks, next, end);
            if (!blocks.TryReadUInt32(next, out uint raw) || new MpegHeader(raw) is not { IsValid: true } following || !following.IsSameStream(first))
            {
                next = afterFrame;
                break;
            }

            header = following;
        }

        // The tables are looked for only where they make a difference: other data holds thousands of chains, and the search reads up to 200 frames of each.
        bool isReal = hasTwoTables && verified != verifiedAsReal
            && UsesRealBitrateTables(blocks, position, freeLength, end, ref tableFrames);
        return (frames, isReal ? verifiedAsReal : verified, next);
    }

    public void Parse(ParseContext context) => Parse(context, null, null, null);

    // stretches: where a container hands the stream over in several pieces, the pieces' file ranges, sorted, apart and inside the reader.
    // map: where the image's bytes lie in the file where that is not the image's own offsets (null where it is).
    // failing: the image's ranges whose bytes come from packets that fail the container's checksum (PacketImage.Failing), sorted and apart.
    private void Parse(ParseContext context, IReadOnlyList<ByteRange>? stretches, ImageMap? map, IReadOnlyList<ByteRange>? failing, List<long>? losses = null,
        bool isContained = false, bool areRecords = false)
    {
        var blocks = new BlockReader(context.Reader) { Stretches = stretches };
        var findings = new FindingCollector(map);
        var build = new BuildContext { Stretches = stretches, Map = map, Failing = failing, Losses = losses, IsContained = isContained, AreRecords = areRecords };
        var stream = new StreamState(blocks, findings, build, new BitReservoir(build.Runs, blocks.Hop), [], [], context.CancellationToken) { Context = context };
        stream.Feed.IsSurroundAsCore = DecodesSurroundAsCore;
        long position = context.Reader.Start;
        if (areRecords)
        {
            AddRateField(stream, context.Root, position, context.Reader.End);
            position = Math.Min(position + 2, context.Reader.End);
        }

        foreach (Node? tag in context.EmbeddedTags.OrderBy(t => t.Offset).Append<Node?>(null))
        {
            long end = tag?.Offset ?? context.Reader.End;
            if (end > position)
            {
                if (areRecords)
                {
                    ParseRecordSegment(stream, context.Root, position, end);
                }
                else
                {
                    ParseSegment(stream, context.Root, position, end);
                }
            }

            position = tag?.End ?? position;
        }

        PairExtension(stream);
        stream.Feed.Settle(stream, build.Frames.Count);
        DecideMultichannel(stream);
        ScanMultilingualStreams(stream);
        stream.Feed.DecodeDeferred(stream);
        CheckMusicCrcs(stream);
        CheckLameSettings(stream);

        // Before the ancillary scan, which names each stream and says what it is decoded to: where the mp3HD data do not belong to the first stream, it is decoded as MP3,
        // as MP3 Surround where its first frames say so.
        ReadMp3Hd(stream, context);
        if (stream.Mp3Hd is null)
        {
            stream.Feed.DecideSurroundBehindMp3Hd(stream);
        }

        foreach (RegionState region in stream.Regions)
        {
            ScanAncillary(stream, region);
            region.Encoder = WeighClaims(stream, region, DetectEncoder(stream, region), ClaimRoles.Encoders(context.EncoderClaims));
            region.Writer = DetectWriter(stream, region, context.EncoderClaims);
            ClaimRoles.CompleteVersion(region.Encoder, context.EncoderClaims);
        }

        AddStatistics(stream);
        if (stream.Mp3Hd is { } restored)
        {
            AddLosslessStatistics(stream, restored.FirstFrame, restored);
        }

        DecodeMp3Hd(stream);
        stream.Feed.DecodeCandidates(stream, FeedsLostFramesAsCore);
        if (map is not null)
        {
            foreach (RegionState region in stream.Regions)
            {
                region.Placed = [.. RegionNodes(region).Select(n => map.PlacedOf(n) is { } done && done != n ? done : map.PlaceRecorded(n))];
            }
        }

        AddStreams(stream, context);

        // The region nodes' factories hold their RegionState; the scan holds the block reader, and
        // with it the input, which the report must not keep alive.
        foreach (RegionState region in stream.Regions)
        {
            region.Ancillary = null;
        }

        findings.Flush(context, map);
    }

    // MPEG audio that a container holds as one payload (WAV's WAVE_FORMAT_MPEGLAYER3, MP4's object
    // type 0x6B) is parsed as the same bytes in a file would be, under the container's node.
    public void Parse(CodecContext context)
    {
        if (context.Payload is { } payload)
        {
            ParseInner(context, payload, null, null, null);
            return;
        }

        // Packets: laid out at their file offsets, with the container's own bytes between them skipped (PacketImage), and read from the container's reader.
        if (context.Configuration?.Source is not { } source)
        {
            context.AddFinding(Severity.Warning, "mpeg-audio.packets-not-analyzed", "MPEG audio handed over as packets is not analyzed: the container gives no way to read them again.", context.Parent);
            return;
        }

        var image = new PacketImage(source, context.Configuration.IsWordSwapped);
        int index = 0;
        foreach (MappedBytes packet in context.Packets ?? [])
        {
            if (index++ % 4096 == 0)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
            }

            image.Add(packet);
        }

        if (image.Skipped > 0)
        {
            long skipped = image.Skipped;
            string why = image.Problem!;
            context.AddFinding(Severity.Warning, "mpeg-audio.packets-not-analyzed",
                $"{Counts.Of(skipped, "packet", "packets")} of MPEG audio {Counts.Agree(skipped, "is", "are")} not analyzed: {why}.", context.Parent);
        }

        if (image.First >= 0)
        {
            var reader = new ByteReader(image, context.CancellationToken);
            int streams = ParseInner(context, reader.Slice(image.First, image.Last - image.First), image.Stretches.Count > 1 ? image.Stretches : null, image.Map.IsIdentity ? null : image.Map, image.Failing.Count > 0 ? image.Failing : null, image.Losses);
            if (streams == 0)
            {
                context.AddFinding(Severity.Warning, "mpeg-audio.packets-no-frame",
                    $"The container hands over {Counts.Of(image.Last - image.First, "byte", "bytes")} of MPEG audio in packets, but no frame header with a chain of frames after it is found in them.", context.Parent);
            }
        }
    }

    private int ParseInner(CodecContext context, ByteReader payload, IReadOnlyList<ByteRange>? stretches, ImageMap? map, IReadOnlyList<ByteRange>? failing, List<long>? losses = null)
    {
        var inner = new ParseContext(payload, context.Parent, encoderClaims: context.EncoderClaims, decodingOwner: context);
        try
        {
            Parse(inner, stretches, map, failing, losses, isContained: true);
        }
        finally
        {
            foreach (Finding finding in inner.Findings)
            {
                context.AddFinding(finding.Severity, finding.Code, finding.Message, finding.Node, finding.Count);
            }

            foreach (StreamInfo info in inner.Streams)
            {
                context.AddStream(info);
            }
        }

        return inner.Streams.Count;
    }

    // Built in a method of its own so that the node's factory captures these arguments and not the
    // locals of ParseSegment, whose block reader would stay alive with the report, and with it the input.
    private static Node RegionNode(long start, long length, RegionState regionState, BuildContext build, IReadOnlyList<ByteRange>? ranges) =>
        new("MPEG Audio", start, length, null, () => BuildRegion(regionState, build))
        {
            Ranges = ranges,
            Kind = NodeKind.Stream,
            Description = Explain.Region,
            Topic = Topics.FrameSync,
        };

    // The node of a region of audio from start to end, with the state its frames are read into.
    private static RegionState AddRegion(StreamState state, Node root, long start, long end)
    {
        BuildContext build = state.Build;
        var regionState = new RegionState(build.Frames.Count);
        state.Regions.Add(regionState);
        Node region;
        if (build.Map is { } map)
        {
            // The region as the file has it; its children are placed as they are built.
            List<ByteRange> extent = map.ToFile(start, end);
            long first = extent.Count > 0 ? extent[0].Offset : map.FileOf(start);
            region = root.Add(RegionNode(first, extent.Count > 0 ? extent[^1].End - first : 0, regionState, build, null));
        }
        else
        {
            region = root.Add(RegionNode(start, end - start, regionState, build, RangesIn(state.Blocks, start, end)));
        }

        regionState.Node = region;
        regionState.Stretches = state.Blocks.Stretches;
        regionState.Map = build.Map;
        return regionState;
    }

    private static void ParseSegment(StreamState state, Node root, long start, long end)
    {
        (BlockReader blocks, FindingCollector findings) = (state.Blocks, state.Findings);
        BuildContext build = state.Build;
        RegionState regionState = AddRegion(state, root, start, end);
        Node region = regionState.Node!;
        int frames = 0;
        long position = start;
        MpegHeader? stream = null;
        // The last audio frame's header since sync was found: a VBR header frame's channel mode
        // describes no audio (ffmpeg writes its Info frame as stereo before joint stereo audio).
        MpegHeader? audio = null;
        int freeLength = 0;
        // The type of the VBR header frame that the stream starts with while no audio frame follows it yet.
        string? headerFrameType = null;
        // Where the audio chain begins after a header frame accepted without one: what lies before it is junk, whatever it starts with.
        long junkEnd = -1;
        long headerStart = -1;
        int junkFreeLength = 0;

        // A stream change found where sync returns after a gap is reported on the frame there,
        // once its length is known.
        (MpegHeader From, MpegHeader To, int FreeLength)? resynced = null;

        // Whether the entry before position is a frame, which zero bytes may follow without breaking the chain.
        bool followsFrame = false;

        // Frames of an odd channel mode still to leave out (OddModeRun).
        int oddMode = 0;

        while (position < end)
        {
            state.CheckCancellation(frames);
            long at = position;
            if (followsFrame && stream is { } running && junkEnd <= at && ZeroBytesBefore(blocks, at, end) is var zeros and > 0
                && (blocks.TryReadUInt32(at + zeros, out uint afterZeros) && new MpegHeader(afterZeros) is { IsValid: true } afterHeader)
                && afterHeader.IsSameStream(running))
            {
                AddZeroBytes(at, at + zeros);
                position = at + zeros;
                followsFrame = false;
                continue;
            }

            followsFrame = false;
            if (stream is { } current && (junkEnd <= at || at == headerStart) && at + 4 <= end && blocks.TryReadUInt32(at, out uint raw) && new MpegHeader(raw) is { IsValid: true } header)
            {
                if (header.IsSameStream(current))
                {
                    // A header is only taken as a frame while a frame follows it. Otherwise a
                    // free-format stream may have changed its frame length, or a stream that starts
                    // inside the frame cuts it short, where it was cut or its header is damaged.
                    long frameEnd = at + header.FrameLength(freeLength);
                    long frameLimit = end;
                    int? previous = null;
                    // A frame whose end no header follows is in doubt, with what reads its bytes: a CRC-16 covers neither the samples nor the main data
                    // (ISO/IEC 11172-3 2.4.3.1). The region ends before a tag it recognizes, so a frame before one, or before the end of the file, stays.
                    bool hasDoubtfulEnd = false;
                    if (blocks.Hop(frameEnd) < end && !IsTrailingPadding(blocks, blocks.Hop(frameEnd), end) && !StartsFrame(blocks, blocks.Hop(frameEnd), header, end))
                    {
                        hasDoubtfulEnd = true;
                        if (header.IsFreeFormat && FindStreamStart(blocks, at, at + 1, end, out int changed) == at && changed != freeLength && !IsLostFreeFrame(blocks, at, header, freeLength, changed, end))
                        {
                            previous = freeLength;
                            freeLength = changed;
                            hasDoubtfulEnd = false;
                        }
                        // A frame cannot end inside its own header or CRC.
                        else if (FindStreamStart(blocks, at + 4 + (header.IsProtected ? 2 : 0), frameEnd, end, out _) is var cut and >= 0)
                        {
                            frameLimit = cut;
                        }
                    }
                    else if ((audio ?? HeaderAt(blocks, blocks.Hop(frameEnd), header, end)) is { } was && SwallowedFrame(blocks, at, header, was, end) is var swallowed and >= 0)
                    {
                        (frameLimit, hasDoubtfulEnd) = (swallowed, true);
                    }

                    // A frame does not reach past its stretch: the container's bytes after it are not its own.
                    frameLimit = Math.Min(frameLimit, blocks.StretchEnd(at));

                    // The node AddFrame's entry will have, so findings keep the order they are found in; built only for a finding.
                    Node? node = null;
                    if (resynced is { } change)
                    {
                        node = new Node("Frame", at, Math.Min(header.FrameLength(freeLength), frameLimit - at), header.Summary) { Kind = NodeKind.Frame };
                        StreamChanged(change.From, change.To, node);
                        FreeFormat(change.To, change.FreeLength);
                        resynced = null;
                    }

                    if (previous is { } from)
                    {
                        int to = freeLength;
                        node ??= new Node("Frame", at, Math.Min(header.FrameLength(freeLength), frameLimit - at), header.Summary) { Kind = NodeKind.Frame };
                        findings.Add(Severity.Warning, "mpeg-audio.free-format-length-changed", node, count =>
                            $"The free-format frame length changes {Times(count)}, first from {Counts.Number(from)} to {Counts.Number(to)} bytes plus padding at {findings.At(at)}; ISO/IEC 11172-3 requires a fixed bitrate.");
                    }

                    bool isInDoubt = hasDoubtfulEnd;
                    // Without a CRC-16 a damaged channel mode shows only in that it is not the neighbors'.
                    if (!header.IsProtected)
                    {
                        if (oddMode == 0 && audio is { } earlier && earlier.IsMono != header.IsMono)
                        {
                            oddMode = OddModeRun(blocks, at, header, earlier.IsMono, end, (p, of) => blocks.Hop(p + of.FrameLength(freeLength)));
                        }

                        if (oddMode > 0)
                        {
                            oddMode--;
                            isInDoubt = true;
                        }
                    }

                    Entry frame = AddFrame(state, regionState, at, frameLimit, header, freeLength, frameLimit < Math.Min(end, frameEnd), isInDoubt: isInDoubt);
                    if (frames == 0 && frame.IsVbrHeader)
                    {
                        headerFrameType = VbrHeader.TryRead(blocks.Read(at, (int)frame.Length), header)?.Type;
                    }

                    if (!frame.IsVbrHeader)
                    {
                        if (audio is { } last && header.ChannelModeBits != last.ChannelModeBits)
                        {
                            AddChannelModeChanged(findings, last, header, FindingNode(frame), at);
                        }

                        audio = header;
                    }

                    position = blocks.Hop(frame.End);
                    stream = header;
                    frames++;
                    followsFrame = true;
                    continue;
                }

                if (FindStreamStart(blocks, at, at + 1, end, out int newFreeLength) == at)
                {
                    freeLength = newFreeLength;
                    stream = header;
                    long outerEnd = at + header.FrameLength(freeLength);
                    long swallowed = HeaderAt(blocks, blocks.Hop(outerEnd), header, end) is { } after ? SwallowedFrame(blocks, at, header, after, end) : -1;
                    long limit = Math.Min(swallowed >= 0 ? swallowed : end, blocks.StretchEnd(at));
                    Entry frame = AddFrame(state, regionState, at, limit, header, freeLength, limit < Math.Min(end, outerEnd), isInDoubt: swallowed >= 0);
                    audio = frame.IsVbrHeader ? null : header;
                    StreamChanged(current, header, FindingNode(frame));
                    FreeFormat(header, freeLength);
                    position = blocks.Hop(frame.End);
                    frames++;
                    followsFrame = true;
                    continue;
                }
            }

            long next = FindStreamStart(blocks, stream is null ? position : position + 1, end, end, out int foundFreeLength);
            if (stream is null && frames == 0 && next >= 0 && !build.IsContained)
            {
                next = SkipFalseChains(blocks, position, next, end, ref foundFreeLength);
            }

            if (stream is null && frames == 0 && next > position && LeadingHeaderFrame(blocks, ZeroRunEnd(blocks, position, next), next, end) is { } headerAt)
            {
                (junkEnd, junkFreeLength, headerStart) = (next, foundFreeLength, headerAt);
                next = headerAt;
                foundFreeLength = 0;
            }
            else if (junkEnd > position)
            {
                next = junkEnd;
                foundFreeLength = junkFreeLength;
            }

            long gapEnd = next < 0 ? end : next;
            if (gapEnd > position)
            {
                AddGap(state, position, gapEnd, end, frames == 0, next < 0 && frames > 0, frames == 1 ? headerFrameType : null);
            }

            if (next < 0)
            {
                break;
            }

            position = next;
            blocks.TryReadUInt32(position, out uint first);
            var found = new MpegHeader(first);
            if (stream is { IsFreeFormat: true } lost && found.IsSameStream(lost) && foundFreeLength != freeLength && IsLostFreeFrame(blocks, position, found, freeLength, foundFreeLength, end))
            {
                foundFreeLength = freeLength;
            }

            resynced = stream is { } before && !found.IsSameStream(before) ? (before, found, foundFreeLength) : null;
            stream = found;
            audio = null;
            freeLength = foundFreeLength;
            if (resynced is null)
            {
                FreeFormat(found, foundFreeLength);
            }
        }

        region.Value = NodeValue.Integer(frames, "frames", "frame");
        regionState.End = build.Frames.Count;

        void StreamChanged(MpegHeader from, MpegHeader to, Node node) => AddStreamChanged(state, from, to, node);

        void FreeFormat(MpegHeader header, int length)
        {
            if (header.IsFreeFormat)
            {
                findings.Add(Severity.Info, "mpeg-audio.free-format", null, _ => $"The stream is free format: frames of {Counts.Of(length, "byte", "bytes")} plus padding.");
            }
        }

        // Zero bytes between two frames of a chain are no loss of sync: the stream goes on, the bit reservoir with it.
        void AddZeroBytes(long from, long to)
        {
            var run = Entry.ZeroBytes(from, to - from);
            build.Frames.Add(run);
            state.Reservoir.NoteZeroBytes(run.Length);
            findings.Add(Severity.Warning, "mpeg-audio.zero-bytes-between-frames", GapNode(run, state.Build.Stretches), count =>
                $"Zero bytes lie between frames in {Counts.Of(count, "place", "places")}, the first at {findings.At(from)}; they are not audio, and the frames on both sides read as one stream.");
        }
    }

    private static void AddChannelModeChanged(FindingCollector findings, MpegHeader from, MpegHeader to, Node node, long at) =>
        findings.Add(Severity.Info, "mpeg-audio.channel-mode-changed", node, count =>
            $"The channel mode changes {Times(count)}, first from {from.ChannelMode} to {to.ChannelMode} at {findings.At(at)}.");

    private static void AddStreamChanged(StreamState state, MpegHeader from, MpegHeader to, Node node)
    {
        FindingCollector findings = state.Findings;
        findings.Add(Severity.Info, "mpeg-audio.stream-changed", node, count =>
            count == 1
                ? $"The stream changes from {from.StreamName} to {to.StreamName} at {findings.At(node.Offset)}."
                : $"The stream changes {Counts.Number(count)} times, first from {from.StreamName} to {to.StreamName} at {findings.At(node.Offset)}.");
    }

    // Records bytes that are no frame, from gapStart to gapEnd of the region that ends at end.
    private static void AddGap(StreamState state, long gapStart, long gapEnd, long end, bool leading, bool trailing, string? afterHeaderFrame, int lostRecordBytes = 0)
    {
        (BlockReader blocks, FindingCollector findings, BuildContext build) = (state.Blocks, state.Findings, state.Build);
        var gap = Entry.Gap(gapStart, gapEnd - gapStart);
        build.Frames.Add(gap);
        state.Feed.PendingGap = true;
        state.Reservoir.NoteJunk(gap.Length);
        long length = gap.Length;
        if (lostRecordBytes > 0)
        {
            string what = length == lostRecordBytes ? "record"
                : length % lostRecordBytes == 0 ? $"{Counts.Number(length / lostRecordBytes)} records"
                : Counts.Of(length, "byte", "bytes");
            findings.AddNow(Severity.Warning, "dcc-studio.records-lost", $"No frame can be read in the first {what} of the file: {(length == lostRecordBytes ? "its" : "their")} audio is lost.", GapNode(gap, state.Build.Stretches));
        }
        else if (leading && !trailing && gapEnd < end)
        {
            string what = ZeroRunEnd(blocks, gapStart, gapEnd) == gapEnd ? " (all zero bytes)" : string.Empty;
            findings.AddNow(Severity.Warning, "mpeg-audio.leading-junk", $"{Counts.Of(length, "byte", "bytes")} before the first frame {Counts.Agree(length, "is", "are")} not audio{what}.", GapNode(gap, state.Build.Stretches));
        }
        else if (leading)
        {
            return;
        }
        else if (afterHeaderFrame is not null && !trailing)
        {
            findings.AddNow(Severity.Warning, "mpeg-audio.junk-after-vbr-header-frame", $"{Counts.Of(length, "byte", "bytes")} after the {afterHeaderFrame} header frame, before the next frame at {findings.At(gapEnd)}, {Counts.Agree(length, "is", "are")} not audio.", GapNode(gap, state.Build.Stretches));
        }
        else if (trailing)
        {
            findings.AddNow(Severity.Warning, "mpeg-audio.trailing-data", $"{Counts.Of(length, "byte", "bytes")} after the last frame at {findings.At(gapStart)} {Counts.Agree(length, "is", "are")} not a frame.", GapNode(gap, state.Build.Stretches));
        }
        else
        {
            findings.AddNow(Severity.Warning, "mpeg-audio.sync-lost", $"Sync is lost for {Counts.Of(length, "byte", "bytes")} at {findings.At(gapStart)}.", GapNode(gap, state.Build.Stretches));
        }
    }

    // Records the frame at position, with the bytes its nodes are built from, and reports its
    // problems. Its nodes are built from the record when the report is read.
    // A cut frame ends where the next frame starts, before the length its header gives.
    private static Entry AddFrame(StreamState state, RegionState region, long position, long end, MpegHeader header, int freeLength, bool isCut = false, bool isDamaged = false, bool isInDoubt = false)
    {
        (BlockReader blocks, FindingCollector findings, BuildContext build) = (state.Blocks, state.Findings, state.Build);
        int index = build.Frames.Count;
        if (build.FollowsLoss(position))
        {
            // The container left out what came before this frame: a decoder has neither its state nor its main data.
            state.Feed.PendingGap = true;
            state.Reservoir.NoteLoss();
        }
        int length = build.AreRecords ? FrameBytes(header) : header.FrameLength(freeLength);
        if (state.UsesRealBitrateTables(header, position, freeLength, end))
        {
            header = header.WithFrameLength(length);
        }

        long available = Math.Min(length, end - position);
        bool isComplete = available == length && !isDamaged;
        int stored = -1;
        int computed = -1;
        int runsBefore = build.Runs.Count;

        if (header.IsProtected && available >= 6)
        {
            byte[] crcBytes = blocks.Read(position + 4, 2);
            stored = (crcBytes[0] << 8) | crcBytes[1];
            int coverage = header.CrcCoverage;
            if (coverage >= 0 && 6 + coverage <= available)
            {
                byte[] headerTail = blocks.Read(position + 2, 2);
                byte[] covered = blocks.Read(position + 6, coverage);
                computed = Crc16.Compute(covered, Crc16.Compute(headerTail));
            }
        }

        // Where Layer I and II audio data ends, in bits from the frame's start, for the statistics.
        int audioEnd = -1;
        Layer2Record? layer2 = header.Layer == 2 ? ReadLayer2(blocks, position, available, length, header, ref computed, findings, out audioEnd) : null;
        bool hasEmptyAllocation15 = false;
        byte[]? layer1 = header.Layer == 1 ? ReadLayer1(blocks, position, available, length, header, findings, out audioEnd, out hasEmptyAllocation15) : null;
        byte[]? vbrFrame = HasVbrMagic(blocks, position, available, header) ? blocks.Read(position, (int)available) : null;
        VbrHeader? vbr = vbrFrame is null ? null : VbrHeader.TryRead(vbrFrame, header);

        var frame = new Entry(position, available, header.Raw) { Crc = stored, ComputedCrc = computed, IsTruncated = available < length || isDamaged, IsInDoubt = isInDoubt, FreeKbps = (ushort)header.FreeKbps, RunsBefore = runsBefore };
        MainDataPlacement? placement = null;
        Layer3SideInfo? audioSideInfo = null;
        long sideInfoOffset = position + 4 + (header.IsProtected ? 2 : 0);
        if (vbr is null && header.Layer == 3 && sideInfoOffset + Layer3SideInfo.Size(header) <= position + available)
        {
            byte[] sideInfo = blocks.Read(sideInfoOffset, Layer3SideInfo.Size(header));
            var info = Layer3SideInfo.Read(sideInfo, header);
            CheckSideInfo(info, position, sideInfoOffset, length, findings);
            long dataOffset = sideInfoOffset + sideInfo.Length;
            placement = state.Reservoir.Add(header, index, position, position + available, dataOffset,
                (int)(position + available - dataOffset), info.MainDataBegin.Value, info.MainDataLength, available < length,
                lostBytes: (int)(length - available), minimumFrameBytes: header.IsFreeFormat ? length : new MpegHeader((header.Raw & ~0xF000u) | 0x1000u).FrameLength());
            if (placement.Value.Problem == MainDataProblem.AcrossGap)
            {
                build.AcrossGap.Add(position);
            }

            frame = frame with
            {
                Data = build.Store.Add(sideInfo),
                DataKind = FrameData.SideInfo,
                DataLength = sideInfo.Length,
                MainDataBegin = info.MainDataBegin.Value,
                MainDataLength = info.MainDataLength,
                Earlier = placement.Value.Earlier,
                ReservoirFill = (int)Math.Min(placement.Value.Reservoir, (1 << info.MainDataBegin.Length) - 1),
                HasMainData = placement.Value is { Problem: MainDataProblem.None or MainDataProblem.AcrossGap, Overflows: false, IsLost: false },
                HasMainDataInHeaderFrame = placement.Value is { Problem: MainDataProblem.InHeaderFrame, Overflows: false, IsLost: false },
            };
            if (isComplete)
            {
                region.Traits.Add(info, position, position + available);
                audioSideInfo = info;
            }
        }
        else if (vbr is not null && sideInfoOffset + Layer3SideInfo.Size(header) <= position + available)
        {
            long dataOffset = sideInfoOffset + Layer3SideInfo.Size(header);
            state.Reservoir.Add(header, index, position, position + available, dataOffset, (int)(position + available - dataOffset), 0, 0, available < length,
                isHeaderFrame: true);
        }
        else
        {
            state.Reservoir.Reset();
        }

        if (vbr is not null)
        {
            frame = frame with { Data = build.Store.Add(vbrFrame), DataKind = FrameData.VbrHeader, DataLength = vbrFrame!.Length };
        }
        else if (layer2 is not null)
        {
            frame = frame with
            {
                Data = build.Store.Add(layer2.Audio, layer2.Multichannel),
                DataKind = FrameData.Layer2,
                DataLength = layer2.Audio.Length,
                MultichannelLength = layer2.Multichannel?.Length ?? 0,
                IsMultichannelCandidate = layer2.Multichannel is not null,
                HasMultichannelUndefinedScalefactor = layer2.HasMultichannelUndefinedScalefactor,
            };
            if (isComplete)
            {
                region.Layer2Frames++;
                region.UndefinedScalefactor ??= layer2.UndefinedScalefactor;
            }
        }
        else if (layer1 is not null)
        {
            frame = frame with { Data = build.Store.Add(layer1), DataKind = hasEmptyAllocation15 ? FrameData.Layer1EmptyAllocation15 : FrameData.Layer1, DataLength = layer1.Length };
        }

        // The streams are the runs AddStreams makes of the frames: a frame starts one where it is not of the stream the frame before it is.
        DecodeFeed feed = state.Feed;
        if (feed.Previous is not { } previousHeader || !header.IsSameStream(previousHeader))
        {
            feed.StartStream(state, index, region.Node, header, vbr is not null);
        }

        feed.Previous = header;
        frame = frame with { RunsAfter = build.Runs.Count };
        if (vbr is null && !feed.IsLimited)
        {
            (int codedLines, int overruns, int intensityLine, bool isUnreadable) = feed.Feed(state, index, position, available, length, isComplete, header, placement, runsBefore, build.DoubtOfMainData(runsBefore, build.Runs.Count, position, frame.FailsCrc || build.FailsContainerCheck(position, available), isInDoubt));
            if (codedLines >= 0)
            {
                frame = frame with { CodedLines = codedLines, IntensityLine = intensityLine };
            }

            if (isUnreadable)
            {
                frame = frame with { IsUnreadable = true, IsInDoubt = true };
            }

            if (overruns > 0)
            {
                long at = position;
                findings.Add(Severity.Warning, "mpeg-audio.huffman-overrun", FindingNode(frame), count =>
                    $"{Frames(count, "has", "have")} Huffman-coded values that run past the part2_3_length of their granule, the first at {findings.At(at)}.");
            }
        }

        if (vbr is null && isComplete && audioSideInfo is not null && !header.IsMpeg1 && HasUndecidedRegionBoundary(audioSideInfo))
        {
            long at = position;
            findings.Add(Severity.Info, "mpeg-audio.mixed-block-region-boundary", FindingNode(frame), count =>
                $"{Frames(count, "has", "have")} a mixed block of MPEG-2 or MPEG-2.5 whose two Huffman regions use different tables, where decoders place the start of region 1 at different lines (from 36 to 108, by decoder and sampling frequency), the first at {findings.At(at)}.");
        }

        build.Frames.Add(frame);
        bool midStream = state.FrameCount > 0;
        state.FrameCount++;
        if (vbr is null && isComplete)
        {
            region.AddAudio(frame);
            region.Tally.Add(header, length, audioSideInfo, audioEnd);
        }

        if (vbr is not null)
        {
            ReportVbrHeader(state, index, frame, vbr, midStream);
        }

        if (placement is { } placed && (placed.Problem != MainDataProblem.None || placed.Overflows))
        {
            ReportPlacement(placed, FindingNode(frame), findings);
        }

        if (header.EmphasisBits == 2)
        {
            findings.Add(Severity.Warning, "mpeg-audio.emphasis-reserved", HeaderField(position, "Emphasis"), count =>
                $"{Frames(count, "uses", "use")} the reserved emphasis value, the first at {findings.At(position)}.");
        }

        // MPEG 2.5 is Fraunhofer's extension of Layer III; mpg123, libmad and ffmpeg decode the
        // other layers at its rates all the same.
        if (header.VersionBits == 0 && header.Layer != 3)
        {
            findings.Add(Severity.Warning, "mpeg-audio.mpeg25-layer", FindingNode(frame), count =>
                $"{Frames(count, "is", "are")} MPEG-2.5 Layer {header.LayerName}, which no standard defines: MPEG 2.5 extends only Layer III. The first at {findings.At(position)}.");
        }

        if (!header.IsLayer2BitrateModeAllowed)
        {
            findings.Add(Severity.Warning, "mpeg-audio.bitrate-mode-not-allowed", FindingNode(frame), count =>
                $"{Frames(count, "combines", "combine")} Layer II at {Counts.Number(header.Bitrate)} kbps with {header.ChannelMode}, which ISO/IEC 11172-3 does not allow, the first at {findings.At(position)}.");
        }

        if (stored >= 0)
        {
            if (computed >= 0 && computed != stored)
            {
                findings.Add(Severity.Warning, "mpeg-audio.crc-mismatch", CrcNode(position, stored), count =>
                    $"{Frames(count, "fails", "fail")} the CRC check, the first at {findings.At(position)}.");
            }
        }

        if (available < length && isCut)
        {
            findings.Add(Severity.Warning, "mpeg-audio.frame-cut", FindingNode(frame), count =>
                $"{Frames(count, "ends", "end")} where the next frame starts, before the length {(count == 1 ? "its" : "their")} header gives: the frame was cut or its header is damaged. The first at {findings.At(position)} has {Counts.Number(available)} of its {Counts.Number(length)} bytes.");
        }
        else if (available < length)
        {
            findings.AddNow(Severity.Warning, "mpeg-audio.frame-truncated", $"The last frame at {findings.At(position)} has {Counts.Number(available)} of its {Counts.Of(length, "byte", "bytes")}.", FindingNode(frame));
        }

        return frame;
    }

    // The pieces of the stretches that lie in [start, end), by a loop (a long list of stretches must not go through a pooled array).
    private static List<ByteRange> Pieces(IReadOnlyList<ByteRange> stretches, long start, long end)
    {
        var pieces = new List<ByteRange>();
        for (int i = BlockReader.FirstEndingAfter(stretches, start); i < stretches.Count && stretches[i].Offset < end; i++)
        {
            ByteRange r = stretches[i];
            pieces.Add(new ByteRange(Math.Max(r.Offset, start), Math.Min(r.End, end) - Math.Max(r.Offset, start)));
        }

        return pieces;
    }

    // Gives a node of the region's own figures (its statistics, its encoder) and the nodes under it the ranges of the stretches they span, so that none lies in a gap between them.
    private static void Spread(Node node, IReadOnlyList<ByteRange> stretches)
    {
        if (node.Ranges is null)
        {
            List<ByteRange> inside = Pieces(stretches, node.Offset, node.End);
            if (inside.Count <= 1)
            {
                // The node lies in one stretch, and so does everything under it.
                return;
            }

            node.Ranges = inside;
        }

        foreach (Node child in node.Children)
        {
            Spread(child, stretches);
        }
    }

    // The stretches that lie in [start, end) as the ranges of a node that spans them, or null where they are one run.
    private static IReadOnlyList<ByteRange>? RangesIn(BlockReader blocks, long start, long end) => Clip(blocks.Stretches, start, end);

    private static IReadOnlyList<ByteRange>? Clip(IReadOnlyList<ByteRange>? stretches, long start, long end)
    {
        if (stretches is null)
        {
            return null;
        }

        List<ByteRange> inside = Pieces(stretches, start, end);
        return inside.Count > 1 ? inside : null;
    }

    // The region's own nodes before its frames: its encoder, writer, ancillary figures and statistics.
    private static List<Node> RegionNodes(RegionState region)
    {
        var nodes = new List<Node>();
        if (region.Encoder is { } encoder)
        {
            nodes.Add(encoder);
        }

        if (region.Writer is { } writer)
        {
            nodes.Add(writer);
        }

        if (region.Enhancement is { } enhancement)
        {
            nodes.Add(enhancement);
        }

        if (region.Ofl is { } ofl)
        {
            nodes.Add(ofl);
        }

        nodes.AddRange(region.MoreAncillary);
        nodes.AddRange(region.Multilingual);
        if (region.Statistics is { } statistics)
        {
            nodes.Add(statistics);
        }

        return nodes;
    }

    private static IReadOnlyList<Node> BuildRegion(RegionState region, BuildContext build)
    {
        List<Node> nodes = RegionNodes(region);
        if (region.Map is { } map)
        {
            // Placed once when the stream's series were anchored, so that they point to the nodes of the tree.
            nodes = region.Placed ?? [.. nodes.Select(map.Place)];
        }
        else if (region.Stretches is { } stretches)
        {
            foreach (Node node in nodes)
            {
                Spread(node, stretches);
            }
        }

        int first = region.First;
        return new BlockedChildren(nodes, (region.End ?? build.Frames.Count) - first, (start, length) => RegionBlock(build, first, start, length));
    }

    // A gap that a container's bytes interrupt (junk at the end of one stretch and the start of the next) covers the stretches' pieces of it only.
    private static Node GapNode(in Entry gap, IReadOnlyList<ByteRange>? stretches)
    {
        long start = gap.Offset;
        long end = gap.Offset + gap.Length;
        IReadOnlyList<ByteRange>? ranges = null;
        if (stretches is not null)
        {
            List<ByteRange> pieces = Pieces(stretches, start, end);
            if (pieces.Count > 0)
            {
                start = pieces[0].Offset;
                end = pieces[^1].End;
                ranges = pieces.Count > 1 ? pieces : null;
            }
        }

        if (gap.IsFilling)
        {
            return new("Record Filling", start, end - start, Bytes(gap.Length)) { Description = Explain.RecordFilling, Topic = Topics.DccStudio };
        }

        return gap.IsZeroBytes
            ? new("Zero Bytes", start, end - start, Bytes(gap.Length)) { Ranges = ranges, Description = Explain.ZeroBytes, Topic = Topics.ZeroBytesBetweenFrames }
            : new("Gap", start, end - start, Bytes(gap.Length)) { Ranges = ranges, Description = Explain.Gap, Topic = Topics.FrameSync };
    }

    private static Node FrameNode(int index, BuildContext build, NodeValue summary)
    {
        ref readonly Entry frame = ref build.Frames[index];
        return new("Frame", frame.Offset, frame.Length, summary, () => BuildFrame(index, build))
        {
            Kind = NodeKind.Frame,
            Description = Explain.Frame,
            Topic = Topics.GranulesAndFrames,
        };
    }

    // The frame's node for a finding: equal to the one in the tree, without its children.
    private static Node FindingNode(in Entry frame) =>
        new("Frame", frame.Offset, frame.Length, frame.Parsed.Summary) { Kind = NodeKind.Frame };

    // ISO/IEC 11172-3 2.4.2.3: the description of the header's emphasis field.
    private static string EmphasisText(MpegHeader header) => header.EmphasisBits switch
    {
        0 => Explain.EmphasisNone,
        1 => Explain.Emphasis5015,
        2 => Explain.EmphasisReserved,
        _ => Explain.EmphasisJ17,
    };

    // ISO/IEC 11172-3 2.4.1.3, with the syncword cut to 11 bits for MPEG 2.5's two version bits.
    private static Node HeaderField(long position, string name, NodeValue? value = null, string? description = null, string? topic = null)
    {
        (int start, int end) = name switch
        {
            "Version" => (11, 13),
            "Layer" => (13, 15),
            "IsProtected" => (15, 16),
            "Bitrate" => (16, 20),
            "Sample Rate" => (20, 22),
            "HasPadding" => (22, 23),
            "IsPrivate" => (23, 24),
            "Channel Mode" => (24, 26),
            "Mode Extension" => (26, 28),
            "IsCopyrighted" => (28, 29),
            "IsOriginal" => (29, 30),
            "Emphasis" => (30, 32),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a header field."),
        };
        return Node.FromBits(name, position, start, end, value, description: description, topic: topic);
    }

    private static Node CrcNode(long position, int crc) => new("CRC", position + 4, 2, NodeValue.Hex(crc, 4)) { Description = Explain.Crc, Topic = Topics.Crc };

    private static NodeValue Bytes(long count) => NodeValue.Integer(count, "bytes");

    private static List<Node> BuildFrame(int index, BuildContext build)
    {
        Entry frame = build.Frames[index];
        var header = frame.Parsed;
        long position = frame.Offset;
        var children = new List<Node>();

        Node fields = new("Header", position, 4) { Description = Explain.Header, Topic = Topics.FrameHeader };
        children.Add(fields);
        fields.Add(HeaderField(position, "Version", header.VersionName, Explain.Version, Topics.MpegVersions));
        fields.Add(HeaderField(position, "Layer", header.LayerName, Explain.Layer, Topics.MpegLayers));
        fields.Add(HeaderField(position, "IsProtected", NodeValue.Boolean(header.IsProtected), Explain.IsProtected, Topics.Crc));
        fields.Add(header.IsFreeFormat
            ? HeaderField(position, "Bitrate", "free", Explain.FreeBitrate, Topics.FreeFormat)
            : HeaderField(position, "Bitrate", NodeValue.Integer(header.Bitrate, "kbps"), Explain.Bitrate, Topics.BitrateModes));
        fields.Add(HeaderField(position, "Sample Rate", NodeValue.Integer(header.SampleRate, "Hz"), Explain.SampleRate, Topics.MpegVersions));
        fields.Add(HeaderField(position, "HasPadding", NodeValue.Boolean(header.Padding == 1), Explain.HasPadding, Topics.Padding));
        fields.Add(HeaderField(position, "IsPrivate", NodeValue.Boolean(header.IsPrivate), Explain.IsPrivate));
        fields.Add(HeaderField(position, "Channel Mode", header.ChannelMode, ChannelModeText(header), header.ChannelModeBits == 1 ? Topics.JointStereo : Topics.ChannelModes));
        fields.Add(HeaderField(position, "Mode Extension", header.ModeExtensionName, ModeExtensionText(header), ModeExtensionTopic(header)));
        fields.Add(HeaderField(position, "IsCopyrighted", NodeValue.Boolean(header.IsCopyrighted), Explain.IsCopyrighted));
        fields.Add(HeaderField(position, "IsOriginal", NodeValue.Boolean(header.IsOriginal), Explain.IsOriginal));
        fields.Add(HeaderField(position, "Emphasis", header.Emphasis, EmphasisText(header), Topics.Emphasis));

        if (header.IsFreeFormat && IsAudio(frame))
        {
            children.Add(new Node("Computed Bitrate", position, frame.Length, NodeValue.Decimal(ComputedBitrate(frame, header), 2, "kbps")) { Description = Explain.ComputedBitrate, Topic = Topics.FreeFormat });
        }

        long dataStart = position + 4;
        if (frame.Crc >= 0)
        {
            Node crc = CrcNode(position, frame.Crc);
            children.Add(crc);
            if (frame.ComputedCrc >= 0)
            {
                crc.Add("Computed", position + 4, 2, NodeValue.Hex(frame.ComputedCrc, 4), Explain.ComputedCrc);
            }

            dataStart += 2;
        }

        if (frame.DataKind == FrameData.VbrHeader)
        {
            VbrHeader vbr = ReadVbrHeader(build, frame);
            List<Node> nodes = vbr.ToNodes(position, (int)(dataStart - position), build.MusicCrcs.TryGetValue(position, out int crc) ? crc : null);
            if (nodes[^1] is { Name: "Unused" } unused)
            {
                nodes.RemoveAt(nodes.Count - 1);
                nodes.AddRange(ReservoirPieces(unused.Offset, unused.End, build, "Unused", Explain.HeaderFrameUnused));
            }

            children.AddRange(nodes);
        }
        else if (frame.DataKind == FrameData.SideInfo)
        {
            children.Add(Layer3SideInfo.Read(build.Store.Span(frame.Data, frame.DataLength).ToArray(), header).ToNode(dataStart, frame.ReservoirFill));
            AddMainData(children, index, frame, dataStart + frame.DataLength, build);
        }
        else if (frame.DataKind == FrameData.Layer2)
        {
            AddLayer2(children, frame, header, build);
        }
        else if (frame.DataKind is FrameData.Layer1 or FrameData.Layer1EmptyAllocation15)
        {
            var audio = Layer1AudioData.Read(build.Store.Span(frame.Data, frame.DataLength).ToArray(), header, frame.DataKind == FrameData.Layer1EmptyAllocation15);
            children.AddRange(audio.ToNodes(frame.Offset, frame.Length));
            long ancillary = frame.Offset + ((audio.End + 7) / 8);
            if (frame.End > ancillary)
            {
                children.Add(Layer12Ancillary(ancillary, frame.End));
            }
        }
        else if (frame.End > dataStart)
        {
            children.Add(new Node("Data", dataStart, frame.End - dataStart, Bytes(frame.End - dataStart)) { Description = Explain.FrameData });
        }

        return children;
    }

    // The bytes from start to end in the main data of later frames, as "Bit Reservoir" nodes, and
    // the bytes between them as nodes named rest.
    private static IEnumerable<Node> ReservoirPieces(long start, long end, BuildContext build, string rest, string restDescription)
    {
        ChunkedList<MainDataRun> runs = build.Runs;
        long cursor = start;
        int low = 0;
        int high = runs.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            (low, high) = runs[middle].End <= start ? (middle + 1, high) : (low, middle);
        }

        for (int i = low; i < runs.Count && runs[i].Offset < end; i++)
        {
            long from = Math.Max(runs[i].Offset, start);
            long to = Math.Min(runs[i].End, end);
            if (from > cursor)
            {
                yield return new Node(rest, cursor, from - cursor, Bytes(from - cursor)) { Description = restDescription };
            }

            yield return ReservoirNode(from, to - from, build.Frames[runs[i].Owner].Offset, build);
            cursor = to;
        }

        if (end > cursor)
        {
            yield return new Node(rest, cursor, end - cursor, Bytes(end - cursor)) { Description = restDescription };
        }
    }

    // Splits a Layer III frame's bytes after the side information by owner: its own main data,
    // main data of later frames in the bit reservoir, and ancillary data no frame uses.
    private static void AddMainData(List<Node> children, int index, in Entry frame, long dataStart, BuildContext build)
    {
        ChunkedList<MainDataRun> runs = build.Runs;
        NodeValue own = frame.Earlier > 0 ? $"{Counts.Bytes(frame.MainDataLength)}, {Counts.Number(frame.Earlier)} of them in earlier frames" : Bytes(frame.MainDataLength);
        int first = children.Count;
        bool hasOwn = false;
        long cursor = dataStart;
        int low = 0;
        int high = runs.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            (low, high) = runs[middle].End <= dataStart ? (middle + 1, high) : (low, middle);
        }

        for (int i = low; i < runs.Count && runs[i].Offset < frame.End; i++)
        {
            MainDataRun run = runs[i];
            AddAncillary(cursor, run.Offset);
            if (run.Owner == index)
            {
                children.Add(new Node("Main Data", run.Offset, run.Length, own) { Description = Explain.MainData, Topic = Topics.BitReservoir });
                hasOwn = true;
            }
            else
            {
                children.Add(ReservoirNode(run.Offset, run.Length, build.Frames[run.Owner].Offset, build));
            }

            cursor = run.End;
        }

        AddAncillary(cursor, frame.End);
        if (!hasOwn)
        {
            children.Insert(first, new Node("Main Data", dataStart, 0, own) { Description = Explain.MainData, Topic = Topics.BitReservoir });
        }

        void AddAncillary(long from, long to)
        {
            if (to > from)
            {
                children.Add(new Node("Ancillary Data", from, to - from, Bytes(to - from)) { Description = Explain.Layer3Ancillary, Topic = Topics.AncillaryData });
            }
        }
    }

    private static Node ReservoirNode(long offset, long length, long owner, BuildContext build) =>
        new("Bit Reservoir", offset, length, $"{Counts.Bytes(length)} of the main data of the frame at 0x{(build.Map?.FileOf(owner) ?? owner):X}") { Description = Explain.ReservoirBytes, Topic = Topics.BitReservoir };

    private static Node Layer12Ancillary(long start, long end) =>
        new("Ancillary Data", start, end - start, Bytes(end - start)) { Description = Explain.Layer12Ancillary, Topic = Topics.AncillaryData };

    private static string ChannelModeText(MpegHeader header) => header.ChannelModeBits switch
    {
        0 => Explain.ChannelStereo,
        1 => Explain.ChannelJoint,
        2 => Explain.ChannelDual,
        _ => Explain.ChannelMono,
    };

    private static string ModeExtensionText(MpegHeader header) =>
        header.ChannelModeBits != 1 ? Explain.ModeExtensionUnused : header.Layer == 3 ? Explain.ModeExtensionLayer3 : Explain.ModeExtensionBound;

    // Layer III: bit 1 mid/side stereo, bit 0 intensity stereo.
    private static string ModeExtensionTopic(MpegHeader header) =>
        header.ChannelModeBits != 1 ? Topics.JointStereo
        : header.Layer != 3 || header.ModeExtension == 1 ? Topics.IntensityStereo
        : header.ModeExtension >= 2 ? Topics.MidSideStereo
        : Topics.JointStereo;

    // Reads a Layer I frame's audio data and reports what breaks ISO/IEC 11172-3 in it.
    // audioEnd: where its samples end, in bits from the frame's start, or int.MaxValue where its
    // allocation and scalefactors do not fit.
    private static byte[]? ReadLayer1(BlockReader blocks, long position, long available, int length, MpegHeader header, FindingCollector findings,
        out int audioEnd, out bool hasEmptyAllocation15)
    {
        byte[] bytes = blocks.Read(position, (int)available);
        var audio = Layer1AudioData.Read(bytes, header);
        hasEmptyAllocation15 = audio.HasEmptyAllocation15;
        bool hasScalefactors = audio.SampleStart <= bytes.Length * 8;
        audioEnd = hasScalefactors ? audio.End : int.MaxValue;
        foreach ((int ch, int sb) in audio.Coded().Where(c => hasScalefactors && audio.Allocation[c.Channel, c.Subband] == Layer1AudioData.ForbiddenAllocation).Take(1))
        {
            string read = audio.HasEmptyAllocation15 ? " No samples follow for it, only a scalefactor, and none are decoded; one known encoder, Xing's, writes it so." : "";
            findings.Add(Severity.Warning, "mpeg-audio.allocation-forbidden", audio.AllocationNode(position, ch, sb), count =>
                $"{Frames(count, "uses", "use")} the bit allocation 15, which ISO/IEC 11172-3 forbids for Layer I and libmad rejects, the first at {findings.At(position)}.{read}");
        }

        foreach ((int ch, int sb) in Enumerable.Range(0, audio.Channels).SelectMany(ch => Enumerable.Range(0, Layer1AudioData.Subbands).Select(sb => (ch, sb)))
            .Where(c => hasScalefactors && audio.Scalefactor[c.ch, c.sb] == 63).Take(1))
        {
            findings.Add(Severity.Warning, "mpeg-audio.scalefactor-undefined", audio.ScalefactorNode(position, ch, sb), count =>
                $"{Frames(count, "uses", "use")} scalefactor index 63, which Table B.1 of ISO/IEC 11172-3 does not define but decoders accept, the first at {findings.At(position)}.");
        }

        if (audio.End > bytes.Length * 8 && available == length)
        {
            findings.Add(Severity.Warning, "mpeg-audio.audio-data-overflow", new Node("Frame", position, available), count =>
                $"{Frames(count, "needs", "need")} more bits for {(count == 1 ? "its" : "their")} Layer I audio data than {(count == 1 ? "it holds" : "they hold")}, the first at {findings.At(position)}.");
        }

        // Without room for its allocation and scalefactors, the frame shows only its bytes.
        return hasScalefactors ? bytes[..((audio.SampleStart + 7) / 8)] : null;
    }

    // Reads a Layer II frame's audio data, verifies its CRC over the header bits, the bit allocation
    // and scfsi (ISO/IEC 11172-3 2.4.3.1), and reads a multichannel candidate after the samples.
    private static Layer2Record? ReadLayer2(BlockReader blocks, long position, long available, int length, MpegHeader header,
        ref int computed, FindingCollector findings, out int audioEnd)
    {
        byte[] bytes = blocks.Read(position, (int)available);
        var audio = Layer2AudioData.Read(bytes, header);
        audioEnd = audio.SampleStart <= bytes.Length * 8 ? audio.End : int.MaxValue;
        if (header.IsProtected && audio.ScalefactorStart <= bytes.Length * 8)
        {
            computed = Crc16.ComputeBits(bytes, audio.AllocationStart, audio.ScalefactorStart - audio.AllocationStart, Crc16.ComputeBits(bytes, 16, 16));
        }

        if (audio.SampleStart > bytes.Length * 8)
        {
            if (available == length)
            {
                ReportOverflow();
            }

            return null;
        }

        Node? undefined = null;
        foreach ((int ch, int sb, int _) in audio.UndefinedScalefactors().Take(1))
        {
            int bit = audio.ScalefactorBit[ch, sb] + (6 * Array.IndexOf(audio.Scalefactors[ch, sb], 63));
            undefined = Layer2AudioData.Span("Scalefactors", position, bit, bit + 6);
            // TwoLAME writes it, and ffmpeg, mpg123 and libmad decode it.
            findings.Add(Severity.Warning, "mpeg-audio.scalefactor-undefined", audio.ScalefactorNode(position, ch, sb), count =>
                $"{Frames(count, "uses", "use")} scalefactor index 63, which Table B.1 of ISO/IEC 11172-3 does not define but decoders accept, the first at {findings.At(position)}.");
        }

        if (audio.End > bytes.Length * 8 && available == length)
        {
            ReportOverflow();
        }

        byte[] audioBytes = bytes[..Math.Min(bytes.Length, (audio.SampleStart + 7) / 8)];
        if (!header.IsMpeg1 || header.IsMono || available < length || audio.End + 32 > bytes.Length * 8)
        {
            return new Layer2Record(audioBytes, null, undefined);
        }

        int[,] baseAllocation = audio.BaseAllocation();
        var mc = Layer2Multichannel.Read(bytes, audio.End, bytes.Length * 8, baseAllocation, header.SampleRate);
        if (!mc.HeaderFits)
        {
            return new Layer2Record(audioBytes, null, undefined);
        }

        int first = audio.End / 8;
        int last = Math.Min(bytes.Length, (Math.Max(mc.SideInfoEnd, mc.CrcBit + 16) + 7) / 8);
        bool isUndefined = false;
        if (mc.IsCrcValid)
        {
            mc.ReadData(bytes);
            isUndefined = mc.HasUndefinedScalefactor;
        }

        return new Layer2Record(audioBytes, bytes[first..last], undefined, isUndefined);

        void ReportOverflow() =>
            findings.Add(Severity.Warning, "mpeg-audio.audio-data-overflow", new Node("Frame", position, available), count =>
                $"{Frames(count, "needs", "need")} more bits for {(count == 1 ? "its" : "their")} Layer {header.LayerName} audio data than {(count == 1 ? "it holds" : "they hold")}, the first at {findings.At(position)}.");
    }

    // A Layer II frame's candidate as its record keeps it: read from the base frame alone, with the bytes, the base allocation and the bits it starts and
    // ends at.
    private static (Layer2Multichannel Mc, byte[] Bytes, int[,] Allocation, int Start, int End) ReadCandidate(BuildContext build, in Entry frame, MpegHeader header)
    {
        var audio = Layer2AudioData.Read(build.Store.Span(frame.Data, frame.DataLength).ToArray(), header);
        int first = audio.End / 8;
        byte[] bytes = build.Store.Span(frame.Data + (uint)frame.DataLength, frame.MultichannelLength).ToArray();
        int[,] allocation = audio.BaseAllocation();
        int start = audio.End - (first * 8);
        int end = (int)(frame.Length - first) * 8;
        return (Layer2Multichannel.Read(bytes, start, end, allocation, header.SampleRate), bytes, allocation, start, end);
    }

    // The base frame alone, whatever it is paired with.
    private static (Layer2Multichannel Mc, long Offset) ReadBase(BuildContext build, in Entry frame, MpegHeader header)
    {
        Layer2Multichannel mc = ReadCandidate(build, frame, header).Mc;
        var audio = Layer2AudioData.Read(build.Store.Span(frame.Data, frame.DataLength).ToArray(), header);
        return (mc, frame.Offset + (audio.End / 8));
    }

    // A Layer II frame's multichannel candidate, read again from the bytes its record keeps: those
    // of the audio data up to the samples, which give the base allocation and where the candidate
    // starts, then the candidate's.
    private static (Layer2Multichannel Mc, long Offset) ReadMultichannel(BuildContext build, in Entry frame, MpegHeader header)
    {
        (Layer2Multichannel mc, byte[] bytes, int[,] allocation, int start, int end) = ReadCandidate(build, frame, header);
        var audio = Layer2AudioData.Read(build.Store.Span(frame.Data, frame.DataLength).ToArray(), header);
        long offset = frame.Offset + (audio.End / 8);
        if (build.Extension?.Find(frame.Offset) is { } pair)
        {
            byte[] joined = Join(bytes, mc.End, build.Store.Span(pair.Data, pair.Kept));
            mc = Layer2Multichannel.Read(joined, start, end, allocation, header.SampleRate, pair.DataLength * 8);
        }

        return (mc, offset);
    }

    // What the candidate frames of the records from to to say about a multichannel extension: the frames whose CRC holds, those that fit, those whose side
    // information continues in an extension bitstream, and those that set ext_bit_stream_present and hold one of the two.
    private readonly record struct Assessment(int Candidates, int Verified, int Fitting, int Continued, int Announcing, bool IsOneHeader,
        (int Index, Layer2Multichannel Mc)? FirstContinued)
    {
        public bool IsVerified => Verified >= 2 && Verified * 2 >= Fitting;

        // Nothing can be checked, and one header in nearly every frame continues its side information.
        public bool IsContinued => Continued >= 2 && Continued * 10 >= Candidates * 9 && IsOneHeader;

        // Whether such frames are worth asking for the second file: not padding, whose bytes read as forbidden values.
        public bool IsPossibleExtension => IsContinued && FirstContinued is { Mc.ForbiddenValue: null };
    }

    private static Assessment Assess(StreamState state, int from, int to)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        int candidates = 0;
        int verified = 0;
        int fitting = 0;
        int continued = 0;
        int announcing = 0;
        bool isOneHeader = true;
        (int Index, Layer2Multichannel Mc)? firstContinued = null;
        for (int i = from; i < to; i++)
        {
            state.CheckCancellation(i - from);
            if (!frames[i].IsMultichannelCandidate)
            {
                continue;
            }

            // Joined with the extension data once a pair is in use; before that, the base frame alone.
            Layer2Multichannel mc = ReadMultichannel(state.Build, frames[i], frames[i].Parsed).Mc;
            candidates++;
            verified += mc.IsCrcValid ? 1 : 0;
            fitting += mc.Fits ? 1 : 0;
            bool isContinued = !mc.Fits && mc.HasExtension && !mc.HasAncillaryOverflow;
            announcing += mc.HasExtension && (mc.IsCrcValid || isContinued) ? 1 : 0;
            if (isContinued)
            {
                continued++;
                firstContinued ??= (i, mc);
                isOneHeader &= mc.HeaderKey == firstContinued.Value.Mc.HeaderKey;
            }
        }

        return new Assessment(candidates, verified, fitting, continued, announcing, isOneHeader, firstContinued);
    }
    // The ancillary data of MPEG-1 Layer II frames carries the multichannel extension only by
    // convention, so a file counts as multichannel once at least two frames' multichannel CRCs
    // hold, and at least half of those whose side information fits the frame: random ancillary
    // data passes a 16-bit CRC about once in 65,536 frames, so a long file passes it a few times
    // by chance. Where every frame's side information continues in an extension bitstream, no CRC
    // can be checked: the same header in nearly every frame is then reported as a possible
    // extension, not as one. The candidates are read once to decide and once more to report, so
    // no more than one is in memory at a time.
    private static void DecideMultichannel(StreamState state)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        Assessment all = Assess(state, 0, frames.Count);
        if (!all.IsVerified)
        {
            if (all.IsContinued && all.FirstContinued is { } found)
            {
                Layer2Multichannel first = found.Mc;
                int continued = all.Continued;
                state.Findings.Add(Severity.Info, "mpeg-audio.multichannel-unverified", FindingNode(frames[found.Index]), count =>
                    $"The ancillary data of {Counts.Of(continued, "frame", "frames")} looks like an MPEG-2 multichannel extension ({first.Configuration}) whose side information continues in an extension bitstream, a separate file, so it cannot be verified.");
            }

            return;
        }

        state.Build.HasMultichannel = true;
        for (int i = 0; i < frames.Count; i++)
        {
            state.CheckCancellation(i);
            if (!frames[i].IsMultichannelCandidate)
            {
                continue;
            }

            Entry frame = frames[i];
            Layer2Multichannel mc = ReadMultichannel(state.Build, frame, frame.Parsed).Mc;
            Node node = FindingNode(frame);
            if (mc.IsCrcValid)
            {
                bool isUndefined = frame.HasMultichannelUndefinedScalefactor || state.Build.Extension?.Find(frame.Offset) is { HasUndefinedScalefactor: true };
                if ((mc.ForbiddenValue ?? (isUndefined ? "a scalefactor index of 63" : null)) is { } forbidden)
                {
                    state.Findings.Add(Severity.Warning, "mpeg-audio.multichannel-value-forbidden", node, count =>
                        $"{Frames(count, "has", "have")} a value in {(count == 1 ? "its" : "their")} multichannel side information that ISO/IEC 13818-3 forbids or leaves unassigned, which decoders read in their own way (the first: {forbidden}, at {state.Findings.At(frame.Offset)}).");
                }
            }

            if (mc.Center == 2)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.multichannel-center-reserved", node, count =>
                    $"{Frames(count, "uses", "use")} the reserved center value in {(count == 1 ? "its" : "their")} multichannel header, read as no center, the first at {state.Findings.At(frame.Offset)}.");
            }

            if (mc.HasAncillaryOverflow)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.multichannel-ancillary-overflow", node, count =>
                    $"{Frames(count, "declares", "declare")} more MPEG-1 ancillary bytes in {(count == 1 ? "its" : "their")} multichannel header than the frame holds after the header and its CRC, the first {Counts.Of(mc.AncillaryBytes, "byte", "bytes")} at {state.Findings.At(frame.Offset)}.");
            }
            else if (mc.UsesFlagReading)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.multichannel-reference-software-reading", node, count =>
                    $"{Frames(count, "follows", "follow")} the reading of the ISO reference software, not ISO/IEC 13818-3 2.5.2.15: {(count == 1 ? "its" : "their")} multichannel CRC holds only where dyn_cross_LR names the base channel of every copied channel, the first at {state.Findings.At(frame.Offset)}.");
            }
            else if (mc.Fits && !mc.IsCrcValid)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.multichannel-crc-mismatch", node, count =>
                    $"{Frames(count, "fails", "fail")} the multichannel CRC check, the first at {state.Findings.At(frame.Offset)}.");
            }
            else if (state.Build.Extension?.Find(frame.Offset) is { } pair)
            {
                if (!mc.Fits || (mc.IsCrcValid && !pair.DataFits))
                {
                    state.Findings.Add(Severity.Warning, "mpeg-audio.multichannel-too-long", node, count =>
                        $"{Frames(count, "has", "have")} multichannel data longer than the frame and its extension frame, the first at {state.Findings.At(frame.Offset)}.");
                }
            }
            else if (!mc.Fits && mc.HasExtension && state.Build.Extension is not { Pairing.IsUsed: true })
            {
                state.Findings.Add(Severity.Info, "mpeg-audio.multichannel-in-extension", node, count =>
                    $"{Frames(count, "continues", "continue")} {(count == 1 ? "its" : "their")} multichannel side information in the extension bitstream, a separate file, so {(count == 1 ? "its" : "their")} multichannel CRC is not verified; the first at {state.Findings.At(frame.Offset)}.");
            }
            else if (!mc.Fits && !mc.HasExtension)
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.multichannel-too-long", node, count =>
                    $"{Frames(count, "has", "have")} multichannel side information longer than the frame, the first at {state.Findings.At(frame.Offset)}.");
            }
        }
    }

    private static void AddLayer2(List<Node> children, in Entry frame, MpegHeader header, BuildContext build)
    {
        var audio = Layer2AudioData.Read(build.Store.Span(frame.Data, frame.DataLength).ToArray(), header);
        children.AddRange(audio.ToNodes(frame.Offset, frame.Length));
        long end = frame.End;
        if (build.HasMultichannel && frame.IsMultichannelCandidate)
        {
            (Layer2Multichannel mc, long offset) = ReadMultichannel(build, frame, header);
            bool isPaired = build.Extension?.Find(frame.Offset) is not null;
            Node multichannel = mc.ToNode(isPaired ? 0 : offset, header.SampleRate);
            AddMultilingualNodes(multichannel, build, frame, isPaired ? 0 : offset);
            children.Add(isPaired ? JoinedSplit.BasePart(multichannel, offset, mc.End)! : multichannel);
            long start = offset + ((mc.End + 7) / 8);
            if (end > start)
            {
                children.Add(Layer12Ancillary(start, end));
            }

            return;
        }

        long ancillary = frame.Offset + ((audio.End + 7) / 8);
        if (end > ancillary)
        {
            children.Add(Layer12Ancillary(ancillary, end));
        }
    }

    private static void CheckSideInfo(Layer3SideInfo info, long position, long offset, int frameLength, FindingCollector findings)
    {
        if (HasSideInfoProblems(info))
        {
            foreach ((string code, Node node, Func<int, string> message) in SideInfoProblems(info, position, offset, findings.Map))
            {
                findings.Add(Severity.Warning, code, node, message);
            }
        }

        // The decoder's buffer holds one frame at the highest bitrate (bitrate_index 14) at the
        // stream's sample rate, so main_data_begin plus the frame's length may not exceed that
        // frame's length, and main_data_begin is 0 at bitrate_index 14. That limit is the analyzer's reading of
        // ISO/IEC 11172-3 2.4.3.4.4: the text sets 7,680 bits (one frame at 320 kbps and 48 kHz) and says that
        // the buffer "should be constrained" at the lower sampling frequencies, which is read as scaling with
        // the sampling frequency (so the limit is larger than 7,680 bits at 44.1 and 32 kHz; it is not the
        // text's rule there). Only MPEG-1 is checked: LAME's --strictly-enforce-ISO applies the rule to MPEG-2 at 160 kbps,
        // but that reading of ISO/IEC 13818-3 could not be confirmed.
        int mainDataBegin = info.MainDataBegin.Value;
        int buffer = new MpegHeader((info.Header.Raw & ~0xF200u) | (14u << 12)).FrameLength();
        if (info.Header.IsMpeg1 && mainDataBegin > 0 && mainDataBegin + frameLength > buffer)
        {
            findings.Add(Severity.Warning, "mpeg-audio.main-data-begin-exceeds-buffer",
                Layer3SideInfo.Span("Main Data Begin", offset, info.MainDataBegin.Bit, info.MainDataBegin.Bit + info.MainDataBegin.Length), count =>
                    $"{Frames(count, "reaches", "reach")} back further for main data than the analyzer's limit, one frame at the highest bitrate at the stream's own sampling frequency (ISO/IEC 11172-3 sets a buffer of 7,680 bits, one frame at 320 kbps and 48 kHz, and says only that it \"should be constrained\" at the lower sampling frequencies, which the analyzer reads as that scaling): the first at {findings.At(position)} has a main_data_begin of {Counts.Of(mainDataBegin, "byte", "bytes")} where at most {Counts.Number(Math.Max(buffer - frameLength, 0))} {Counts.Agree(Math.Max(buffer - frameLength, 0), "is", "are")} allowed. Encoders such as LAME exceed it, and decoders accept it.");
        }
    }

    [Flags]
    private enum GranuleProblems
    {
        None = 0,
        BigValues = 1,
        ReservedBlockType = 2,
        UndefinedTable = 4,
        ScalefactorsExceed = 8,
        ScfsiWithShortBlocks = 16,
    }

    // The conditions of the side information that are reported, in one place: the checks of a granule and channel as flags, and whether the
    // channels of a granule differ in block type under joint stereo. Nearly every frame has none, so they are found without allocating;
    // SideInfoProblems expands what they flag into findings, and IsWellFormedFrame asks only whether there is any.
    private static GranuleProblems GranuleProblemsOf(Layer3SideInfo info, int gr, int ch)
    {
        Layer3Granule g = info.Granules[gr][ch];
        GranuleProblems problems = GranuleProblems.None;
        if (g.BigValues.Value > 288)
        {
            problems |= GranuleProblems.BigValues;
        }

        if (g.IsSwitched && g.BlockType.Value == 0)
        {
            problems |= GranuleProblems.ReservedBlockType;
        }

        foreach (BitField table in g.TableSelect)
        {
            if (table.Value is 4 or 14)
            {
                problems |= GranuleProblems.UndefinedTable;
            }
        }

        if (info.Part2Bits(gr, ch) > g.Part23Length.Value)
        {
            problems |= GranuleProblems.ScalefactorsExceed;
        }

        // libmad rejects these frames; ffmpeg and mpg123 decode them.
        if (info.Header.IsMpeg1 && g.IsShort && info.Scfsi[ch].Value != 0)
        {
            problems |= GranuleProblems.ScfsiWithShortBlocks;
        }

        return problems;
    }

    // A mixed block's region 1 starts at a line that the bitstream does not state (ISO/IEC 13818-3 gives none) and that decoders place at 36 to 108 by sampling frequency, so it matters only where
    // the two regions use different tables and the big values reach past the first of those lines.
    private static bool HasUndecidedRegionBoundary(Layer3SideInfo info)
    {
        foreach (Layer3Granule[] row in info.Granules)
        {
            foreach (Layer3Granule g in row)
            {
                if (g.IsShort && g.IsMixed && g.TableSelect.Length >= 2 && g.TableSelect[0].Value != g.TableSelect[1].Value && g.BigValues.Value * 2 > 36)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool StereoBlockTypesDiffer(Layer3SideInfo info, Layer3Granule[] row) =>
        info.Header.ChannelModeBits == 1 && info.Header.ModeExtension != 0 && row.Length == 2
        && (row[0].BlockTypeValue != row[1].BlockTypeValue || row[0].IsMixed != row[1].IsMixed);

    internal static bool HasSideInfoProblems(Layer3SideInfo info, bool allowsBlockTypePairs = false)
    {
        for (int gr = 0; gr < info.Granules.Length; gr++)
        {
            for (int ch = 0; ch < info.Granules[gr].Length; ch++)
            {
                GranuleProblems ignored = allowsBlockTypePairs ? GranuleProblems.ScfsiWithShortBlocks : GranuleProblems.None;
                if ((GranuleProblemsOf(info, gr, ch) & ~ignored) != GranuleProblems.None)
                {
                    return true;
                }
            }

            if (!allowsBlockTypePairs && StereoBlockTypesDiffer(info, info.Granules[gr]))
            {
                return true;
            }
        }

        return false;
    }

    internal static IEnumerable<(string Code, Node Node, Func<int, string> Message)> SideInfoProblems(Layer3SideInfo info, long position, long offset, ImageMap? map = null)
    {
        for (int gr = 0; gr < info.Granules.Length; gr++)
        {
            for (int ch = 0; ch < info.Granules[gr].Length; ch++)
            {
                GranuleProblems problems = GranuleProblemsOf(info, gr, ch);
                if (problems == GranuleProblems.None)
                {
                    continue;
                }

                Layer3Granule g = info.Granules[gr][ch];
                if ((problems & GranuleProblems.BigValues) != 0)
                {
                    yield return ("mpeg-audio.big-values-too-large", Field("Big Values", g.BigValues), count =>
                        $"{Frames(count, "has", "have")} more than 288 big_values pairs, the first {g.BigValues.Value} at {At(map, position)}.");
                }

                if ((problems & GranuleProblems.ReservedBlockType) != 0)
                {
                    yield return ("mpeg-audio.block-type-reserved", Layer3SideInfo.BlockTypeSpan(offset, g), count =>
                        $"{Frames(count, "switches", "switch")} windows with block type 0, which is reserved, the first at {At(map, position)}.");
                }

                if ((problems & GranuleProblems.UndefinedTable) != 0)
                {
                    foreach (BitField table in g.TableSelect.Where(t => t.Value is 4 or 14))
                    {
                        yield return ("mpeg-audio.huffman-table-undefined", Layer3SideInfo.TableSelectSpan(offset, g), count =>
                            $"{Frames(count, "selects", "select")} a Huffman table that does not exist, the first table {table.Value} at {At(map, position)}.");
                    }
                }

                if ((problems & GranuleProblems.ScalefactorsExceed) != 0)
                {
                    int part2 = info.Part2Bits(gr, ch);
                    yield return ("mpeg-audio.scalefactors-exceed-granule", Field("Part 2 and 3 Length", g.Part23Length), count =>
                        $"{Frames(count, "has", "have")} scalefactors longer than part2_3_length, the first {Counts.Number(part2)} of {Counts.Of(g.Part23Length.Value, "bit", "bits")} at {At(map, position)}.");
                }

                if ((problems & GranuleProblems.ScfsiWithShortBlocks) != 0)
                {
                    yield return ("mpeg-audio.scfsi-with-short-blocks", Field($"Channel {ch}", info.Scfsi[ch]), count =>
                        $"{Frames(count, "sets", "set")} scfsi for a channel with short blocks, which libmad rejects, the first at {At(map, position)}.");
                }
            }
        }

        foreach (Layer3Granule[] row in info.Granules)
        {
            if (StereoBlockTypesDiffer(info, row))
            {
                yield return ("mpeg-audio.stereo-block-types-differ", Layer3SideInfo.BlockTypeSpan(offset, row[1]), count =>
                    $"{Frames(count, "uses", "use")} mid/side or intensity stereo with a different block type in each channel, which libmad rejects, the first at {At(map, position)}.");
            }
        }

        Node Field(string name, BitField field) => Layer3SideInfo.Span(name, offset, field.Bit, field.Bit + field.Length);
    }

    private static void ReportPlacement(MainDataPlacement placement, Node frame, FindingCollector findings)
    {
        long position = frame.Offset;
        switch (placement.Problem)
        {
            case MainDataProblem.BeforeStream:
                findings.Add(Severity.Warning, "mpeg-audio.main-data-before-stream", frame, count =>
                    $"{Frames(count, "has", "have")} main data that begins before the stream, the first at {findings.At(position)}; the stream was probably cut.");
                break;
            case MainDataProblem.Overlap:
                findings.Add(Severity.Warning, "mpeg-audio.main-data-overlap", frame, count =>
                    $"{Frames(count, "has", "have")} a main_data_begin that reaches back past the bytes the frames before it leave free; the first, at {findings.At(position)}, reaches {Counts.Of(placement.MainDataBegin, "byte", "bytes")} back past {Counts.Of(placement.Reservoir, "byte", "bytes")} free.");
                break;
            case MainDataProblem.InHeaderFrame:
                findings.Add(Severity.Warning, "mpeg-audio.main-data-in-vbr-header-frame", frame, count =>
                    $"{Frames(count, "has", "have")} main data that reaches back into the Xing, Info or VBRI header frame before {(count == 1 ? "it" : "them")}, the first at {findings.At(position)}. {(findings.HeaderFrameDecoded.Any(r => position >= r.From && position < r.To)
                        ? "The bytes are used here, as an MP3 Surround decoder and minimp3 use them (a converter of stereo files writes such a file); mpg123 and ffmpeg skip that frame and decode with data missing."
                        : "minimp3 decodes from its bytes, mpg123 and ffmpeg skip that frame and decode with data missing; a stream cut and given a header frame afterwards looks like this.")}");
                break;
            case MainDataProblem.AcrossGap:
                findings.Add(Severity.Warning, "mpeg-audio.reservoir-across-gap", frame, count =>
                    $"{Frames(count, "takes", "take")} main data from before a gap, the first at {findings.At(position)}; decoders differ on whether it is still there.");
                break;
        }

        if (placement.Overflows)
        {
            findings.Add(Severity.Warning, "mpeg-audio.main-data-overflow", frame, count =>
                $"{Frames(count, "has", "have")} more main data than the bit reservoir and the frame hold, the first at {findings.At(position)}.");
        }
    }

    // The first offset in [from, limit) where a stream starts, or -1. A stream starts at a valid
    // header followed by two more frames of the same stream, or whose one or two well-formed frames
    // end exactly at end.
    private static long FindStreamStart(BlockReader blocks, long from, long limit, long end, out int freeLength)
    {
        freeLength = 0;
        for (long position = blocks.IndexOf(0xFF, from, limit); position >= 0; position = blocks.IndexOf(0xFF, position + 1, limit))
        {
            if (!blocks.TryReadUInt32(position, out uint raw))
            {
                continue;
            }

            var header = new MpegHeader(raw);
            if (!header.IsValid)
            {
                continue;
            }

            foreach (int candidate in FreeLengths(blocks, position, header, end))
            {
                // Where a header of the chain was lost, the next one is two or more frames on, and further headers still stand at the frames' own spacing.
                int shortest = header.IsFreeFormat ? ShortestSpacing(blocks, position, header, candidate, end) : candidate;
                if (shortest < candidate || IsChain(blocks, position, header, candidate, end) || (header.IsFreeFormat && HasHeadersAt(blocks, position, header, candidate, 0, 3, end)))
                {
                    freeLength = shortest;
                    return position;
                }
            }
        }

        return -1;
    }

    // Where a region's first stream starts: at the first chain the frame search finds, unless the sniff accepts a later one and no
    // chain from the first up to that one can be audio. Then it is that later one, and what lies before it (header-like words of other
    // data) is junk. A chain can be audio where it has the version, layer and sample rate of the accepted one (that stream's own first
    // frames, damaged ones and a header lost among them included), is free format, or has one well-formed frame (another stream before
    // it). Without an accepted chain (a forced analysis, a damaged stream) the first chain is it.
    private static long SkipFalseChains(BlockReader blocks, long regionStart, long first, long end, ref int freeLength)
    {
        SniffResult accepted = FindChain(blocks, regionStart, end);
        if (accepted.Class <= SniffResult.WeakClass || accepted.Offset <= first || !blocks.TryReadUInt32(accepted.Offset, out uint raw))
        {
            return first;
        }

        var stream = new MpegHeader(raw);
        int judged = 0;
        for (long at = first; at >= 0 && at < accepted.Offset; at = FindStreamStart(blocks, at + 1, accepted.Offset, end, out freeLength))
        {
            blocks.TryReadUInt32(at, out uint found);
            var header = new MpegHeader(found);
            if (header.IsSameStream(stream) || header.IsFreeFormat)
            {
                return at;
            }

            // As in the sniff, data full of header-like words is not judged chain by chain to its end.
            if (judged < MaxRejectedChains)
            {
                judged++;
                int tableFrames = MaxTableFrames;
                (int frames, _, _) = CountChain(blocks, at, header, 0, end, ref tableFrames);
                if (HoldsWellFormedFrames(blocks, at, header, frames, 1, end))
                {
                    return at;
                }
            }
        }

        FindStreamStart(blocks, accepted.Offset, accepted.Offset + 1, end, out freeLength);
        return accepted.Offset;
    }

    // How many frames from position on, 1 or 2, have a channel count that the frame before them did not (wasMono) and the one after them returns from: a header damaged from two
    // channels to one or back reads like that. 0 where more follow with this count, or the stream ends first. next gives the place of the frame after one, from that one's header.
    private static int OddModeRun(BlockReader blocks, long position, MpegHeader header, bool wasMono, long end, Func<long, MpegHeader, long> next)
    {
        MpegHeader at = header;
        for (int frames = 1; frames <= 2; frames++)
        {
            position = next(position, at);
            if (position + 4 > end || !blocks.TryReadUInt32(position, out uint raw) || new MpegHeader(raw) is not { IsValid: true } after || !after.IsSameStream(header))
            {
                break;
            }

            if (after.IsMono == wasMono)
            {
                return frames;
            }

            // The next frame's place comes from this one's length, its padding among it.
            at = after;
        }

        return 0;
    }

    // How far on a free-format frame length is looked for, in frames of that length.
    private const int FreeSpacingReach = 8;

    // Whether at least needed headers of the stream stand at multiples of the frame length from position (each frame a padding slot longer or not). Where the length is tested
    // as one of parts of a longer one (0: it is not), only the multiples that share no factor with parts count: a length of fewer parts explains the others as well.
    // Where isWhole, only a header whose frame ends inside the file counts.
    private static bool HasHeadersAt(BlockReader blocks, long position, MpegHeader header, int freeLength, int parts, int needed, long end, bool isWhole = false)
    {
        for (int frames = 1; frames <= FreeSpacingReach; frames++)
        {
            if (parts > 0 && !AreCoprime(frames, parts))
            {
                continue;
            }

            for (int padded = 0; padded <= frames; padded++)
            {
                long at = blocks.Advance(position, ((long)frames * freeLength) + (padded * header.SlotSize));
                if (at < end && blocks.TryReadUInt32(at, out uint raw) && new MpegHeader(raw) is { IsValid: true } there && there.IsSameStream(header)
                    && (!isWhole || blocks.Advance(at, there.FrameLength(freeLength)) <= end))
                {
                    needed--;
                    break;
                }
            }

            if (needed == 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool AreCoprime(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a == 1;
    }

    // The length, or the shortest part of it that headers of the stream stand at: a length that chains over lost headers is a multiple of the frames' own.
    private static int ShortestSpacing(BlockReader blocks, long position, MpegHeader header, int freeLength, long end)
    {
        for (int parts = FreeSpacingReach; parts >= 2; parts--)
        {
            int part = freeLength / parts / header.SlotSize * header.SlotSize;
            if (part >= header.MinimumLength && HasHeadersAt(blocks, position, header, part, parts, 2, end))
            {
                return part;
            }
        }

        return freeLength;
    }

    // Whether a free-format length measured at position is that of a frame and of the lost ones after it, not a change (ISO/IEC 11172-3 2.4.2.3 requires a fixed bitrate): it is a
    // multiple of the length so far, to a padding slot a frame, and headers still stand at that length further on, or none stands at the measured length after the
    // next one whose frame is whole: a zeroed frame leaves no header, so near the end the frames at a multiple are all there is, which is no change of length.
    private static bool IsLostFreeFrame(BlockReader blocks, long position, MpegHeader header, int freeLength, int measured, long end)
    {
        if (freeLength <= 0)
        {
            return false;
        }

        int frames = (measured + (freeLength / 2)) / freeLength;
        if (frames < 2 || Math.Abs(measured - (frames * freeLength)) > frames * header.SlotSize)
        {
            return false;
        }

        long next = blocks.Hop(position + header.FrameLength(measured));
        return blocks.Advance(next, freeLength) >= end || HasHeadersAt(blocks, next, header, freeLength, frames, 1, end) || !HasHeadersAt(blocks, next, header, measured, 0, 1, end, isWhole: true);
    }

    // The exception to "a header only counts as sync when a chain of frames follows it": a Xing, Info or VBRI header frame at position, where
    // the stream starts, is a frame on its own structure (VbrHeader.TryRead: its signature at the offset its version and channel mode give,
    // zero side information) and plausible fields, even when bytes that are not audio come before the first audio frame, which chainStart
    // is, so that the junk after the header frame is reported as such and the frame is not lost in leading junk. Without a chain of audio
    // frames of the same stream after it, a header frame is not accepted. Returns position, or null.
    private static long? LeadingHeaderFrame(BlockReader blocks, long position, long chainStart, long end)
    {
        if (position >= chainStart || !blocks.TryReadUInt32(position, out uint raw) || new MpegHeader(raw) is not { IsValid: true, Layer: 3, IsFreeFormat: false } header)
        {
            return null;
        }

        int length = header.FrameLength();
        if (position + length > chainStart || position + length > end || !blocks.TryReadUInt32(chainStart, out uint audioRaw) || !new MpegHeader(audioRaw).IsSameStream(header))
        {
            return null;
        }

        VbrHeader? vbr = VbrHeader.TryRead(blocks.Read(position, length), header);
        bool plausible = vbr is { IsTruncated: false } && (vbr.IsVbri
            ? vbr.VbriVersion == 1 && vbr.InvalidEntrySize is null && vbr.FrameCount is > 0
            : vbr.Flags is > 0 and <= 0xF && vbr.FrameCount is null or > 0);
        return plausible ? position : null;
    }

    // The header of the stream's frame at position, null where there is none.
    private static MpegHeader? HeaderAt(BlockReader blocks, long position, MpegHeader stream, long end) =>
        position + 4 <= end && blocks.TryReadUInt32(position, out uint raw) && new MpegHeader(raw) is { IsValid: true } header && header.IsSameStream(stream) ? header : null;

    // Where a frame longer than the one before (a stream's first frame: than the one after) holds the next one: a header of the stream at the old spacing, whose frame ends
    // no later than the outer one and where another frame starts, as a damaged bitrate index that doubles the length leaves it. A false header in the audio data that states
    // the outer frame's own length would end where the next frame does, past the outer one. -1 where there is none.
    private static long SwallowedFrame(BlockReader blocks, long position, MpegHeader header, MpegHeader was, long end)
    {
        if (header.IsFreeFormat || header.FrameLength() <= was.FrameLength() + was.SlotSize)
        {
            return -1;
        }

        int unpadded = was.FrameLength() - (was.Padding * was.SlotSize);
        for (int padding = 0; padding <= 1; padding++)
        {
            long inner = blocks.Advance(position, unpadded + (padding * was.SlotSize));
            if (inner < end && blocks.TryReadUInt32(inner, out uint raw) && new MpegHeader(raw) is { IsValid: true, IsFreeFormat: false } found && found.IsSameStream(header)
                && blocks.Hop(inner + found.FrameLength()) is var after && after <= blocks.Hop(position + header.FrameLength()) && (after >= end || StartsFrame(blocks, after, found, end)))
            {
                return inner;
            }
        }

        return -1;
    }

    // Whether nothing but the padding that may lie between two frames follows position.
    private static bool IsTrailingPadding(BlockReader blocks, long position, long end)
    {
        if (end - position > MaxZeroBytesBetweenFrames)
        {
            return false;
        }

        for (long at = position; at < end; at++)
        {
            if (blocks.ByteAt(at) != 0)
            {
                return false;
            }
        }

        return true;
    }

    // Whether a frame starts at position: a header of the same stream, or a new stream.
    // Up to MaxZeroBytesBetweenFrames zero bytes may come first.
    private static bool StartsFrame(BlockReader blocks, long position, MpegHeader stream, long end)
    {
        position += ZeroBytesBefore(blocks, position, end);
        return position + 4 <= end && blocks.TryReadUInt32(position, out uint raw) && new MpegHeader(raw) is { IsValid: true } next
            && (next.IsSameStream(stream) || FindStreamStart(blocks, position, position + 1, end, out _) == position);
    }

    // The most zero bytes that can lie between two frames of a chain without breaking it: a file with zero bytes written between frames
    // is still one stream (the lead, 2026-12-15). More are junk like any other bytes.
    internal const int MaxZeroBytesBetweenFrames = 2;

    // How many zero bytes (at most MaxZeroBytesBetweenFrames) lie at position where a valid header follows them, else 0. A header starts with
    // 0xFF, so a position that holds a header has none.
    private static int ZeroBytesBefore(BlockReader blocks, long position, long end)
    {
        for (int zeros = 1; zeros <= MaxZeroBytesBetweenFrames; zeros++)
        {
            if (position + zeros + 4 > end || !blocks.IsInStretch(position, zeros + 4) || blocks.ByteAt(position + zeros - 1) != 0)
            {
                return 0;
            }

            if (blocks.TryReadUInt32(position + zeros, out uint raw) && new MpegHeader(raw).IsValid)
            {
                return zeros;
            }
        }

        return 0;
    }

    // Where the run of zero bytes from start ends, at most at end.
    private static long ZeroRunEnd(BlockReader blocks, long start, long end)
    {
        long position = start;
        while (position < end && blocks.ByteAt(position) == 0)
        {
            position++;
        }

        return position;
    }

    // The possible unpadded length of a free-format frame: the distance to the next header of the
    // same stream, as mpg123 finds it, if that leaves room for what every frame holds, in whole
    // slots. Data with a header every few bytes would otherwise chain at any multiple of its
    // period. For other frames the length comes from the header, so there is one dummy value.
    private static IEnumerable<int> FreeLengths(BlockReader blocks, long position, MpegHeader header, long end)
    {
        if (!header.IsFreeFormat)
        {
            yield return 0;
            yield break;
        }

        long limit = Math.Min(end - 4, position + MaxFreeFormatLength);
        for (long next = blocks.IndexOf(0xFF, position + 4, limit + 1); next >= 0; next = blocks.IndexOf(0xFF, next + 1, limit + 1))
        {
            if (blocks.TryReadUInt32(next, out uint raw)
                && new MpegHeader(raw) is { IsValid: true } candidate && candidate.IsSameStream(header))
            {
                int length = (int)(next - position) - (header.Padding * header.SlotSize);
                if (length >= header.MinimumLength && length % header.SlotSize == 0)
                {
                    yield return length;
                }

                yield break;
            }
        }
    }

    private static bool IsChain(BlockReader blocks, long position, MpegHeader first, int freeLength, long end)
    {
        long next = position;
        MpegHeader header = first;
        for (int frame = 0; frame < 3; frame++)
        {
            next = blocks.Hop(next + header.FrameLength(freeLength));
            if (frame == 2)
            {
                return true;
            }

            // A header alone is a 4-byte match, so a short chain only counts where its frames
            // hold what their headers promise.
            if (next == end)
            {
                return IsWellFormedRun(blocks, position, frame + 1, freeLength);
            }

            next += ZeroBytesBefore(blocks, next, end);
            if (next > end || !blocks.TryReadUInt32(next, out uint raw) || new MpegHeader(raw) is not { IsValid: true } following
                || !following.IsSameStream(first))
            {
                return false;
            }

            header = following;
        }

        return true;
    }

    // A free-format chain is only four bytes of header repeating at one distance, which data with a header-like word at a fixed period
    // (the 0xFFFF that ends a DTS subframe, in frames of one size) makes as well. Real free-format frames hold what their headers
    // promise, and those with a CRC pass it: the chain's frames that fit in the data must be well-formed, and in Layers I and II, where
    // free format is a curiosity, one of them must be protected and have the CRC its header says (ISO/IEC 11172-3 2.4.1.4, 2.4.3.1).
    private static bool IsCredibleFreeFormat(BlockReader blocks, long position, MpegHeader first, int freeLength, long end, ref int tableFrames)
    {
        // As in CountChain, the tables are looked for only where they make a difference.
        bool isCredible = IsCredibleFreeFormat(blocks, position, first, freeLength, end, isReal: false);
        if (first.Layer != 2)
        {
            return isCredible;
        }

        bool isCredibleAsReal = IsCredibleFreeFormat(blocks, position, first, freeLength, end, isReal: true);
        return isCredible != isCredibleAsReal && UsesRealBitrateTables(blocks, position, freeLength, end, ref tableFrames) ? isCredibleAsReal : isCredible;
    }

    private static bool IsCredibleFreeFormat(BlockReader blocks, long position, MpegHeader first, int freeLength, long end, bool isReal)
    {
        var protectedFrames = new List<bool>();
        int count = 0;
        long next = position;
        MpegHeader header = first;
        while (count < 3 && next + header.FrameLength(freeLength) <= end)
        {
            if (header.IsProtected)
            {
                protectedFrames.Add(FrameCrcHolds(blocks, next, header, header.FrameLength(freeLength), isReal));
            }

            next += header.FrameLength(freeLength);
            count++;
            next += ZeroBytesBefore(blocks, next, end);
            if (count < 3 && blocks.TryReadUInt32(next, out uint raw) && new MpegHeader(raw) is { IsValid: true } following)
            {
                header = following;
            }
            else
            {
                break;
            }
        }

        // Layers I and II are silent when their allocation is all zero, which any run of zero bytes under a repeating header is; only a CRC
        // that holds says such a frame was written as one.
        bool crcHolds = protectedFrames.Contains(true);
        return count > 0 && IsWellFormedRun(blocks, position, count, freeLength, isReal)
            && (crcHolds || (protectedFrames.Count == 0 && (first.Layer == 3 || (first.Layer == 2 && HoldsLayer2Audio(blocks, position, count, freeLength, isReal)))));
    }

    // How many of the count frames of a chain without a CRC must be well-formed for the sniff to accept it: three, or all of a shorter
    // chain. Other data can cut the third frame of a chain of three (a packet header of a program stream, a chunk size of HTTP): where
    // no header follows it and the data goes on, two are enough.
    private static int FramesNeeded(BlockReader blocks, MpegHeader header, int count, long chainEnd, long end)
    {
        bool isCut = count == 3 && chainEnd < end
            && !(blocks.TryReadUInt32(chainEnd, out uint after) && new MpegHeader(after) is { IsValid: true } next && next.IsSameStream(header));
        return isCut ? 2 : Math.Min(3, count);
    }

    // Whether needed of the count frames of the chain at position are what their headers promise: well-formed, with their samples coded
    // in the values a quantizer writes. Damaged frames among them do not count against a stream. Program files hold runs of 0xFF bytes,
    // which chain as Layer I headers whose frames do not fit their allocation or hold sample codes of all ones
    // (docs/development.md, "Program files"). Values that real encoders write (scalefactor index 63, the Layer I allocation 15) and
    // reserved header fields say nothing here.
    private static bool HoldsWellFormedFrames(BlockReader blocks, long position, MpegHeader header, int count, int needed, long end)
    {
        int good = 0;
        for (int i = 0; i < count && good < needed; i++)
        {
            int length = header.FrameLength();
            byte[] bytes = blocks.Read(position, length);
            if (IsWellFormedFrame(bytes, header, allowsRealEncoderValues: true) && UsesOnlySampleCodes(bytes, header))
            {
                good++;
            }

            position += length;
            position += ZeroBytesBefore(blocks, position, end);
            if (blocks.TryReadUInt32(position, out uint raw) && new MpegHeader(raw) is { IsValid: true } following)
            {
                header = following;
            }
        }

        return count > 0 && good >= needed;
    }

    // Whether every one of count well-formed Layer II frames from position allocates bits to some subband, and there are at least three of them: a
    // frame without a CRC whose allocation codes audio and whose coded samples fit the frame and name possible sample combinations is more
    // than a header repeating at a distance, where the zero bytes of padding would make a silent frame and random bytes one with grouped sample codewords no combination of samples gives (TwoLAME and Xing write scalefactor index 63, so it says nothing).
    private static bool HoldsLayer2Audio(BlockReader blocks, long position, int count, int freeLength, bool isReal)
    {
        if (count < 3)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            blocks.TryReadUInt32(position, out uint raw);
            var header = new MpegHeader(raw);
            int length = header.FrameLength(freeLength);
            if (isReal)
            {
                header = header.WithFrameLength(length);
            }

            var audio = Layer2AudioData.Read(blocks.Read(position, length), header);
            bool allocates = false;
            for (int ch = 0; ch < audio.Allocation.GetLength(0) && !allocates; ch++)
            {
                for (int sb = 0; sb < audio.Allocation.GetLength(1) && !allocates; sb++)
                {
                    allocates = audio.Allocation[ch, sb] != 0;
                }
            }

            if (!allocates || audio.End > length * 8 || !UsesOnlySampleCodes(blocks.Read(position, length), header))
            {
                return false;
            }

            position += length;
            position += ZeroBytesBefore(blocks, position, blocks.End);
        }

        return true;
    }

    // Whether every sample codeword of a well-formed Layer I or II frame is a value its quantizer writes: below the number of levels,
    // so never all ones where that is 2^n - 1 for n bits, and for the grouped samples of 3, 5 or 9 levels (three samples in one
    // codeword) below the cube of the levels. Layer I: ISO/IEC 11172-3 C.1.5.1.7 (informative: "the all 1 code is used for the
    // synchronization word"); Layer II: the numbers of levels of Tables B.2 and B.4. Random bytes and runs of 0xFF hold other values.
    // True for Layer III, whose samples are Huffman coded.
    private static bool UsesOnlySampleCodes(byte[] frame, MpegHeader header)
    {
        if (header.Layer == 3)
        {
            return true;
        }

        var bits = new BitReader(frame);
        bool IsLevel(int width, int levels) => bits.Read(width) < levels;
        void SkipTo(int position)
        {
            while (bits.Position < position)
            {
                bits.Read(Math.Min(31, position - bits.Position));
            }
        }

        if (header.Layer == 1)
        {
            var layer1 = Layer1AudioData.Read(frame, header);
            SkipTo(layer1.SampleStart);
            for (int group = 0; group < 12; group++)
            {
                foreach ((int ch, int sb) in layer1.Coded())
                {
                    // Read with no samples for allocation 15, as Xing writes it: of the other subbands of external-xing-layer1's 138 frames with it,
                    // no code is all ones that way, and 15 read as 16-bit samples puts such codes in every one of them.
                    int allocation = layer1.Allocation[ch, sb];
                    int width = allocation + 1;
                    if (allocation is not (0 or Layer1AudioData.ForbiddenAllocation) && !IsLevel(width, (1 << width) - 1))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        var audio = Layer2AudioData.Read(frame, header);
        SkipTo(audio.SampleStart);
        for (int group = 0; group < 12; group++)
        {
            for (int sb = 0; sb < audio.Subbands; sb++)
            {
                for (int ch = 0; ch < (sb < audio.Bound ? audio.Channels : 1); ch++)
                {
                    int levels = Layer2AudioData.Levels(audio.TableIndex, sb)[audio.Allocation[ch, sb]];
                    if (levels == 0)
                    {
                        continue;
                    }

                    bool isGrouped = levels is 3 or 5 or 9;
                    int samples = isGrouped ? 1 : 3;
                    int width = Layer2AudioData.SampleBits(levels) / samples;
                    for (int i = 0; i < samples; i++)
                    {
                        if (!IsLevel(width, isGrouped ? levels * levels * levels : levels))
                        {
                            return false;
                        }
                    }
                }
            }
        }

        return true;
    }

    // Whether the CRC of the protected frame at position is the one its header and bit allocation give (Layer II needs its allocation tables).
    private static bool FrameCrcHolds(BlockReader blocks, long position, MpegHeader header, int length, bool isReal) =>
        HoldsCrc(blocks.Read(position, length), isReal ? header.WithFrameLength(length) : header);

    private static bool HoldsCrc(byte[] bytes, MpegHeader header)
    {
        if (bytes.Length < 6)
        {
            return false;
        }

        int stored = (bytes[4] << 8) | bytes[5];
        if (header.Layer == 2)
        {
            var audio = Layer2AudioData.Read(bytes, header);
            return audio.ScalefactorStart <= bytes.Length * 8
                && Crc16.ComputeBits(bytes, audio.AllocationStart, audio.ScalefactorStart - audio.AllocationStart, Crc16.ComputeBits(bytes, 16, 16)) == stored;
        }

        int coverage = header.CrcCoverage;
        return coverage >= 0 && 6 + coverage <= bytes.Length && Crc16.Compute(bytes.AsSpan(6, coverage), Crc16.Compute(bytes.AsSpan(2, 2))) == stored;
    }

    // Whether count consecutive frames from position are each well-formed (IsWellFormedFrame).
    private static bool IsWellFormedRun(BlockReader blocks, long position, int count, int freeLength, bool isReal = false)
    {
        for (int i = 0; i < count; i++)
        {
            blocks.TryReadUInt32(position, out uint raw);
            var header = new MpegHeader(raw);
            int length = header.FrameLength(freeLength);
            if (!IsWellFormedFrame(blocks.Read(position, length), isReal ? header.WithFrameLength(length) : header, allowsRealEncoderValues: false))
            {
                return false;
            }

            position += length;
            position += ZeroBytesBefore(blocks, position, blocks.End);
        }

        return true;
    }

    // Whether a frame holds what its header promises: in Layers I and II audio data that fits the frame (ISO/IEC 11172-3 2.4.1.5,
    // 2.4.1.6) without the forbidden Layer I allocation 15; in Layer III side information that fits the frame, shows none of the
    // problems CheckSideInfo reports and declares no more main data than the frame and the reservoir before it can hold. bytes are the
    // whole frame, and header has its length where that gives the bitrate (WithFrameLength). allowsRealEncoderValues lets pass what real
    // streams can hold throughout: the Layer I allocation 15 where the frame fits it (Xing's tompg writes it, fixture
    // external-xing-layer1), and the two Layer III problems that only libmad rejects (stereo block types that differ, scfsi with short
    // blocks).
    private static bool IsWellFormedFrame(byte[] bytes, MpegHeader header, bool allowsRealEncoderValues)
    {
        int length = bytes.Length;
        if (header.Layer == 1)
        {
            var audio = Layer1AudioData.Read(bytes, header);
            return audio.End <= length * 8
                && (allowsRealEncoderValues || !audio.Coded().Any(c => audio.Allocation[c.Channel, c.Subband] == Layer1AudioData.ForbiddenAllocation));
        }

        if (header.Layer == 2)
        {
            return Layer2AudioData.Read(bytes, header).End <= length * 8;
        }

        int offset = 4 + (header.IsProtected ? 2 : 0);
        int size = Layer3SideInfo.Size(header);
        var info = offset + size <= length ? Layer3SideInfo.Read(bytes[offset..(offset + size)], header) : null;
        return info is not null && !HasSideInfoProblems(info, allowsRealEncoderValues) && info.MainDataLength <= length - offset - size + info.MainDataBegin.Value;
    }

    // What a frame record keeps of the frame's bytes, in the ByteStore, to build its nodes from.
    private enum FrameData : byte
    {
        None,

        // Layer III side information.
        SideInfo,

        // The whole frame, which carries a Xing, Info or VBRI header and is not audio.
        VbrHeader,

        // Layer I audio data up to the samples.
        Layer1,

        // Layer II audio data up to the samples, then the bytes of a multichannel candidate.
        Layer2,

        // A gap of zero bytes between two frames of a chain, which is no loss of sync.
        ZeroBytes,

        // The bytes of a DCC-Studio record after its frame, which are no loss of sync either.
        Filling,

        // As Layer1, in a frame whose allocation 15 has no samples (Layer1AudioData.HasEmptyAllocation15), which the stored bytes do not reach far enough to show.
        Layer1EmptyAllocation15,
    }

    // A frame or, with a zero header (never a valid one), a gap, in 48 bytes: all a region keeps per
    // frame until its nodes are asked for, so a long file costs little more than the records. Crc and
    // ComputedCrc are -1 when absent. MainDataBegin, MainDataLength and Earlier give where a Layer III
    // frame's main data starts, how long it is and how much of it lies in earlier frames;
    // ReservoirFill, the bytes in the bit reservoir when the frame starts. Data and DataLength place
    // the bytes kept for its nodes in the ByteStore, and MultichannelLength those of a Layer II
    // multichannel candidate after them. IsTruncated marks a frame the data ends inside.
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Entry
    {
        private const byte HasCrcFlag = 1;
        private const byte HasComputedCrcFlag = 2;
        private const byte TruncatedFlag = 4;
        private const byte CandidateFlag = 8;
        private const byte UndefinedScalefactorFlag = 16;
        private const byte UnreadableFlag = 32;
        private const byte MainDataFlag = 64;
        private const byte HeaderMainDataFlag = 128;
        private const ushort InDoubtFlag = 256;
        private const ushort FailedElementFlag = 512;
        private const ushort UnreadElementFlag = 1024;

        private readonly ushort _crc;
        private readonly ushort _computedCrc;
        private readonly ushort _dataLength;
        private readonly ushort _multichannelLength;
        private readonly ushort _mainDataBegin;
        private readonly ushort _mainDataLength;
        private readonly ushort _earlier;
        private readonly ushort _reservoirFill;
        private readonly ushort _codedLines;
        private readonly ushort _intensityLine;
        private readonly uint _runsBefore;
        private readonly uint _runsAfter;
        private readonly ushort _flags;

        public Entry(long offset, long length, uint header)
        {
            Offset = offset;
            Length = length;
            Header = header;
        }

        public long Offset { get; }

        public long Length { get; }

        public uint Header { get; }

        public uint Data { get; init; }

        public FrameData DataKind { get; init; }

        public bool IsGap => Header == 0;

        public long End => Offset + Length;

        // Frames are at most a few kilobytes and main data at most 2,048 bytes, so 16 bits hold
        // every length and count below.
        public int Crc
        {
            get => (_flags & HasCrcFlag) != 0 ? _crc : -1;
            init => (_crc, _flags) = value >= 0 ? ((ushort)value, (ushort)(_flags | HasCrcFlag)) : (_crc, _flags);
        }

        public int ComputedCrc
        {
            get => (_flags & HasComputedCrcFlag) != 0 ? _computedCrc : -1;
            init => (_computedCrc, _flags) = value >= 0 ? ((ushort)value, (ushort)(_flags | HasComputedCrcFlag)) : (_computedCrc, _flags);
        }

        // The frame states a CRC and the bytes it covers are there, and the two differ: the check the frame's tally counts as failed.
        public bool FailsCrc => Crc >= 0 && ComputedCrc >= 0 && Crc != ComputedCrc;

        public bool IsTruncated
        {
            get => (_flags & TruncatedFlag) != 0;
            init => _flags = value ? (ushort)(_flags | TruncatedFlag) : _flags;
        }

        // No checksum has to fail for the frame to be wrong: no header follows where it ends, its channel mode is not its neighbors', or it could not be read. What is wrong
        // may be in the main data it holds for later frames too.
        public bool IsInDoubt
        {
            get => (_flags & InDoubtFlag) != 0;
            init => _flags = value ? (ushort)(_flags | InDoubtFlag) : _flags;
        }

        // An mp3PRO element that starts in the frame fails its CRC: the frame counts as one whose own CRC fails.
        public bool HoldsFailedElement
        {
            get => (_flags & FailedElementFlag) != 0;
            init => _flags = value ? (ushort)(_flags | FailedElementFlag) : _flags;
        }

        // An mp3PRO element that starts in the frame cannot be read although no checksum of it fails: the frame counts as one in doubt.
        public bool HoldsUnreadElement
        {
            get => (_flags & UnreadElementFlag) != 0;
            init => _flags = value ? (ushort)(_flags | UnreadElementFlag) : _flags;
        }

        public bool IsMultichannelCandidate
        {
            get => (_flags & CandidateFlag) != 0;
            init => _flags = value ? (ushort)(_flags | CandidateFlag) : _flags;
        }

        // Whether the frame's multichannel data hold a scalefactor index of 63.
        public bool HasMultichannelUndefinedScalefactor
        {
            get => (_flags & UndefinedScalefactorFlag) != 0;
            init => _flags = value ? (ushort)(_flags | UndefinedScalefactorFlag) : _flags;
        }

        // A complete frame whose syntax the parser cannot read (the walk of its coded data fails): its samples are lost.
        public bool IsUnreadable
        {
            get => (_flags & UnreadableFlag) != 0;
            init => _flags = value ? (ushort)(_flags | UnreadableFlag) : _flags;
        }

        // The count of main-data runs recorded before the frame's own, which the deferred feed of a stream (mp3PRO's candidates) gathers its main data from, and whether
        // the reservoir placed those bytes (the frame's main data are available to a decoder).
        public int RunsBefore { get => (int)_runsBefore; init => _runsBefore = (uint)value; }

        public int RunsAfter { get => (int)_runsAfter; init => _runsAfter = (uint)value; }

        public bool HasMainData
        {
            get => (_flags & MainDataFlag) != 0;
            init => _flags = value ? (ushort)(_flags | MainDataFlag) : _flags;
        }

        // The frame's main data begin in the VBR header frame before it. The plain decoder withholds it, as mpg123 and FFmpeg skip that frame; MP3 Surround's feeds it,
        // as its reference decoder keeps the header frame's bytes in the reservoir.
        public bool HasMainDataInHeaderFrame
        {
            get => (_flags & HeaderMainDataFlag) != 0;
            init => _flags = value ? (ushort)(_flags | HeaderMainDataFlag) : _flags;
        }

        public int DataLength { get => _dataLength; init => _dataLength = (ushort)value; }

        public int MultichannelLength { get => _multichannelLength; init => _multichannelLength = (ushort)value; }

        public int MainDataBegin { get => _mainDataBegin; init => _mainDataBegin = (ushort)value; }

        public int MainDataLength { get => _mainDataLength; init => _mainDataLength = (ushort)value; }

        public int Earlier { get => _earlier; init => _earlier = (ushort)value; }

        public int ReservoirFill { get => _reservoirFill; init => _reservoirFill = (ushort)value; }

        // The lines of a Layer III frame's granules that the entropy pass found coded, in the 576-line scale of the highest of them, or -1 where it did not walk the frame.
        public int CodedLines { get => _codedLines - 1; init => _codedLines = (ushort)(value + 1); }

        // The lowest line, in the same scale, from which the right channel of the frame's granules codes intensity positions, or -1 where none does or the frame was not walked.
        public int IntensityLine { get => _intensityLine - 1; init => _intensityLine = (ushort)(value + 1); }

        public bool HasSideInfo => DataKind == FrameData.SideInfo;

        public bool IsVbrHeader => DataKind == FrameData.VbrHeader;

        // The kbps of a Layer II free-format frame, from its length (MpegHeader.FreeKbps), which its allocation table follows.
        public ushort FreeKbps { get; init; }

        // The frame's header, with what its record knows beyond the header's bits.
        public MpegHeader Parsed => new MpegHeader(Header) { FreeKbps = FreeKbps };

        // Bytes between frames that are no loss of sync: zero bytes of a chain, or a record's filling.
        public bool IsZeroBytes => IsGap && DataKind is FrameData.ZeroBytes or FrameData.Filling;

        public bool IsFilling => IsGap && DataKind == FrameData.Filling;

        public static Entry Gap(long offset, long length) => new(offset, length, 0);

        public static Entry ZeroBytes(long offset, long length) => new(offset, length, 0) { DataKind = FrameData.ZeroBytes };

        public static Entry Filling(long offset, long length) => new(offset, length, 0) { DataKind = FrameData.Filling };
    }

    // "0x" and the file offset of the image position; map is where the image lies in the file where that is not its own offsets (null where it is).
    private static string At(ImageMap? map, long position) => $"0x{(map?.FileOf(position) ?? position):X}";

    private static string Frames(int count) => count == 1 ? "1 frame" : $"{Counts.Number(count)} frames";

    // The count of frames with the verb that agrees with it.
    private static string Frames(int count, string singular, string plural) => $"{Frames(count)} {(count == 1 ? singular : plural)}";

    private static string Times(int count) => count == 1 ? "once" : $"{Counts.Number(count)} times";

    // What a file's frames share: the bytes, the findings, and the bit reservoir with the main-data
    // runs it has recorded, which frames on both sides of a tag can own.
    private sealed record StreamState(BlockReader Blocks, FindingCollector Findings, BuildContext Build, BitReservoir Reservoir,
        List<RegionState> Regions, List<(int Index, VbrHeader Tag)> LameTags, CancellationToken Cancellation)
    {
        // The frames recorded so far, gaps not counted.
        public int FrameCount { get; set; }

        // The parse's context, for the decoding sessions, and what feeding the decoder keeps.
        public ParseContext? Context { get; set; }

        public DecodeFeed Feed { get; } = new();

        // Whether the free-format Layer II stream of the frame before takes the tables of its real bitrate.
        private bool _usesRealBitrate;
        private int _tableFrames = MaxTableFrames;

        // Decided at a stream's first frame and kept for every frame of it, over gaps, damage and a changed frame length, so that the parser reads the stream as the
        // decode session, which starts with it, was configured.
        public bool UsesRealBitrateTables(MpegHeader header, long position, int freeLength, long end)
        {
            if (!header.IsFreeFormat || header.Layer != 2)
            {
                return false;
            }

            if (Feed.Previous is not { } previous || !header.IsSameStream(previous))
            {
                _usesRealBitrate = MpegAudioParser.UsesRealBitrateTables(Blocks, position, freeLength, end, ref _tableFrames);
            }

            return _usesRealBitrate;
        }

        // The lossless frames of mp3HD that belong to a stream.
        public Mp3HdStream? Mp3Hd { get; set; }

        // The frames each VBR header describes, by the header frame's index.
        public Dictionary<int, Coverage> Coverages { get; } = [];

        // Reads check cancellation already; passes over the recorded frames only compute, so they
        // check it every few thousand frames.
        public void CheckCancellation(int frame)
        {
            if (frame % 4096 == 0)
            {
                Cancellation.ThrowIfCancellationRequested();
            }
        }
    }

    // A region's frames and gaps, First to End in the file's records, what its frames have in
    // common, and the encoder they point to and their statistics, known once every frame is read.
    private sealed class RegionState(int first)
    {
        public int First => first;

        // The stretches of a stream a container hands over in pieces, which the nodes that span the region must have as their ranges; null where the region is one run.
        public IReadOnlyList<ByteRange>? Stretches { get; set; }

        // Where the stream's image lies in the file, where it is not at its own offsets: the region's nodes are placed there.
        public ImageMap? Map { get; set; }

        // The region's own nodes as the file has them (RegionNodes placed), where the image is mapped.
        public List<Node>? Placed { get; set; }

        // Null while the region is being read.
        public int? End { get; set; }

        // Its complete audio frames: not a frame that holds a VBR header, not a truncated one.
        public int AudioFrames { get; private set; }

        public long AudioStart { get; private set; }

        public long AudioEnd { get; private set; }

        public Layer3Traits Traits { get; } = new();

        public FrameTally Tally { get; } = new();

        // Its complete Layer II frames with their audio data, and the first scalefactor with index 63
        // in them.
        public int Layer2Frames { get; set; }

        public Node? UndefinedScalefactor { get; set; }

        // The "Multilingual Audio" nodes of the streams that start in the region.
        public List<Node> Multilingual { get; } = [];

        public Node? Encoder { get; set; }

        public Node? Writer { get; set; }

        // mp3PRO or MP3 Surround, and the Original File Length block, from the ancillary data.
        public Node? Enhancement { get; set; }

        // The elements of the region's MP3 Surround streams, one scan a stream, in file order.
        public List<SurroundScan> Surrounds { get; } = [];

        // The Enhancement node's stream also carries another extension's data.
        public bool IsNamedByElements { get; set; }

        // The frames the Enhancement's signature leaves out as damaged.
        public int EnhancementLeftOut { get; set; }

        public Node? Ofl { get; set; }

        // The enhancement and OFL nodes of the region's later streams.
        public List<Node> MoreAncillary { get; } = [];

        public AncillaryScan? Ancillary { get; set; }

        public Node? Statistics { get; set; }

        // The statistics figures the stream's series are shown after.
        public Node? Distribution { get; set; }

        // The tally nodes the stream's category series and coding series are anchored to.
        public TallyNodes Nodes { get; } = new();

        public Node? MaximumFill { get; set; }

        public Node? Node { get; set; }

        public void AddAudio(in Entry frame)
        {
            AudioStart = AudioFrames == 0 ? frame.Offset : AudioStart;
            AudioEnd = frame.End;
            AudioFrames++;
        }
    }

    // What building nodes needs: every frame's and gap's record, the bytes kept for them, the
    // Layer III main-data runs, and whether the file carries the MPEG-2 multichannel extension,
    // known once every frame is read.
    private sealed class BuildContext
    {
        public ChunkedList<Entry> Frames { get; } = new();

        public ByteStore Store { get; } = new();

        // The mp3PRO scans of the regions whose streams pass the evidence test.
        public List<Mp3ProScan> ProScans { get; } = [];

        // The MP3 Surround scans of the streams named MP3 Surround, in file order.
        public List<SurroundScan> SurroundScans { get; } = [];

        // The MP3+V scans of the streams that pass the evidence test.
        public List<PlusVScan> PlusVScans { get; } = [];

        public ChunkedList<MainDataRun> Runs { get; } = new();

        // The offsets of the frames whose main data reach back over bytes that are no frame's (MainDataProblem.AcrossGap), in order: where sync was lost inside the reservoir, a decoder
        // cannot tell how many bytes of main data are missing, so what these frames read is in doubt as if it failed a checksum.
        public ChunkedList<long> AcrossGap { get; } = new();

        private bool ReadsAcrossGap(long position)
        {
            int low = 0;
            int high = AcrossGap.Count;
            while (low < high)
            {
                int mid = (low + high) >>> 1;
                if (AcrossGap[mid] < position)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }

            return low < AcrossGap.Count && AcrossGap[low] == position;
        }

        public bool HasMultichannel { get; set; }

        // Whether the frames lie in the records of a DCC-Studio file (MpegAudioParser.Records.cs), with what its start states and the first frame's header.
        public bool AreRecords { get; init; }

        public int RateField { get; set; }

        public Node? RateFieldNode { get; set; }

        public MpegHeader? RecordStream { get; set; }

        // The streams with multilingual channels by their first record, their nodes where the image is mapped, and what each frame's nodes need of its data.
        public Dictionary<int, MultilingualStream> Multilingual { get; } = [];

        public Dictionary<int, Node> MultilingualPlaced { get; } = [];

        public Dictionary<long, (uint Data, ushort Length, int Bit, bool IsHalfRate, int Channels, int Table)> MultilingualFrames { get; } = [];

        // Whether the stream is one a container holds, which has no file beside it.
        public bool IsContained { get; init; }

        // The stream that announces an extension bitstream, and what the pairing gave it.
        public ExtensionState? Extension { get; set; }

        // The later streams that announce one too, and what they are told.
        public (List<int> Starts, ExtensionPairing Pairing)? ExtensionOfOthers { get; set; }

        // The stretches of a stream a container hands over in pieces, or null.
        public IReadOnlyList<ByteRange>? Stretches { get; set; }

        // Where the stream's image lies in the file, where it is not at its own offsets, or null.
        public ImageMap? Map { get; set; }

        // The image's ranges whose bytes come from packets that fail the container's checksum (MappedBytes.FailsChecksum), sorted and apart, or null.
        public IReadOnlyList<ByteRange>? Failing { get; set; }

        // PacketImage.Losses.
        public List<long>? Losses { get; set; }

        public bool FollowsLoss(long offset) => Losses is { } losses && losses.BinarySearch(offset) >= 0;

        // Why a frame's output is in doubt: "checksum failed" where the frame fails a check of its own (failsCheck) or any main-data byte it reads (its runs from index first to end, which
        // reach back into earlier frames through the reservoir) comes from a packet that fails the container's checksum or from a frame whose own CRC fails (it covers no main data, so what
        // is wrong there may be anywhere in the frame); otherwise "damaged data" where it reads out of a frame that could not be read or whose end is in doubt, or back over bytes that are no frame's, or where the
        // caller found it in doubt (docs/design/measured-bound.md). Only earlier frames count among those read: the frame's own failures are the caller's.
        public WithholdReason? DoubtOfMainData(int first, int end, long position, bool failsCheck, bool isInDoubt = false)
        {
            bool isDamaged = isInDoubt || ReadsAcrossGap(position);
            for (int i = first; i < end && !failsCheck; i++)
            {
                failsCheck = FailsContainerCheck(Runs[i].Offset, Runs[i].Length);
            }

            // Every frame main_data_begin counts through, whether or not the frame uses its bytes: a damaged header there shifts where the main data start.
            for (int i = first < end ? FrameFrom(Runs[first].Offset) : Frames.Count; i < Frames.Count && Frames[i].Offset < position && !failsCheck; i++)
            {
                failsCheck = Frames[i] is { IsGap: false, FailsCrc: true } or { IsGap: false, HoldsFailedElement: true };
                isDamaged |= Frames[i] is { IsGap: false, IsInDoubt: true } or { IsGap: false, HoldsUnreadElement: true };
            }

            return failsCheck ? WithholdReason.ChecksumFailed : isDamaged ? WithholdReason.DamagedData : null;
        }

        // The index of the frame that holds the byte at offset, or of the next one where none does. Frames lie in the order of their offsets.
        private int FrameFrom(long offset)
        {
            int low = 0;
            int high = Frames.Count;
            while (low < high)
            {
                int mid = (low + high) >>> 1;
                if (Frames[mid].Offset + Frames[mid].Length <= offset)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }

            return low;
        }

        // Whether any of the frame's bytes [position, position + length) comes from such a packet.
        public bool FailsContainerCheck(long position, long length)
        {
            if (Failing is not { } ranges || length <= 0)
            {
                return false;
            }

            int low = 0;
            int high = ranges.Count;
            while (low < high)
            {
                int mid = (low + high) >>> 1;
                if (ranges[mid].Offset + ranges[mid].Length <= position)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }

            return low < ranges.Count && ranges[low].Offset < position + length;
        }

        // The music CRC computed for each LAME tag, by the offset of its frame.
        public Dictionary<long, int> MusicCrcs { get; } = [];
    }

    // Neighboring frames mostly share a header, and so the text that sums it up. The nodes of a
    // region's frames and gaps are built in blocks (BlockedChildren) after its leading nodes.
    private static Node[] RegionBlock(BuildContext build, int first, int start, int length)
    {
        var nodes = new Node[length];
        var summaries = new Dictionary<uint, NodeValue>();
        for (int i = 0; i < nodes.Length; i++)
        {
            int index = first + start + i;
            ref readonly Entry entry = ref build.Frames[index];
            if (entry.IsGap)
            {
                nodes[i] = build.Map is { } gapMap ? gapMap.Place(GapNode(entry, null)) : GapNode(entry, build.Stretches);
                continue;
            }

            if (!summaries.TryGetValue(entry.Header, out NodeValue? summary))
            {
                summaries[entry.Header] = summary = entry.Parsed.Summary;
            }

            nodes[i] = build.Map is { } map ? map.Place(FrameNode(index, build, summary)) : FrameNode(index, build, summary);
        }

        return nodes;
    }

    // A Layer II frame's bytes up to its samples, the bytes of a multichannel candidate, from the
    // byte its first bit is in, and the first scalefactor with index 63, which Table B.1 leaves
    // undefined, if any.
    private sealed record Layer2Record(byte[] Audio, byte[]? Multichannel, Node? UndefinedScalefactor, bool HasMultichannelUndefinedScalefactor = false);

    // Findings of one kind are reported once per stream with a count, pointing at the first case.
    private sealed class FindingCollector(ImageMap? map)
    {
        private readonly Dictionary<string, (Severity Severity, Node? Node, int Count, Func<int, string> Message, bool IsInFile)> _aggregated = [];
        private readonly List<Finding> _immediate = [];

        // "0x" and the file offset of the image position.
        public ImageMap? Map => map;

        // Where the streams lie that are decoded with the bytes of their header frame, as MP3 Surround is, in image offsets.
        public List<(long From, long To)> HeaderFrameDecoded { get; } = [];

        public string At(long position) => MpegAudioParser.At(map, position);

        public void Add(Severity severity, string code, Node? node, Func<int, string> message) => Add(severity, code, node, message, false);

        // A finding whose node is one of the file's own, such as the container element of a claim, which the map leaves where it is.
        public void AddInFile(Severity severity, string code, Node node, Func<int, string> message) => Add(severity, code, node, message, true);

        private void Add(Severity severity, string code, Node? node, Func<int, string> message, bool isInFile)
        {
            _aggregated[code] = _aggregated.TryGetValue(code, out var existing)
                ? existing with { Count = existing.Count + 1 }
                : (severity, node, 1, message, isInFile);
        }

        public void AddNow(Severity severity, string code, string message, Node node) =>
            _immediate.Add(new Finding(severity, code, message, node));

        // map: where the image lies in the file, for a node of the image's own offsets.
        public void Flush(ParseContext context, ImageMap? map)
        {
            foreach (Finding finding in _immediate)
            {
                context.AddFinding(finding.Severity, finding.Code, finding.Message, map is null || finding.Node is null ? finding.Node : map.Place(finding.Node));
            }

            foreach ((string code, var entry) in _aggregated)
            {
                context.AddFinding(entry.Severity, code, entry.Message(entry.Count), entry.Node is { } node ? (map is null || entry.IsInFile ? node : map.Place(node)) : context.Root, entry.Count);
            }
        }
    }
}
