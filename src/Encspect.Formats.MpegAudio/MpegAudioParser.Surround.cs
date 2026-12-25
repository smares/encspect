using Encspect.Core;

namespace Encspect.Formats.MpegAudio;

// What an MP3 Surround stream reports of its elements: the "Surround Elements" node, the "Surround" statistics, the findings and the series.
// The data behind each element's CRC is not decoded, so only the stereo downmix is (docs/design/mp3-surround.md, option B).
public sealed partial class MpegAudioParser
{
    // The stand-in the findings point to: equal to the "Surround Element" node in name, offset and length.
    private static Node SurroundFindingNode(SurroundScan scan, int at)
    {
        SurroundRecord r = scan.Records[at];
        if (scan.Ranges.TryGetValue(at, out ByteRange[]? ranges))
        {
            long start = ranges[0].Offset;
            return new Node("Surround Element", start, ranges[^1].End - start, Bytes(r.Bytes)) { Ranges = ranges, Kind = NodeKind.Detail };
        }

        return new Node("Surround Element", r.Offset, r.Bytes, Bytes(r.Bytes)) { Kind = NodeKind.Detail };
    }

    // The stream's elements, one node each, built on demand. As with mp3PRO's, they lie in the region and not in their frames, whose bytes they need not be in.
    private static Node? SurroundElementsNode(StreamState state, SurroundScan scan)
    {
        if (scan.Records.Count == 0)
        {
            return null;
        }

        long start = long.MaxValue;
        long end = 0;
        for (int at = 0; at < scan.Records.Count; at++)
        {
            state.CheckCancellation(at);
            SurroundRecord r = scan.Records[at];
            if (scan.Ranges.TryGetValue(at, out ByteRange[]? ranges))
            {
                start = Math.Min(start, ranges[0].Offset);
                end = Math.Max(end, ranges[^1].End);
            }
            else
            {
                start = Math.Min(start, r.Offset);
                end = Math.Max(end, r.Offset + r.Bytes);
            }
        }

        BuildContext build = state.Build;
        return new Node("Surround Elements", start, end - start, NodeValue.Integer(scan.Records.Count, "elements", "element"),
            () => new BlockedChildren([], scan.Records.Count, i => SurroundElementNode(build, scan, i)))
        {
            Description = Explain.SurroundElements,
            Topic = Topics.Mp3Surround,
        };
    }

    private static Node SurroundElementNode(BuildContext build, SurroundScan scan, int at)
    {
        SurroundRecord r = scan.Records[at];
        IReadOnlyList<ByteRange> ranges = scan.Ranges.TryGetValue(at, out ByteRange[]? pieces) ? pieces : [new ByteRange(r.Offset, r.Bytes)];
        return SurroundElementNode(build, r, ranges, Explain.SurroundElement);
    }

    private static Node SurroundElementNode(BuildContext build, SurroundRecord r, IReadOnlyList<ByteRange> ranges, string description)
    {
        byte[] data = build.Store.Span(r.Data, r.Bytes).ToArray();
        var mapped = new MappedBytes(data, ranges);
        int bits = r.Bytes * 8;
        Node element = Node.FromBits("Surround Element", mapped, 0, bits, Bytes(r.Bytes), NodeKind.Detail, description, Topics.Mp3Surround);
        void Field(string name, int from, int to, NodeValue value, string description, string? topic = null)
        {
            if (to <= bits)
            {
                element.Add(Node.FromBits(name, mapped, from, to, value, NodeKind.Detail, description, topic));
            }
        }

        Field("Sync Pattern", 0, 12, NodeValue.Hex(SurroundElement.SyncPattern, 3), Explain.SurroundSync);
        Field("Element Length", 12, 20, NodeValue.Integer(r.StatedLength, "bytes", "byte"), r.Status == SurroundStatus.BadLength ? Explain.SurroundBadLength : Explain.SurroundLength);
        Field("Element CRC", 20, 32, NodeValue.Hex(r.StoredCrc, 3),
            r.Status == SurroundStatus.Verified ? Explain.SurroundCrcVerified : r.Status == SurroundStatus.CrcFailed ? Explain.SurroundCrcFailed : Explain.SurroundCrcUnchecked, Topics.Crc);
        if (bits > SurroundElement.HeaderBytes * 8)
        {
            Field("Spatial Data", SurroundElement.HeaderBytes * 8, bits, Bytes(r.Bytes - SurroundElement.HeaderBytes), Explain.SurroundData, Topics.Mp3Surround);
        }

        return element;
    }

