using Encspect.Core;
using Encspect.Formats.MpegAudio.Extension;

namespace Encspect.Formats.MpegAudio;

// The extension bitstream of an MPEG-2 multichannel stream (ISO/IEC 13818-3 2.5; docs/design/mpeg2-extension.md): asked of the host once, after all
// frames are read, and paired with the base frames by order, since nothing numbers either (the k-th base frame that announces an extension takes the k-th
// extension frame). After a gap in either file the lost frames are counted where only one number fits, or nothing after it is paired; a gap before the
// stream's first frame leaves the file unused.
public sealed partial class MpegAudioParser
{
    private const string Extension = "ext";

    // The pairs after a gap whose errors tell that the count of lost frames was wrong, and how many of them must show one.
    private const int PairsChecked = 8;
    private const int PairsWrong = 2;

    // The extension frames read before the rest is, so that a file that belongs to another stream costs little, and the bytes searched for the next frame
    // in the extension file, past which it is not read (docs/design/mpeg2-extension.md, "A file that does not belong").
    private const int ProbeFrames = 64;
    private const long SearchLimit = 1 << 20;

    // What is said instead of "ends early" where the file goes on after a stretch the chain does not search past (SearchLimit).
    private const string UnsearchedStretch = "has more than 1 MiB without a frame, past which it is not read";

    // A base frame paired with an extension frame: the offset of the base frame, the extension frame's index in the chain, the bytes of its data that the
    // side information reaches (in the ByteStore) and all the bytes of its data.
    private readonly record struct PairedFrame(long Offset, int Entry, uint Data, ushort Kept, ushort DataLength, long DataOffset, bool FailsCrc, bool DataFits,
        bool HasUndefinedScalefactor, bool IsLost, bool IsCut);

    // What the pairing gave the stream that starts at StreamStart.
    private sealed class ExtensionState
    {
        public required int StreamStart { get; init; }

        public required ExtensionPairing Pairing { get; init; }

        public ExtensionState With(ExtensionPairing pairing) => new()
        {
            StreamStart = StreamStart,
            Pairing = pairing,
            Frames = Frames,
            Checked = Checked,
            Failed = Failed,
            Blocks = Blocks,
        };

        // Reads the extension file, for the decoding, which needs a pair's whole data; set where the file is used.
        public BlockReader? Blocks { get; init; }

        // Whether nothing says the pairs are shifted: a difference of the two counts that no gap or cut explains does.
        public bool IsDecodable => Pairing.IsUsed && !Pairing.Problems.Any(p => p.Kind is ExtensionProblemKind.FramesShort or ExtensionProblemKind.FramesLeft);

        // Sorted by the base frame's offset; empty where the file is not used.
        public ChunkedList<PairedFrame> Frames { get; private init; } = new();

        public long Checked { get; set; }

        public long Failed { get; set; }

        public PairedFrame? Find(long offset)
        {
            int low = 0;
            int high = Frames.Count - 1;
            while (low <= high)
            {
                int middle = (low + high) >>> 1;
                long at = Frames[middle].Offset;
                if (at == offset)
                {
                    return Frames[middle];
                }

                (low, high) = at < offset ? (middle + 1, high) : (low, middle - 1);
            }

            return null;
        }
    }

    // The first stream (a run of frames of one kind) whose multichannel data the decision accepts and in which at least two of its candidate frames set
    // ext_bit_stream_present, the number of those frames, the later streams that do the same, and the index past its last record.
    private static (int Start, int End, List<int> Others) AnnouncingStream(StreamState state)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        (int Start, int End) found = (-1, -1);
        var others = new List<int>();
        int start = -1;
        MpegHeader? previous = null;
        for (int i = 0; i <= frames.Count; i++)
        {
            state.CheckCancellation(i);
            if (i < frames.Count && frames[i].IsGap)
            {
                continue;
            }

            if (start >= 0 && (i == frames.Count || (previous is { } last && !frames[i].Parsed.IsSameStream(last))))
            {
                Assessment run = Assess(state, start, i);
                if (run.Announcing >= 2 && (run.IsVerified || run.IsPossibleExtension))
                {
                    if (found.Start < 0)
                    {
                        found = (start, i);
                    }
                    else
                    {
                        others.Add(start);
                    }
                }

                start = -1;
            }

            if (i == frames.Count)
            {
                break;
            }

            previous = frames[i].Parsed;
            start = start < 0 ? i : start;
        }

