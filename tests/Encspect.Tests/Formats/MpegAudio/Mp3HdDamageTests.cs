using System.Collections;
using System.Text.RegularExpressions;
using Encspect.Core;
using Encspect.Formats.MpegAudio;
using Encspect.Formats.MpegAudio.Mp3Hd;
using Encspect.Host;
using Encspect.Host.Measurement;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.MpegAudio;

// Damage at every unit of mp3HD encodes (docs/design/mp3hd.md, "Damage"): every sample that the measurements keep equals that of the undamaged decode within
// 4 LSB of 16 bits, and the samples left out are counted. A unit is one MP3 frame with its lossless frame.
public class Mp3HdDamageTests(ITestOutputHelper output)
{
    private const int Bound = 4;
    private const int Unit = 1152;

    // The samples of the decoder's output before the first of the original (mpeg-audio.md): the measurements start there and end with the header's count.
    private const int Delay = 961;

    private static readonly string[] Sources =
    [
        "external-mp3hd-clicks-st44-cbr128.mp3", "external-mp3hd-chord-st48-vbr2.mp3", "external-mp3hd-chord-mo32-cbr64.mp3", "external-mp3hd-sparse-5s-st44.mp3",
        "external-mp3hd-tone-st44-cbr320.mp3", "external-mp3hd-noise-st44-cbr128.mp3",
    ];

