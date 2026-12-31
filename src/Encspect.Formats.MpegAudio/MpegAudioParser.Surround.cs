using Encspect.Core;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Formats.MpegAudio;

// What an MP3 Surround stream reports of its elements: the "Surround Elements" node, the "Surround" statistics, the findings and the series.
// Whether the decoding restores 5.1 channels from them is decided on the stream's first frames (docs/design/mp3-surround.md, "The decision").
public sealed partial class MpegAudioParser
{
    // By how much the synthesis of the six channels lags behind the downmix: one set of 576 samples (docs/design/mp3-surround.md, "Synthesis").
    private const int SurroundDelaySamples = 576;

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
        return SurroundElementNode(build, r, ranges, Explain.SurroundElement,
            r.Configuration < 0 ? null : scan.Configurations[r.Configuration], r.Base < 0 ? null : scan.Bases[r.Base]);
    }

    // last is the configuration received before the element, and before the values its differences over time refer to, where it has such.
    private static Node SurroundElementNode(BuildContext build, SurroundRecord r, IReadOnlyList<ByteRange> ranges, string description, SurroundConfig? last, SurroundBase? before)
    {
        byte[] data = build.Store.Span(r.Data, r.Bytes).ToArray();
        var mapped = new MappedBytes(data, ranges);
        int bits = r.Bytes * 8;
        Node element = Node.FromBits("Surround Element", mapped, 0, bits, Bytes(r.Bytes), NodeKind.FrameExtension, description, Topics.Mp3Surround);
        var fields = new SurroundFields(mapped, bits);
        fields.Add(element, "Sync Pattern", 0, 12, NodeValue.Hex(SurroundElement.SyncPattern, 3), Explain.SurroundSync);
        fields.Add(element, "Element Length", 12, 20, NodeValue.Integer(r.StatedLength, "bytes", "byte"), r.Status == SurroundStatus.BadLength ? Explain.SurroundBadLength : Explain.SurroundLength);
        fields.Add(element, "Element CRC", 20, 32, NodeValue.Hex(r.StoredCrc, 3),
            r.Status == SurroundStatus.Verified ? Explain.SurroundCrcVerified : r.Status == SurroundStatus.CrcFailed ? Explain.SurroundCrcFailed : Explain.SurroundCrcUnchecked, Topics.Crc);
        if (bits <= SurroundElement.HeaderBytes * 8)
        {
            return element;
        }

        if (r.Status != SurroundStatus.Verified)
        {
            fields.Add(element, "Spatial Data", SurroundElement.HeaderBytes * 8, bits, Bytes(r.Bytes - SurroundElement.HeaderBytes), ExplainSurround.Unread);
            return element;
        }

        var basis = new SurroundBase();
        if (before is not null)
        {
            basis.CopyFrom(before);
        }
        else
        {
            basis.Known = 0;
        }

        var parsed = new SurroundData();
        SurroundSyntax.Read(data, last, basis, parsed);
        AddSurroundElementFields(element, fields, parsed, basis);
        return element;
    }

    private static void ReportSurround(StreamState state, SurroundScan scan, bool isDecodedAsMp3Hd)
    {
        if (scan.IsInfoElementFailed)
        {
            Entry info = state.Build.Frames[scan.FailedInfoFrame];
            state.Findings.Add(Severity.Warning, "mpeg-audio.mp3-surround-info-crc-mismatch", FindingNode(info), _ =>
                $"The Info frame before the audio, at {state.Findings.At(info.Offset)}, has an MP3 Surround element whose CRC-12 differs from the one computed over its data; the element is not applied.");
        }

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
                    $"{Frames(count, "has", "have")} an MP3 Surround element whose CRC-12 differs from the one computed over its data, the first at {state.Findings.At(where)}; {cause}.{(isDecodedAsMp3Hd ? "" : count == 1 ? " The frame is written as the downmix." : " The frames are written as the downmix.")}");
            }
            else
            {
                state.Findings.Add(Severity.Warning, "mpeg-audio.mp3-surround-element-length", SurroundFindingNode(scan, index), count =>
                    $"{Frames(count, "has", "have")} an MP3 Surround element whose length runs past the frame's ancillary data or is shorter than its own header, the first at {state.Findings.At(where)}; {(count == 1 ? "it is" : "they are")} not checked{(isDecodedAsMp3Hd ? "" : ", and written as the downmix")}.");
            }
        }
    }

    // The scans of the streams among the frames of the records start to end.
    private static List<SurroundScan> SurroundScansOf(StreamState state, int start, int end) =>
        [.. state.Build.SurroundScans.Where(s => s.Records[0].Frame >= start && s.Records[0].Frame < end)];

    // One finding with the count of the stream's frames that have no element.
    private static void ReportSurroundMissing(StreamState state, SurroundScan scan, bool isPlusVReported, bool isDecodedAsMp3Hd)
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
                $"{Frames(count, "has", "have")} no MP3 Surround element in {(count == 1 ? "its" : "their")} ancillary data, the first at {state.Findings.At(first.Offset)}{(isDecodedAsMp3Hd ? "" : "; the frames are written as the downmix")}.");
        }
    }

    // The "Surround" statistics of a region, over all its streams, under mp3PRO's names where the concept is the same.
    private static void AddSurroundStatistics(Node statistics, RegionState region, IReadOnlyList<SurroundScan> scans, long start, long length, long ticks, long bits, int backDelay)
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

        AddSurroundDataStatistics(region.Nodes, surround, scans, start, length);
        if (backDelay > 0)
        {
            surround.Add("Surround Delay", start, length, NodeValue.Integer(SurroundDelaySamples, "samples"), Explain.StatSurroundDelay);
            surround.Add("Back Channel Delay", start, length, NodeValue.Integer(backDelay, "samples"), Explain.StatBackDelay);
        }
    }
}
