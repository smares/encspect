using System.Text.RegularExpressions;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The spans of docs/design/mp3pro.md, "What is withheld", checked on the derived fixtures of Nero's mp3PRO 64 kbps file against the decode of the undamaged file. A span is computed
// from the damage and the parser's scan of the elements (`Mp3ProScan` records: header flags and the frequency-coded flag, as the design defines them), never from the decoder's own
// spans: a lost frame, or a core frame whose main data are not available, leaves out the frames through the later of the third frame after it and the frame after the next
// frequency-coded frame; frames without a usable header, the frames through the frame after the first frequency-coded one at or after the next accepted header; a failed element CRC, the frames
// through the frame after the next frequency-coded one; a failed core CRC-16, the frame and the three after it (2 x (576 + 1,056) + 962 output samples from its first). The test checks:
//   - the frames written, exactly, and the lost, main-data-unavailable and after-gap counts;
//   - the positions of the "checksum failed" span, by decoding the file cut after each frame around its ends (the count after a cut at frame N is the span's frames before N);
//   - before the damage, bit for bit equality with the undamaged decode;
//   - past every span, without a gap (an element's or the core's CRC fails; no noise generator restarts), bit for bit equality in the whole band;
//   - past every span after a gap, the noise floor runs from a phase the lost frames moved: below the replicated range (less one QMF band) the energy of the difference is under 1 (float
//     round-off), and in each of four bands of the replicated range the energy summed over the frames past the span is within 2 dB of the undamaged decode's and within 10 dB in each frame.
// Limits: the replicated range's per-frame energies move by noise alone by up to 6 dB, so these tolerances cannot show a state error smaller than that, nor a span longer than it
// needs to be; a failed element CRC's effect here fades long before the span's end (0.003 of an LSB at frame 45, none from 75 on, the span ends at 77), so that span is shown not too short only.
public class Mp3ProSpanTests
{
    private const string Source = "mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3";
    private const string Prefix = "mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-";
    // Frame 17 of this file is the header that changes the pseudo-stereo width from 3 to 2: cut out, the decoder would keep 3 up to the next header, 22.0 LSB off in audio that was measured.
    [Fact]
    public void TheFramesUpToAHeaderThatDiffersAfterALossAreNotMeasured()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3pro/external-audition3-mp3pro-44k-cbr48-lcs.mp3"));
        Node[] frames = Decode(data).Report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        byte[] cut = [.. data.AsSpan(0, (int)frames[17].Offset), .. data.AsSpan((int)(frames[17].Offset + frames[17].Length))];

        (Report report, _) = Decode(cut);

