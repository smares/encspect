using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding.Mp3Pro;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// What the decoder keeps and what it drops around damage (docs/design/mp3pro.md, "Damaged input"), as the black-box comparison with MusicMatch Jukebox 10 shows it: a frame lost to a level out of
// range keeps the decoder's state, a header whose element fails its checksum is not applied, the elements that code across time after a failed checksum are decoded as read, and a header
// whose tables cannot be built leaves the replicated range unbuilt for the frames after it.
public class Mp3ProDamagedStateTests
{
    private const string Source = "mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3";
    private const string Prefix = "mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-";
    private const int Frame = 1152;
    private const int Frames = 80;

    // A header whose checksum fails leaves the next one to start the stream again, also where it is the same header as before: the headers after it must still be read with their own tables.
    [Fact]
    public void A_header_accepted_again_after_one_whose_checksum_fails_leaves_the_later_headers_their_own_band_tables()
    {
        byte[] source = Load("mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-stop-band-one-step-down.mp3");
        Report report = Analyzer.CreateDefault().Analyze("source.mp3", new MemoryStream(source));
        Node audio = report.Root.Children.Single(n => n.Name == "MPEG Audio");
        Node[] frames = audio.Children.Where(n => n.Name == "Frame").ToArray();
        Node[] elements = Descendants(audio).Where(n => n.Name == "SBR Element").ToArray();

        // The stream up to the header of frame 37 twice, the second time with a bit of the first element's CRC flipped, then the whole stream.
        int cut = (int)frames[37].Offset;
        int start = (int)frames[0].Offset;
        byte[] second = source[start..cut];
        int[] positions = (elements[0].Ranges ?? [new ByteRange(elements[0].Offset, elements[0].Length)]).SelectMany(r => Enumerable.Range((int)r.Offset - start, (int)r.Length)).ToArray();
        SbrFraming framing = Mp3ProElement.Frame(positions.Take(4).Select(i => second[i]).ToArray(), positions.Length, false);
        int bit = framing.BodyBit + 1;
        second[positions[bit >> 3]] ^= (byte)(0x80 >> (bit & 7));
        byte[] file = [.. source[..cut], .. second, .. source[start..]];

        string[] Ranges(Report of) => Descendants(of.Root).Where(n => n.Name == "Replicated Range").Select(n => n.Value!.ToString()!).ToArray();
        string[] plain = Ranges(report);
        // The headers of frames 0, 37 and 75, and the summary.
        Assert.Equal(4, plain.Length);
        Assert.NotEqual(plain[0], plain[1]);
        Assert.Equal([plain[0], plain[0], plain[1], plain[2], plain[3]], Ranges(Analyzer.CreateDefault().Analyze("crafted.mp3", new MemoryStream(file))));
    }

