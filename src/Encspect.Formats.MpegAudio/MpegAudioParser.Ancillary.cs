using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Formats.MpegAudio.PlusV;

namespace Encspect.Formats.MpegAudio;

// mp3PRO, MP3 Surround and the Original File Length (OFL) block, which their encoders and
// Fraunhofer's mp3sEncoder write into the ancillary data of Layer III frames. No specification is
// public, so the rules are those of "Ancillary data" in docs/formats/mpeg-audio.md, which match
// mp3guessenc 0.27.6's output as the MPEG cross-check confirms: a frame's ancillary segment runs
// from the end of its main data, rounded up to a byte, to where the next frame's main data starts
// in the bit reservoir, and the last frame's to the end of its data. mp3PRO and MP3 Surround
// encoders start every segment with signature bits; an OFL block starts the first frame's segment.
// In mp3PRO, the OFL block counts samples at the rate an mp3PRO decoder outputs, twice the core's:
// Thomson's mp3PRO Encoder 1.1 stores 88200 samples for two seconds at 44100 Hz in a 22050 Hz
// stream (checked by hand; check_restricted_encoders.py).
public sealed partial class MpegAudioParser
{
    // More than any reservoir and frame hold, so a segment that junk has stretched is not read whole.
    private const int MaximumSearchedBytes = 1 << 16;

    // Verified elements name a stream where there are MinEnhancedSegments of them and at least one in this many segments: chance matches once in 2^24
    // byte places, at most one segment in 11,000 with the largest frames.
    private const int MinVerifiedShare = 1000;

    // A stream too short for MinEnhancedSegments is named where every one of its segments, and at least this many, has a verified element.
    private const int MinSegmentsAllVerified = 3;

    private const string PlusVName = "MP3+V (PlusV)";

    // A short stream would match mp3PRO's three signature bits by chance: 1 in 8 per frame.
    private const int MinEnhancedSegments = 8;

    // The signature, detection and OFL block belong to each stream of the region (the rules'
    // Terms); the counts the statistics show are the region's, summed over its streams.
    private static void ScanAncillary(StreamState state, RegionState region)
    {
        var scan = new AncillaryScan(state.Blocks, state.Build.Store);
        ChunkedList<Entry> frames = state.Build.Frames;
        int end = region.End ?? frames.Count;
        for (int i = region.First; i < end; i++)
        {
            state.CheckCancellation(i - region.First);
            ref readonly Entry entry = ref frames[i];
            if (!entry.IsGap)
            {
                scan.Add(entry, i);
            }
            else if (!entry.IsZeroBytes)
            {
                scan.Resync();
            }
        }

        scan.Close();
        region.Ancillary = scan;
        foreach (StreamAncillary stream in scan.Streams)
        {
            // Verified MP3 Surround elements win over MP3+V where both would match (docs/design/mp3-combinations.md).
            if (stream.Surround is { } verified && (IsNamedByElements(verified, stream.Segments) || IsDecidedSurround(state, verified)) && stream.PlusV is { } other)
            {
                if (other.HasEvidence)
                {
                    stream.ForeignPlusV = other.CountReadFrames();
                }

                stream.PlusV = null;
            }

            if (stream.PlusV is { HasEvidence: true } plusV)
            {
                state.Build.PlusVScans.Add(plusV);
                ReportPlusV(state, plusV);
                if (PlusVFramesNode(state, plusV) is { } frameList)
                {
                    region.MoreAncillary.Add(frameList);
                }
            }

            if (stream.Pro is { HasEvidence: true } pro)
            {
                state.Build.ProScans.Add(pro);
                ReportSbr(state, pro);
                if (SbrElementsNode(state, pro) is { } elements)
                {
                    region.MoreAncillary.Add(elements);
                }
            }

            if (stream.First is not null && stream.AudioFrames > 0)
            {
                Report(state, region, stream);
            }
        }
    }

    private static bool IsNamedByElements(SurroundScan surround, int segments) =>
        (surround.Verified >= MinEnhancedSegments && (long)surround.Verified * MinVerifiedShare >= segments)
        || (surround.Verified >= MinSegmentsAllVerified && surround.Verified >= segments);

    private static bool IsDecidedSurround(StreamState state, SurroundScan surround) =>
        surround.Records.Count > 0 && state.Feed.IsDecodedAsSurround(surround.Records[0].Frame);

    // Whether the frames a held stream's decision is made on name it MP3 Surround with an element to apply: two channels, and, where MP3+V's data are there as well,
    // elements enough with a right CRC-12 to win over them.
    private static bool IsDecodableSurround(StreamAncillary stream) =>
        !stream.Header.IsMono && stream.Surround is { HasDecodedRecord: true } surround
        && (IsNamedByElements(surround, stream.Segments) || (stream.PlusV is not { HasEvidence: true } && IsNamedByMarkers(surround, stream.Segments)));

    private static bool IsNamedByMarkers(SurroundScan surround, int segments) =>
        surround.Marked >= MinEnhancedSegments && surround.Marked * 4 >= segments * 3;