    public static TheoryData<string, string> Cases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (string source in Sources)
            {
                foreach (string damage in new[] { "lossless flipped", "lossless zeroed", "lossless zeroed over several", "main data flipped", "side info flipped", "header flipped", "two headers flipped", "bytes inserted", "frame zeroed", "frames zeroed over several", "frame removed", "frame doubled", "cut" })
                {
                    data.Add(source, damage);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Only_samples_close_to_the_undamaged_decode_are_measured(string source, string damage)
    {
        Original original = Original.Read(source);
        (byte[] file, Node[] lossless, Node[] mp3, _, Dictionary<long, int[]> expected, _) = original;
        bool isLossless = damage.StartsWith("lossless", StringComparison.Ordinal);
        long wrong = 0;
        var leftOut = new List<long>();
        Node[] frames = isLossless ? lossless : mp3;
        int units = frames.Length;

        // The first frame of the list is the information frame. The long source is damaged at every seventh unit, which keeps the test's time down.
        for (int i = isLossless ? 0 : 1; i < units; i += units > 100 ? 7 : 1)
        {
            byte[] damaged = Damage(file, damage, frames, i);
            (Dictionary<long, int[]> actual, List<(long First, long Samples)> spans, string[] findings) = Decode(damaged);
            Assert.DoesNotContain(findings, code => code is "parse.failed" or "decode.failed" or "measure.failed");

            // One damaged place does not make the data another encode's. A cut stream has nothing past the cut, and a clip of less than 40 frames has too few
            // to number anew after frames were lost or repeated: there it can.
            if (damage != "cut" && (units >= 40 || damage is not ("frame removed" or "frame doubled" or "bytes inserted")))
            {
                Assert.DoesNotContain("mp3hd.data-mismatch", findings);
            }

            if (actual.Count == 0)
            {
                output.WriteLine($"unit {i}: not decoded as mp3HD");
                continue;
            }

            (long off, long first, _) = Compare(original, actual, spans);

            // Damage that neither a check nor a finding about the data shows is outside what can be left out (docs/design/mp3hd.md, "Damage"). A sample beyond
            // 16 bits can show it only after some of the wrong ones are written.
            if (off > 0 && findings.Any(code => code.StartsWith("mp3hd.", StringComparison.Ordinal) && code != "mp3hd.sample-out-of-range"))
            {
                output.WriteLine($"unit {i}: {off} samples measured wrong from {first}");
                wrong += off;
            }

            leftOut.Add(expected.Keys.LongCount(p => !actual.ContainsKey(p) || spans.Any(s => p >= s.First && p < s.First + s.Samples)));
        }

        output.WriteLine($"left out of {expected.Count}: least {leftOut.Min()}, average {leftOut.Average():F0}, most {leftOut.Max()}");
        Assert.Equal(0, wrong);
    }

    // One crafted damage for each rule that only damage reaches (docs/design/mp3hd.md, "Damage"): the frame is an MP3 frame, the information frame being
    // frame 0, but for "lossless start". Without its rule each case measures another number of samples, and some of them measure wrong ones.
    [Theory]
    // Where the MP3 size does not fit, checks that also hold beside the frame before do not prove a number: a removed and a repeated frame of quiet streams.
    [InlineData("external-mp3hd-sparse-5s-st44.mp3", "removed", 42, 218167)]
    [InlineData("external-mp3hd-silence-st44.mp3", "doubled", 1, 5760)]
    // Nor do 16 bits of checks, which a periodic signal meets under a wrong number.
    [InlineData("external-mp3hd-chord-mo32-cbr64.mp3", "removed", 5, 0)]
    // A sample beyond 16 bits shows damage only after it: the output is held back.
    [InlineData("built-mp3hd-block-types-st48.mp3", "global gain", 5, 7679)]
    [InlineData("external-mp3hd-clicks-st44-cbr128.mp3", "main data begin", 3, 6802)]
    [InlineData("external-mp3hd-st44-cbr128.mp3", "undefined table", 1, 42181)]
    [InlineData("external-mp3hd-clicks-st44-cbr128.mp3", "long scalefactors", 11, 8831)]
    [InlineData("external-mp3hd-chord-mo32-cbr64.mp3", "bytes after", 1, 1473)]
    [InlineData("external-mp3hd-opposite-st44.mp3", "channel mode", 1, 5749)]
    [InlineData("external-mp3hd-one-sample-st44.mp3", "channel mode", 1, 0)]
    // The frame before the damaged one has a granule without a check.
    [InlineData("external-mp3hd-tone-st44-cbr320.mp3", "lossless start", 8, 6527)]
    // A cut at the start takes the information frame, which alone says how many frames there were, so only proven numbers are measured: with the information
    // frame gone, and with two audio frames gone after it.
    [InlineData("external-mp3hd-opposite-st44.mp3", "start cut", 0, 8820)]
    [InlineData("external-mp3hd-clicks-st44-cbr128.mp3", "start cut", 0, 11025)]
    [InlineData("external-mp3hd-sparse-60-mo32-cbr64.mp3", "start cut", 2, 0)]
    // Frames lost or repeated are numbered anew: two of them, one lost and another repeated, which leaves the sizes as they were, a cut inside and bytes
    // inserted early in the stream.
    [InlineData("external-mp3hd-sparse-5s-st44.mp3", "two removed", 42, 217015)]
    [InlineData("external-mp3hd-sparse-5s-st44.mp3", "removed and doubled", 42, 204343)]
    [InlineData("external-mp3hd-sparse-5s-st44.mp3", "cut inside", 42, 215863)]
    [InlineData("external-mp3hd-sparse-5s-st44.mp3", "inserted", 3, 233719)]
    // An MP3 frame with damaged Huffman data says nothing of the numbers: compared, its failed check would end the proofs around it.
    [InlineData("external-mp3hd-sparse-5s-st44.mp3", "removed, another with an undefined table", 156, 210103)]
    // Without the information frame the number of the first frame is not known: taken as known, it would anchor the proofs and leave out less.
    [InlineData("external-mp3hd-sparse-5s-st44.mp3", "removed, and the information frame", 119, 207799)]
    // The lossless data are cut, so that their end is not reached: what lies past it anchors and rules out nothing, and nothing is proven here.
    [InlineData("external-mp3hd-st44-cbr128.mp3", "doubled, and the lossless data cut", 20, 0)]
    // Data that state more samples than the MP3 frames hold are not missing frames: nothing is left out for that.
    [InlineData("external-mp3hd-sparse-250-mo32-cbr64.mp3", "sample count", 0, 8000)]
    public void Each_sign_of_damage_leaves_out_what_it_makes_doubtful(string source, string damage, int frame, int measured)
    {
        Original original = Original.Read(source);
        byte[] file = original.File;
        byte[] damaged = damage switch
        {
            "removed" => Damage(file, "frame removed", original.Mp3, frame),
            "doubled" => Damage(file, "frame doubled", original.Mp3, frame),
            "two removed" => [.. file[..(int)original.Mp3[frame].Offset], .. file[(int)End(original.Mp3[frame + 1])..]],
            "removed and doubled" => Damage(Damage(file, "frame doubled", original.Mp3, 3 * frame), "frame removed", original.Mp3, frame),
            "cut inside" => [.. file[..(int)(original.Mp3[frame].Offset + 100)], .. file[(int)(original.Mp3[frame + 3].Offset + 100)..]],
            "inserted" => Damage(file, "bytes inserted", original.Mp3, frame),
            "bytes after" => [.. file[..(int)End(original.Mp3[frame])], .. new byte[47], .. file[(int)End(original.Mp3[frame])..]],
            // Stereo becomes joint stereo, and joint stereo stereo.
            "channel mode" => With(file, c => c[original.Mp3[frame].Offset + 3] ^= 0x40),
            "lossless start" => With(file, c => c[original.Lossless[frame].Offset] ^= 0x80),
            "start cut" => [.. file[..(int)original.Mp3[0].Offset], .. file[(int)End(original.Mp3[frame])..]],
            "sample count" => WithSampleCount(file, original.SampleCount, 1200),
            "removed, and the information frame" => Damage(Damage(file, "frame removed", original.Mp3, frame), "frame removed", original.Mp3, 0),
            "doubled, and the lossless data cut" => Damage(Cut(file, 102661, 40, (int)original.Mp3[0].Offset), "frame doubled", original.Mp3, frame),
            "removed, another with an undefined table" => Damage(WithSideInfo(file, original.Mp3[frame], "undefined table"), "frame removed", original.Mp3, 42),
            _ => WithSideInfo(file, original.Mp3[frame], damage),
        };
        (Dictionary<long, int[]> actual, List<(long First, long Samples)> spans, _) = Decode(damaged);

        (long wrong, _, long kept) = Compare(original, actual, spans);

        Assert.Equal(0, wrong);
        Assert.Equal(measured, kept);
    }

    // The finding says from where on the numbers change and by how many frames.
    [Theory]
    [InlineData("frame removed", "1 MP3 frame is missing at or before it")]
    [InlineData("frame doubled", "1 MP3 frame is repeated at or before it")]
    public void Renumbered_frames_are_reported(string damage, string says)
    {
        Original original = Original.Read("external-mp3hd-sparse-5s-st44.mp3");
        byte[] damaged = Damage(original.File, damage, original.Mp3, 42);

        Report report = Analyzer.CreateDefault().Analyze("damaged.mp3", new MemoryStream(damaged));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.frames-renumbered");
        Assert.Contains(says, finding.Message);
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.data-mismatch");

        // Every lossless frame but the lost one still has its MP3 frame: the sizes per frame go to the stream's end.
        Series sizes = report.Streams[0].Series.Single(s => s.Name == "Lossless Data Size");
        Assert.True(sizes.Values.Span[^1] > 0);
    }

    // Where nothing is numbered anew, nothing says so: a zeroed frame, which the distance counts rightly, and bytes inserted near the end, after which the
    // distance gives numbers that no check confirms.
    [Theory]
    [InlineData("external-mp3hd-sparse-5s-st44.mp3", "frame zeroed", 7)]
    [InlineData("external-mp3hd-mo48-cbr64.mp3", "bytes inserted", 1)]
    [InlineData("external-mp3hd-silence-st44.mp3", "bytes inserted", 1)]
    // Twice, two frames apart: the frames between get a number from the distance alone, which is no ground to count frames as repeated after them.
    [InlineData("external-mp3hd-mo48-cbr64.mp3", "bytes inserted twice", 1)]
    public void Numbers_that_no_search_changes_are_not_reported(string source, string damage, int every)
    {
        Original original = Original.Read(source);
        for (int i = 1; i < original.Mp3.Length; i += every)
        {
            byte[] damaged = damage == "bytes inserted twice" ? original.File : Damage(original.File, damage, original.Mp3, i);
            if (damage == "bytes inserted")
            {
                int at = (int)(original.Mp3[i].Offset + (original.Mp3[i].Length / 2));
                damaged = [.. original.File[..at], .. new byte[1400], .. original.File[at..]];
            }
            else if (damage == "bytes inserted twice" && i + 2 < original.Mp3.Length)
            {
                int at = (int)(original.Mp3[i].Offset + (original.Mp3[i].Length / 2));
                int then = (int)(original.Mp3[i + 2].Offset + (original.Mp3[i + 2].Length / 2));
                damaged = [.. original.File[..at], .. new byte[1400], .. original.File[at..then], .. new byte[1400], .. original.File[then..]];
            }

            Report report = Analyzer.CreateDefault().Analyze("damaged.mp3", new MemoryStream(damaged));

            // A frame that the inserted bytes split may be lost, and is then missing; none is repeated, and no more than those around them are missing.
            Assert.All(report.Findings.Where(f => f.Code == "mp3hd.frames-renumbered"), f => Assert.True(damage != "frame zeroed" && Regex.IsMatch(f.Message, ": [1-3] MP3 frames? (is|are) missing"), $"{i}: {f.Message}"));
        }
    }

    // The first audio frame of a VBR encode turned into bytes that are no frame: neither the table's places nor the distance then give the frames after it a number,
    // so only the search over the granule checks can.
    [Fact]
    public void Frames_that_no_place_or_distance_numbers_are_found_by_their_checks()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3hd", "external-mp3hd-chord-st48-vbr2.mp3"));
        Node[] frames = Analyzer.CreateDefault().Analyze("intact.mp3", new MemoryStream(file)).Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        // frames[0] is the information frame.
        byte[] damaged = [.. file[..(int)frames[1].Offset], .. Enumerable.Repeat((byte)0x55, 10), .. file[(int)frames[2].Offset..]];

        Report report = Analyzer.CreateDefault().Analyze("damaged.mp3", new MemoryStream(damaged));

        Assert.Contains(report.Findings, f => f.Code == "mp3hd.frames-renumbered");
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.not-decoded");
        Assert.StartsWith("mp3HD", Assert.Single(report.Streams).Codec, StringComparison.Ordinal);
    }

    // The same damage with the lossless data past their first 2,000 bytes replaced by noise: no check numbers a frame either, and the report says why.
    [Fact]
    public void Frames_that_nothing_numbers_leave_the_file_analyzed_as_MP3_with_the_reason()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3hd", "external-mp3hd-chord-st48-vbr2.mp3"));
        Report intact = Analyzer.CreateDefault().Analyze("intact.mp3", new MemoryStream(file));
        Node[] frames = intact.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        Node lossless = Descendants(intact.Root).Single(n => n.Name == "Lossless Frames");
        new Random(1).NextBytes(file.AsSpan((int)lossless.Offset + 2000, (int)lossless.Length - 2000));
        byte[] damaged = [.. file[..(int)frames[1].Offset], .. Enumerable.Repeat((byte)0x55, 10), .. file[(int)frames[2].Offset..]];

        Report report = Analyzer.CreateDefault().Analyze("damaged.mp3", new MemoryStream(damaged));

        Assert.Contains("cannot be placed", Assert.Single(report.Findings, f => f.Code == "mp3hd.not-decoded").Message, StringComparison.Ordinal);
        Assert.Equal("MPEG-1 Layer III", Assert.Single(report.Streams).Codec);
    }