        return (found.Start, found.End, others);
    }

    // The bytes that are no frames before the record start: any of them may be what is left of a lost frame, but for runs of zero bytes alone, which are
    // padding.
    private static long LeadingGap(StreamState state, int start)
    {
        long bytes = 0;
        for (int i = start - 1; i >= 0 && state.Build.Frames[i].IsGap; i--)
        {
            Entry gap = state.Build.Frames[i];
            bytes += ZeroRunEnd(state.Blocks, gap.Offset, gap.Offset + gap.Length) == gap.Offset + gap.Length ? 0 : gap.Length;
        }

        return bytes;
    }

    // The number of the stream's frames before the first one whose multichannel CRC holds without the extension bitstream, or int.MaxValue.
    private static int FramesBeforeFirstCrc(StreamState state, int start, int end)
    {
        int before = 0;
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            Entry frame = state.Build.Frames[i];
            if (frame.IsGap || frame.IsVbrHeader)
            {
                continue;
            }

            if (frame.IsMultichannelCandidate && ReadBase(state.Build, frame, frame.Parsed).Mc.IsCrcValid)
            {
                return before;
            }

            before++;
        }

        return int.MaxValue;
    }

    // Asks for the extension bitstream and pairs it, where a stream announces one. Sets BuildContext.Extension; the multichannel decision then reads
    // the joined data of the paired frames.
    private static void PairExtension(StreamState state)
    {
        if (state.Build.IsContained || state.Context is not { } context)
        {
            return;
        }

        (int start, int end, List<int> others) = AnnouncingStream(state);
        if (start < 0)
        {
            return;
        }

        ChunkedList<Entry> frames = state.Build.Frames;
        Node first = FindingNode(frames[start]);
        Companion companion = context.OpenCompanion(Extension, CompanionReport.Extension);

        ExtensionPairing? own = null;
        switch (companion.Status)
        {
            case CompanionStatus.Missing:
                own = new() { Status = ExtensionStatus.Missing, Source = companion.Source };
                string anyway = !IsDecodedFromBaseAlone(state, start, end, out int lost) ? string.Empty
                    : lost == 0 ? " Every frame's main channel data fit its base frame, so all main channels are decoded without it."
                    : $" All main channels are decoded without it, except in {Counts.Of(lost, "frame", "frames")} whose multichannel side information continues in it.";
                state.Findings.Add(Severity.Info, "mpeg-audio.extension-missing", first, _ =>
                    $"The stream announces an extension bitstream, and no {companion.Source} was found beside the file, so what it holds of the multichannel data cannot be read.{anyway}");
                break;
            case CompanionStatus.Unchecked:
                string? source = companion.Source.Length == 0 ? null : companion.Source;
                own = new() { Status = ExtensionStatus.Unchecked, Source = source, Reason = companion.Reason, IsUnreadable = companion.IsUnreadable };
                if (companion.IsUnreadable)
                {
                    state.Findings.Add(Severity.Warning, "mpeg-audio.extension-unreadable", first, _ =>
                        $"The extension bitstream {source} exists and could not be read: {companion.Reason}.");
                }
                else
                {
                    state.Findings.Add(Severity.Info, "mpeg-audio.extension-unchecked", first, _ =>
                        $"The stream announces an extension bitstream, which was not looked for: {companion.Reason}.");
                }

                break;
        }

        if (others.Count > 0)
        {
            state.Build.ExtensionOfOthers = (others, own ?? new ExtensionPairing
            {
                Status = ExtensionStatus.Unchecked,
                Source = companion.Source,
                Reason = $"{companion.Source} is read with an earlier stream of the file",
            });
            if (own is null)
            {
                state.Findings.Add(Severity.Info, "mpeg-audio.extension-unchecked", first, _ =>
                    $"{Counts.Of(others.Count, "later stream", "later streams")} of the file also {Counts.Agree(others.Count, "announces", "announce")} an extension bitstream; {companion.Source} is read with the first stream alone.");
            }
        }

        if (own is not null)
        {
            state.Build.Extension = new ExtensionState { StreamStart = start, Pairing = own };
            return;
        }

        ParseContext other = companion.Context!;
        var blocks = new BlockReader(other.Reader);
        ExtensionChain ReadChain(int maxFrames) => ExtensionChain.Read(blocks, other.Reader.Start, other.Reader.End, state.Cancellation, maxFrames, SearchLimit);

        // The probe reads 64 frames past those of the base frames before the first one whose multichannel CRC holds by itself (all, where none does), so
        // that damage at the start of the base file does not decide; no more than twice the stream's records and 64 are ever read.
        int most = (int)Math.Min((2L * (end - start)) + ProbeFrames, int.MaxValue);
        int probe = (int)Math.Min((long)FramesBeforeFirstCrc(state, start, end) + ProbeFrames, most);
        ExtensionChain chain = ReadChain(probe);
        var pairs = new PairWalk(state, chain, start, end);
        long leading = LeadingGap(state, start);
        ExtensionState result;
        if (leading > 0)
        {
            result = pairs.Reject(companion.Source, ExtensionProblemKind.PairingLost,
                $"is not used: {Counts.Of(leading, "byte that is", "bytes that are")} no frame {Counts.Agree(leading, "comes", "come")} before the stream's first frame, so it cannot be told how many frames were lost there");
        }
        else if (chain.Frames > 0 && chain.Entries[0].IsGap)
        {
            long before = chain.Entries[0].Length;
            result = pairs.Reject(companion.Source, ExtensionProblemKind.PairingLost,
                $"is not used: {Counts.Of(before, "byte that is", "bytes that are")} no extension frame {Counts.Agree(before, "comes", "come")} before its first one, so it cannot be told how many frames were lost there");
        }
        else
        {
            pairs.Walk();
            pairs.Judge(blocks);
            if (pairs.ProbeFails)
            {
                result = pairs.Reject(companion.Source, ExtensionProblemKind.Mismatch, pairs.ProbeReason);
            }
            else
            {
                if (chain.Frames == probe && chain.IsCapped && probe < most)
                {
                    chain = ReadChain(most);
                    pairs = new PairWalk(state, chain, start, end);
                    pairs.Walk();
                    pairs.Judge(blocks);
                }

                result = pairs.Finish(blocks, companion.Source);
            }
        }

        state.Build.Extension = result;
        ExtensionNodes.Add(other, chain, Continuation(state.Build, chain, result), isAlone: false);
    }

    // The pairing of the stream that starts at the record start, or null for one that announces no extension bitstream.
    private static ExtensionPairing? ExtensionOf(StreamState state, int start) =>
        state.Build.Extension is { } extension && extension.StreamStart == start ? extension.Pairing
        : state.Build.ExtensionOfOthers is { } others && others.Starts.Contains(start) ? others.Pairing
        : null;

    private static ChecksumTally[] ExtensionChecksums(StreamState state, int start) =>
        state.Build.Extension is { Pairing.IsUsed: true } extension && extension.StreamStart == start
            ? [new ChecksumTally { Name = ExtensionNodes.CrcName, Covers = ChecksumCoverage.Header, Stored = extension.Frames.Count, Checked = extension.Checked, Failed = extension.Failed }]
            : [];

    // The statistics of the extension frames that a region's frames take, or nothing where the region has none.
    private static void AddExtensionStatistics(Node node, StreamState state, RegionState region, long start, long length, long ticks)
    {
        if (state.Build.Extension is not { Pairing.IsUsed: true } extension)
        {
            return;
        }

        ChunkedList<Entry> frames = state.Build.Frames;
        int end = region.End ?? frames.Count;
        long paired = 0;
        long headerOnly = 0;
        long bytes = 0;
        var sizes = new SortedDictionary<int, int>();
        for (int i = region.First; i < end; i++)
        {
            state.CheckCancellation(i - region.First);
            if (extension.Find(frames[i].Offset) is { } pair)
            {
                int size = pair.DataLength + ExtensionChain.HeaderBytes;
                paired++;
                headerOnly += pair.DataLength == 0 ? 1 : 0;
                bytes += size;
                sizes[size] = sizes.GetValueOrDefault(size) + 1;
            }
        }

        if (paired == 0)
        {
            return;
        }

        Node extensionNode = node.Add(new Node("Extension Bitstream", start, length) { Description = Explain.ExtensionStatistics, Topic = Topics.ExtensionBitstream });
        extensionNode.Add("Frames with an Extension", start, length, NodeValue.Integer(paired, "frames", "frame"), Explain.ExtensionPaired);
        extensionNode.Add("Header-Only Frames", start, length, NodeValue.Integer(headerOnly, "frames", "frame"), Explain.ExtensionHeaderOnly);
        Node size2 = extensionNode.Add(new Node("Extension Frame Size", start, length) { Description = Explain.ExtensionFrameSize });
        size2.Add("Smallest", start, length, NodeValue.Integer(sizes.Keys.First(), "bytes", "byte"), Explain.ExtensionSizeSmallest);
        size2.Add("Most Common", start, length, NodeValue.Integer(sizes.MaxBy(s => s.Value).Key, "bytes", "byte"), Explain.ExtensionSizeMostCommon);
        size2.Add("Largest", start, length, NodeValue.Integer(sizes.Keys.Last(), "bytes", "byte"), Explain.ExtensionSizeLargest);
        if (ticks > 0)
        {
            extensionNode.Add("Extension Bitrate", start, length, NodeValue.Decimal(RoundHalfEven((Int128)bytes * 8 * Clock * 10, (Int128)ticks * 1000) / 10.0, 1, "kbps"), Explain.ExtensionBitrate);
        }
    }

    // Per audio frame the length of its extension frame (0 where it has none), and per second the bitrate of the extension frames that start in it,
    // over the playing time of the frames that start in that second, as Bitrate Over Time counts it.
    private static void AddExtensionSeries(List<Series> series, StreamState state, ExtensionState extension, int start, int end, double[] offsets,
        double[] starts, Node? anchor)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        var sizes = new double[offsets.Length];
        var bytes = new long[starts.Length];
        var ticks = new long[starts.Length];
        long time = 0;
        int n = 0;
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            ref readonly Entry frame = ref frames[i];
            if (!IsAudio(frame))
            {
                continue;
            }

            int size = extension.Find(frame.Offset) is { } pair ? pair.DataLength + ExtensionChain.HeaderBytes : 0;
            sizes[n++] = size;
            int second = (int)(time / Clock);
            bytes[second] += size;
            ticks[second] += Ticks(frame);
            time += Ticks(frame);
        }

        series.Add(new Series("Extension Frame Size", "bytes", SeriesAxis.FrameOffset, offsets, sizes, anchor)
        {
            Description = Explain.ExtensionSizeSeries,
            Concept = GraphConcept.BitDistribution,
            Quantity = "Extension Frame Size",
        });
        var rates = new double[starts.Length];
        for (int s = 0; s < rates.Length; s++)
        {
            rates[s] = ticks[s] > 0 ? (double)RoundHalfEven((Int128)bytes[s] * 8 * Clock, (Int128)ticks[s] * 1000) : 0;
        }

        series.Add(new Series("Extension Bitrate", "kbps", SeriesAxis.Seconds, starts, rates, anchor)
        {
            Description = Explain.ExtensionBitrateSeries,
            Concept = GraphConcept.BitDistribution,
            Quantity = "Extension Bitrate",
        });
    }

    // The nodes of the fields that a paired frame's multichannel data continue with, by the chain's index of the extension frame. Built in a method of
    // its own so that the node's factory captures the build alone.
    private static Func<int, Node?> Continuation(BuildContext build, ExtensionChain chain, ExtensionState result)
    {
        var frameOf = new Dictionary<int, PairedFrame>(result.Frames.Count);
        for (int i = 0; i < result.Frames.Count; i++)
        {
            frameOf[result.Frames[i].Entry] = result.Frames[i];
        }

        ChunkedList<ExtensionEntry> entries = chain.Entries;
        return index =>
        {
            if (!frameOf.TryGetValue(index, out PairedFrame pair) || IndexOfFrame(build, pair.Offset) is not (>= 0 and int frameIndex)
                || !build.Frames[frameIndex].IsMultichannelCandidate)
            {
                return null;
            }

            Entry frame = build.Frames[frameIndex];
            MpegHeader header = frame.Parsed;
            (Layer2Multichannel mc, long offset) = ReadMultichannel(build, frame, header);
            Node multichannel = mc.ToNode(0, header.SampleRate);
            AddMultilingualNodes(multichannel, build, frame, 0);
            return JoinedSplit.ExtensionPart(multichannel, entries[pair.Entry].Offset + ExtensionChain.HeaderBytes, mc.End);
        };
    }

    // The record of the frame at offset: the records are in file order.
    private static int IndexOfFrame(BuildContext build, long offset)
    {
        int low = 0;
        int high = build.Frames.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) >>> 1;
            long at = build.Frames[middle].Offset;
            if (at == offset && !build.Frames[middle].IsGap)
            {
                return middle;
            }

            (low, high) = at < offset || (at == offset) ? (middle + 1, high) : (low, middle - 1);
        }

        return -1;
    }

    // The joined string of a base frame's candidate bytes and the extension data: the base part up to where its n_ad_bytes of MPEG-1 ancillary data
    // begin (2.5.1.9), then ext_data (2.5.1.12.3). The candidate bytes may end earlier, with the side information, so the rest reads as zeros.
    private static byte[] Join(ReadOnlySpan<byte> candidate, int baseEnd, ReadOnlySpan<byte> extensionData)
    {
        int basePart = Math.Max(baseEnd / 8, 0);
        var joined = new byte[basePart + extensionData.Length];
        candidate[..Math.Min(basePart, candidate.Length)].CopyTo(joined);
        extensionData.CopyTo(joined.AsSpan(basePart));
        return joined;
    }

    // The walk over a stream's frames and the chain's entries that pairs them, and what it finds.
    private sealed class PairWalk(StreamState state, ExtensionChain chain, int start, int end)
    {
        private readonly List<(int Frame, int Entry, bool IsAfterGap, bool? IsBad)> _pairs = [];
        private readonly List<(uint Data, ushort Kept, bool DataFits, bool HasUndefinedScalefactor)> _read = [];
        private int _next;
        private int _missingEarlier;
        private bool _isAfterGap;
        private bool _isLost;
        private long _announcing;
        private long _missing;
        private long _short;
        private long _lost;
        private long _left;
        private int _firstAnnouncing = -1;
        private int _firstMissing = -1;
        private int _firstLost = -1;

        private long Readable => _pairs.Count(p => p.IsBad == false);

        // Whether none of the pairs can be read, so that the rest of the file need not be.
        public bool ProbeFails => Readable == 0;

        public string ProbeReason
        {
            get
            {
                long compared = _pairs.Count(p => p.IsBad is not null);
                return chain.Frames == 0 ? "holds no extension frame, so it is not used"
                    : compared == 0 ? "holds no extension frame that can be paired with a frame of the stream, so it is not used"
                    : $"fits none of the first {Counts.Of(compared, "frame that announces", "frames that announce")} an extension, so it is not used";
            }
        }

        public void Walk()
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            bool announces = true;
            MpegHeader? previous = null;
            long previousLength = 0;

            for (int i = start; i < end; i++)
            {
                state.CheckCancellation(i - start);
                Entry frame = frames[i];
                if (frame.IsGap)
                {
                    if (!frame.IsZeroBytes && previous is { } before)
                    {
                        PassGap(frame.Length, i, previousLength, before);
                    }

                    continue;
                }

                if (frame.IsVbrHeader)
                {
                    continue;
                }

                if (!IsCut(frame))
                {
                    previous = frame.Parsed;
                    previousLength = frame.Length;
                }

                if (frame.IsMultichannelCandidate)
                {
                    Layer2Multichannel mc = ReadBase(state.Build, frame, frame.Parsed).Mc;
                    if (mc.IsCrcValid || (!mc.Fits && mc.HasExtension && !mc.HasAncillaryOverflow))
                    {
                        announces = mc.HasExtension;
                    }
                }

                if (!announces)
                {
                    continue;
                }

                _announcing++;
                _firstAnnouncing = _firstAnnouncing < 0 ? i : _firstAnnouncing;
                Take(i);
            }

            if (!_isLost)
            {
                for (int i = _next; i < chain.Entries.Count; i++)
                {
                    _left += chain.Entries[i].IsGap ? 0 : 1;
                }
            }
        }

        // Passes over the frames that a gap of the base file at record index held, where only one number of them fits its bytes.
        private void PassGap(long gap, int index, long lengthBefore, MpegHeader before)
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            int next = index + 1;
            while (next < end && (frames[next].IsGap || frames[next].IsVbrHeader))
            {
                next++;
            }

            bool isLast = next >= end;
            long lengthAfter = isLast || IsCut(frames[next]) ? lengthBefore : frames[next].Length;
            long padding = isLast || IsCut(frames[next]) ? before.Padding : frames[next].Parsed.Padding;

            // A padded frame is one byte longer; only 44.1 kHz streams pad MPEG-1 Layer II frames.
            int slack = before.SampleRate == 44100 ? 1 : 0;
            int count = CountFrames(gap, lengthBefore - (before.Padding != 0 ? 1 : 0), lengthAfter - (padding != 0 ? 1 : 0), slack);
            if (count >= 0)
            {
                Skip(count);
                _isAfterGap = true;
            }
            else if (!isLast)
            {
                _isLost = true;
            }
        }

        // The number of frames of the two lengths (those of the frames beside the gap) that fill gap bytes, or -1 where none or more than one does.
        private static int CountFrames(long gap, long first, long second, int slack)
        {
            if (first <= 0 || second <= 0)
            {
                return -1;
            }

            long found = -1;
            for (long i = 0; i * first <= gap; i++)
            {
                long rest = gap - (i * first);
                for (long j = Math.Max((rest / second) - 1, 0); j <= rest / second; j++)
                {
                    long n = i + j;
                    if (n > 0 && rest - (j * second) <= n * slack)
                    {
                        if (found >= 0 && found != n)
                        {
                            return -1;
                        }

                        found = n;
                    }
                }

                if (first == second)
                {
                    break;
                }
            }

            return found <= int.MaxValue ? (int)found : -1;
        }

        // The frames a gap of the extension file holds: the frames on both sides of it have one length and it is a multiple of that, or -1.
        private int CountInGap(int index)
        {
            ChunkedList<ExtensionEntry> entries = chain.Entries;
            if (index == 0 || index + 1 >= entries.Count)
            {
                return -1;
            }

            ExtensionEntry before = entries[index - 1];
            ExtensionEntry after = entries[index + 1];
            ExtensionEntry gap = entries[index];
            return !before.IsGap && !after.IsGap && before.Declared == after.Declared && gap.Length % before.Declared == 0 ? (int)(gap.Length / before.Declared) : -1;
        }

        // Whether bytes that are no whole frames follow the frame at index where no sync word stands at its stated end: it may have gained bytes, so what it
        // holds may be read shifted. A gap of a whole number of frames says nothing against the frame before it.
        private bool HasGrown(BlockReader blocks, int index)
        {
            ChunkedList<ExtensionEntry> entries = chain.Entries;
            if (index + 1 >= entries.Count || !entries[index + 1].IsGap || entries[index].IsTruncated || ExtensionChain.HasSync(blocks, entries[index].End))
            {
                return false;
            }

            return index + 2 < entries.Count ? CountInGap(index + 1) < 0 : entries[index + 1].Length % entries[index].Declared != 0;
        }

        // Passes over the extension frames of count base frames that are lost.
        private void Skip(int count)
        {
            while (count > 0 && !_isLost && _next < chain.Entries.Count)
            {
                if (chain.Entries[_next].IsGap)
                {
                    int held = CountInGap(_next);
                    if (held < 0)
                    {
                        _isLost = true;
                        return;
                    }

                    _missingEarlier += Math.Max(held - count, 0);
                    count -= Math.Min(held, count);
                }
                else
                {
                    count--;
                }

                _next++;
            }
        }

        // Gives the base frame at index its extension frame.
        private void Take(int index)
        {
            if (!_isLost && _missingEarlier == 0 && _next < chain.Entries.Count && chain.Entries[_next].IsGap)
            {
                int held = CountInGap(_next);
                if (held < 0)
                {
                    _isLost = true;
                }
                else
                {
                    _missingEarlier = held;
                    _next++;
                    _isAfterGap = true;
                }
            }

            if (_isLost)
            {
                _lost++;
                _firstLost = _firstLost < 0 ? index : _firstLost;
                return;
            }

            if (_missingEarlier > 0)
            {
                _missingEarlier--;
                _missing++;
                _firstMissing = _firstMissing < 0 ? index : _firstMissing;
                return;
            }

            if (_next >= chain.Entries.Count)
            {
                // A file that ends inside a frame says where it ends; one that ends between frames says nothing.
                if (chain.Entries.Count > 0 && chain.Entries[chain.Entries.Count - 1].IsTruncated)
                {
                    _missing++;
                    _firstMissing = _firstMissing < 0 ? index : _firstMissing;
                }
                else
                {
                    _short++;
                }

                return;
            }

            _pairs.Add((index, _next++, _isAfterGap, null));
            _isAfterGap = false;
        }

        // Reads every pair's joined data: a pair is bad where the multichannel CRC fails or the data run past the joined string. Where two of the first
        // eight pairs after a gap are bad, the count of lost frames was wrong, and nothing after that gap is paired. A base frame that holds no
        // multichannel data says nothing about its pair.
        public void Judge(BlockReader blocks)
        {
            int? gapAt = null;
            int checkedPairs = 0;
            int bad = 0;
            for (int p = 0; p < _pairs.Count; p++)
            {
                state.CheckCancellation(p);
                (int index, int entry, bool isAfterGap, _) = _pairs[p];
                if (isAfterGap)
                {
                    (gapAt, checkedPairs, bad) = (p, 0, 0);
                }

                bool? isBad = Read(blocks, state.Build.Frames[index], entry);
                _pairs[p] = (index, entry, isAfterGap, isBad);
                if (gapAt is { } from && checkedPairs < PairsChecked && isBad is not null)
                {
                    checkedPairs++;
                    bad += isBad.Value ? 1 : 0;
                    if (bad >= PairsWrong)
                    {
                        _lost += _pairs.Count - from;
                        _firstLost = _firstLost < 0 ? _pairs[from].Frame : Math.Min(_firstLost, _pairs[from].Frame);
                        _left = 0;
                        _short = 0;
                        _pairs.RemoveRange(from, _pairs.Count - from);
                        _read.RemoveRange(from, _read.Count - from);
                        return;
                    }
                }
            }
        }

        // Reads one pair and keeps what the side information reaches past the base part. The extension CRC holds over 128 bits, as the encoder writes it
        // (the frame's own reading), or over ext_data alone where the pair shows that it ends earlier, as 13818-3 2.5.2.10 words it. Whether the pair is bad, or null where the base frame holds no multichannel data.
        private bool? Read(BlockReader blocks, in Entry frame, int index)
        {
            if (!frame.IsMultichannelCandidate)
            {
                _read.Add((0, 0, true, false));
                return null;
            }

            ExtensionEntry entry = chain.Entries[index];
            (Layer2Multichannel alone, byte[] candidate, int[,] allocation, int startBit, int endBit) = ReadCandidate(state.Build, frame, frame.Parsed);
            byte[] data = entry.DataLength > 0 ? blocks.Read(entry.Offset + ExtensionChain.HeaderBytes, entry.DataLength) : [];
            byte[] joined = Join(candidate, alone.End, data);
            var mc = Layer2Multichannel.Read(joined, startBit, endBit, allocation, frame.Parsed.SampleRate, data.Length * 8);
            bool fits = true;
            bool undefined = false;
            int kept = Math.Clamp((mc.SideInfoEnd - mc.End + 7) / 8, 0, data.Length);
            if (mc.IsCrcValid)
            {
                mc.ReadData(joined);
                (fits, undefined) = (mc.DataFits, mc.HasUndefinedScalefactor);

                // The multilingual data are not read, so with them the end of ext_data is not known.
                if (!entry.IsCrcValid && mc.MultilingualChannels == 0 && !entry.IsTruncated)
                {
                    chain.Entries.Set(index, entry.WithCrc(ExtensionChain.CrcHolds(blocks, entry, Math.Clamp(mc.DataEnd - mc.End, 0, data.Length * 8))));
                }
            }

            // Only what the side information reaches is kept, as the base part's own bytes are.
            _read.Add((state.Build.Store.Add(data.AsSpan(0, kept).ToArray()), (ushort)kept, fits, undefined));
            return !mc.IsCrcValid || !fits;
        }

        // The file is not used: one finding says why, and the pairing holds one problem.
        public ExtensionState Reject(string source, ExtensionProblemKind kind, string why, long count = 1)
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            Node at = FindingNode(frames[_firstAnnouncing < 0 ? start : _firstAnnouncing]);
            state.Findings.Add(Severity.Warning, "mpeg-audio.extension-mismatch", at, _ => $"The extension bitstream {source} {why}.");
            return new ExtensionState
            {
                StreamStart = start,
                Pairing = new()
                {
                    Status = ExtensionStatus.Inconsistent,
                    Source = source,
                    Problems = [new ExtensionProblem(kind, count, at)],
                },
            };
        }

        public ExtensionState Finish(BlockReader blocks, string source)
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            Node Node(int index) => FindingNode(frames[index < 0 ? start : index]);
            long readable = Readable;
            long silent = _pairs.Count(p => p.IsBad is null);
            long announced = _announcing - silent;
            if (readable * 2 < announced)
            {
                // Where most pairs that exist fit, the file is the stream's and too few frames have one.
                bool isOwn = readable > 0 && readable * 2 >= _pairs.Count - silent;
                return !isOwn
                    ? Reject(source, ExtensionProblemKind.Mismatch, $"fits fewer than half of the frames that announce an extension ({Counts.Number(readable)} of {Counts.Number(announced)}), so it is not used")
                    : _lost > 0
                        ? Reject(source, ExtensionProblemKind.PairingLost, $"is not used: only {Counts.Number(readable)} of the {Counts.Number(announced)} frames that announce an extension can be paired, the rest lying after a gap whose lost frames cannot be counted")
                        : Reject(source, _short > 0 ? ExtensionProblemKind.FramesShort : ExtensionProblemKind.FramesMissing,
                            $"{(chain.IsCapped ? UnsearchedStretch : "ends early")}: it fits {Counts.Number(readable)} of the {Counts.Number(announced)} frames that announce an extension, so it is not used", announced - readable);
            }

            int crcFailures = 0;
            int firstFailure = -1;
            int firstCut = -1;
            int cuts = 0;
            int cutInFile = 0;
            int grown = 0;
            long badPairs = 0;
            int firstBad = -1;
            var result = new ExtensionState { StreamStart = start, Pairing = new() { Status = ExtensionStatus.Consistent, Source = source }, Blocks = blocks };
            for (int p = 0; p < _pairs.Count; p++)
            {
                (int index, int entry, _, bool? isBad) = _pairs[p];
                ExtensionEntry extension = chain.Entries[entry];
                if (!extension.IsTruncated || extension.IsCrcValid)
                {
                    result.Checked++;
                    result.Failed += extension.IsCrcValid ? 0 : 1;
                }

                if (!extension.IsCrcValid && !extension.IsTruncated)
                {
                    crcFailures++;
                    firstFailure = firstFailure < 0 ? index : firstFailure;
                }

                if (extension.IsTruncated)
                {
                    cuts++;
                    firstCut = firstCut < 0 ? index : firstCut;
                }
                if (isBad == true)
                {
                    badPairs++;
                    firstBad = firstBad < 0 ? index : firstBad;
                }

                // A frame cut in the middle of the file has lost bytes at an unknown place, so what follows them is read shifted, however much of it "fits"; one the
                // file ends inside holds what it holds.
                bool isCutInFile = extension.IsTruncated && entry < chain.Entries.Count - 1;
                bool isGrown = HasGrown(blocks, entry);
                cutInFile += isCutInFile ? 1 : 0;
                grown += isGrown ? 1 : 0;
                bool isLost = isCutInFile || isGrown;
                (uint data, ushort kept, bool fits, bool undefined) = _read[p];
                result.Frames.Add(new PairedFrame(frames[index].Offset, entry, data, kept, (ushort)extension.DataLength, extension.Offset + ExtensionChain.HeaderBytes,
                    !extension.IsCrcValid && !extension.IsTruncated, fits, undefined, isLost, extension.IsTruncated));
            }

            var problems = new List<ExtensionProblem>();
            void Problem(ExtensionProblemKind kind, long count, int index)
            {
                if (count > 0)
                {
                    problems.Add(new ExtensionProblem(kind, count, Node(index)));
                }
            }

            Problem(ExtensionProblemKind.ChecksumsFail, crcFailures, firstFailure);
            Problem(ExtensionProblemKind.PairsFail, badPairs, firstBad);
            Problem(ExtensionProblemKind.FramesMissing, _missing, _firstMissing);
            Problem(ExtensionProblemKind.FramesShort, _short, _firstAnnouncing);
            Problem(ExtensionProblemKind.PairingLost, _lost, _firstLost);
            Problem(ExtensionProblemKind.FramesLeft, _left, _firstAnnouncing);
            Problem(ExtensionProblemKind.Junk, chain.Gaps, _pairs.Count > 0 ? _pairs[0].Frame : -1);
            Problem(ExtensionProblemKind.Truncated, cuts, firstCut);
            bool arePairsDecoded = _short == 0 && _left == 0;
            Report(crcFailures, firstFailure, firstCut, cuts, arePairsDecoded ? cutInFile : 0, arePairsDecoded ? grown : 0);
            return result.With(new()
            {
                Status = problems.Count == 0 ? ExtensionStatus.Consistent : ExtensionStatus.Inconsistent,
                Source = source,
                IsUsed = true,
                Problems = problems,
            });
        }

        private void Report(int crcFailures, int firstFailure, int firstCut, int cuts, int lostToCuts, int lostToGrowth)
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            FindingCollector findings = state.Findings;

            // What happens to a stream whose pairs may be shifted.
            string shifted = _short == 0 && _left == 0 ? string.Empty
                : IsDecodedFromBaseAlone(state, start, end, out int continued)
                    ? continued == 0 ? "the pairs are not used in decoding: every frame's main channel data fit its base frame, so all main channels are decoded from the base frames alone"
                    : $"the pairs are not used in decoding: all main channels are decoded from the base frames alone, except in {Counts.Of(continued, "frame", "frames")} whose multichannel side information continues in the extension bitstream"
                : "the stream is decoded as its stereo base alone";
            void Add(string code, int index, long count, Func<string, string> message)
            {
                long offset = frames[index < 0 ? start : index].Offset;
                string text = message(findings.At(offset));
                findings.Add(Severity.Warning, code, FindingNode(frames[index < 0 ? start : index]), _ => text);
            }

            if (crcFailures > 0)
            {
                Add("mpeg-audio.extension-crc-mismatch", firstFailure, crcFailures, at =>
                    $"{Counts.Of(crcFailures, "extension frame", "extension frames")} {Counts.Agree(crcFailures, "fails its", "fail their")} CRC, the first paired with the frame at {at}.");
            }

            if (chain.Gaps > 0)
            {
                Add("mpeg-audio.extension-junk", _pairs.Count > 0 ? _pairs[0].Frame : -1, chain.Gaps, _ =>
                    $"The extension bitstream holds bytes that are no extension frame in {Counts.Of(chain.Gaps, "place", "places")}.{(lostToGrowth == 0 ? string.Empty : $" {Counts.Of(lostToGrowth, "frame before such bytes is", "frames before such bytes are")} decoded from the base frame alone, where that holds the data whole, since {Counts.Agree(lostToGrowth, "its extension frame", "their extension frames")} may have gained them.")}");
            }

            if (firstCut >= 0)
            {
                string lost = lostToCuts == 0 ? string.Empty
                    : $" {Counts.Of(lostToCuts, "frame is", "frames are")} decoded from the base frame alone, where that holds the data whole: where a frame cut in the middle of the file lost its bytes is not known.";
                Add("mpeg-audio.extension-truncated", firstCut, cuts, at =>
                    $"{Counts.Of(cuts, "extension frame is", "extension frames are")} cut short of the length {Counts.Agree(cuts, "it states", "they state")}, {(cuts == 1 ? string.Empty : "the first ")}paired with the frame at {at}.{lost}");
            }

            if (_missing > 0)
            {
                Add("mpeg-audio.extension-frames-missing", _firstMissing, _missing, at =>
                    $"{Counts.Of(_missing, "frame that announces", "frames that announce")} an extension {Counts.Agree(_missing, "has", "have")} no extension frame, the first at {at}.");
            }

            if (_short > 0)
            {
                Add("mpeg-audio.extension-frames-missing", _firstAnnouncing, _short, _ =>
                    $"{(chain.IsCapped ? $"The extension bitstream {UnsearchedStretch}: the frames read are {Counts.Of(_short, "frame", "frames")} fewer than the stream takes" : $"The extension bitstream holds {Counts.Of(_short, "frame", "frames")} fewer than the stream takes, and no gap or cut explains it")}: where {Counts.Agree(_short, "it is", "they are")} missing is not known, so frames may be paired with the wrong extension frame, and {shifted}.");
            }

            if (_lost > 0)
            {
                Add("mpeg-audio.extension-frames-missing", _firstLost, _lost, at =>
                    $"{Counts.Of(_lost, "frame is", "frames are")} not paired with an extension frame after a gap whose lost frames cannot be counted, the first at {at}.");
            }

            if (_left > 0)
            {
                string atLeast = chain.IsCapped ? "at least " : string.Empty;
                Add("mpeg-audio.extension-frames-left", _firstAnnouncing, _left, _ =>
                    $"The extension bitstream holds {atLeast}{Counts.Of(_left, "frame", "frames")} more than the stream takes, and no gap explains it: which {Counts.Agree(_left, "frame belongs", "frames belong")} to none is not known, so frames may be paired with the wrong extension frame, and {shifted}.");
            }
        }
    }
}