        // Up to the next header and the width's settling behind it.
        Assert.Equal(70272, report.Streams.Single(s => s.Codec is not null).Measurements!.WithheldByReason[WithholdReason.AfterGap]);
    }

    // Frame 18 of this file zeroed, so that it and its element are lost: the frame after the next one's unsettled borders is the third the chirp factors reach (14.6 LSB of 16 bits with two).
    [Fact]
    public void TheThirdFrameOfUnsettledChirpFactorsIsNotMeasured()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3pro/external-lamex-mp3pro-vbr-v2-mono.mp3"));
        Node[] frames = Decode(data).Report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        byte[] zeroed = [.. data];
        zeroed.AsSpan((int)frames[18].Offset, (int)frames[18].Length).Clear();

        (Report report, _) = Decode(zeroed);

        Assert.Equal(6912, report.Streams.Single(s => s.Codec is not null).Measurements!.WithheldByReason[WithholdReason.AfterGap]);
    }

    // At most this many samples more after a gap while the chirp factor is followed from both ends: six frames to agree within 1/4,096, and the one after them.
    internal const long ChirpReach = 7 * 2304;

    private const int Frame = 1152;
    private const double ToleranceDb = 2.0;
    private const double FrameToleranceDb = 10.0;

    // The frames after a failed core CRC-16's frame that depend on it: 962 + 2 x (576 + 1,056) output samples from its first.
    private static readonly int CoreDependent = (962 + (2 * (576 + 1056)) - 1) / Frame;

    // A damage: the frames whose element is lost, whose element CRC fails, whose core CRC-16 fails, the core frames whose main data are not available, whether the stream
    // starts without a usable header, the frames the fixture lacks from `Shift` on (the reference's frames are that many ahead of the fixture's from the first damage), and the frame
    // of the first damage that changes output (-1: none).
    private sealed record Spec(int Frames, int Skipped, int[] Lost, int[] Crc, int[] Core, int[] Mdu, bool NoHeader, int Shift, int FirstDamage);

    private static readonly int[] None = [];

    private static readonly Dictionary<string, Spec> Specs = new()
    {
        ["gap-span"] = new(80, 0, [10], None, None, None, false, 0, 10),
        ["crc-in-gap-span"] = new(80, 0, [10], [11], None, None, false, 0, 10),
        ["crc-at-gap-span-end"] = new(90, 0, [36], [39], None, None, false, 0, 36),
        ["element-crc-fails"] = new(80, 0, None, [40], None, None, false, 0, 40),
        ["core-crc-fails"] = new(84, 0, None, None, [78], None, false, 0, 78),
        ["core-crc-fails-far-from-frequency-coded"] = new(80, 0, None, None, [40], None, false, 0, 40),
        ["level-out-of-range-first-channel"] = new(80, 0, [18], None, None, None, false, 0, 18),
        ["before-header"] = new(80, 0, None, None, None, None, true, 0, 0),
        ["cut-mid-stream"] = new(80, 43, None, None, None, [0, 1], true, 0, 0),
        ["damaged-headers"] = new(80, 0, [38], None, None, None, false, 0, 38),
        ["damaged-elements"] = new(80, 0, [18, 20, 24, 28], [14], None, None, false, 0, 12),
        ["frame-dropped"] = new(120, 0, [40], None, None, [41], false, 1, 40),
    };

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (string name in Specs.Keys)
        {
            data.Add(name);
        }

        return data;
    }

    // The records of the parser's scan of a file's elements, in file order.
    // Without the map, the elements are placed by their order after the frames that have none at the start: the files this is used on have an element in every frame after those. A file with a frame
    // missing an element mid-stream needs the map (Mp3ProMutationTests builds it from the undamaged file's offsets).
    internal static SbrRecord[] Records(byte[] file, int frames, Dictionary<long, int>? frameByOffset = null)
    {
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(file));
        Node audio = probe.Root.Children.Single(n => n.Name == "MPEG Audio");
        bool isMono = probe.Streams.Single(s => s.Codec is not null).Channels == 1;
        var scan = new Mp3ProScan(22050);
        Node[] elements = audio.Children.Single(n => n.Name == "SBR Elements").Children.Where(n => n.Name == "SBR Element").ToArray();
        var records = new SbrRecord[frames];
        int lead = frames - elements.Length;
        // The frame an element belongs to: by its place in the list, or, where frames have none, by the frame the undamaged file has at its offset.
        Node?[] byFrame = new Node?[frames];
        for (int j = 0; j < elements.Length; j++)
        {
            int frame = frameByOffset is null ? lead + j : frameByOffset[(elements[j].Ranges?.First().Offset) ?? elements[j].Offset];
            byFrame[frame] = elements[j];
        }

        int first = frameByOffset is null ? lead : 0;
        for (int i = first; i < frames; i++)
        {
            Node? element = byFrame[i];
            if (element is null)
            {
                scan.Process(i - first, false, isMono, Mp3ProElement.Frame([], 0, isMono), null, -1, null, 0);
                continue;
            }

            ByteRange[] ranges = (element.Ranges ?? [new ByteRange(element.Offset, element.Length)]).ToArray();
            byte[] segment = ranges.SelectMany(r => file.AsSpan((int)r.Offset, (int)r.Length).ToArray()).ToArray();
            SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, isMono);
            scan.Process(i - first, false, isMono, framing, segment, ranges[0].Offset, ranges.Length > 1 ? ranges : null, 0);
        }

        for (int i = first; i < frames; i++)
        {
            records[i] = scan.Records[i - first];
        }

        return records;
    }

    private static (Report Report, VorbisStreams.RecordingSink Sink) Decode(byte[] data)
    {
        var sink = new VorbisStreams.RecordingSink();
        Report report = Analyzer.CreateDefault().Analyze("span.mp3", new MemoryStream(data), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = DecodeGoldenCounts.Measure, Output = _ => sink },
        });
        return (report, sink);
    }

    // The band replication's delay: the first samples of a frame after one that is left out are left out too.
    internal const int Delayed = 962;

    // The samples of frame i that are left out for one reason: its own where the frame is left out, the delayed ones where the frame before is. A frame that is not written has none.
    internal static long LeftOut(bool[] frames, bool[] unwritten, int i) =>
        unwritten[i] ? 0 : frames[i] ? Frame - (i > 0 && unwritten[i - 1] ? Delayed : 0) : i > 0 && frames[i - 1] ? Delayed : 0;

    private static float[][] ByFrame(VorbisStreams.RecordingSink sink, int frames, out bool[] written)
    {
        float[][] samples = [new float[frames * Frame], new float[frames * Frame]];
        written = new bool[frames];
        foreach ((long position, float[][] channels) in sink.Blocks)
        {
            for (int i = 0; i < channels[0].Length && position + i < frames * Frame; i++)
            {
                samples[0][position + i] = channels[0][i];
                samples[1][position + i] = channels[1][i];
                written[(position + i) / Frame] = true;
            }
        }

        return samples;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_spans_are_where_the_design_puts_them_and_the_output_past_them_equals_the_undamaged_decode(string name)
    {
        Spec spec = Specs[name];
        int frames = spec.Frames;
        byte[] whole = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Source));
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(whole));
        Node[] sourceFrames = probe.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        int sourceCount = spec.Skipped + frames + spec.Shift;
        byte[] undamaged = whole[..(int)sourceFrames[sourceCount].Offset];
        bool[] coded = Records(undamaged, sourceCount).Select(r => (r.Flags & SbrFlags.FrequencyCoded) != 0).ToArray();
        (Report _, VorbisStreams.RecordingSink referenceSink) = Decode(undamaged);
        float[][] expected = ByFrame(referenceSink, sourceCount, out _);

        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Prefix + name + ".mp3"));
        (Report report, VorbisStreams.RecordingSink sink) = Decode(data);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.limit");
        float[][] actual = ByFrame(sink, frames, out bool[] written);
        StreamMeasurements measurements = report.Streams.Single(s => s.Codec is not null).Measurements!;
        Node[] fixtureFrames = report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();

        // The reference frame that a fixture frame corresponds to.
        int Reference(int frame) => spec.Skipped + frame + (frame >= spec.FirstDamage && spec.FirstDamage >= 0 ? spec.Shift : 0);
        bool IsCoded(int frame) => coded[Reference(frame)];
        int NextCoded(int from) => Enumerable.Range(from, frames - from).Cast<int?>().FirstOrDefault(j => IsCoded(j!.Value)) ?? frames;
        int SpanEnd(int from, int minimum) => Math.Max(Math.Min(from + minimum, frames - 1), Math.Min(NextCoded(from + 1) + 1, frames - 1));

        // The unwritten frames: each lost frame, main-data-unavailable frame or run without a header opens a span, and spans that overlap join. Before the first accepted header band replication is off, so a span a gap opens
        // there ends after its minimum, and the frames after it are written like any other before the header.
        var unwritten = new bool[frames];
        var noHeader = new bool[frames];
        SbrRecord[] own = Records(data, frames);
        int firstHeader = Enumerable.Range(0, frames).Cast<int?>().FirstOrDefault(i => (own[i!.Value].Flags & SbrFlags.HasHeader) != 0 && own[i.Value].Decision is SbrDecision.Decoded or SbrDecision.ReBordered) ?? frames;

        void Open(int from, int minimum)
        {
            int end = from < firstHeader ? Math.Min(from + minimum, frames - 1) : SpanEnd(from, minimum);
            for (int i = from; i <= end; i++)
            {
                unwritten[i] = true;
            }
        }

        foreach (int lost in spec.Lost)
        {
            Open(lost, 3);
        }

        // Each core frame whose main data are not available opens a span of its own (frame 41 of the dropped-frame file, one after its lost frame).
        foreach (int unavailable in spec.Mdu)
        {
            Open(unavailable, 3);
        }

        if (spec.NoHeader)
        {
            // The frames before the first accepted header, the header frame and the frame after the first frequency-coded one at or after it are left out of the measurements as "no SBR header", where they are written.
            for (int i = 0; i <= Math.Min(NextCoded(firstHeader) + 1, frames - 1); i++)
            {
                noHeader[i] = !unwritten[i];
            }
        }

        for (int i = 0; i < frames; i++)
        {
            Assert.Equal(!unwritten[i], written[i]);
        }

        // The delayed output of a frame that is not written is not written either; the comparisons below take the reference's samples for it.
        int afterUnwritten = 0;
        for (int i = 1; i < frames; i++)
        {
            if (written[i] && !written[i - 1])
            {
                afterUnwritten++;
                Assert.Contains(sink.Blocks, b => b.Position == (i * Frame) + Delayed);
                for (int c = 0; c < 2; c++)
                {
                    expected[c].AsSpan(Reference(i) * Frame, Delayed).CopyTo(actual[c].AsSpan(i * Frame));
                }
            }
        }

        int unwrittenCount = unwritten.Count(u => u);
        Assert.Equal(spec.Lost.Length * (long)Frame, measurements.LostSamples);
        Assert.Equal(spec.Mdu.Length * (long)Frame, measurements.WithheldByReason[WithholdReason.MainDataUnavailable]);
        // And the frames written while the chirp factor may still differ, left out of the measurements only (ChirpReach after each gap).
        long afterGap = ((unwrittenCount - spec.Lost.Length - spec.Mdu.Length) * (long)Frame) + (afterUnwritten * Delayed);
        Assert.InRange(measurements.WithheldByReason[WithholdReason.AfterGap], afterGap, afterGap + (Math.Max(1, spec.Lost.Length + spec.Mdu.Length) * ChirpReach));

        // The "checksum failed" frames: written frames within a failed element's span (through the frame after the next frequency-coded one) or a failed core CRC-16's (the frame and
        // the frames that depend on it).
        var failed = new bool[frames];
        foreach (int crc in spec.Crc)
        {
            for (int i = crc; i <= SpanEnd(crc, 0); i++)
            {
                failed[i] = true;
            }
        }

        foreach (int core in spec.Core)
        {
            for (int i = core; i <= Math.Min(core + CoreDependent, frames - 1); i++)
            {
                failed[i] = true;
            }
        }

        for (int i = 0; i < frames; i++)
        {
            failed[i] &= written[i];
        }

        long Failed(int count) => Enumerable.Range(0, count).Sum(i => LeftOut(failed, unwritten, i));
        // The chirp factor after a failed frame may take some frames more than the core's span, up to ChirpReach after each run of them.
        long runs = Enumerable.Range(0, frames).Count(i => failed[i] && (i == 0 || !failed[i - 1]));
        Assert.InRange(measurements.WithheldByReason[WithholdReason.ChecksumFailed], Failed(frames), Failed(frames) + (runs * ChirpReach));
        Assert.Equal(Enumerable.Range(0, frames).Sum(i => noHeader[i] || i == 0 || !failed[i - 1] ? LeftOut(noHeader, unwritten, i) : 0), measurements.WithheldByReason[WithholdReason.NoSbrHeader]);

        // Their positions: the count of a file cut after frame N is the failed frames before N, for N at each end of each run.
        for (int n = 1; n < frames; n++)
        {
            bool edge = failed[n - 1] != failed[n] || (n > 1 && failed[n - 2] != failed[n - 1]) || (n + 1 < frames && failed[n] != failed[n + 1]);
            if (!edge || !failed.Any(f => f))
            {
                continue;
            }

            (Report cut, _) = Decode(data[..(int)fixtureFrames[n].Offset]);
            long count = cut.Streams.Single(s => s.Codec is not null).Measurements!.WithheldByReason[WithholdReason.ChecksumFailed];
            Assert.True(count >= Failed(n) && count <= Failed(n) + (runs * ChirpReach), $"{name}: {count} samples are withheld as checksum failed before frame {n}, expected {Failed(n)}");
        }

        // Before the damage: the same samples, bit for bit.
        for (int i = 0; i < spec.FirstDamage; i++)
        {
            Assert.True(Equal(actual, expected, i, spec.Skipped), $"{name}: frame {i} differs");
        }

        int pastSpan = Math.Max(Math.Max(Array.FindLastIndex(unwritten, u => u), Array.FindLastIndex(failed, f => f)), Array.FindLastIndex(noHeader, n => n)) + 1;
        bool hasGap = unwrittenCount > 0 || noHeader.Any(n => n);
        if (spec.Lost.Length + spec.Crc.Length + spec.Core.Length == 0 && !spec.NoHeader && spec.Mdu.Length == 0)
        {
            return;
        }

        if (!hasGap)
        {
            // No gap, no noise generator restarts: past the span the whole band equals the undamaged decode bit for bit.
            Assert.True(frames - pastSpan >= 2, $"{name}: only {frames - pastSpan} frames past the span");
            for (int i = pastSpan; i < frames; i++)
            {
                Assert.True(Equal(actual, expected, i, spec.Skipped), $"{name}: frame {i} past the span differs");
            }

            if (spec.Crc.Length > 0)
            {
                for (int i = spec.Crc[0]; i < spec.Crc[0] + 2; i++)
                {
                    Assert.True(MaxDifference(actual, expected, i, spec.Skipped) > 1.0 / 32768, $"{name}: frame {i} inside the span does not differ");
                }
            }
            else
            {
                // A failed core CRC-16 does not change the samples written: the span is for the measurements only.
                for (int i = 0; i < frames; i++)
                {
                    Assert.True(Equal(actual, expected, i, spec.Skipped), $"{name}: frame {i} differs");
                }
            }

            return;
        }

        if (pastSpan >= frames)
        {
            return;
        }

        // After a gap: below the replicated range the difference is round-off; in the replicated range the energy of each band agrees.
        Node rangeNode = probe.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Single(n => n.Name == "SBR Elements").Children.SelectMany(e => e.Children).First(n => n.Name == "Replicated Range");
        Match range = Regex.Match(Fixtures.Plain(rangeNode.Value?.ToString()) ?? string.Empty, @"(\d+) to (\d+)");
        double first = double.Parse(range.Groups[1].Value);
        double last = double.Parse(range.Groups[2].Value);
        double[] edges = Enumerable.Range(0, 5).Select(i => first + ((last - first) * i / 4)).ToArray();
        double coreEdge = first - (44100.0 / 128);
        var bandsActual = new double[4];
        var bandsExpected = new double[4];
        int compared = 0;
        // A frame after one that is not written holds too few samples for its spectrum.
        for (int i = pastSpan; i < frames; i++)
        {
            if (i > 0 && !written[i - 1])
            {
                continue;
            }

            for (int c = 0; c < 2; c++)
            {
                double low = Energy(Difference(actual[c], expected[c], i * Frame, Reference(i) * Frame), 0, coreEdge);
                Assert.True(low < 1.0, $"{name}: frame {i} channel {c} differs below the replicated range by an energy of {low:F2}");
                for (int b = 0; b < 4; b++)
                {
                    double got = Energy(Window(actual[c], i * Frame), edges[b], edges[b + 1]);
                    double want = Energy(Window(expected[c], Reference(i) * Frame), edges[b], edges[b + 1]);
                    bandsActual[b] += got;
                    bandsExpected[b] += want;
                    double frameDb = 10 * Math.Log10(got / want);
                    Assert.True(Math.Abs(frameDb) <= FrameToleranceDb, $"{name}: frame {i} channel {c}, the band from {edges[b]:F0} to {edges[b + 1]:F0} Hz differs by {frameDb:F2} dB");
                }
            }

            compared++;
        }

        for (int b = 0; b < 4; b++)
        {
            // Over a single frame only the frame's own tolerance holds.
            double db = 10 * Math.Log10(bandsActual[b] / bandsExpected[b]);
            Assert.True(Math.Abs(db) <= (compared > 1 ? ToleranceDb : FrameToleranceDb), $"{name}: the band from {edges[b]:F0} to {edges[b + 1]:F0} Hz differs by {db:F2} dB over {compared} frames past the span");
        }
    }

    // The flush frames at the end of an encode are written and measured: nothing is lost or withheld in the undamaged file.
    [Fact]
    public void Flush_frames_of_the_undamaged_file_are_written_and_measured()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Source));
        (Report report, VorbisStreams.RecordingSink sink) = Decode(data);
        StreamInfo stream = report.Streams.Single(s => s.Measurements is not null);
        int frames = sink.Blocks.Sum(b => b.Item2[0].Length) / Frame;
        ByFrame(sink, frames, out bool[] written);
        Assert.All(written, w => Assert.True(w));
        Assert.Equal(0, stream.Measurements!.LostSamples);
        Assert.Equal(0, stream.Measurements.WithheldSamples);
    }

    // A border mismatch that the parser re-borders, not loses, and a continuity bit flipped, which is decoded as read: both frames are written and measured, and no span follows them.
    // Both are MusicMatch Jukebox 10 files of the mp3PRO fixtures, whose first lost frame (frame 3 of the border file, frame 38 of the crossover file) has a span of its own earlier on.
    [Theory]
    [InlineData("derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches", 165, "ReBordered", 3)]
    [InlineData("derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32", 37, "Decoded", -1)]
    public void A_re_bordered_or_continuity_flipped_frame_is_written_and_measured_with_no_span(string name, int frame, string decision, int lost)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3pro/" + name + ".mp3"));
        (Report report, VorbisStreams.RecordingSink sink) = Decode(data);
        int frames = report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Count(n => n.Name == "Frame");
        SbrRecord[] records = Records(data, frames);
        Assert.Equal(decision, records[frame].Decision.ToString());
        ByFrame(sink, frames, out bool[] written);
        Assert.True(written[frame], $"{name}: frame {frame} is not written");
        StreamMeasurements measurements = report.Streams.Single(s => s.Codec is not null).Measurements!;
        Assert.Equal(0, measurements.WithheldByReason[WithholdReason.ChecksumFailed]);

        // The frame is outside every span: the frames not written are those of the lost frames' spans (through the frame after the next frequency-coded one, at least three).
        bool IsCoded(int i) => (records[i].Flags & SbrFlags.FrequencyCoded) != 0 && records[i].Decision is SbrDecision.Decoded or SbrDecision.ReBordered;
        int NextCoded(int from) => Enumerable.Range(from, Math.Max(0, frames - from)).Cast<int?>().FirstOrDefault(j => IsCoded(j!.Value)) ?? frames;
        var inSpan = new bool[frames];
        for (int i = 0; i < frames; i++)
        {
            if (records[i].Decision == SbrDecision.Lost)
            {
                for (int j = i; j <= Math.Max(Math.Min(i + 3, frames - 1), Math.Min(NextCoded(i + 1) + 1, frames - 1)); j++)
                {
                    inSpan[j] = true;
                }
            }
        }

        Assert.False(inSpan[frame], $"{name}: frame {frame} lies in a span");
        long delayed = Enumerable.Range(1, frames - 1).Count(i => !inSpan[i] && inSpan[i - 1]) * (long)Delayed;
        long left = (inSpan.Count(x => x) * (long)Frame) + delayed;
        Assert.InRange(measurements.LostSamples + measurements.WithheldByReason[WithholdReason.AfterGap], left, left + (records.Count(r => r.Decision == SbrDecision.Lost) * ChirpReach));
        if (lost >= 0)
        {
            Assert.Equal(SbrDecision.Lost, records[lost].Decision);
        }

        for (int i = 0; i < frames; i++)
        {
            if (i < 38 || i >= frame)
            {
                Assert.Equal(!inSpan[i], written[i]);
            }
        }
    }

    private static bool Equal(float[][] actual, float[][] expected, int frame, int skipped) =>
        actual[0].AsSpan(frame * Frame, Frame).SequenceEqual(expected[0].AsSpan((skipped + frame) * Frame, Frame)) && actual[1].AsSpan(frame * Frame, Frame).SequenceEqual(expected[1].AsSpan((skipped + frame) * Frame, Frame));

    private static double MaxDifference(float[][] actual, float[][] expected, int frame, int skipped) =>
        Enumerable.Range(0, Frame).Max(i => Math.Max(Math.Abs(actual[0][(frame * Frame) + i] - expected[0][((skipped + frame) * Frame) + i]), Math.Abs(actual[1][(frame * Frame) + i] - expected[1][((skipped + frame) * Frame) + i])));

    private static double[] Window(float[] a, int offset)
    {
        var d = new double[Frame];
        for (int i = 0; i < Frame; i++)
        {
            d[i] = a[offset + i] * 32768.0 * (0.5 - (0.5 * Math.Cos(2 * Math.PI * i / Frame)));
        }

        return d;
    }

    private static double[] Difference(float[] a, float[] b, int offsetA, int offsetB)
    {
        var d = new double[Frame];
        for (int i = 0; i < Frame; i++)
        {
            d[i] = (a[offsetA + i] - b[offsetB + i]) * 32768.0 * (0.5 - (0.5 * Math.Cos(2 * Math.PI * i / Frame)));
        }

        return d;
    }

    private static readonly double[] Cos = Enumerable.Range(0, Frame).Select(i => Math.Cos(2 * Math.PI * i / Frame)).ToArray();
    private static readonly double[] Sin = Enumerable.Range(0, Frame).Select(i => Math.Sin(2 * Math.PI * i / Frame)).ToArray();

    // The energy of a windowed frame's bins from `low` up to `high` Hz at 44,100 Hz.
    private static double Energy(double[] d, double low, double high)
    {
        int first = (int)Math.Ceiling(low / 44100.0 * Frame);
        int last = Math.Min(Frame / 2, (int)Math.Ceiling(high / 44100.0 * Frame) - 1);
        double total = 0;
        for (int k = first; k <= last; k++)
        {
            double re = 0, im = 0;
            for (int i = 0; i < Frame; i++)
            {
                int index = (int)((long)k * i % Frame);
                re += d[i] * Cos[index];
                im -= d[i] * Sin[index];
            }

            total += (re * re) + (im * im);
        }

        return total;
    }

    [Fact]
    public void A_mono_core_before_the_first_header_has_equal_channels_bit_for_bit()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3pro/derived-musicmatch10-mp3pro-44k-cbr32-before-header.mp3"));
        (Report report, VorbisStreams.RecordingSink sink) = Decode(data);
        float[][] samples = ByFrame(sink, 160, out bool[] written);

        // The first header is in frame 36: its pseudo-stereo starts there.
        for (int i = 0; i < 36; i++)
        {
            Assert.True(written[i], $"frame {i} is not written");
            Assert.True(samples[0].AsSpan(i * Frame, Frame).SequenceEqual(samples[1].AsSpan(i * Frame, Frame)), $"the channels of frame {i} differ");
        }

        Assert.Contains(Enumerable.Range(40, 100), i => !samples[0].AsSpan(i * Frame, Frame).SequenceEqual(samples[1].AsSpan(i * Frame, Frame)));
    }

    [Fact]
    public void The_core_before_the_first_header_is_at_the_alignment_of_the_frames_after_it()
    {
        byte[] whole = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3pro/external-musicmatch10-mp3pro-44k-cbr64.mp3"));
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(whole));
        Node[] sourceFrames = probe.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        float[][] expected = ByFrame(Decode(whole[..(int)sourceFrames[80].Offset]).Sink, 80, out _);
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3pro/derived-musicmatch10-mp3pro-44k-cbr64-before-header.mp3"));
        float[][] actual = ByFrame(Decode(data).Sink, 80, out bool[] written);

        // The first header is in frame 38. Below the core's cutoff the frames before it equal the undamaged decode's within round-off, which a shifted core would not.
        for (int i = 3; i < 38; i++)
        {
            Assert.True(written[i], $"frame {i} is not written");
            for (int c = 0; c < 2; c++)
            {
                double low = Energy(Difference(actual[c], expected[c], i * Frame, i * Frame), 0, 8000);
                Assert.True(low < 1.0, $"frame {i} channel {c} differs below the core's cutoff by an energy of {low:F2}");
            }
        }
    }

    // A lost frame takes a change of the header with it (two encodes joined): the frames to the next header are left out, and so is what the filter banks
    // still hold after it (without that, 12.2 LSB were measured in the frame after the header's), and the chirp factors settle only on elements read under a header
    // that is not doubted (without that, 6.5 LSB were measured three frames after the next header change).
    [Theory]
    [InlineData("mp3pro/external-musicmatch10-mp3pro-44k-cbr24.mp3", "sample-kit/external-nero-rom-mp3pro-cbr18-mono.mp3", 40)]
    [InlineData("mp3pro/external-lamex-mp3pro-vbr-v2-mono.mp3", "sample-kit/external-nero-rom-mp3pro-cbr64.mp3", 41)]
    public void NothingReadUnderAStaleHeaderIsMeasured(string start, string joined, int startFrames)
    {
        static byte[] Head(string name, int count)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
            Node[] frames = Analyzer.CreateDefault().Analyze(name, new MemoryStream(data)).Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
            return data[..(int)frames[count].Offset];
        }

        byte[] first = Head(start, startFrames);
        byte[] second = Head(joined, 37);
        var bench = new DamageBench("joined.mp3", [.. first, .. second, .. first], "mp3pro");

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.ZeroedUnit, 40, 0));

        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumFor("mp3pro"));
    }
}