    private static IEnumerable<Node> Descendants(Node node) => node.Children.SelectMany(c => new[] { c }.Concat(Descendants(c)));

    // One flipped bit in the entry count drops the table, not the lossless frames behind it.
    [Fact]
    public void An_entry_count_with_its_top_bit_set_drops_the_table_alone()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3hd", "external-mp3hd-chord-st48-vbr2.mp3"));
        Node table = Descendants(Analyzer.CreateDefault().Analyze("intact.mp3", new MemoryStream(file)).Root).Single(n => n.Name == "Frame Access Table");
        file[(int)table.Offset + 1] ^= 0x80;

        Report report = Analyzer.CreateDefault().Analyze("damaged.mp3", new MemoryStream(file));

        Assert.Contains("top bit", Assert.Single(report.Findings, f => f.Code == "mp3hd.header-invalid").Message, StringComparison.Ordinal);
        Assert.StartsWith("mp3HD", Assert.Single(report.Streams).Codec, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.not-decoded");
    }

    // A zeroed stretch has no checks: all the frames without one before the failed check are suspect, not only the last.
    [Fact]
    public void The_whole_run_without_a_check_before_a_failed_one_is_suspect()
    {
        Mp3HdCheck[] checks =
        [
            Mp3HdCheck.Holds, Mp3HdCheck.Unchecked, Mp3HdCheck.Unchecked, Mp3HdCheck.Unchecked, Mp3HdCheck.Fails, Mp3HdCheck.Unchecked, Mp3HdCheck.Holds,
        ];
        var frames = new ChunkedList<Mp3HdFrame>();
        foreach (Mp3HdCheck check in checks)
        {
            var granule = new Mp3HdGranule(0, 0, 0, 0, 0, 0, check);
            frames.Add(new Mp3HdFrame(0, 0, granule, granule, 2));
        }

        BitArray marked = MpegAudioParser.UncheckedBeforeFailed(frames);

        Assert.Equal([false, true, true, true, false, false, false], marked.Cast<bool>());
    }

