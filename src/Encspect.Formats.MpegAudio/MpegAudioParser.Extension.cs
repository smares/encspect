using Encspect.Core;
using Encspect.Formats.MpegAudio.Extension;

namespace Encspect.Formats.MpegAudio;

// The extension bitstream of an MPEG-2 multichannel stream (ISO/IEC 13818-3 2.5; docs/design/mpeg2-extension.md): asked of the host once, after all
// frames are read, and paired with the base frames by order, since nothing numbers either (the k-th base frame that announces an extension takes the k-th
// extension frame). After a gap in either file the lost frames are counted from frames of one length, or nothing after it is paired.
public sealed partial class MpegAudioParser
{
    private const string Extension = "ext";

    // The pairs after a gap whose errors tell that the count of lost frames was wrong, and how many of them must show one.
    private const int PairsChecked = 8;
    private const int PairsWrong = 2;

    // A base frame paired with an extension frame: the offset of the base frame, the extension frame's index in the chain, the bytes of its data that the
    // side information reaches (in the ByteStore) and all the bytes of its data.
    private readonly record struct PairedFrame(long Offset, int Entry, uint Data, ushort Kept, ushort DataLength);

    // What the pairing gave the stream that starts at StreamStart.
    private sealed class ExtensionState
    {
        public required int StreamStart { get; init; }

        public required ExtensionPairing Pairing { get; init; }

        // Sorted by the base frame's offset; empty where the file is not used.
        public ChunkedList<PairedFrame> Frames { get; } = new();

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