    // Data of an extension that the stream is not named for, or that cannot be in such a stream: what no known encoder writes, one finding a stream and extension.
    private static void ReportUnexpected(StreamState state, StreamAncillary stream, string? name)
    {
        MpegHeader header = stream.Header;
        void Add((int Frames, int First) found, Func<string, string> message)
        {
            if (found.Frames > 0)
            {
                Entry first = state.Build.Frames[found.First];
                state.Findings.AddNow(Severity.Warning, "mpeg-audio.unexpected-extension",
                    $"{message(Frames(found.Frames, "carries", "carry"))} The first is at {state.Findings.At(first.Offset)}.", FindingNode(first));
            }
        }

        string treatment = name == "MP3 Surround" ? "The stereo downmix is as it is."
            : stream.PlusV is { IsCoreAlone: true } && name == PlusVName ? "The stream is decoded as the core alone."
            : "They are written as the core alone and left out of the measurements.";
        if (name is "MP3 Surround" or "mp3PRO")
        {
            Add(stream.ForeignPlusV, frames => $"{frames} MP3+V data in a stream that is {name}; no known encoder writes both. {treatment}");
        }
        else if (name == PlusVName)
        {
            Add(stream.ForeignPro, frames => $"{frames} mp3PRO data in a stream that is MP3+V; no known encoder writes both. {treatment}");
        }

        string actual = $"this stream is {header.VersionName} Layer III at {Counts.Number(header.SampleRate)} Hz{(header.IsMono ? ", mono" : "")}. Nothing is decoded from them.";
        if (stream.StraySurround.Frames >= MinEnhancedSegments && (long)stream.StraySurround.Frames * MinVerifiedShare >= stream.Segments)
        {
            Add(stream.StraySurround, frames => $"{frames} MP3 Surround data, which belong to MPEG-1 Layer III at 44,100 or 48,000 Hz with two channels; {actual}");
        }

        Add(stream.StrayPlusV, frames => $"{frames} MP3+V data, which belong to MPEG-1 and MPEG-2 Layer III; {actual}");
    }

