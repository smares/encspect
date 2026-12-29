using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The mutation families of the private fuzz harness applied to the elements of two encodes (docs/design/mp3pro.md, "Damaged input"): bit flips, a byte set to 0, 1 and 255,
// the header flag raised and cleared, the length changed, the element zeroed or replaced by another, each with the CRC fixed and broken. Every mutant must decode
// without an exception or a hang, within the work allowance, with the findings of the rule it breaks, every lost frame followed by its after-gap span and every frame whose
// CRC fails counted among the samples a decode leaves out.
public class Mp3ProMutationTests
{
    private const int Frames = 100;

    private static readonly string[] Sources =
    [
        "mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3",
        "mpeg-audio/sample-kit/external-nero-rom-mp3pro-mono-cbr32.mp3",
    ];

    private static readonly string[] Families = ["flip", "zero-byte", "one-byte", "ff-byte", "header-flag-raised", "header-flag-cleared", "length-plus-1", "length-minus-1", "element-zeroed", "element-copied"];

    // The header's fields, from the bit after the CRC: name, offset, width. Each is set to 0, 1 and its maximum.
    private static readonly (string Name, int Offset, int Width)[] HeaderFields =
    [
        ("field1", 0, 2), ("amplitude", 2, 1), ("start-frequency", 3, 4), ("stop-frequency", 7, 4), ("crossover", 11, 3), ("reserved", 14, 2),
    ];

    public static TheoryData<int, string, bool, int> Cases()
    {
        var data = new TheoryData<int, string, bool, int>();
        for (int source = 0; source < Sources.Length; source++)
        {
            foreach (string family in Families)
            {
                foreach (bool fixCrc in new[] { true, false })
                {
                    for (int seed = 0; seed < 2; seed++)
                    {
                        data.Add(source, family, fixCrc, seed);
                    }
                }
            }
        }

        return data;
    }

    public static TheoryData<int, string, bool, int> FieldCases()
    {
        var data = new TheoryData<int, string, bool, int>();
        for (int source = 0; source < Sources.Length; source++)
        {
            foreach ((string name, _, _) in HeaderFields)
            {
                for (int value = 0; value < 3; value++)
                {
                    data.Add(source, name, true, value);
                }
            }
        }

        return data;
    }

    private sealed record Element(int[] Positions, bool IsMono);