    // The samples of the measured range that differ from the undamaged decode, the first of them, and the number of samples measured.
    private static (long Wrong, long First, long Kept) Compare(Original original, Dictionary<long, int[]> actual, List<(long First, long Samples)> spans)
    {
        long wrong = 0;
        long first = long.MaxValue;
        long kept = 0;
        foreach ((long position, int[] samples) in actual.Where(p => p.Key >= Delay && p.Key < original.End))
        {
            if (!spans.Any(s => position >= s.First && position < s.First + s.Samples))
            {
                kept++;
                if (!original.Samples.TryGetValue(position, out int[]? want) || samples.Zip(want).Any(p => Math.Abs(p.First - p.Second) > Bound))
                {
                    wrong++;
                    first = Math.Min(first, position);
                }
            }
        }

        return (wrong, first, kept);
    }

    private static long End(Node node) => node.Offset + node.Length;

    private static byte[] With(byte[] file, Action<byte[]> change)
    {
        byte[] copy = [.. file];
        change(copy);
        return copy;
    }

    // Bytes cut out of the ID3v2 tag, which is padded to the size it had.
    private static byte[] Cut(byte[] file, int at, int count, int tagEnd) =>
        [.. file[..at], .. file[(at + count)..tagEnd], .. new byte[count], .. file[tagEnd..]];