    // The first stream (a run of frames of one kind) in which at least two candidate frames set ext_bit_stream_present, how many of the later runs do
    // too, and the index past its last record.
    private static (int Start, int End, List<int> Others) AnnouncingStream(StreamState state)
    {
        ChunkedList<Entry> frames = state.Build.Frames;
        (int Start, int End) found = (-1, -1);
        var others = new List<int>();
        int start = -1;
        int announcing = 0;
        MpegHeader? previous = null;
        for (int i = 0; i <= frames.Count; i++)
        {
            state.CheckCancellation(i);
            if (i < frames.Count && frames[i].IsGap)
            {
                continue;
            }

            if (i == frames.Count || (previous is { } last && !frames[i].Parsed.IsSameStream(last)))
            {
                if (announcing >= 2)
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
                announcing = 0;
                if (i == frames.Count)
                {
                    break;
                }
            }

            previous = frames[i].Parsed;
            start = start < 0 ? i : start;
            if (frames[i].IsMultichannelCandidate && ReadBase(state.Build, frames[i], frames[i].Parsed).Mc.HasExtension)
            {
                announcing++;
            }
        }

        return (found.Start, found.End, others);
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
        if (others.Count > 0 && companion.Status == CompanionStatus.Found)
        {
            state.Build.ExtensionOfOthers = (others, new ExtensionPairing
            {
                Status = ExtensionStatus.Unchecked,
                Source = companion.Source,
                Reason = $"{companion.Source} is read with an earlier stream of the file",
            });
            state.Findings.Add(Severity.Info, "mpeg-audio.extension-unchecked", first, _ =>
                $"{Counts.Of(others.Count, "later stream", "later streams")} of the file also {Counts.Agree(others.Count, "announces", "announce")} an extension bitstream; {companion.Source} is read with the first stream alone.");
        }

        switch (companion.Status)
        {
            case CompanionStatus.Missing:
                state.Build.Extension = new ExtensionState { StreamStart = start, Pairing = new() { Status = ExtensionStatus.Missing, Source = companion.Source } };
                state.Findings.Add(Severity.Info, "mpeg-audio.extension-missing", first, _ =>
                    $"The stream announces an extension bitstream, and no {companion.Source} was found beside the file, so the channels it holds part of are not decoded.");
                return;
            case CompanionStatus.Unchecked:
                string? source = companion.Source.Length == 0 ? null : companion.Source;
                state.Build.Extension = new ExtensionState
                {
                    StreamStart = start,
                    Pairing = new() { Status = ExtensionStatus.Unchecked, Source = source, Reason = companion.Reason, IsUnreadable = companion.IsUnreadable },
                };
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

                return;
        }

        ParseContext other = companion.Context!;
        var blocks = new BlockReader(other.Reader);
        ExtensionChain chain = ExtensionChain.Read(blocks, other.Reader.Start, other.Reader.End, state.Cancellation);
        var pairs = new PairWalk(state, chain, start, end);
        pairs.Walk();
        pairs.Judge(blocks);
        ExtensionState result = pairs.Finish(blocks, companion.Source);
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
        extensionNode.Add("Frames With an Extension", start, length, NodeValue.Integer(paired, "frames", "frame"), Explain.ExtensionPaired);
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
            if (!frameOf.TryGetValue(index, out PairedFrame pair) || IndexOfFrame(build, pair.Offset) is not (>= 0 and int frameIndex))
            {
                return null;
            }

            Entry frame = build.Frames[frameIndex];
            MpegHeader header = frame.Parsed;
            (Layer2Multichannel mc, long offset) = ReadMultichannel(build, frame, header);
            return JoinedSplit.ExtensionPart(mc.ToNode(0, header.SampleRate), entries[pair.Entry].Offset + ExtensionChain.HeaderBytes, mc.End);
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
        private readonly List<(int Frame, int Entry, bool IsAfterGap, bool IsBad)> _pairs = [];
        private int _next;
        private int _missingEarlier;
        private bool _isAfterGap;
        private bool _isLost;
        private long _announcing;
        private long _missing;
        private long _lost;
        private long _left;
        private int _firstAnnouncing = -1;
        private int _firstMissing = -1;
        private int _firstLost = -1;

        public void Walk()
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            bool announces = true;
            bool hasFrame = false;
            MpegHeader? previous = null;
            long previousLength = 0;

            // A gap before the first frame counts where it holds whole frames of its length (a damaged first header); other bytes there are no frames.
            if (start > 0 && frames[start - 1] is { IsGap: true, IsZeroBytes: false } leading && CountFrames(leading.Length, LengthAt(start), IsPadded(start)) is > 0 and var before)
            {
                Skip(before);
            }

            for (int i = start; i < end; i++)
            {
                state.CheckCancellation(i - start);
                Entry frame = frames[i];
                if (frame.IsGap)
                {
                    if (!frame.IsZeroBytes && hasFrame && i + 1 < end)
                    {
                        int count = CountFrames(frame.Length, previousLength, previous!.Value.Padding != 0);
                        if (count < 0)
                        {
                            _isLost = true;
                        }
                        else
                        {
                            Skip(count);
                        }

                        _isAfterGap = true;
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
                    hasFrame = true;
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

        private long LengthAt(int index) => state.Build.Frames[index].Length;

        private bool IsPadded(int index) => state.Build.Frames[index].Parsed.Padding != 0;

        // The frames a gap of the base file holds, from the length of a frame beside it, padding allowed for, or -1 where that cannot be told.
        private static int CountFrames(long gap, long length, bool isPadded)
        {
            long shortest = length - (isPadded ? 1 : 0);
            if (shortest <= 0 || gap < shortest)
            {
                return -1;
            }

            long count = gap / shortest;
            return gap - (count * shortest) <= count && count <= int.MaxValue ? (int)count : -1;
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

            if (_missingEarlier > 0 || _next >= chain.Entries.Count)
            {
                _missingEarlier = Math.Max(_missingEarlier - 1, 0);
                _missing++;
                _firstMissing = _firstMissing < 0 ? index : _firstMissing;
                return;
            }

            _pairs.Add((index, _next++, _isAfterGap, false));
            _isAfterGap = false;
        }

        // Reads every pair's joined data: a pair is bad where the multichannel CRC fails or the data run past the joined string. Where two of the first
        // eight pairs after a gap are bad, the count of lost frames was wrong, and nothing after that gap is paired.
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

                Entry frame = state.Build.Frames[index];
                bool isBad = IsBad(blocks, frame, chain.Entries[entry]);
                _pairs[p] = (index, entry, isAfterGap, isBad);
                if (gapAt is { } from && checkedPairs < PairsChecked)
                {
                    checkedPairs++;
                    bad += isBad ? 1 : 0;
                    if (bad >= PairsWrong)
                    {
                        _lost += _pairs.Count - from;
                        _firstLost = _firstLost < 0 ? _pairs[from].Frame : Math.Min(_firstLost, _pairs[from].Frame);
                        _left = 0;
                        _pairs.RemoveRange(from, _pairs.Count - from);
                        return;
                    }
                }
            }
        }

        private bool IsBad(BlockReader blocks, in Entry frame, in ExtensionEntry entry)
        {
            if (!frame.IsMultichannelCandidate)
            {
                return true;
            }

            (Layer2Multichannel alone, byte[] candidate, int[,] allocation, int startBit, int endBit) = ReadCandidate(state.Build, frame, frame.Parsed);
            byte[] data = entry.DataLength > 0 ? blocks.Read(entry.Offset + ExtensionChain.HeaderBytes, entry.DataLength) : [];
            byte[] joined = Join(candidate, alone.End, data);
            var mc = Layer2Multichannel.Read(joined, startBit, endBit, allocation, frame.Parsed.SampleRate, data.Length * 8);
            if (!mc.IsCrcValid)
            {
                return true;
            }

            mc.ReadData(joined);
            return !mc.DataFits;
        }

        public ExtensionState Finish(BlockReader blocks, string source)
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            long readable = _pairs.Count(p => !p.IsBad);
            Node Node(int index) => FindingNode(frames[index < 0 ? start : index]);
            if (chain.Frames == 0 || readable * 2 < _announcing)
            {
                Node at = Node(_firstAnnouncing);
                string why = chain.Frames == 0
                    ? "holds no extension frame"
                    : $"fits fewer than half of the frames that announce an extension ({readable} of {_announcing})";
                state.Findings.Add(Severity.Warning, "mpeg-audio.extension-mismatch", at, _ => $"The extension bitstream {source} {why}, so it is not used.");
                return new ExtensionState
                {
                    StreamStart = start,
                    Pairing = new()
                    {
                        Status = ExtensionStatus.Inconsistent,
                        Source = source,
                        Problems = [new ExtensionProblem(ExtensionProblemKind.Mismatch, 1, at)],
                    },
                };
            }

            int crcFailures = 0;
            int firstFailure = -1;
            int firstCut = -1;
            long badPairs = 0;
            int firstBad = -1;
            foreach ((int index, int entry, _, bool isBad) in _pairs)
            {
                ExtensionEntry extension = chain.Entries[entry];
                if (!extension.IsCrcValid && !extension.IsTruncated)
                {
                    crcFailures++;
                    firstFailure = firstFailure < 0 ? index : firstFailure;
                }

                firstCut = extension.IsTruncated ? index : firstCut;
                badPairs += isBad ? 1 : 0;
                firstBad = isBad && firstBad < 0 ? index : firstBad;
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
            Problem(ExtensionProblemKind.PairingLost, _lost, _firstLost);
            Problem(ExtensionProblemKind.FramesLeft, _left, _pairs.Count > 0 ? _pairs[^1].Frame : -1);
            Problem(ExtensionProblemKind.Junk, chain.Gaps, _pairs.Count > 0 ? _pairs[0].Frame : -1);
            Problem(ExtensionProblemKind.Truncated, firstCut >= 0 ? 1 : 0, firstCut);
            Report(crcFailures, firstFailure, firstCut);

            var result = new ExtensionState
            {
                StreamStart = start,
                Pairing = new()
                {
                    Status = problems.Count == 0 ? ExtensionStatus.Consistent : ExtensionStatus.Inconsistent,
                    Source = source,
                    IsUsed = true,
                    Problems = problems,
                },
            };
            foreach ((int index, int entry, _, _) in _pairs)
            {
                ExtensionEntry extension = chain.Entries[entry];
                Entry frame = frames[index];
                if (!extension.IsTruncated || extension.IsCrcValid)
                {
                    result.Checked++;
                    result.Failed += extension.IsCrcValid ? 0 : 1;
                }

                if (!frame.IsMultichannelCandidate)
                {
                    continue;
                }

                // Only what the side information reaches past the base part is kept, as the base part's own bytes are.
                (Layer2Multichannel alone, byte[] candidate, int[,] allocation, int startBit, int endBit) = ReadCandidate(state.Build, frame, frame.Parsed);
                byte[] data = extension.DataLength > 0 ? blocks.Read(extension.Offset + ExtensionChain.HeaderBytes, extension.DataLength) : [];
                var mc = Layer2Multichannel.Read(Join(candidate, alone.End, data), startBit, endBit, allocation, frame.Parsed.SampleRate, data.Length * 8);
                int kept = Math.Clamp((mc.SideInfoEnd - mc.End + 7) / 8, 0, data.Length);
                result.Frames.Add(new PairedFrame(frame.Offset, entry, state.Build.Store.Add(data.AsSpan(0, kept).ToArray()), (ushort)kept, (ushort)data.Length));
            }

            return result;
        }

        private void Report(int crcFailures, int firstFailure, int firstCut)
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            FindingCollector findings = state.Findings;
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
                    $"The extension bitstream holds bytes that are no extension frame in {Counts.Of(chain.Gaps, "place", "places")}.");
            }

            if (firstCut >= 0)
            {
                Add("mpeg-audio.extension-truncated", firstCut, 1, at => $"The last extension frame, paired with the frame at {at}, is cut short of the length it states.");
            }

            if (_missing > 0)
            {
                Add("mpeg-audio.extension-frames-missing", _firstMissing, _missing, at =>
                    $"{Counts.Of(_missing, "frame that announces", "frames that announce")} an extension {Counts.Agree(_missing, "has", "have")} no extension frame, the first at {at}.");
            }

            if (_lost > 0)
            {
                Add("mpeg-audio.extension-frames-missing", _firstLost, _lost, at =>
                    $"{Counts.Of(_lost, "frame is", "frames are")} not paired with an extension frame after a gap whose lost frames cannot be counted, the first at {at}.");
            }

            if (_left > 0)
            {
                Add("mpeg-audio.extension-frames-left", _pairs.Count > 0 ? _pairs[^1].Frame : -1, _left, _ =>
                    $"The extension bitstream holds {Counts.Of(_left, "frame", "frames")} more than the stream has frames that announce one.");
            }
        }
    }
}