    private static (byte[] Data, Element[] Elements) Load(string name)
    {
        byte[] whole = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(whole));
        Node audio = probe.Root.Children.Single(n => n.Name == "MPEG Audio");
        int cut = (int)audio.Children.Where(n => n.Name == "Frame").ElementAt(Frames).Offset;
        byte[] data = whole[..cut];
        Report report = Analyzer.CreateDefault().Analyze("cut.mp3", new MemoryStream(data));
        Node elements = report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Single(n => n.Name == "SBR Elements");
        Element[] list = elements.Children.Where(n => n.Name == "SBR Element").Select(n =>
        {
            IEnumerable<ByteRange> ranges = n.Ranges ?? [new ByteRange(n.Offset, n.Length)];
            return new Element(ranges.SelectMany(r => Enumerable.Range((int)r.Offset, (int)r.Length)).ToArray(), n.Children.Any(c => c.Name == "IsMonoElement" && c.Value?.ToString() == "True"));
        }).ToArray();
        return (data, list);
    }

    private static byte[] Segment(byte[] data, Element element) => element.Positions.Select(p => data[p]).ToArray();

    private static void Store(byte[] data, Element element, byte[] segment)
    {
        for (int i = 0; i < segment.Length; i++)
        {
            data[element.Positions[i]] = segment[i];
        }
    }

    // Writes the CRC the element's covered bits give, as an encoder does.
    private static void FixCrc(byte[] data, Element element, bool coreIsMono)
    {
        byte[] segment = Segment(data, element);
        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, coreIsMono);
        if (!framing.HasElement || framing.SegmentBits < framing.BodyBit + 8 + 1)
        {
            return;
        }

        int computed = Mp3ProElement.Crc(segment, framing).Computed;
        for (int i = 0; i < 7; i++)
        {
            int position = framing.BodyBit + 1 + i;
            int bit = (computed >> (6 - i)) & 1;
            segment[position >> 3] = (byte)((segment[position >> 3] & ~(0x80 >> (position & 7))) | (bit << (7 - (position & 7))));
        }

        Store(data, element, segment);
    }

    private static (string What, int Index, bool Changed) Apply(byte[] data, Element[] elements, bool coreIsMono, string family, bool fixCrc, int seed)
    {
        var random = new Random(1000 + seed * 7 + Array.IndexOf(Families, family));
        // Elements of frames 10 and later: the first frames carry the stream's gate, which damaged-elements covers.
        int index = 10 + random.Next(elements.Length - 20);
        if (family == "header-flag-cleared")
        {
            index = Enumerable.Range(index, elements.Length - 10 - index).Concat(Enumerable.Range(10, index - 10)).First(i => (data[elements[i].Positions[0]] & 0x20) != 0);
        }

        Element element = elements[index];
        byte[] segment = Segment(data, element);
        int bytes = segment.Length;
        string what = $"{family} at element {index}";
        switch (family)
        {
            case "flip":
                segment[(20 >> 3) + random.Next(bytes - 3)] ^= (byte)(1 << random.Next(8));
                break;
            case "zero-byte":
                segment[3 + random.Next(bytes - 3)] = 0;
                break;
            case "one-byte":
                segment[3 + random.Next(bytes - 3)] = 1;
                break;
            case "ff-byte":
                segment[3 + random.Next(bytes - 3)] = 0xFF;
                break;
            case "header-flag-raised":
                segment[0] |= 0x20;
                break;
            case "header-flag-cleared":
                segment[0] &= 0xDF;
                break;
            case "length-plus-1":
            case "length-minus-1":
                {
                    int length = ((segment[0] & 0x0F) << 4) | (segment[1] >> 4);
                    length = Math.Clamp(length + (family == "length-plus-1" ? 1 : -1), 0, 255);
                    segment[0] = (byte)((segment[0] & 0xF0) | (length >> 4));
                    segment[1] = (byte)((segment[1] & 0x0F) | ((length & 15) << 4));
                    break;
                }

            case "element-zeroed":
                Array.Clear(segment);
                break;
            default:
                {
                    byte[] other = Segment(data, elements[10 + random.Next(elements.Length - 20)]);
                    Array.Copy(other, segment, Math.Min(other.Length, segment.Length));
                    break;
                }
        }

        bool changed = !segment.SequenceEqual(Segment(data, element));
        Store(data, element, segment);
        if (fixCrc)
        {
            FixCrc(data, element, coreIsMono);
        }

        return (what, index, changed);
    }

    private static (Report Report, List<(long Position, int Length)> Written) Decode(byte[] data)
    {
        var written = new List<(long, int)>();
        var sink = new Sink(written);
        Report report = Analyzer.CreateDefault().Analyze("mutant.mp3", new MemoryStream(data), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = DecodeGoldenCounts.Measure, Output = _ => sink },
        });
        return (report, written);
    }

    private sealed class Sink(List<(long, int)> written) : IPcmSink
    {
        public void Write(PcmBlock block) => written.Add((block.Position, block.Length));

        public void End(long samples)
        {
        }
    }

    // The frame of each element of the undamaged file, by the offset of its first byte.
    private static Dictionary<long, int> FrameByOffset(Element[] elements, Report baseline)
    {
        int frames = baseline.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Count(n => n.Name == "Frame");
        int lead = frames - elements.Length;
        return elements.Select((e, j) => (e.Positions[0], j)).ToDictionary(x => (long)x.Item1, x => lead + x.j);
    }

    private static (string What, int Index, bool Changed) ApplyField(byte[] data, Element[] elements, bool coreIsMono, string field, int value)
    {
        (string _, int offset, int width) = HeaderFields.Single(f => f.Name == field);
        int index = Enumerable.Range(10, elements.Length - 20).First(i => (data[elements[i].Positions[0]] & 0x20) != 0);
        Element element = elements[index];
        byte[] segment = Segment(data, element);
        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, coreIsMono);
        int set = value switch { 0 => 0, 1 => 1, _ => (1 << width) - 1 };
        int bit = framing.BodyBit + 8 + offset;
        for (int i = 0; i < width; i++)
        {
            int position = bit + i;
            int one = (set >> (width - 1 - i)) & 1;
            segment[position >> 3] = (byte)((segment[position >> 3] & ~(0x80 >> (position & 7))) | (one << (7 - (position & 7))));
        }

        bool changed = !segment.SequenceEqual(Segment(data, element));
        Store(data, element, segment);
        FixCrc(data, element, coreIsMono);
        return ($"{field} = {set} at element {index}", index, changed);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_mutant_decodes_without_failing_and_keeps_the_rules_of_its_damage(int source, string family, bool fixCrc, int seed)
    {
        (byte[] data, Element[] elements) = Load(Sources[source]);
        (Report baseline, _) = Decode(data);
        bool coreIsMono = baseline.Streams.Single(s => s.Codec is not null).Channels == 1;
        int baselineCrcFailures = baseline.Findings.Count(f => f.Code == "mpeg-audio.mp3pro-crc-mismatch");
        string[] baselineCodes = baseline.Findings.Select(f => f.Code).Distinct().ToArray();
        Dictionary<long, int> frameByOffset = FrameByOffset(elements, baseline);
        (string what, int mutated, bool changed) = Apply(data, elements, coreIsMono, family, fixCrc, seed);
        CheckMutant(data, frameByOffset, baseline, what, mutated, changed, family, fixCrc, baselineCodes);
    }

    [Theory]
    [MemberData(nameof(FieldCases))]
    public void A_header_field_set_to_0_1_and_its_maximum_decodes_without_failing_and_keeps_the_rules_of_its_damage(int source, string field, bool fixCrc, int value)
    {
        (byte[] data, Element[] elements) = Load(Sources[source]);
        (Report baseline, _) = Decode(data);
        bool coreIsMono = baseline.Streams.Single(s => s.Codec is not null).Channels == 1;
        string[] baselineCodes = baseline.Findings.Select(f => f.Code).Distinct().ToArray();
        Dictionary<long, int> frameByOffset = FrameByOffset(elements, baseline);
        (string what, int mutated, bool changed) = ApplyField(data, elements, coreIsMono, field, value);
        CheckMutant(data, frameByOffset, baseline, what, mutated, changed, "field:" + field, fixCrc, baselineCodes);
    }

    // The expected spans come from the mutant's own parser records and the design's rules (docs/design/mp3pro.md, "What is withheld"): a lost frame and the frames through the one
    // after the next frequency-coded frame (at least three), the same for a run of frames without a usable header, and, for each failed element CRC, the written frames through the
    // one after the next frequency-coded frame as "checksum failed".
    private static void CheckMutant(byte[] data, Dictionary<long, int> frameByOffset, Report baseline, string what, int mutated, bool changed, string family, bool fixCrc, string[] baselineCodes)
    {
        (Report report, List<(long Position, int Length)> written) = Decode(data);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.limit");
        StreamInfo stream = report.Streams.Single(s => s.Codec is not null);
        StreamMeasurements measurements = stream.Measurements!;
        Node[] frameNodes = report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        int frames = frameNodes.Length;
        SbrRecord[] records = Mp3ProSpanTests.Records(data, frames, frameByOffset);

        bool IsCoded(int i) => i < frames && (records[i].Flags & SbrFlags.FrequencyCoded) != 0 && records[i].Decision is SbrDecision.Decoded or SbrDecision.ReBordered;
        int NextCoded(int from) => Enumerable.Range(from, Math.Max(0, frames - from)).Cast<int?>().FirstOrDefault(j => IsCoded(j!.Value)) ?? frames;
        int SpanEnd(int from, int minimum) => Math.Max(Math.Min(from + minimum, frames - 1), Math.Min(NextCoded(from + 1) + 1, frames - 1));

        var unwritten = new bool[frames];
        void Open(int from, int to)
        {
            for (int i = from; i <= to; i++)
            {
                unwritten[i] = true;
            }
        }

        int lostCount = 0;
        for (int i = 0; i < frames; i++)
        {
            if (records[i].Decision == SbrDecision.Lost)
            {
                lostCount++;
                Open(i, SpanEnd(i, 3));
            }
        }

        for (int i = 0; i < frames; i++)
        {
            if (records[i].Decision == SbrDecision.Off && records[i].Reason is SbrReason.BeforeHeader or SbrReason.UnderFailedTables)
            {
                int end = i;
                while (end + 1 < frames && records[end + 1].Decision == SbrDecision.Off && records[end + 1].Reason is SbrReason.BeforeHeader or SbrReason.UnderFailedTables)
                {
                    end++;
                }

                Open(i, Math.Max(end, Math.Min(NextCoded(end + 1) + 1, frames - 1)));
                i = end;
            }
        }

        bool[] isWritten = new bool[frames];
        foreach ((long position, int length) in written)
        {
            for (long f = position / 1152; f <= (position + length - 1) / 1152 && f < frames; f++)
            {
                isWritten[f] = true;
            }
        }

        // The two sources have no frame whose main data are unavailable, so the oracle needs no span for one.
        long mainDataUnavailable = measurements.WithheldByReason[WithholdReason.MainDataUnavailable];
        Assert.Equal(baseline.Streams.Single(s => s.Codec is not null).Measurements!.WithheldByReason[WithholdReason.MainDataUnavailable], mainDataUnavailable);
        for (int i = 0; i < frames; i++)
        {
            Assert.True(isWritten[i] == !unwritten[i], $"{what}: frame {i} is {(isWritten[i] ? "written" : "not written")}, expected {(unwritten[i] ? "not written" : "written")}");
        }

        long unwrittenCount = unwritten.Count(u => u);
        Assert.Equal(lostCount * 1152L, measurements.LostSamples);
        long delayed = Enumerable.Range(1, frames - 1).Count(i => !unwritten[i] && unwritten[i - 1]) * (long)Mp3ProSpanTests.Delayed;
        // And the written frames while the chirp factors may differ, or up to a header that differs, after each run of them.
        long chirpRuns = Enumerable.Range(0, frames).Count(i => records[i].Decision == SbrDecision.Lost && (i == 0 || records[i - 1].Decision != SbrDecision.Lost)) + 1L;
        long afterGap = (unwrittenCount - lostCount) * 1152L - mainDataUnavailable + delayed;
        Assert.InRange(measurements.WithheldByReason[WithholdReason.AfterGap], afterGap, afterGap + (chirpRuns * Mp3ProSpanTests.ChirpReach));

        var failed = new bool[frames];
        int failedRecords = 0;
        for (int i = 0; i < frames; i++)
        {
            if ((records[i].Flags & SbrFlags.CrcFailed) != 0)
            {
                failedRecords++;
                for (int j = i; j <= SpanEnd(i, 0); j++)
                {
                    failed[j] = true;
                }
            }
        }

        for (int i = 0; i < frames; i++)
        {
            failed[i] &= isWritten[i];
        }

        long Failed(int count) => Enumerable.Range(0, count).Sum(i => Mp3ProSpanTests.LeftOut(failed, unwritten, i));
        Assert.InRange(measurements.WithheldByReason[WithholdReason.ChecksumFailed], Failed(frames), Failed(frames) + (Math.Max(1, failedRecords) * Mp3ProSpanTests.ChirpReach));
        ChecksumTally tally = stream.Verification!.Checksums.Single(c => c.Name == "SBR CRC-7");
        Assert.True(tally.Failed >= failedRecords, $"{what}: the tally counts {tally.Failed} failed CRCs, the records {failedRecords}");
        int baselineFailed = (int)baseline.Streams.Single(s => s.Codec is not null).Verification!.Checksums.Single(c => c.Name == "SBR CRC-7").Failed;
        // A changed length moves the end of the covered bits, which the element's bytes in place cannot hold the CRC of: only the other families are comparable.
        if (fixCrc && family is not ("length-plus-1" or "length-minus-1" or "element-copied"))
        {
            Assert.True(tally.Failed == baselineFailed, $"{what}: the CRC was fixed and {tally.Failed - baselineFailed} CRC(s) fail");
        }

        // Positions of the "checksum failed" frames: a file cut after frame N counts the failed frames before N.
        for (int n = 1; n < frames; n++)
        {
            bool edge = failed[n - 1] != failed[n] || (n > 1 && failed[n - 2] != failed[n - 1]);
            if (!edge)
            {
                continue;
            }

            (Report cut, _) = Decode(data[..(int)frameNodes[n].Offset]);
            long count = cut.Streams.Single(s => s.Codec is not null).Measurements!.WithheldByReason[WithholdReason.ChecksumFailed];
            Assert.True(count >= Failed(n) && count <= Failed(n) + (Math.Max(1, failedRecords) * Mp3ProSpanTests.ChirpReach), $"{what}: {count} samples are withheld as checksum failed before frame {n}, expected {Failed(n)}");
        }

        string[] added = report.Findings.Select(f => f.Code).Distinct().Except(baselineCodes).ToArray();
        if (Environment.GetEnvironmentVariable("ENCSPECT_MUTANT_LOG") is { } log)
        {
            File.AppendAllText(log, $"{family}\t{fixCrc}\t{changed}\t{string.Join(",", added.Order())}\n");
        }

        // The findings of the rule each family breaks (the lists come from the mutants' own reports).
        if (changed)
        {
            switch (family)
            {
                case "length-minus-1":
                    Assert.Contains("mpeg-audio.mp3pro-data-invalid", added);
                    break;
                case "length-plus-1":
                    Assert.Contains(added, c => c is "mpeg-audio.mp3pro-data-invalid" or "mpeg-audio.mp3pro-element-overlaps-main-data");
                    break;
                case "header-flag-raised":
                    Assert.Contains("mpeg-audio.mp3pro-header-rejected", added);
                    break;
                case "header-flag-cleared":
                    Assert.NotEmpty(added);
                    break;
                case "field:field1":
                    Assert.Contains("mpeg-audio.mp3pro-header-rejected", added);
                    break;
                case "field:reserved":
                    Assert.Contains("mpeg-audio.mp3pro-reserved-bits", added);
                    break;
                case "field:amplitude" or "field:start-frequency" or "field:stop-frequency" or "field:crossover":
                    Assert.Contains(added, c => c is "mpeg-audio.mp3pro-data-invalid" or "mpeg-audio.mp3pro-header-invalid");
                    break;
            }

        }

        if (tally.Failed > baselineFailed)
        {
            Assert.Contains("mpeg-audio.mp3pro-crc-mismatch", added);
        }

        if (family == "element-zeroed")
        {
            Assert.Contains("mpeg-audio.mp3pro-element-missing", added.Concat(baselineCodes));
            Assert.True(unwrittenCount > 0 || measurements.WithheldSamples > 0, $"{what}: no sample counted as lost or withheld");
        }
    }

    [Fact]
    public void Clearing_the_header_flag_of_the_first_element_writes_the_frames_until_the_next_header_as_the_core()
    {
        (byte[] data, Element[] elements) = Load(Sources[0]);
        data[elements[0].Positions[0]] &= 0xDF;
        FixCrc(data, elements[0], false);

        (Report report, List<(long Position, int Length)> written) = Decode(data);

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-before-header");
        Assert.Contains(written, w => w.Position == 0);
        Assert.Contains(written, w => w.Position >= 20 * 1152);
        StreamMeasurements measurements = report.Streams.Single(s => s.Codec is not null).Measurements!;
        Assert.True(measurements.WithheldByReason[WithholdReason.NoSbrHeader] > 0);
        Assert.Equal(0, measurements.WithheldByReason[WithholdReason.AfterGap]);
    }

    [Fact]
    public void A_gap_before_the_first_header_ends_after_its_minimum_and_the_frames_after_it_are_written_as_the_core()
    {
        // The cut stream starts with two core frames whose main data are not available; its first header is later.
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-cut-mid-stream.mp3"));

        (Report report, List<(long Position, int Length)> written) = Decode(data);

        Assert.DoesNotContain(written, w => w.Position == 0);
        Assert.DoesNotContain(written, w => w.Position == 1152);
        Assert.Contains(written, w => w.Position == (5 * 1152) + Mp3ProSpanTests.Delayed);
        StreamMeasurements measurements = report.Streams.Single(s => s.Codec is not null).Measurements!;
        Assert.Equal(2 * 1152, measurements.WithheldByReason[WithholdReason.MainDataUnavailable]);
        Assert.Equal((3 * 1152) + Mp3ProSpanTests.Delayed, measurements.WithheldByReason[WithholdReason.AfterGap]);
        Assert.True(measurements.WithheldByReason[WithholdReason.NoSbrHeader] > 0);
    }

    [Fact]
    public void A_failed_element_checksum_before_the_first_header_is_counted_as_checksum_failed()
    {
        (byte[] data, Element[] elements) = Load(Sources[0]);
        data[elements[0].Positions[0]] &= 0xDF;
        FixCrc(data, elements[0], false);
        data[elements[10].Positions[6]] ^= 1;

        (Report report, _) = Decode(data);

        StreamMeasurements measurements = report.Streams.Single(s => s.Codec is not null).Measurements!;
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-crc-mismatch");
        // The frames of both failed elements are left out whole, core included, with what depends on their cores, and the frames until the chirp factors, which the first failed header leaves unknown, are those of any history.
        Assert.Equal(11520, measurements.WithheldByReason[WithholdReason.ChecksumFailed]);
        Assert.True(measurements.Gaps > 0);
    }

    [Fact]
    public void A_rejected_header_gates_in_the_first_frame_with_an_element_behind_a_VBR_header_frame_and_frames_without_one()
    {
        (byte[] data, Element[] elements) = Load("mpeg-audio/mp3pro/external-musicmatch10-mp3pro-44k-vbr-q25.mp3");
        data[elements[0].Positions[2]] ^= 0x08;
        FixCrc(data, elements[0], false);
        byte[] rejected = Segment(data, elements[0]);
        SbrFraming rejectedFraming = Mp3ProElement.Frame(rejected.AsSpan(0, 4), rejected.Length, false);
        byte[] shortSegment = [0xC0, 0x1E, 0xE8];

        // The VBR header frame carries a short element and does not gate; the frame behind it has no element, so it does not settle the question; the next one has the rejected header.
        var scan = new Mp3ProScan(22050);
        scan.Process(0, true, false, Mp3ProElement.Frame(shortSegment, shortSegment.Length, false), shortSegment, -1, null, 0);
        Assert.False(scan.IsGated);
        scan.Process(1, false, false, Mp3ProElement.Frame([], 0, false), null, -1, null, 0);
        Assert.False(scan.IsGated);
        scan.Process(2, false, false, rejectedFraming, rejected, 0, null, 0);

        Assert.True(scan.IsGated);
        Assert.Equal(2, scan.JudgedFrame);
    }

    [Fact]
    public void A_rejected_header_in_the_first_element_behind_a_VBR_header_frame_gates_the_stream()
    {
        const string name = "mpeg-audio/mp3pro/external-musicmatch10-mp3pro-44k-vbr-q25.mp3";
        (byte[] data, Element[] elements) = Load(name);
        (Report plain, _) = Decode(data);
        Assert.DoesNotContain(plain.Findings, f => f.Code == "mpeg-audio.mp3pro-decoded-as-core");

        data[elements[0].Positions[2]] ^= 0x08;
        FixCrc(data, elements[0], false);
        (Report report, _) = Decode(data);

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-decoded-as-core");
    }
}