    private static void Report(StreamState state, RegionState region, StreamAncillary stream)
    {
        MpegHeader header = stream.Header;
        long start = stream.AudioStart;
        long length = stream.AudioEnd - start;
        byte[] signature = stream.Signature;
        // A stream that the decision on its first frames decodes as MP3 Surround (DecodeFeed.Settle) is named so whatever follows: the one decision, from which the
        // report, the channel count and the decoder all go.
        string? name = stream.Surround is { } held && IsDecidedSurround(state, held) ? "MP3 Surround" : stream.PlusV is { HasEvidence: true } ? PlusVName : null;
        // MP3 Surround is named by its elements alone: a marker of 16 bits or two fits filler too. Eight with a right CRC-12 (24 matching bits each) and at
        // least one in a thousand segments; without them, the marker and a length that fits, at the encoder's places, in three quarters of the segments.
        SurroundScan? surround = stream.Surround;
        // A stream that its elements decide to be mp3PRO, which the decoder follows, is named so although another extension's frames or a frame without an element break the signature, which names a
        // stream without that decision (a gated one among them).
        if (name is null && stream.Pro is { IsMp3Pro: true })
        {
            name = "mp3PRO";
        }

        if (name is null && surround is not null && (IsNamedByElements(surround, stream.Segments) || IsNamedByMarkers(surround, stream.Segments)))
        {
            name = "MP3 Surround";
        }

        bool hasSignature = stream.Segments >= MinEnhancedSegments && stream.Bytes > 0
            && !header.IsMpeg1 && (signature[0] & 0xC0) == 0xC0 && (signature[1] & 0x08) == 0x08;
        if (name is null && hasSignature)
        {
            name = "mp3PRO";
        }

        if (name is not null)
        {
            bool isSurround = name == "MP3 Surround";
            // Another extension's frames break mp3PRO's signature and lie in the byte count.
            bool isMixedPro = name == "mp3PRO" && stream.ForeignPlusV.Frames > 0;
            bool isNamedByElements = isMixedPro || (name == "mp3PRO" && !hasSignature);
            Node node = new("Enhancement", start, length, name) { Description = name == PlusVName ? ExplainPlusV.Enhancement : isSurround ? Explain.SurroundEnhancement : isMixedPro ? Explain.MixedEnhancement : isNamedByElements ? Explain.ElementEnhancement : Explain.Enhancement, Topic = name == PlusVName ? Topics.Mp3V : name == "mp3PRO" ? Topics.Mp3Pro : Topics.Mp3Surround };
            if (region.Enhancement is null)
            {
                region.EnhancementLeftOut = stream.DamagedFrames;
            }

            node.Add("Ancillary Data", start, length, Bytes(stream.Bytes), isSurround ? Explain.SurroundEnhancementBytes : isMixedPro ? Explain.MixedEnhancementBytes : Explain.EnhancementBytes);
            node.Add("Data Rate", start, length, NodeValue.Decimal(RoundHalfEven((Int128)stream.Bytes * 8 * Clock * 10, (Int128)stream.Ticks * 1000) / 10.0, 1, "kbps"), Explain.EnhancementRate);
            bool isDecodedAsSurround = isSurround && IsDecidedSurround(state, surround!);
            if (isDecodedAsSurround)
            {
                state.Findings.HeaderFrameDecoded.Add(state.Feed.OffsetsOfStream(state, surround!.Records[0].Frame));
                node.Add("Downmix", start, length, "Stereo", Explain.SurroundDownmix, Topics.Mp3Surround);
                node.Add("Output", start, length, "5.1", Explain.SurroundOutput, Topics.Mp3Surround);
            }

            if (region.Enhancement is null)
            {
                region.Enhancement = node;
                region.IsNamedByElements = isNamedByElements;
            }
            else
            {
                region.MoreAncillary.Add(node);
            }

            if (name == PlusVName)
            {
                PlusVScan plusV = stream.PlusV!;
                node.Add("Mode", start, length, plusV.IsHalfRate ? "half-rate" : "full-rate", ExplainPlusV.Mode, Topics.Mp3V);
                state.Findings.AddNow(Severity.Info, "mpeg-audio.mp3v",
                    $"The stream is MP3+V: ancillary data carry PlusV blocks that describe the upper half of the spectrum. Decoders without PlusV play only the MP3 core at {Counts.Number(header.SampleRate)} Hz.", node);
            }
            else
            {
                string carried = isMixedPro
                    ? $"its ancillary data, {Counts.Of(stream.Bytes, "byte", "bytes")} with those of the frames that carry MP3+V data, carry its spectral band replication data"
                    : $"{Counts.Of(stream.Bytes, "byte", "bytes")} of ancillary data carry its spectral band replication data";
                // Where the mp3HD data restore the stream, it is decoded from them and nothing of the elements is applied.
                bool isDecodedAsMp3Hd = surround is { Records.Count: > 0 } && state.Mp3Hd?.FirstFrame == state.Feed.StartOf(surround.Records[0].Frame);
                string message = name == "mp3PRO"
                    ? $"The stream is mp3PRO: {carried}. Decoders without mp3PRO support play only the MP3 core at {Counts.Number(header.SampleRate)} Hz, without the high frequencies."
                    : $"The stream is MP3 Surround: its {Counts.Of(stream.Bytes, "byte", "bytes")} of ancillary data hold {Counts.Of(surround!.Verified + surround.Failed, "element", "elements")} of spatial data, {Counts.Number(surround.Verified)} of them with a CRC-12 that holds, from which an MP3 Surround decoder restores 5.1 channels. {(isDecodedAsSurround
                        ? "They are decoded and measured here; decoders without MP3 Surround support play only the stereo downmix."
                        : isDecodedAsMp3Hd ? "The stream is decoded from its mp3HD data here, and the elements are not applied."
                        : "Only the stereo downmix is decoded here, as decoders without MP3 Surround support play it.")}";
                state.Findings.AddNow(Severity.Info, name == "mp3PRO" ? "mpeg-audio.mp3pro" : "mpeg-audio.mp3-surround", message, node);
                if (name == "MP3 Surround" && surround is not null && SurroundElementsNode(state, surround) is { } elementsNode)
                {
                    region.Surrounds.Add(surround);
                    state.Build.SurroundScans.Add(surround);
                    region.MoreAncillary.Add(elementsNode);
                    foreach ((SurroundRecord Record, ByteRange[] Ranges) inHeader in surround.Headers)
                    {
                        region.MoreAncillary.Add(SurroundElementNode(state.Build, inHeader.Record, inHeader.Ranges, surround.InfoElement is { } info && info.Offset == inHeader.Record.Offset ? Explain.SurroundInfoElement : Explain.SurroundHeaderElement, null, null));
                    }

                    if (!isDecodedAsSurround && !isDecodedAsMp3Hd && surround.HasDecodedRecord && state.Feed.IsWithinStreamLimit(surround.Records[0].Frame))
                    {
                        state.Findings.AddNow(Severity.Info, "mpeg-audio.mp3-surround-decoded-as-core",
                            $"No MP3 Surround element can be applied within the first {Counts.Number(DecodeFeed.HeldFrames)} frames, where the decoder's channels are decided, so the stream is decoded as the stereo downmix, although elements that can be applied follow.", node);
                    }

                    ReportSurround(state, surround, isDecodedAsMp3Hd);
                    ReportSurroundData(state, surround, isDecodedAsMp3Hd);
                    ReportSurroundMissing(state, surround, stream.ForeignPlusV.Frames > 0, isDecodedAsMp3Hd);
                }
            }
        }

        ReportUnexpected(state, stream, name);
        if (stream.Ofl is { } ofl)
        {
            int rate = ofl.IsMp3Pro ? header.SampleRate * 2 : header.SampleRate;
            Node Make(string label, NodeValue? value, string? description, string? topic = null) =>
                new(label, ofl.Offset, ofl.Length, value) { Ranges = ofl.Ranges, Description = description, Topic = topic };

            Node node = Make("Original File Length", NodeValue.Integer(ofl.Samples, "samples"), Explain.Ofl, Topics.GaplessPlayback);
            node.Add(Make("Delay", NodeValue.Integer(ofl.Delay, "samples"), Explain.OflDelay));
            node.Add(Make("Original Length", NodeValue.Integer(ofl.Samples, "samples"), Explain.OflLength));
            node.Add(Make("Sample Rate", NodeValue.Integer(rate, "Hz"), Explain.OflRate));
            node.Add(Make("Duration", Duration(ofl.Samples * (Clock / rate)), Explain.OflDuration));
            if (region.Ofl is null)
            {
                region.Ofl = node;
            }
            else
            {
                region.MoreAncillary.Add(node);
            }

            long streamSamples = stream.Samples * (rate / header.SampleRate);
            if (ofl.Delay + ofl.Samples > streamSamples)
            {
                state.Findings.AddNow(Severity.Warning, "mpeg-audio.ofl-exceeds-stream",
                    $"The Original File Length block at {state.Findings.At(ofl.Offset)} gives a delay of {Number(ofl.Delay)} and {Counts.Of(ofl.Samples, "sample", "samples")} of audio, {Number(ofl.Delay + ofl.Samples)} samples, more than the {Number(streamSamples)} of the stream.",
                    node);
            }
        }
    }

    // What the scan keeps of one stream: its first frame with side information, the signature and
    // counts of its segments, and its audio frames.
    private sealed class StreamAncillary(MpegHeader header)
    {
        public MpegHeader Header => header;

        public Entry? First { get; set; }

        public int Segments { get; set; }

        // The frames with side information.
        public int Frames { get; set; }

        // The frames whose segments the signature leaves out because the analyzer knows them
        // damaged (R2), except the overlap frames, which AddOverlap keeps apart.
        public int LeftOut { get; set; }

        private readonly List<int> _recentOverlaps = [];
        private int _earlyOverlaps;

        public void AddOverlap()
        {
            // Entries four frames back can no longer be among the last four.
            _earlyOverlaps += _recentOverlaps.RemoveAll(o => o <= Frames - LastFrames);
            _recentOverlaps.Add(Frames);
        }

        // The frames left out as damaged: an overlap frame among the stream's last four is none
        // (Encspect's test files show encoders writing one there, docs/design/mp3pro.md); it
        // stays out of the signature all the same.
        public int DamagedFrames => LeftOut + _earlyOverlaps + _recentOverlaps.Count(o => o <= Frames - LastFrames);

        private const int LastFrames = 4;

        public long Bytes { get; set; }

        // The signature of R2 and R3.
        public byte[] Signature { get; } = [0xFF, 0xFF];

        public OflBlock? Ofl { get; set; }

        // MP3 Surround's elements, where the stream is MPEG-1 Layer III at a rate its encoder writes.
        public SurroundScan? Surround { get; set; }

        // The PlusV data, where the stream is Layer III; MPEG-2.5 is scanned only to report what cannot be there.
        public PlusVScan? PlusV { get; set; }

        // Frames, and the first of them, with data of an extension that the stream is not named for.
        public (int Frames, int First) ForeignPlusV { get; set; }

        public (int Frames, int First) ForeignPro { get; set; }

        // The same for data that cannot be in a stream of this version, rate or mode.
        public (int Frames, int First) StraySurround { get; set; }

        public (int Frames, int First) StrayPlusV { get; set; }

        // mp3PRO's band replication data, where the stream is MPEG-2 Layer III at a core rate that an mp3PRO decoder accepts.
        public Mp3ProScan? Pro { get; set; }

        public int AudioFrames { get; private set; }

        public long AudioStart { get; private set; }

        public long AudioEnd { get; private set; }

        public long Ticks { get; private set; }

        public long Samples { get; private set; }

        public void AddAudio(in Entry entry)
        {
            AudioStart = AudioFrames == 0 ? entry.Offset : AudioStart;
            AudioEnd = entry.End;
            AudioFrames++;
            Ticks += MpegAudioParser.Ticks(entry);
            Samples += entry.Parsed.Samples;
        }
    }

    // Ranges holds the pieces of the file that the block's bytes lie in, in file order; Offset and
    // Length cover them.
    private sealed record OflBlock(long Offset, long Length, IReadOnlyList<ByteRange> Ranges, int Delay, long Samples, bool IsMp3Pro);

    // The ancillary segments of a region's Layer III frames in reservoir order. A VBR header frame
    // keeps its place in the reservoir but has no segment; a stream change or a frame outside the
    // reservoir ends the stream, so the frame before it keeps the rest of its data, and the next
    // frame starts a stream of its own with its own signature, counts and first frame.
    private sealed class AncillaryScan(BlockReader blocks, ByteStore store)
    {
        // Frames without data after their side information add no bytes and are not kept, so the
        // list stays bounded whatever the frame lengths.
        private readonly List<(long Stream, long File, int Length)> _areas = [];
        private StreamAncillary? _stream;
        private long _position;
        private long? _previousEnd;
        private bool _hasPrevious;
        private bool _previousIsFirst;
        private bool _previousIsTruncated;
        private bool _previousIsDamaged;
        private int _previousIndex;
        private bool _previousIsMono;
        private bool _afterResync;

        // Where the data of a VBR header frame of the stream begin in the reservoir, or -1, until the next frame says where its main data begin.
        private long _headerFrom = -1;
        private long _headerTo;
        private int _headerIndex;
        private bool _headerIsInfo;

        // Where a header frame's data begin that lie in the segment of the audio frame before it, or -1: its element is not that frame's.
        private long _surroundLimit = -1;

        // The last frame with side information, whose segment the next frame gives (its index, or -1), and whether data were lost before it.
        private int _plusVFrame = -1;
        private int _plusVChannels;
        private bool _plusVIsCut;
        private bool _plusVAfterGap;

        // Data were lost after that frame (a frame cut short or skipped).
        private bool _plusVLost;

        public List<StreamAncillary> Streams { get; } = [];

        // The bytes of all segments of the region and of its last one, the last frame's
        // ancillary data.
        public long Bytes { get; private set; }

        public long LastSegmentBytes { get; private set; }

        // The statistics' ancillary data: the bytes of the segments of the region's streams, and
        // the smallest and largest such segment that is not empty, 0 when there is none. The
        // segment of a truncated frame is left out (R5), as the audio bytes and time it is set
        // against leave the frame out, and empty segments from the smallest.
        public long AudioBytes { get; private set; }

        public long SmallestSegment { get; private set; }

        public long LargestSegment { get; private set; }

        // Bytes that are not a frame (and no zero fill) lie between the last frame and the next.
        // The bytes after a VBR header frame are no resync: no audio frame before them has a reservoir to break.
        public void Resync()
        {
            if (_hasPrevious)
            {
                _afterResync = true;
            }
        }

        public void Add(in Entry entry, int index)
        {
            var header = entry.Parsed;
            // A truncated last frame keeps its place as long as its side information is there: its
            // main data starts in the reservoir, which ends the previous frame's segment (BladeEnc
            // 0.80 to 0.83 cut the last frame short), and it has a segment of its own where its main
            // data fits what is left of it (R1).
            bool inReservoir = header.Layer == 3 && (entry.HasSideInfo || entry.IsVbrHeader);
            if (!inReservoir || _stream is not { } stream || !stream.Header.IsSameStream(header))
            {
                Close();
                if (!inReservoir)
                {
                    return;
                }

                stream = new StreamAncillary(header);
                if (header.Layer == 3 && !header.IsMpeg1 && header.SampleRate is 16000 or 22050 or 24000)
                {
                    stream.Pro = new Mp3ProScan(header.SampleRate);
                }

                if (header.Layer == 3 && header.IsMpeg1 && header.SampleRate is 44100 or 48000)
                {
                    stream.Surround = new SurroundScan();
                }

                if (header.Layer == 3)
                {
                    stream.PlusV = new PlusVScan(header.SampleRate, store);
                }

                _stream = stream;
                Streams.Add(stream);
            }

            if (IsAudio(entry))
            {
                // Only a stream whose first audio frame has two channels: the reference decoder ignores elements in a mono stream.
                if (stream.AudioFrames == 0 && header.IsMono)
                {
                    stream.Surround = null;
                }

                stream.AddAudio(entry);
            }

            long dataOffset = entry.Offset + 4 + (header.IsProtected ? 2 : 0) + Layer3SideInfo.Size(header);
            long start = _position;
            if (entry.End > dataOffset)
            {
                _areas.Add((start, dataOffset, (int)(entry.End - dataOffset)));
            }

            _position += entry.End - dataOffset;
            if (IsAudio(entry))
            {
                stream.Surround?.Cover(index);
            }

            if (!entry.HasSideInfo)
            {
                if (entry.IsVbrHeader && stream.Surround is not null)
                {
                    _headerFrom = start;
                    _headerTo = _position;
                    _headerIndex = index;
                    _headerIsInfo = IsInfoFrame(entry, header);
                    _surroundLimit = _surroundLimit < 0 ? start : _surroundLimit;
                }

                if (entry.IsVbrHeader && stream.Pro is { } vbrPro)
                {
                    ProcessElement(vbrPro, entry, index, true, start);
                }

                // A frame whose side information cannot be read ends what can be located.
                if (!entry.IsVbrHeader && stream.PlusV is not null)
                {
                    ProcessPlusV(-1, 0);
                    Await(entry, index, true);
                    ProcessPlusV(-1, 0);
                    _plusVLost = true;
                }

                return;
            }

            stream.First ??= entry;
            long begin = start - entry.MainDataBegin;
            long end = begin + entry.MainDataLength;
            // Damage the analyzer knows (R2). A failed CRC, a frame after a resync and main data
            // that begin before the stream or inside the previous frame's main data make this
            // frame's main_data_begin untrustworthy; a cut frame's side information is intact.
            bool overlaps = _hasPrevious && (begin < 0 || (_previousEnd is { } before && before > begin));
            bool afterResync = _afterResync;
            bool isBeginUnreliable = entry.FailsCrc || afterResync || overlaps;
            bool isDamaged = isBeginUnreliable || entry.IsTruncated;
            _afterResync = false;
            stream.Frames++;
            if (isDamaged)
            {
                if (overlaps && !entry.FailsCrc && !entry.IsTruncated && !afterResync)
                {
                    stream.AddOverlap();
                }
                else
                {
                    stream.LeftOut++;
                }
            }
            if (stream.Pro is { } pro)
            {
                MarkOverlap(pro, begin);
                // An element is located where it starts inside the stream, also where the frame's main data begin before it.
                long located = end >= 0 && end <= _position ? end : -1;
                // A cut frame is no complete audio frame (the statistics and series leave it out), so it has no element decision either.
                if (!entry.IsTruncated)
                {
                    ProcessElement(pro, entry, index, false, located, begin < 0 && located < 0);
                }
            }

            if (_plusVFrame >= 0)
            {
                // After a resync the last frame's segment ends with its own bytes: the next frame's main_data_begin may reach over lost ones.
                long to = afterResync ? start : begin;
                bool hasSegment = _hasPrevious && _previousEnd is { } end0 && to >= 0 && end0 <= to;
                ProcessPlusV(hasSegment ? _previousEnd!.Value : -1, to);
            }

            if (stream.PlusV is not null)
            {
                Await(entry, index, _plusVLost || afterResync || overlaps || begin < 0);
                _plusVLost = entry.IsTruncated;
            }

            ProcessHeaderElement(Math.Min(begin, _headerTo));

            // R1: the segment between the previous frame and this one is skipped where this
            // frame's main data starts before the stream or inside the previous frame's, and the
            // previous frame has none where its main data does not fit the reservoir as it stands
            // after it.
            if (_hasPrevious && _previousEnd is { } previousEnd && begin >= 0 && previousEnd <= begin)
            {
                Segment(previousEnd, begin, !_previousIsTruncated, _previousIsDamaged || isBeginUnreliable);
            }
            else if (_hasPrevious)
            {
                LoseSurround();
            }

            // Bytes that are not frames lie before this one: what its element's differences over time refer to may be among them.
            if (afterResync)
            {
                stream.Surround?.Break();
            }

            _hasPrevious = true;
            _previousIsDamaged = isDamaged;
            _previousIsFirst = entry.Offset == stream.First.Value.Offset;
            _previousIndex = index;
            _previousIsMono = header.IsMono;
            _previousIsTruncated = entry.IsTruncated;
            _previousEnd = begin >= 0 && end <= _position ? end : null;

            // main_data_begin reaches back at most 511 bytes.
            _areas.RemoveAll(a => a.Stream + a.Length <= start - 511);
        }

        // LAME's tag lies behind the side information, or two bytes further in a frame with a CRC-16.
        private bool IsInfoFrame(in Entry entry, MpegHeader header)
        {
            int at = 4 + Layer3SideInfo.Size(header);
            var bytes = new byte[at + 6];
            if (entry.Length < bytes.Length)
            {
                return false;
            }

            blocks.ReadInto(entry.Offset, bytes);
            return bytes.AsSpan(at, 4).SequenceEqual("Info"u8) || (header.IsProtected && bytes.AsSpan(at + 2, 4).SequenceEqual("Info"u8));
        }

        // The header frame's bytes up to where the next frame's main data begin: only a right CRC makes an element of what is there.
        private void ProcessHeaderElement(long to)
        {
            long from = _headerFrom;
            _headerFrom = -1;
            if (from < 0 || _stream?.Surround is not { } scan || to - from < SurroundElement.HeaderBytes)
            {
                return;
            }

            byte[] data = Read(from, (int)Math.Min(to - from, MaximumSearchedBytes));
            int at = SurroundElement.Find(data);
            bool isBeforeAudio = _headerIsInfo && (scan.FirstFrame < 0 || _headerIndex < scan.FirstFrame);
            if (at < 0)
            {
                // An Info frame before the audio is where a converter writes an element, so one without a right CRC there is damage.
                if (isBeforeAudio && SurroundElement.HasCandidate(data))
                {
                    scan.FailedInfoFrame = _headerIndex;
                }

                return;
            }

            ReadOnlySpan<byte> element = data.AsSpan(at, SurroundElement.Length(data.AsSpan(at)));
            int crc = SurroundElement.StoredCrc(element);
            IReadOnlyList<ByteRange> ranges = RangesOf(from + at, element.Length);
            uint offset = store.Add(element);
            var record = new SurroundRecord(_headerIndex, ranges[0].Offset, element.Length, offset, element.Length, crc, crc, SurroundStatus.Verified);
            scan.Headers.Add((record, [.. ranges]));
            if (isBeforeAudio)
            {
                scan.InfoElement ??= record;
            }
        }

        private void Await(in Entry entry, int index, bool isAfterGap)
        {
            _plusVFrame = index;
            _plusVChannels = entry.Parsed.IsMono ? 1 : 2;
            _plusVIsCut = entry.IsTruncated;
            _plusVAfterGap = isAfterGap;
        }

        // Hands the pending frame's segment, from the end of its main data to the next frame's main data, to the PlusV scan; from below 0
        // is a segment the reservoir cannot place.
        private void ProcessPlusV(long from, long to)
        {
            PlusVScan? plusV = _stream?.PlusV;
            if (_plusVFrame < 0 || plusV is null)
            {
                return;
            }

            int frame = _plusVFrame;
            _plusVFrame = -1;
            if (plusV.IsDead && !TryRevive(plusV, from, to))
            {
                if (HasVerifiedOther)
                {
                    plusV.Skip(frame, _plusVChannels);
                }

                return;
            }

            byte[]? data = null;
            IReadOnlyList<ByteRange>? ranges = null;
            int length = 0;
            if (from >= 0 && to >= from && !_plusVIsCut)
            {
                length = (int)(to - from);
                data = Read(from, Math.Min(length, PlusVSyntax.MaximumFrameBytes));
                ranges = RangesOf(from, data.Length);
            }

            plusV.Process(frame, data, length, ranges, _plusVAfterGap, _plusVChannels, _plusVIsCut);
        }

        // Whether another extension's verified elements name the stream.
        private bool HasVerifiedOther => _stream!.Pro is { VerifiedElements: >= MinEnhancedSegments } || _stream.Surround is { Verified: >= MinEnhancedSegments };

        // A scan that found nothing in the first frames reads on where another extension's verified elements name the stream and a segment starts with the
        // PlusV sync word, as in files joined one behind the other: four bytes a frame, only in such streams.
        private bool TryRevive(PlusVScan plusV, long from, long to)
        {
            if (from < 0 || to - from < 4 || !HasVerifiedOther)
            {
                return false;
            }

            Span<byte> head = stackalloc byte[4];
            head.Clear();
            ReadInto(from, head);
            return plusV.TryRevive(head);
        }

        // Which of mp3PRO and MP3+V a stream with both is named for: the one with more readable frames, mp3PRO's counted only where its decoder takes the stream,
        // and mp3PRO where they are equal, since its elements have a CRC.
        private void Choose()
        {
            if (_stream is not { } stream)
            {
                return;
            }

            if (stream.PlusV is { } plusV)
            {
                plusV.Finish();
                if (plusV.CoreRate < 16000)
                {
                    if (plusV.HasEvidence)
                    {
                        stream.StrayPlusV = plusV.CountReadFrames();
                    }

                    stream.PlusV = null;
                }
            }

            Func<int, bool>? isForeign = null;
            Func<int, bool>? proVerified = null;
            if (stream.PlusV is { HasEvidence: true } found)
            {
                (int Frames, int First) read = found.CountReadFrames();
                // Whether it is mp3PRO is decided at the latest in Finish below; until then only its count speaks.
                int pro = stream.Pro is { IsDecided: true, IsMp3Pro: false } or null ? 0 : stream.Pro.VerifiedElements;
                if (stream.Pro is { } candidate && candidate.VerifiedElements >= Mp3ProScan.EvidenceNeeded && candidate.EvidenceCount >= Mp3ProScan.EvidenceNeeded
                    && !candidate.IsGated && pro >= read.Frames)
                {
                    stream.ForeignPlusV = read;
                    isForeign = found.Reads;
                }
                else
                {
                    if (stream.Pro is { VerifiedElements: >= MinEnhancedSegments } other)
                    {
                        stream.ForeignPro = (other.VerifiedElements, other.FirstVerifiedFrame);
                        proVerified = other.IsVerified;
                    }

                    stream.Pro = null;
                }
            }

            if (stream.Pro is { IsDecided: false } undecided)
            {
                undecided.Finish(isForeign);
            }

            if (isForeign is not null)
            {
                stream.PlusV = null;
            }

            stream.PlusV?.Summarize(stream.ForeignPro.Frames > 0 ? proVerified : null);
        }

        public void Close()
        {
            ProcessHeaderElement(_headerTo);
            ProcessPlusV(_hasPrevious && _previousEnd is { } last ? last : -1, _position);
            if (_hasPrevious && _previousEnd is { } previousEnd)
            {
                Segment(previousEnd, _position, !_previousIsTruncated, _previousIsDamaged);
            }
            else if (_hasPrevious)
            {
                LoseSurround();
            }

            Choose();

            _afterResync = false;
            _plusVLost = false;

            _areas.Clear();
            _stream = null;
            _position = 0;
            _surroundLimit = -1;
            _previousEnd = null;
            _hasPrevious = false;
            (_proEnd, _proIndex) = (-1, -1);
        }

        // The previous frame's element cannot be read. A cut frame is left out of the statistics (R5), so it has no decision.
        private void LoseSurround()
        {
            if (!_previousIsTruncated)
            {
                _stream?.Surround?.AddLost(_previousIndex);
            }
        }

        // One segment of the reservoir: the signature (R2), the Original File Length block of the
        // first frame's segment (R3) and the counts (R1, R5); isCounted is false for the segment
        // of a truncated frame, which R5 leaves out of the statistics.
        // A segment next to a damaged frame is counted in the bytes but not in the signature (R2).
        private void Segment(long from, long to, bool isCounted, bool isLeftOut)
        {
            if (to < from || _stream is not { } stream)
            {
                LoseSurround();
                _surroundLimit = -1;
                return;
            }

            int length = (int)(to - from);
            stream.Bytes += length;
            Bytes += length;
            LastSegmentBytes = length;
            if (isCounted)
            {
                AudioBytes += length;
                if (length > 0)
                {
                    SmallestSegment = SmallestSegment == 0 ? length : Math.Min(SmallestSegment, length);
                    LargestSegment = Math.Max(LargestSegment, length);
                }
            }

            if (isCounted && stream.Surround is { } surround)
            {
                ProcessSurround(surround, from, _surroundLimit >= from && _surroundLimit < to ? (int)(_surroundLimit - from) : length);
            }
            else if (isCounted && stream.Surround is null && length >= SurroundElement.HeaderBytes
                && SurroundElement.Find(Read(from, Math.Min(length, MaximumSearchedBytes))) >= 0)
            {
                stream.StraySurround = (stream.StraySurround.Frames + 1, stream.StraySurround.Frames == 0 ? _previousIndex : stream.StraySurround.First);
            }

            _surroundLimit = -1;
            if (isLeftOut)
            {
                return;
            }

            stream.Segments++;
            byte[] signature = stream.Signature;
            if (length == 0)
            {
                signature[0] = 0;
                signature[1] = 0;
                return;
            }

            // Only the first frame's segment can hold an OFL block, up to 20 bytes in; every other
            // segment contributes its first two.
            bool mayHoldOfl = _previousIsFirst && stream.Ofl is null;
            byte[] data = Read(from, Math.Min(length, mayHoldOfl ? 20 : 2));
            if (mayHoldOfl)
            {
                if (!stream.Header.IsMpeg1 && length > 20 && data[0] == 0xE0 && data[1] == 0xBA)
                {
                    int delay = data[14] << 8 | data[15];
                    long samples = (long)data[16] << 24 | (long)data[17] << 16 | (long)data[18] << 8 | data[19];
                    stream.Ofl = BlockAt(from, 20, delay, samples, true);
                }
                else if (stream.Header.IsMpeg1 && length > 9 && data[0] == 0xB4 && data[1] is 0x04 or 0x08)
                {
                    int delay = data[1] << 8 | data[2];
                    long samples = (long)data[3] << 24 | (long)data[4] << 16 | (long)data[5] << 8 | data[6];
                    stream.Ofl = BlockAt(from, 7, delay, samples, false);
                }
            }

            signature[0] &= data[0];
            if (length >= 2)
            {
                signature[1] &= data[1];
            }
        }

        // The element of the frame's segment (docs/design/mp3-surround.md, "What the frame reader must change"): the first place of the segment that has the
        // sync pattern, a length that fits and a right CRC, since other ancillary bytes such as LAME's version string can come first. Without one, the two
        // places the encoder writes it at decide between a failed CRC, a wrong length and no element: the segment's start, or behind the Original File Length
        // block of the first frame's. A sync pattern elsewhere without a right CRC is chance.
        private void ProcessSurround(SurroundScan scan, long from, int length)
        {
            byte[] segment = length < 2 ? [] : Read(from, Math.Min(length, MaximumSearchedBytes));
            int place = _previousIsFirst && segment.Length > 10 && segment is [0xB4, 0x08, ..] ? 10 : 0;
            int at = segment.Length < SurroundElement.HeaderBytes ? -1 : SurroundElement.Find(segment);
            bool isVerified = at >= 0;
            at = isVerified ? at : place;
            ReadOnlySpan<byte> data = segment.Length <= at ? [] : segment.AsSpan(at, Math.Min(segment.Length - at, SurroundElement.MaximumBytes));
            if (!SurroundElement.HasSync(data))
            {
                scan.AddMissing(_previousIndex, _stream?.PlusV?.Reads(_previousIndex) == true);
                return;
            }

            bool hasHeader = data.Length >= SurroundElement.HeaderBytes;
            int stated = hasHeader ? SurroundElement.Length(data) : 0;
            int stored = hasHeader ? SurroundElement.StoredCrc(data) : 0;
            var status = SurroundStatus.BadLength;
            int computed = 0;
            int count = data.Length;
            if (hasHeader && stated >= SurroundElement.HeaderBytes && stated <= data.Length)
            {
                count = stated;
                computed = SurroundElement.Crc(data[SurroundElement.HeaderBytes..count]);
                status = computed == stored ? SurroundStatus.Verified : SurroundStatus.CrcFailed;
            }

            IReadOnlyList<ByteRange> ranges = RangesOf(from + at, count);
            uint offset = store.Add(data[..count]);
            scan.Add(new SurroundRecord(_previousIndex, ranges[0].Offset, count, offset, stated, stored, computed, status), ranges, at == place,
                data[..count], _previousIsMono);
        }

        // The block's bytes are contiguous in the reservoir but may not be in the file: the pieces
        // of the frame data areas they lie in, as ranges.
        private OflBlock BlockAt(long position, int count, int delay, long samples, bool isMp3Pro)
        {
            var ranges = new List<ByteRange>();
            foreach ((long stream, long file, int length) in _areas)
            {
                long low = Math.Max(position, stream);
                long high = Math.Min(position + count, stream + length);
                if (low < high)
                {
                    ranges.Add(new ByteRange(file + (low - stream), high - low));
                }
            }

            return new OflBlock(ranges[0].Offset, ranges[^1].Offset + ranges[^1].Length - ranges[0].Offset, ranges, delay, samples, isMp3Pro);
        }

        // The previous element's last byte lies in this frame's main data where it ends after the main data's start.
        private long _proEnd = -1;
        private int _proIndex = -1;

        private void MarkOverlap(Mp3ProScan pro, long begin)
        {
            if (_proEnd > begin && begin >= 0 && _proIndex >= 0 && _proIndex < pro.Records.Count)
            {
                SbrRecord record = pro.Records[_proIndex];
                record.Flags |= SbrFlags.Overlaps;
                pro.Records.Set(_proIndex, record);
            }

            _proEnd = -1;
            _proIndex = -1;
        }

        // Frames the segment from its first bytes, reads it where there is an element and hands it to the stream's scan.
        private void ProcessElement(Mp3ProScan pro, in Entry entry, int index, bool isVbrHeader, long segmentStart, bool beforeStream = false)
        {
            bool isMono = entry.Parsed.IsMono;
            long range = segmentStart < 0 ? 0 : Math.Min(_position - segmentStart, 510);
            Span<byte> head = stackalloc byte[4];
            int count = (int)Math.Min(range, 4);
            if (count > 0)
            {
                ReadInto(segmentStart, head[..count]);
            }

            SbrFraming framing = Mp3ProElement.Frame(head[..count], (int)range, isMono);
            byte[]? segment = null;
            ByteRange[]? ranges = null;
            long offset = -1;
            uint data = 0;
            if (framing.HasElement)
            {
                segment = new byte[framing.SegmentBytes];
                ReadInto(segmentStart, segment);
                data = store.Add(segment);
                IReadOnlyList<ByteRange> pieces = RangesOf(segmentStart, segment.Length);
                offset = pieces[0].Offset;
                ranges = pieces.Count > 1 ? [.. pieces] : null;
                if (!isVbrHeader)
                {
                    _proEnd = segmentStart + segment.Length;
                    _proIndex = pro.Records.Count;
                }
            }

            pro.StartsAsPlusV |= pro.FirstFrame < 0 && PlusVSyntax.StartsWithSync(head[..count]);
            pro.Process(index, isVbrHeader, isMono, framing, segment, offset, ranges, data, beforeStream);
        }

        private IReadOnlyList<ByteRange> RangesOf(long position, int count)
        {
            var ranges = new List<ByteRange>();
            foreach ((long stream, long file, int length) in _areas)
            {
                long low = Math.Max(position, stream);
                long high = Math.Min(position + count, stream + length);
                if (low < high)
                {
                    ranges.Add(new ByteRange(file + (low - stream), high - low));
                }
            }

            return ranges;
        }

        private void ReadInto(long from, Span<byte> destination)
        {
            int done = 0;
            foreach ((long stream, long file, int length) in _areas)
            {
                long low = Math.Max(from, stream);
                long high = Math.Min(from + destination.Length, stream + length);
                if (low < high)
                {
                    blocks.Read(file + (low - stream), (int)(high - low)).CopyTo(destination[done..]);
                    done += (int)(high - low);
                }
            }
        }

        private byte[] Read(long from, int count)
        {
            var bytes = new byte[count];
            int done = 0;
            foreach ((long stream, long file, int length) in _areas)
            {
                long low = Math.Max(from, stream);
                long high = Math.Min(from + count, stream + length);
                if (low < high)
                {
                    blocks.Read(file + (low - stream), (int)(high - low)).CopyTo(bytes, done);
                    done += (int)(high - low);
                }
            }

            return bytes;
        }
    }
}