    private static byte[] Load(string path) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, path));

    private static float[][] Decode(byte[] data, int frames)
    {
        var sink = new VorbisStreams.RecordingSink();
        Analyzer.CreateDefault().Analyze("state.mp3", new MemoryStream(data), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = DecodeGoldenCounts.Measure, Output = _ => sink },
        });
        float[][] samples = [new float[frames * Frame], new float[frames * Frame]];
        foreach ((long position, float[][] channels) in sink.Blocks)
        {
            for (int i = 0; i < channels[0].Length && position + i < frames * Frame; i++)
            {
                samples[0][position + i] = channels[0][i];
                samples[1][position + i] = channels[1][i];
            }
        }

        return samples;
    }

    // The largest difference in the frame, in 16-bit steps.
    private static double Lsb(float[][] a, float[][] b, int frame, int from = 0) =>
        Enumerable.Range(from, Frame - from).Max(i => Math.Max(Math.Abs(a[0][(frame * Frame) + i] - b[0][(frame * Frame) + i]), Math.Abs(a[1][(frame * Frame) + i] - b[1][(frame * Frame) + i]))) * 32768;

    [Fact]
    public void A_frame_lost_to_a_level_out_of_range_leaves_the_frames_after_its_span_equal_to_the_undamaged_decode()
    {
        float[][] damaged = Decode(Load(Prefix + "second-channel-failed.mp3"), Frames);
        float[][] undamaged = Decode(Load(Source), Frames);

        // Frame 40 follows frames that are not written: its delayed output is not written either.
        for (int i = 40; i < Frames; i++)
        {
            int from = i == 40 ? Mp3ProSpanTests.Delayed : 0;
            Assert.True(Lsb(damaged, undamaged, i, from) <= 2.5, $"frame {i} differs from the undamaged decode by {Lsb(damaged, undamaged, i, from):F1} LSB");
        }
    }

    [Fact]
    public void A_header_whose_element_fails_its_checksum_before_the_first_header_is_not_applied()
    {
        byte[] file = Load(Prefix + "header-crc-fails.mp3");
        SbrRecord[] records = Mp3ProSpanTests.Records(file, Frames);

        Assert.Equal(SbrDecision.Off, records[0].Decision);
        Assert.Equal(SbrReason.BeforeHeader, records[0].Reason);
        Assert.NotEqual(SbrFlags.None, records[0].Flags & SbrFlags.CrcFailed);
        for (int i = 1; i < 38; i++)
        {
            Assert.Equal((SbrDecision.Off, SbrReason.BeforeHeader), (records[i].Decision, records[i].Reason));
        }

        Assert.Equal(SbrDecision.Decoded, records[38].Decision);
        Assert.NotEqual(SbrFlags.None, records[38].Flags & SbrFlags.Rebuilt);
    }

    [Fact]
    public void A_header_whose_element_fails_its_checksum_in_the_middle_of_a_stream_makes_the_frames_wait_for_the_next_header()
    {
        byte[] file = Load(Prefix + "header-crc-fails-mid-stream.mp3");
        SbrRecord[] records = Mp3ProSpanTests.Records(file, Frames);

        for (int i = 1; i < 38; i++)
        {
            Assert.Equal(SbrDecision.Decoded, records[i].Decision);
        }

        for (int i = 38; i < 76; i++)
        {
            Assert.Equal((SbrDecision.Off, SbrReason.BeforeHeader), (records[i].Decision, records[i].Reason));
        }

        Assert.NotEqual(SbrFlags.None, records[38].Flags & SbrFlags.CrcFailed);
        Assert.Equal(SbrDecision.Decoded, records[76].Decision);
        Assert.NotEqual(SbrFlags.None, records[76].Flags & SbrFlags.Rebuilt);
    }

    [Fact]
    public void The_elements_that_code_across_time_after_a_failed_checksum_are_decoded_as_read()
    {
        byte[] file = Load(Prefix + "element-crc-fails.mp3");
        SbrRecord[] records = Mp3ProSpanTests.Records(file, Frames);

        Assert.Equal((SbrDecision.Decoded, SbrReason.CrcFailed), (records[40].Decision, records[40].Reason));
        for (int i = 41; i < 76; i++)
        {
            Assert.Equal(SbrDecision.Decoded, records[i].Decision);
        }
    }

    [Fact]
    public void The_slot_coded_blocks_above_the_top_band_are_kept_while_the_replicated_range_is_unbuilt()
    {
        // A block on bands above the range's top, in a channel that has not been rebuilt (the state after a header whose tables cannot be built): the bands stay, as MusicMatch Jukebox 10 writes them.
        var header = new SbrHeader(0, 0, 0, 0, 0, 0, false, false, false, 0, 2, 1, 2, 2, 2, 1, 1, 0, 0);
        Mp3ProBands tables = Mp3ProBands.Build(header, 44100, 0, out _)!;
        double[] Output(bool wide)
        {
            var channel = new Mp3ProChannel(44100);
            channel.Reset();
            if (wide)
            {
                channel.SetWide();
            }

            var capture = new SbrCapture { Header = header, Tables = tables, Channels = 1 };
            var grid = new SbrGrid { Class = SbrFrameClass.FixFix, Envelopes = 1, Borders = [0, 9], Resolutions = [0], Pointer = 0 };
            double[][] energy = Enumerable.Range(0, 5).Select(_ => Enumerable.Repeat(64.0, 64).ToArray()).ToArray();
            double[][] noise = Enumerable.Range(0, 2).Select(_ => Enumerable.Repeat(0.01, 64).ToArray()).ToArray();
            SbrChannelCapture data = capture.Channel[0];
            data.Grid = grid;
            data.LeadingBorder = 0;
            data.Levels = [new double[tables.LowBands]];
            data.Noise = [new int[tables.NoiseBands]];
            data.Block = [new SbrBlockComponent(tables.K2 + 4, 2, 0, false) { Widths = [4, 4], Scales = [10, 10], Values = [Enumerable.Repeat(7, 9).ToArray(), Enumerable.Repeat(-7, 9).ToArray()] }];
            channel.Analyze(new float[576]);
            channel.Active(capture, data, tables, false, energy, noise);
            var synth = new double[1152];
            channel.Synthesize(synth);
            return synth;
        }

        double wide = Output(true).Sum(v => v * v);
        double narrow = Output(false).Sum(v => v * v);
        Assert.True(wide > 100 * Math.Max(narrow, 1e-9), $"wide {wide}, narrow {narrow}");
    }

    // The largest level of the first channel's frame between 17.2 and 18.6 kHz, which bands 50 to 53 cover (the range's top band is 47).
    private static double HighLevel(float[][] samples, int frame) => Enumerable.Range(0, 8).Max(k =>
    {
        double re = 0, im = 0;
        for (int i = 0; i < Frame; i++)
        {
            double v = samples[0][(frame * Frame) + i] * 32768.0;
            double angle = 2 * Math.PI * (17200 + (k * 200)) * i / 44100.0;
            re += v * Math.Cos(angle);
            im += v * Math.Sin(angle);
        }

        return Math.Sqrt((re * re) + (im * im)) / Frame;
    });

    [Fact]
    public void The_blocks_above_the_top_band_are_written_after_an_unbuildable_header_followed_by_the_previous_one()
    {
        // Frame 38's header cannot be built, frame 39 carries the previous header again and frames 39 to 45 carry a block on bands 50 to 53, above the range's top band 47.
        float[][] samples = Decode(Load(Prefix + "unbuildable-header-then-previous.mp3"), 50);
        double above = HighLevel(samples, 44);
        double before = HighLevel(samples, 36);
        Assert.True(above > 20 * Math.Max(before, 0.01), $"above the top band: {above:F2} in frame 44, {before:F2} before the damage");
    }

    private const string MusicMatch = "mpeg-audio/mp3pro/external-musicmatch10-mp3pro-44k-cbr64.mp3";
    private const string MusicMatchPrefix = "mpeg-audio/mp3pro/derived-musicmatch10-mp3pro-44k-cbr64-";

    // A border that differs across time costs the frames up to the next one coded across frequency (frame 3 to 39, and 117 to 130, both high bands of which MusicMatch Jukebox 10 writes near silent), and
    // the noise table's place goes on, so that what is written afterwards equals the undamaged decode. With two such frames in a row, the second one's border must still be checked, or the noise
    // is at another place from frame 131 on (up to 62 LSB); written from the damaged frame on, the loud passage differs by up to 10,800 LSB.
    [Theory]
    [InlineData("border-mismatches.mp3", 3, 40)]
    [InlineData("two-border-mismatches.mp3", 117, 131)]
    public void A_frame_lost_to_its_border_is_waited_out_and_keeps_the_noise_place(string fixture, int lost, int resumes)
    {
        float[][] damaged = Decode(Load(MusicMatchPrefix + fixture), 168);
        float[][] undamaged = Decode(Load(MusicMatch), 168);

        for (int i = lost; i < resumes; i++)
        {
            Assert.True(IsSilent(damaged, i), $"frame {i} is written");
        }

        // The first frame written follows frames that are not: its delayed output is not written either. Frame 165 of the first file has a second damaged border.
        for (int i = resumes; i < 165; i++)
        {
            int from = i == resumes ? Mp3ProSpanTests.Delayed : 0;
            Assert.True(Lsb(damaged, undamaged, i, from) <= 4.5, $"frame {i} differs from the undamaged decode by {Lsb(damaged, undamaged, i, from):F1} LSB");
        }
    }

    private static bool IsSilent(float[][] samples, int frame) => samples.All(channel => channel.AsSpan(frame * Frame, Frame).IndexOfAnyExcept(0f) < 0);

    [Fact]
    public void The_blocks_above_the_top_band_are_not_written_after_an_unbuildable_header_that_follows_a_clear_continuity_bit()
    {
        // Frame 37's continuity bit is 0 and frame 38's header cannot be built: MusicMatch Jukebox 10 writes no block above the top band then (with the bit set it does, as in the Nero file above).
        // The noise table is at another place after the lost frame, which gives up to 20 LSB here; the tone of the blocks is 11,694.
        float[][] damaged = Decode(Load(MusicMatchPrefix + "crossover-above-band-32.mp3"), 168);
        float[][] undamaged = Decode(Load(MusicMatch), 168);

        for (int i = 147; i < 155; i++)
        {
            Assert.True(Lsb(damaged, undamaged, i) <= 50, $"frame {i} differs from the undamaged decode by {Lsb(damaged, undamaged, i):F1} LSB");
        }
    }

    [Fact]
    public void The_continuity_bit_of_the_last_element_read_counts_across_a_frame_without_one()
    {
        // Frame 36's continuity bit is 0, frame 37 has no element and frame 38's header cannot be built: MusicMatch Jukebox 10 writes no block above the top band.
        float[][] damaged = Decode(Load(MusicMatchPrefix + "continuity-clear-then-no-element.mp3"), 168);
        float[][] undamaged = Decode(Load(MusicMatch), 168);

        for (int i = 147; i < 155; i++)
        {
            Assert.True(Lsb(damaged, undamaged, i) <= 50, $"frame {i} differs from the undamaged decode by {Lsb(damaged, undamaged, i):F1} LSB");
        }
    }

    [Fact]
    public void The_continuity_bit_of_an_element_that_fails_its_checksum_does_not_count()
    {
        // As the file above with the clear bit in frame 37, whose checksum is made wrong: MusicMatch Jukebox 10 writes the blocks again, as where the bit is set.
        byte[] data = Load(MusicMatchPrefix + "crossover-above-band-32.mp3");
        Node checksum = Descendants(Analyzer.CreateDefault().Analyze("state.mp3", new MemoryStream(data)).Root).Where(node => node.Name == "SBR CRC").ElementAt(37);
        data[(int)checksum.Offset] ^= (byte)(0x80 >> checksum.BitOffset!.Value);
        float[][] damaged = Decode(data, 168);
        float[][] undamaged = Decode(Load(MusicMatch), 168);

        Assert.True(Lsb(damaged, undamaged, 148) > 5000, $"frame 148 differs from the undamaged decode by only {Lsb(damaged, undamaged, 148):F1} LSB");
    }

    private static IEnumerable<Node> Descendants(Node node) => node.Children.SelectMany(child => Descendants(child).Prepend(child));

    [Fact]
    public void The_blocks_above_the_top_band_are_not_written_after_a_level_out_of_range_that_no_header_follows()
    {
        // Frame 30's second channel has a level below 0; no header rebuilds the range afterwards, so the block of frames 39 to 45 stays unwritten as in an undamaged stream and in MusicMatch Jukebox 10.
        float[][] samples = Decode(Load(Prefix + "level-out-of-range-then-blocks.mp3"), 50);
        double above = HighLevel(samples, 44);
        double before = HighLevel(samples, 36);
        Assert.True(above < 4 * Math.Max(before, 0.1), $"above the top band: {above:F2} in frame 44, {before:F2} before the block");
    }

    // The power of the first channel's frame between 9 and 13 kHz, in dB (a Hann window over the frame's 1,152 samples).
    private static double BandPower(float[][] samples, int frame, double low, double high)
    {
        double total = 0;
        for (int k = (int)Math.Ceiling(low * Frame / 44100.0); k * 44100.0 / Frame < high; k++)
        {
            double re = 0, im = 0;
            for (int i = 0; i < Frame; i++)
            {
                double v = samples[0][(frame * Frame) + i] * 32768.0 * (0.5 - (0.5 * Math.Cos(2 * Math.PI * i / Frame)));
                double angle = 2 * Math.PI * k * i / Frame;
                re += v * Math.Cos(angle);
                im += v * Math.Sin(angle);
            }

            total += (re * re) + (im * im);
        }

        return 10 * Math.Log10(total + 1e-9);
    }

    [Fact]
    public void The_first_frame_with_new_tables_keeps_the_old_generation_in_the_slots_ahead()
    {
        // Frame 38's header lowers the stop band by one step. MusicMatch Jukebox 10's frame there agrees with the decoder to 1 LSB when the six slots the last frame generated ahead are kept with their old
        // layout and only the rising half of the new prediction is added (75.9 to 76.4 dB between 9 and 13 kHz); regenerated from the new layout it is 74.5 dB.
        float[][] samples = Decode(Load(Prefix + "stop-band-one-step-down.mp3"), 80);
        double power = BandPower(samples, 38, 9000, 13000);
        Assert.InRange(power, 75.7, 76.6);
    }

    // FNV-1a over the frames' samples at 16-bit scale, both channels interleaved: pins a frame's output exactly, as the black-box comparison with MusicMatch Jukebox 10 fixes it (within 1 LSB for the rules below).
    private static ulong Hash(float[][] samples, int first, int count)
    {
        ulong hash = 14695981039346656037UL;
        for (int i = first * Frame; i < (first + count) * Frame; i++)
        {
            for (int c = 0; c < 2; c++)
            {
                short v = (short)Math.Clamp(Math.Round(samples[c][i] * 32768.0), short.MinValue, short.MaxValue);
                hash = (hash ^ (byte)v) * 1099511628211UL;
                hash = (hash ^ (byte)(v >> 8)) * 1099511628211UL;
            }
        }

        return hash;
    }

    [Fact]
    public void The_six_slots_from_a_later_leading_border_are_the_new_tables_alone()
    {
        // Frame 38 rebuilds the tables with its leading border at slot 4: the old generation's falling half is not added there (the other rule gives 31 to 45 LSB more).
        float[][] samples = Decode(Load(Prefix + "stop-band-down-later-leading-border.mp3"), 80);
        Assert.Equal(0x772d9997ae5a60bUL, Hash(samples, 38, 2));
    }

    [Fact]
    public void The_two_oldest_low_band_slots_are_empty_in_the_first_frame_with_new_tables()
    {
        // The same frame as the first rule's, pinned by its samples: keeping the two oldest slots changes the prediction coefficients of the frame and the frame after it.
        float[][] samples = Decode(Load(Prefix + "stop-band-one-step-down.mp3"), 80);
        Assert.Equal(0x836f984d4dfa537aUL, Hash(samples, 38, 2));
    }

    [Fact]
    public void A_header_that_builds_the_tables_in_force_after_an_off_run_is_no_rebuild()
    {
        // Frame 38's header fails its checksum and the frames to frame 76 wait for a header; frame 76 builds the tables that were in force before them, so the rebuild rules do not apply
        // (applied regardless, the frame differs from MusicMatch Jukebox 10's by 68 LSB instead of 25).
        float[][] samples = Decode(Load(Prefix + "header-crc-fails-mid-stream.mp3"), 80);
        Assert.Equal(0xa47b19bf2319edbUL, Hash(samples, 76, 2));
    }
}