    private static byte[] WithSampleCount(byte[] file, Node count, long more) =>
        With(file, c => Mp3HdBuilder.Integer(count.Value!.AsInteger()!.Value + more, (int)count.Length).CopyTo(c, (int)count.Offset));

    // One field of the side information of an MPEG-1 frame without CRC, in every granule and channel but where one granule is enough.
    private static byte[] WithSideInfo(byte[] file, Node frame, string field) => With(file, copy =>
    {
        int side = (int)frame.Offset + 4;
        bool isMono = (copy[frame.Offset + 3] >> 6) == 3;

        // main_data_begin, private bits and scfsi come first; a granule of one channel has 59 bits (ISO/IEC 11172-3 2.4.1.7).
        int granules = 9 + (isMono ? 5 + 4 : 3 + 8);
        switch (field)
        {
            case "main data begin":
                SetBits(copy, side, 0, 9, 511);
                break;
            case "global gain":
                SetBits(copy, side, granules + (59 * 1) + 21, 8, 235);
                break;
            case "long scalefactors":
                SetBits(copy, side, granules + (59 * 2) + 29, 4, 15);
                break;
            default:
                // The first table_select, after block_type and mixed_block_flag where the windows switch: table 4 is not defined.
                bool isSwitched = (copy[side + ((granules + 33) / 8)] & (0x80 >> ((granules + 33) % 8))) != 0;
                SetBits(copy, side, granules + 34 + (isSwitched ? 3 : 0), 5, 4);
                break;
        }
    });

    private static void SetBits(byte[] data, int at, int bit, int width, int value)
    {
        for (int i = 0; i < width; i++)
        {
            int position = (at * 8) + bit + i;
            int mask = 0x80 >> (position % 8);
            data[position / 8] = (byte)(((value >> (width - 1 - i)) & 1) != 0 ? data[position / 8] | mask : data[position / 8] & ~mask);
        }
    }