    private static void ReportSurround(StreamState state, SurroundScan scan)
    {
        for (int at = 0; at < scan.Records.Count; at++)
        {
            state.CheckCancellation(at);
            SurroundRecord r = scan.Records[at];
            if (r.Status == SurroundStatus.Verified)
            {
                continue;
            }

            int index = at;
            long where = r.Offset;
            if (r.Status == SurroundStatus.CrcFailed)
            {
                // With fewer right CRCs than name a stream by themselves, damage is not the only explanation.
                string cause = scan.Verified >= MinEnhancedSegments ? "the spatial data are damaged" : "the spatial data are damaged, or laid out in a way the analyzer does not know";
                state.Findings.Add(Severity.Warning, "mpeg-audio.mp3-surround-crc-mismatch", SurroundFindingNode(scan, index), count =>
                    $"{Frames(count, "has", "have")} an MP3 Surround element whose CRC-12 differs from the one computed over its data, the first at {state.Findings.At(where)}; {cause}, which leaves the stereo downmix as it is.");
            }
            else
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.mp3-surround-element-length", SurroundFindingNode(scan, index), count =>
                    $"{Frames(count, "has", "have")} an MP3 Surround element whose length runs past the frame's ancillary data or is shorter than its own header, the first at {state.Findings.At(where)}; {(count == 1 ? "it is" : "they are")} not checked, and the stereo downmix is as it is.");
            }
        }
    }

    // The scans of the streams among the frames of the records start to end.
    private static List<SurroundScan> SurroundScansOf(StreamState state, int start, int end) =>
        [.. state.Build.SurroundScans.Where(s => s.Records[0].Frame >= start && s.Records[0].Frame < end)];

    // One finding with the count of the stream's frames that have no element.
    private static void ReportSurroundMissing(StreamState state, SurroundScan scan, bool isPlusVReported)
    {
        int missing = isPlusVReported ? scan.Missing - scan.MissingWithPlusV : scan.Missing;
        if (missing == 0)
        {
            return;
        }

        Entry first = state.Build.Frames[isPlusVReported ? scan.FirstMissingAlone : scan.FirstMissing];
        for (int k = 0; k < missing; k++)
        {
            state.CheckCancellation(k);
            state.Findings.Add(Severity.Warning, "mpeg-audio.mp3-surround-element-missing", FindingNode(first), count =>
                $"{Frames(count, "has", "have")} no MP3 Surround element in {(count == 1 ? "its" : "their")} ancillary data, the first at {state.Findings.At(first.Offset)}; the stereo downmix is as it is.");
        }
    }

    // The "Surround" statistics of a region, over all its streams, under mp3PRO's names where the concept is the same.
    private static void AddSurroundStatistics(Node statistics, RegionState region, IReadOnlyList<SurroundScan> scans, long start, long length, long ticks, long bits)
    {
        int records = scans.Sum(s => s.Records.Count);
        int verified = scans.Sum(s => s.Verified);
        int failed = scans.Sum(s => s.Failed);
        long elementBytes = scans.Sum(s => s.ElementBytes);
        Node surround = statistics.Add("Surround", start, length, FramesText(records), Explain.StatSurround, Topics.Mp3Surround);
        region.Nodes.Surround = surround;
        surround.Add("Surround Frames", start, length, NodeValue.Integer(records, "frames", "frame"), Explain.StatSurroundFrames);
        if (verified + failed > 0)
        {
            surround.Add("Verified Surround Checksums", start, length, NodeValue.Integer(verified, "elements", "element"), Explain.StatSurroundChecksums, Topics.Crc);
            if (failed > 0)
            {
                surround.Add("Failed Surround Checksums", start, length, NodeValue.Integer(failed, "elements", "element"), Explain.StatSurroundChecksumsFailed, Topics.Crc);
            }
        }

        int missing = scans.Sum(s => s.Missing);
        if (missing > 0)
        {
            surround.Add("Without Surround data", start, length, Share(FramesText(missing), missing, records + missing), Explain.StatSurroundWithout);
        }

        if (ticks > 0 && elementBytes > 0)
        {
            long rate = RoundHalfEven((Int128)elementBytes * 8 * Clock, ticks);
            surround.Add("Surround Data Rate", start, length, $"{Number(rate)} bit/s ({TenthsText(RoundHalfEven((Int128)elementBytes * 8 * 1000, Math.Max(1, bits)))}% of the stream's bits)", Explain.StatSurroundRate);
        }

        var sizes = new SortedDictionary<int, int>();
        foreach (SurroundScan scan in scans)
        {
            for (int at = 0; at < scan.Records.Count; at++)
            {
                SurroundRecord r = scan.Records[at];
                if (r.Status != SurroundStatus.BadLength)
                {
                    sizes[r.Bytes] = sizes.GetValueOrDefault(r.Bytes) + 1;
                }
            }
        }

        if (sizes.Count > 0)
        {
            Node size = surround.Add("Surround Data Size", start, length, null, Explain.StatSurroundSize);
            size.Add("Smallest", start, length, NodeValue.Integer(sizes.Keys.First(), "bytes"), Explain.StatSurroundSize);
            size.Add("Most Common", start, length, NodeValue.Integer(sizes.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key, "bytes"), Explain.StatSurroundSize);
            size.Add("Largest", start, length, NodeValue.Integer(sizes.Keys.Last(), "bytes"), Explain.StatSurroundSize);
            region.Nodes.SurroundDataSize = size;
        }
    }

    // The element sizes per frame and per second, under mp3PRO's SBR Data Size. offsets are those of the stream's audio frames.
    private static void AddSurroundSeries(StreamState state, int start, int end, double[] offsets, double[] secondStarts, IReadOnlyList<RegionState> regions, List<SurroundScan> scans, List<Series> series)
    {
        if (scans.Count == 0)
        {
            return;
        }

        ChunkedList<Entry> frames = state.Build.Frames;
        var size = new Numeric(offsets.Length, offsets);
        long time = 0;
        int unit = 0;
        // Scans and their records are in frame order, as the frames are: one pass over both.
        int scan = 0;
        int record = 0;
        for (int i = start; i < end; i++)
        {
            state.CheckCancellation(i - start);
            ref readonly Entry frame = ref frames[i];
            if (!IsAudio(frame))
            {
                continue;
            }

            while (scan < scans.Count && (record >= scans[scan].Records.Count || scans[scan].Records[record].Frame < i))
            {
                if (record >= scans[scan].Records.Count)
                {
                    scan++;
                    record = 0;
                }
                else
                {
                    record++;
                }
            }

            double? value = scan < scans.Count && scans[scan].Records[record] is { Status: not SurroundStatus.BadLength } r && r.Frame == i ? r.Bytes : null;

            size.Add(unit++, (int)(time / Clock), value, 0);
            time += Ticks(frame);
        }

        if (size.Count == 0)
        {
            return;
        }

        Node? anchor = regions.Select(r => r.Nodes.SurroundDataSize ?? r.Nodes.Surround).FirstOrDefault(n => n is not null);
        anchor = anchor is null ? null : regions[0].Map?.PlacedOf(anchor) ?? anchor;
        series.Add(size.PerFrame("Surround Data Size", "bytes", Explain.SurroundSizeSeries, GraphConcept.BitDistribution, "Surround Data Size", anchor, size.X));
        series.Add(size.PerSecond("Surround Data Size Over Time", "bytes", Explain.SurroundSizeSeries, GraphConcept.BitDistribution, "Surround Data Size", secondStarts, anchor, share: false));
    }
}