    // An undamaged fixture: its bytes, its frames and its decode.
    private sealed record Original(byte[] File, Node[] Lossless, Node[] Mp3, Node SampleCount, Dictionary<long, int[]> Samples, long End)
    {
        public static Original Read(string source)
        {
            byte[] file = System.IO.File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd", source));
            Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(file));
            Node[] lossless = Nodes(probe.Root, "Lossless Frames").SelectMany(n => n.Children).Where(n => n.Name == "Lossless Frame").ToArray();
            Node[] mp3 = Nodes(probe.Root, "MPEG Audio").SelectMany(n => n.Children).Where(n => n.Name == "Frame").ToArray();
            return new(file, lossless, mp3, Nodes(probe.Root, "Sample Count").First(), Decode(file).Samples, Delay + probe.Streams[0].Samples);
        }
    }

    private static byte[] Damage(byte[] file, string damage, Node[] frames, int unit)
    {
        Node frame = frames[unit];
        Node last = frames[Math.Min(unit + 3, frames.Length - 1)];
        int at = (int)frame.Offset, length = (int)frame.Length;
        byte[] copy = [.. file];
        switch (damage)
        {
            case "lossless flipped":
                copy[at + (length / 2)] ^= 0x10;
                return copy;
            case "lossless zeroed":
            case "frame zeroed":
                copy.AsSpan(at, length).Clear();
                return copy;
            case "lossless zeroed over several":
            case "frames zeroed over several":
                copy.AsSpan(at + (length / 2), (int)(last.Offset + last.Length) - at - (length / 2)).Clear();
                return copy;
            case "side info flipped":
                copy[at + 8] ^= 0x10;
                return copy;
            case "header flipped":
                copy[at] ^= 0x10;
                return copy;
            case "two headers flipped":
                copy[at] ^= 0x10;
                copy[(int)frames[Math.Min(unit + 5, frames.Length - 1)].Offset + 1] ^= 0x80;
                return copy;
            case "bytes inserted":
                return [.. file[..(at + (length / 2))], .. new byte[516], .. file[(at + (length / 2))..]];
            case "main data flipped":
                copy[at + length - 8] ^= 0x10;
                return copy;
            case "frame removed":
                return [.. file[..at], .. file[(at + length)..]];
            case "frame doubled":
                return [.. file[..(at + length)], .. file[at..]];
            default:
                return file[..(at + (length / 2))];
        }
    }

    private static IEnumerable<Node> Nodes(Node node, string name) =>
        (node.Name == name ? [node] : Enumerable.Empty<Node>()).Concat(node.Children.SelectMany(c => Nodes(c, name)));

    // The decoded samples by position, the spans that the measurements leave out and the codes of the findings.
    private static (Dictionary<long, int[]> Samples, List<(long First, long Samples)> LeftOut, string[] Findings) Decode(byte[] file)
    {
        var sink = new PositionSink();
        var spans = new List<(long, long)>();
        Report report = Analyzer.CreateDefault().Analyze("damaged.mp3", new MemoryStream(file), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Output = sink.Declare, Measure = new MeasureOptions { LeftOut = (first, samples) => spans.Add((first, samples)) } },
        });
        return (sink.Samples, spans, report.Findings.Select(finding => finding.Code).ToArray());
    }

    private sealed class PositionSink : IPcmSink
    {
        private int _bits;

        public Dictionary<long, int[]> Samples { get; } = [];

        public IPcmSink Declare(DecodedStream stream)
        {
            _bits = stream.Format.BitsPerSample;
            return this;
        }

        public void Write(PcmBlock block)
        {
            // Analyzed as MP3: nothing is restored.
            if (_bits != 16)
            {
                return;
            }

            var bytes = new byte[CanonicalPcm.ByteCount(block, _bits)];
            CanonicalPcm.Write(block, _bits, bytes);
            int channels = bytes.Length / (2 * block.Length);
            for (int i = 0; i < block.Length; i++)
            {
                var values = new int[channels];
                for (int c = 0; c < channels; c++)
                {
                    values[c] = BitConverter.ToInt16(bytes, 2 * ((i * channels) + c));
                }

                Samples[block.Position + i] = values;
            }
        }

        public void End(long samples)
        {
        }
    }
}
