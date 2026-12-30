using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The header and the frame access table of mp3HD's data (docs/formats/mpeg-audio.md, "mp3HD"), on built data.
public class Mp3HdDataTests
{
    [Fact]
    public void The_header_the_layer_and_the_table_are_shown_and_fit()
    {
        Report report = new Mp3HdBuilder().Analyze();

        Assert.Empty(Codes(report));
        Node data = Data(report);
        Assert.Equal(["Header", "Lossless Layer"], data.Children.Select(c => c.Name));
        Assert.Equal(44100, Value(data, "Header", "Sample Count"));
        Assert.Equal(Mp3HdBuilder.Mp3Bytes, Value(data, "Header", "MP3 Size"));
        Assert.Equal("38 entries of 1 frame each", At(data, "Lossless Layer", "Frame Access Table").Value!.ToString());
        Assert.Equal(40, Value(data, "Lossless Layer", "Lossless Frames"));
        Assert.All(Walk(data), n => Assert.True(n.Offset >= data.Offset && n.Offset + n.Length <= data.Offset + data.Length, n.Name));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void The_integers_have_the_width_the_header_states(int width)
    {
        // A width of 1 holds 7 bits.
        var builder = new Mp3HdBuilder { Width = width, Samples = width == 1 ? 100 : 30000, Mp3Size = 0, LayerSize = width == 1 ? 100 : null, FrameData = new byte[width == 1 ? 0 : 1000] };
        if (width == 1)
        {
            builder.LayerFlags = 0x48;
            builder.FrameData = new byte[97];
        }

        Report report = builder.Analyze();

        Assert.Equal(width == 1 ? 100 : 30000, Value(Data(report), "Header", "Sample Count"));
        Assert.DoesNotContain(report.Findings, f => f.Code is "mp3hd.header-invalid" or "mp3hd.data-truncated" or "mp3hd.size-mismatch");
    }

    // The fixtures' information frame holds what the encoder writes after the Xing fields.
    [Theory]
    [InlineData("st44-cbr128")]
    [InlineData("mo48-cbr64")]
    [InlineData("st44-title")]
    public void The_information_frame_names_the_frame_with_the_data(string name)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3hd/external-mp3hd-{name}.mp3");

        Node block = Walk(report.Root).First(n => n.Name == "mp3HD");
        Assert.Equal("XHD3", block.Children.Single(c => c.Name == "Frame ID").Value!.ToString());
        Assert.Equal(1, block.Children.Single(c => c.Name == "Frame ID Count").Value!.AsInteger());
        Assert.Empty(Codes(report));
    }

    public static TheoryData<string> Encodes => [.. Directory.GetFiles(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd"), "*.mp3").Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    // Every check of every encode holds: the residuals are read and the MP3 lines computed as the encoder had them. Whether the samples follow is the decoder's test.
    [Theory]
    [MemberData(nameof(Encodes))]
    public void Every_check_of_an_encode_holds(string name)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3hd/{name}");

        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("mp3hd.", StringComparison.Ordinal));
        ChecksumTally tally = report.Streams[0].Verification!.Checksums.Single(c => c.Name == "lossless granule check");
        Assert.True(tally.Checked > 0 && tally.Failed == 0, $"{tally.Failed} of {tally.Checked} failed");
    }

    // The tag comes first, so a cut download cuts the MP3 frames. 417 bytes a frame, the information frame included.
    [Theory]
    [InlineData(3 * 417)]
    [InlineData(6 * 417)]
    [InlineData(12 * 417)]
    [InlineData(20 * 417)]
    [InlineData(30 * 417)]
    [InlineData((20 * 417) + 200)]
    [InlineData(39 * 417)]
    [InlineData((39 * 417) + 200)]
    public void A_cut_mp3_stream_is_not_compared_past_its_end(int bytes)
    {
        var builder = new Mp3HdBuilder();

        Report report = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(builder.Payload())), .. Mp3HdBuilder.Audio[..bytes]]);

        Assert.DoesNotContain(report.Findings, f => f.Code is "mp3hd.checksum-mismatch" or "mp3hd.data-mismatch" or "mp3hd.frames-missing" or "mp3hd.data-after-frames");
        Assert.Contains(report.Findings, f => f.Code == "mp3hd.size-mismatch" && f.Message.Contains("MP3 stream of", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.size-mismatch" && f.Message.Contains("frames give", StringComparison.Ordinal));
        StreamInfo info = Assert.Single(report.Streams);
        Assert.Equal(44100, info.Samples);
        Assert.True(info.LostSamples > 0);
    }

    // One audio frame after the information frame: no lossless frame has its MP3 frame, so no check is compared, and a cut stream says nothing else for the data.
    [Fact]
    public void With_nothing_compared_a_cut_stream_does_not_belong()
    {
        var builder = new Mp3HdBuilder();

        Report report = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(builder.Payload())), .. Mp3HdBuilder.Audio[..(2 * 417)]]);

        Assert.Contains(report.Findings, f => f.Code == "mp3hd.data-mismatch" && f.Message.Contains("no lossless granule check could be compared", StringComparison.Ordinal));
        Assert.NotEqual("mp3HD", Assert.Single(report.Streams).Codec);
    }

    [Fact]
    public void The_lowest_and_highest_compression_ratio_are_those_of_the_units()
    {
        Report report = Fixtures.AnalyzeMpeg("mpeg-audio/mp3hd/external-mp3hd-clicks-st44-cbr128.mp3");

        Node ratio = Walk(report.Root).First(n => n.Name == "Compression Ratio");
        double[] values = [.. new[] { "Lowest", "Overall", "Highest" }.Select(name => double.Parse(ratio.Children.Single(c => c.Name == name).Value!.ToString()!.TrimEnd('%', ' '), System.Globalization.CultureInfo.InvariantCulture))];
        Assert.True(values[0] < values[1] && values[1] < values[2], string.Join(" ", values));
    }

    // Short band 12 takes the right channel's position 7, legal there where window 2 ends in band 11. The MP3 frame and the lossless granule are the model's
    // (position_seven), which computes the lines the check holds for; every frame and granule of the file is the same.
    [Fact]
    public void Position_seven_is_read_where_it_is_legal()
    {
        byte[] frame = new byte[417];
        Convert.FromBase64String(
            "//uQVAAAAVNp5H4EIAAn6/yPwIQABU2nkfgQgACfr/I/AhAAERERERERERERJJJJJJJPJ///////////////////////////////////QiIiIiIiIiIiJJJJJJJJ5P////////////////////////" +
            "///////oREREREREREREkkkkkkk8n//////////////////////////////////9CIiIiIiIiIiIkkkkkkknk///////////////////////////////+g").CopyTo(frame, 0);
        byte[] granule = Convert.FromBase64String(
            "vVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVV" +
            "VVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVU+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAADU=");
        byte[] mp3 = [.. Enumerable.Repeat(frame, 9).SelectMany(f => f)];
        var builder = new Mp3HdBuilder
        {
            LayerFlags = 0x48,
            Samples = (16 * 576) - 961,
            Mp3Size = mp3.Length,
            FrameData = [.. Enumerable.Repeat(granule, 16).SelectMany(g => g)],
        };

        Report report = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(builder.Payload())), .. mp3]);

        Assert.DoesNotContain(report.Findings, f => (f.Code.StartsWith("mp3hd.", StringComparison.Ordinal)) || f.Code == "parse.failed");
        ChecksumTally tally = Assert.Single(report.Streams[0].Verification!.Checksums, t => t.Name == "lossless granule check");
        Assert.Equal((16, 16, 0), (tally.Stored, tally.Checked, tally.Failed));
    }

    [Fact]
    public void Lossless_frames_are_frames()
    {
        Report report = new Mp3HdBuilder().Analyze();

        var frames = new List<Node>();
        Collect(report.Root, frames);

        Assert.NotEmpty(frames);
        Assert.All(frames, f => Assert.Equal(NodeKind.Frame, f.Kind));

        static void Collect(Node node, List<Node> found)
        {
            if (node.Name == "Lossless Frame")
            {
                found.Add(node);
                return;
            }

            foreach (Node child in node.Children)
            {
                Collect(child, found);
            }
        }
    }

    [Fact]
    public void Without_table_entries_every_frame_is_past_the_last_one()
    {
        Report report = new Mp3HdBuilder { LosslessEntries = [], Mp3Entries = [] }.Analyze();

        Assert.Equal(40, Find(report.Root, "Frames Past the Last Entry")!.Value!.AsInteger());

        static Node? Find(Node node, string name) => node.Name == name ? node : node.Children.Select(c => Find(c, name)).FirstOrDefault(n => n is not null);
    }

    // One bit of a lossless frame: the checks of the frames that can still be read say where.
    [Fact]
    public void A_changed_lossless_frame_fails_its_check()
    {
        byte[] frames = Mp3HdBuilder.FixtureFrames;
        // The last byte of the fifth frame is the check of its second granule.
        frames[Mp3HdBuilder.FixtureFrameSizes.Take(5).Sum(s => (int)s) - 1] ^= 0x01;

        Report report = new Mp3HdBuilder { FrameData = frames }.Analyze();

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.checksum-mismatch");
        Assert.Contains("1 of 79 lossless granule checks fails, the first in lossless frame 4", finding.Message);
        Assert.Equal(1, report.Streams[0].Verification!.Checksums.Single(c => c.Name == "lossless granule check").Failed);
    }

    // A zeroed frame says nothing about its check; the table's entry for the frames after it shows that the reading has left its place, and finds it again.
    [Fact]
    public void A_lost_place_is_found_again_at_the_next_table_entry()
    {
        byte[] frames = [.. Mp3HdBuilder.FixtureFrames];
        frames.AsSpan((int)Mp3HdBuilder.FixtureFrameSizes.Take(5).Sum(), (int)Mp3HdBuilder.FixtureFrameSizes[5]).Clear();

        Report report = new Mp3HdBuilder { FrameData = frames }.Analyze();

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.position-lost");
        Assert.True(finding.Message.Contains("the first stretch from lossless frame 5 to 5", StringComparison.Ordinal), finding.Message);
        Assert.DoesNotContain(report.Findings, f => f.Code is "mp3hd.data-mismatch" or "mp3hd.frame-invalid" or "mp3hd.frames-missing" or "parse.failed");
        Assert.Equal(("mp3HD", 0), (report.Streams[0].Codec, report.Streams[0].LostSamples));
    }

    // The data end after the first granule of a frame while the MP3 stream goes on: the unit is written whole, so that nothing after it moves.
    [Fact]
    public void Data_that_end_after_a_first_granule_move_nothing()
    {
        Node frame = Walk(new Mp3HdBuilder().Analyze().Root).First(n => n.Name == "Lossless Frames").Children.ElementAt(13);
        Node first = frame.Children.First(n => n.Name == "Granule 0");
        int upToFrame = (int)Mp3HdBuilder.FixtureFrameSizes.Take(13).Sum();
        var sink = new LengthSink();

        var builder = new Mp3HdBuilder { FrameData = Mp3HdBuilder.FixtureFrames[..(upToFrame + (int)first.Length)], LayerFlags = 0x48 };
        byte[] file = [.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(builder.Payload())), .. Mp3HdBuilder.Audio];
        Report report = Analyzer.CreateDefault().Analyze("built.mp3", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        Assert.Contains(report.Findings, f => f.Code == "mp3hd.frames-missing");
        long position = 0;
        foreach ((long at, int length) in sink.Blocks)
        {
            Assert.Equal(position, at);
            position += length;
        }

        // 40 MP3 audio frames, the first of which gives no output.
        Assert.Equal(39 * 1152, position);
    }

    // Frames of another stream: most checks fail, so the data are said not to belong, and nothing is verified.
    [Fact]
    public void Frames_of_another_encode_do_not_belong()
    {
        byte[] other = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd/external-mp3hd-clicks-st44-cbr128.mp3"));
        Report source = Fixtures.AnalyzeMpeg("mpeg-audio/mp3hd/external-mp3hd-clicks-st44-cbr128.mp3");
        Node clicks = Walk(source.Root).First(n => n.Name == "Lossless Frames");

        Report report = new Mp3HdBuilder { FrameData = other[(int)clicks.Offset..(int)(clicks.Offset + clicks.Length)], Samples = 11025, LayerFlags = 0x48 }.Analyze();

        Assert.Single(report.Findings, f => f.Code == "mp3hd.data-mismatch");
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.checksum-mismatch");
        Assert.DoesNotContain(report.Streams[0].Verification?.Checksums ?? [], c => c.Name == "lossless granule check");
    }

    [Theory]
    [InlineData("cut", "mp3hd.frame-invalid")]
    [InlineData("short", "mp3hd.frames-missing")]
    [InlineData("long", "mp3hd.data-after-frames")]
    [InlineData("samples", "mp3hd.size-mismatch")]
    [InlineData("entry", "mp3hd.frame-size-mismatch")]
    public void Frames_that_do_not_fit_are_reported(string what, string code)
    {
        var builder = new Mp3HdBuilder();
        int tenFrames = Mp3HdBuilder.FixtureFrameSizes.Take(10).Sum(s => (int)s);
        switch (what)
        {
            case "cut":
                builder.FrameData = Mp3HdBuilder.FixtureFrames[..(tenFrames + 100)];
                break;
            case "short":
                builder.FrameData = Mp3HdBuilder.FixtureFrames[..tenFrames];
                break;
            case "long":
                builder.FrameData = [.. Mp3HdBuilder.FixtureFrames, .. new byte[5000]];
                builder.Samples = 40000;
                break;
            case "samples":
                builder.Samples = 50000;
                break;
            case "entry":
                builder.LosslessEntries[4]++;
                break;
        }

        Report report = builder.Analyze();

        Assert.Contains(report.Findings, f => f.Code == code);
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.data-mismatch" || f.Code.StartsWith("parse.", StringComparison.Ordinal));
    }

    // Whatever the frames hold, reading ends without a failure and keeps no more frames than the MP3 stream accounts for.
    [Fact]
    public void Damaged_frames_are_never_a_failure_and_stay_bounded()
    {
        var random = new Random(5);
        for (int round = 0; round < 200; round++)
        {
            byte[] frames = Mp3HdBuilder.FixtureFrames;
            for (int i = random.Next(1, 20); i > 0; i--)
            {
                frames[random.Next(frames.Length)] = (byte)random.Next(256);
            }

            if (round % 4 == 0)
            {
                frames = new byte[200_000];
                random.NextBytes(frames.AsSpan(0, random.Next(frames.Length)));
            }

            Report report = new Mp3HdBuilder { FrameData = frames, Samples = long.MaxValue >> 30, LayerFlags = (byte)(round % 2 == 0 ? 0x58 : 0x48) }.Analyze();

            Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("parse.", StringComparison.Ordinal));
            Node? list = Walk(report.Root).FirstOrDefault(n => n.Name == "Lossless Frames");
            Assert.True(list is null || list.Value!.AsInteger() <= 40 + 8, list?.Value?.ToString());
        }
    }

    [Fact]
    public void Optional_fields_and_extra_layers_are_shown()
    {
        var builder = new Mp3HdBuilder
        {
            Flags1 = 0x83,
            Flags2 = 0x7C,
            // The start offset takes its samples from the end of what the frames give.
            Samples = 40000,
            Check = [1, 2, 3, 4],
            StartOffset = [0x00, 0x41, 0x03],
            LayerFlags = 0x78,
            Extension = [9, 9, 9],
            Extra = new byte[10],
        };
        builder.ExtraSizes.AddRange([4, 3, 2, 1]);

        Report report = builder.Analyze();

        Node data = Data(report);
        Assert.Equal(2 * 1152 + (1 << 7) + 1, Value(data, "Header", "Start Offset"));
        Assert.Equal(["Header", "Lossless Layer", "High-Resolution Layer", "Surround Layer", "Extension Layer", "Unnamed Layer"], data.Children.Select(c => c.Name));
        Assert.Equal(4, report.Findings.Count(f => f.Code == "mp3hd.extra-layer"));
        // The extension before the table is the one value here with no known meaning.
        Assert.Contains("an extension of 3 bytes", Assert.Single(report.Findings, f => f.Code == "mp3hd.unknown-value").Message);
        Assert.DoesNotContain(report.Findings, f => f.Code is "mp3hd.header-invalid" or "mp3hd.data-truncated" or "mp3hd.size-mismatch");
    }

    [Fact]
    public void Values_not_seen_in_the_encoders_files_are_noted_once()
    {
        Report report = new Mp3HdBuilder { Version = 1, UnknownByte = 2, UnknownBytes = [1, 2, 3], Flags2 = 0x0A, UnknownInteger = [0, 0, 0, 7], LayerFlags = 0x5A }.Analyze();

        List<Finding> findings = report.Findings.Where(f => f.Code == "mp3hd.unknown-value").ToList();
        Assert.Equal(2, findings.Count);
        Assert.Contains("version 1, the byte after the version 0x02, the three bytes after it 0x010203, flags 2 0x0A, the 4-byte integer 0x00000007", findings[0].Message);
        Assert.Contains("the lossless layer's flags 0x5A", findings[1].Message);
    }

    [Theory]
    [InlineData(255, 0x80, "its version is 255")]
    [InlineData(0, 0x00, "its first flags are all clear")]
    [InlineData(0, 0x90, "its reserved flags are set")]
    [InlineData(0, 0x88, "it is in a streaming mode")]
    [InlineData(0, 0x84, "a variant marked as not supported")]
    public void Variants_no_decoder_plays_are_not_read_further(int version, int flags1, string reason)
    {
        Report report = new Mp3HdBuilder { Version = (byte)version, Flags1 = (byte)flags1 }.Analyze();

        Assert.Contains(reason, Assert.Single(report.Findings, f => f.Code == "mp3hd.not-decoded").Message);
        Assert.DoesNotContain(Data(report).Children, c => c.Name == "Lossless Layer");
    }

    [Fact]
    public void A_compressed_frame_is_not_read()
    {
        using var compressed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(new Mp3HdBuilder().Payload());
        }

        byte[] body = [.. Mp3HdBuilder.Syncsafe(new Mp3HdBuilder().Payload().Length), .. compressed.ToArray()];
        Report report = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(body, 0x09)), .. Mp3HdBuilder.Audio]);

        Assert.Contains("the frame is compressed", Assert.Single(report.Findings, f => f.Code == "mp3hd.not-decoded").Message);
        Assert.DoesNotContain(Walk(report.Root), n => n.Name == "Lossless Layer");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unsynchronization_is_undone_and_nodes_point_at_the_file(bool wholeTag)
    {
        // The three bytes 00 FF 00 and the lossless frames hold $FF bytes that unsynchronization follows with a $00.
        var builder = new Mp3HdBuilder();
        byte[] plain = builder.Payload();
        byte[] tag;
        if (wholeTag)
        {
            byte[] frames = [.. "XHD3"u8, 0, (byte)(plain.Length >> 16), (byte)(plain.Length >> 8), (byte)plain.Length, 0, 0, .. plain];
            tag = Mp3HdBuilder.Tag(Unsynchronize(frames), 3, 0x80);
        }
        else
        {
            tag = Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(Unsynchronize(plain), 0x02));
        }

        byte[] file = [.. tag, .. Mp3HdBuilder.Audio];
        Report report = Mp3HdBuilder.Analyze(file);

        Node data = Data(report);
        Assert.Equal(44100, Value(data, "Header", "Sample Count"));
        Assert.Equal(40, Value(data, "Lossless Layer", "Lossless Frames"));
        Node unknown = At(data, "Header", "Unknown Bytes");
        Assert.Equal("0x00FF00", unknown.Value!.ToString());
        // The inserted byte lies inside the field, which is then two runs of the file.
        Assert.Equal(4, unknown.Length);
        Assert.Equal(2, unknown.Ranges!.Count);
        Assert.DoesNotContain(report.Findings, f => f.Code is "mp3hd.header-invalid" or "mp3hd.data-truncated" or "mp3hd.size-mismatch");
    }

    [Fact]
    public void A_payload_is_read_at_any_position_of_an_unsynchronized_stretch()
    {
        var random = new Random(3);
        var plain = new byte[300_000];
        for (int i = 0; i < plain.Length; i++)
        {
            plain[i] = random.Next(3) switch { 0 => 0xFF, 1 => 0, _ => (byte)random.Next(256) };
        }

        byte[] stored = Unsynchronize(plain);
        var reader = new ByteReader(new MemoryStream(stored));
        var payload = new TagPayload("XHD3", new Node("Data", 0, stored.Length), reader, 0, stored.Length, plain.Length, true, 0, stored.Length);
        var buffer = new byte[1000];
        foreach (int position in new[] { 250_000, 0, 65_535, 65_536, 131_000, 299_500, 70_000 })
        {
            int read = payload.Read(position, buffer);

            Assert.Equal(Math.Min(buffer.Length, plain.Length - position), read);
            Assert.Equal(plain.AsSpan(position, read).ToArray(), buffer.AsSpan(0, read).ToArray());
            IReadOnlyList<ByteRange> ranges = payload.RangesOf(position, read);
            Assert.Equal(buffer.AsSpan(0, read).ToArray(), ranges.SelectMany(r => stored.AsSpan((int)r.Offset, (int)r.Length).ToArray()).ToArray());
        }
    }

    [Fact]
    public void Data_cut_anywhere_are_reported_and_never_a_failure()
    {
        byte[] payload = new Mp3HdBuilder { Flags2 = 0x1C, Check = new byte[4], StartOffset = new byte[3], LayerFlags = 0x78, Extension = [1] }.Payload();
        for (int length = 1; length < payload.Length; length += length < 300 ? 1 : 97)
        {
            Report report = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(payload[..length])), .. Mp3HdBuilder.Audio]);

            Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("parse.", StringComparison.Ordinal));
            Assert.Contains(report.Findings, f => f.Code is "mp3hd.data-truncated" or "mp3hd.header-invalid");
        }
    }

    [Fact]
    public void Random_damage_is_never_a_failure()
    {
        byte[] plain = new Mp3HdBuilder().Payload();
        var random = new Random(7);
        for (int round = 0; round < 500; round++)
        {
            byte[] payload = [.. plain];
            for (int i = random.Next(1, 6); i > 0; i--)
            {
                payload[random.Next(Math.Min(payload.Length, 200))] = (byte)random.Next(256);
            }

            byte flags = (byte)(random.Next(2) * 2);
            Report report = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(payload, flags)), .. Mp3HdBuilder.Audio]);

            Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("parse.", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("signature", "do not start with the signature")]
    [InlineData("width", "a width of 9 bytes")]
    [InlineData("layer", "does not start with the signature \"cd\"")]
    [InlineData("entry width", "a width of 1 byte")]
    [InlineData("stereo width", "stereo mode a width of 3")]
    [InlineData("no frames", "gives its entries no frames")]
    public void What_the_format_does_not_have_is_invalid(string what, string message)
    {
        var builder = new Mp3HdBuilder();
        switch (what)
        {
            case "entry width":
                builder.LosslessWidth = 1;
                break;
            case "stereo width":
                builder.LayerFlags = 0xD8;
                break;
            case "no frames":
                builder.FramesPerEntry = 0;
                break;
        }

        byte[] payload = builder.Payload();
        if (what == "signature")
        {
            payload[0] = (byte)'x';
        }
        else if (what == "width")
        {
            payload[14] = 9;
        }
        else if (what == "layer")
        {
            payload[30] = (byte)'x';
        }

        Report report = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(payload)), .. Mp3HdBuilder.Audio]);

        Assert.Contains(message, Assert.Single(report.Findings, f => f.Code == "mp3hd.header-invalid").Message);
    }

    [Theory]
    [InlineData("mp3 size", "an MP3 stream of 17000 bytes")]
    [InlineData("layer size", "are there")]
    [InlineData("mp3 entries", "MP3 entry 3")]
    [InlineData("lossless entries", "add up to 1140000 bytes")]
    [InlineData("frames per entry", "7 frames per entry, more than the 1")]
    [InlineData("samples", "states no samples")]
    public void Sizes_that_do_not_fit_are_a_mismatch(string what, string message)
    {
        var builder = new Mp3HdBuilder();
        switch (what)
        {
            case "mp3 size":
                builder.Mp3Size = 17000;
                break;
            case "layer size":
                builder.Extra = new byte[5];
                break;
            case "mp3 entries":
                builder.Mp3Entries[3] = 418;
                builder.Mp3Entries[9] = 1;
                break;
            case "lossless entries":
                // No group of this size is completed, so only the sum of the entries can be compared.
                builder.FramesPerEntry = 50;
                builder.Mp3Width = 1;
                builder.LosslessEntries = [.. Enumerable.Repeat(30_000L, 38)];
                break;
            case "frames per entry":
                builder.FramesPerEntry = 7;
                builder.Mp3Width = 1;
                // Entry j sums frames 7j-1 to 7j+5, so the entries fit the frames there are.
                List<long> sizes = [0, .. Mp3HdBuilder.FixtureFrameSizes];
                builder.LosslessEntries = [.. sizes.Chunk(7).Where(c => c.Length == 7).Select(c => c.Sum()), .. Enumerable.Repeat(0L, 95)];
                break;
            case "samples":
                builder.Samples = 0;
                break;
        }

        Report report = builder.Analyze();

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.size-mismatch");
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains(message, Fixtures.Plain(finding.Message));
    }

    [Fact]
    public void A_stated_layer_larger_than_the_data_is_truncated()
    {
        Report report = new Mp3HdBuilder { LayerSize = 200_000 }.Analyze();

        Assert.Single(report.Findings, f => f.Code == "mp3hd.data-truncated");
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.size-mismatch");
    }

    [Fact]
    public void More_frames_and_more_tags_are_not_read()
    {
        byte[] frame = Mp3HdBuilder.Frame(new Mp3HdBuilder().Payload());
        Report two = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag([.. frame, .. frame, .. frame]), .. Mp3HdBuilder.Audio]);
        Report tags = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag(frame), .. Mp3HdBuilder.Tag(frame), .. Mp3HdBuilder.Audio]);

        Finding duplicate = Assert.Single(two.Findings, f => f.Code == "mp3hd.duplicate-data");
        Assert.Equal(2, duplicate.Count);
        Assert.Single(Walk(two.Root), n => n.Name == "Lossless Layer");
        Assert.Contains("A later ID3v2 tag", Assert.Single(tags.Findings, f => f.Code == "mp3hd.not-decoded").Message);
        Assert.Single(Walk(tags.Root), n => n.Name == "Lossless Layer");
    }

    // The encodes around ID3v2's limit of the design's table (docs/design/mp3hd.md, "At ID3v2's size limit"), as built headers and tables: the header's
    // sample count, the table's frames per entry, how far below the limit the tag ends, the samples the source had beyond that count, and what is said.
    [Theory]
    [InlineData(75_556_530, 655, 88_498, 0, null)]
    [InlineData(75_574_170, 656, 26_752, 0, null)]
    [InlineData(75_575_808, 656, 20_699, 0, Severity.Info)]
    [InlineData(75_575_809, 656, 20_700, 0, null)]
    [InlineData(75_575_808, 656, 20_699, 33_642, Severity.Info)]
    [InlineData(75_573_504, 656, 28_760, 35_946, Severity.Info)]
    [InlineData(75_575_808, 658, 20_699, 276_192, Severity.Warning)]
    [InlineData(75_575_808, 689, 20_699, 3_804_192, Severity.Warning)]
    [InlineData(79_123_968, 687, 17_164, 76_032, Severity.Warning)]
    [InlineData(71_458_560, 791, 13_733, 19_741_440, Severity.Warning)]
    [InlineData(77_945_472, 694, 22_149, 2_054_528, Severity.Warning)]
    [InlineData(151_500_672, 1378, 436, 7_259_328, Severity.Warning)]
    [InlineData(79_135_488, 708, 23_076, 2_449_512, Severity.Warning)]
    [InlineData(76_226_688, 668, 21_005, 727_812, Severity.Warning)]
    [InlineData(80_701_056, 727, 22_939, 3_088_944, Severity.Warning)]
    public void A_tag_at_the_size_limit_is_reported(long samples, int framesPerEntry, int below, long lost, Severity? severity)
    {
        var builder = new Mp3HdBuilder
        {
            Samples = samples,
            Mp3Size = 0,
            Mp3Width = 1,
            FramesPerEntry = framesPerEntry,
            LosslessEntries = [.. Enumerable.Repeat(0L, 100)],
        };

        Report report = builder.AnalyzeBigTag(Mp3HdBuilder.TagLimit - below);

        Finding? finding = report.Findings.SingleOrDefault(f => f.Code == "mp3hd.tag-size-limit");
        Assert.Equal(severity, finding?.Severity);
        // The built data hold the frames of a one-second encode only, so the header's sample count does not fit them.
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.size-mismatch" && !f.Message.Contains("but the frames give"));
        if (severity == Severity.Warning)
        {
            long missing = long.Parse(System.Text.RegularExpressions.Regex.Match(Fixtures.Plain(finding!.Message), "about (\\d+) samples of the original or more").Groups[1].Value);
            Assert.InRange(missing, (1152L * ((100 * framesPerEntry) - 1)) - samples, lost);
        }
        else if (severity == Severity.Info)
        {
            Assert.Contains("may be cut short. If it is, fewer than 100 frames are missing", finding!.Message);
        }
    }

    [Fact]
    public void A_tag_at_the_limit_without_a_table_may_be_cut()
    {
        var builder = new Mp3HdBuilder { Samples = 1152 * 1000, Mp3Size = 0, LayerFlags = 0x48 };

        Finding finding = Assert.Single(builder.AnalyzeBigTag(Mp3HdBuilder.TagLimit - 100).Findings, f => f.Code == "mp3hd.tag-size-limit");

        Assert.Equal(Severity.Info, finding.Severity);
        Assert.EndsWith("may be cut short.", finding.Message);
    }

    // Ordinary encodes by mp3HD encoder 1.5.0 of 1,152 to 3,455 samples have tables of fewer than 100 entries: 1 of 2 frames, 1 of 3 or 2 of 1 for 5 MP3
    // frames, 2 of 2 or 3 of 1 for 6.
    [Theory]
    [InlineData(1152, 2, 1)]
    [InlineData(2303, 2, 1)]
    [InlineData(3409, 3, 1)]
    [InlineData(3455, 2, 2)]
    public void A_short_table_has_no_rule_for_its_frames_per_entry(long samples, int framesPerEntry, int entries)
    {
        var builder = new Mp3HdBuilder
        {
            Samples = samples,
            Mp3Width = 1,
            FramesPerEntry = framesPerEntry,
            LosslessEntries = [.. Enumerable.Repeat(0L, entries)],
        };

        Assert.DoesNotContain(builder.Analyze().Findings, f => f.Code == "mp3hd.size-mismatch");
    }

    // The "cut off" warning needs a table that otherwise fits; else the file only may be cut.
    [Fact]
    public void A_cut_is_not_certain_beside_a_table_that_does_not_fit()
    {
        var builder = new Mp3HdBuilder
        {
            Samples = 1152 * 1000,
            Mp3Size = 0,
            FramesPerEntry = 20,
            Mp3Entries = [.. Enumerable.Repeat(1L, 100)],
            LosslessEntries = [.. Enumerable.Repeat(0L, 100)],
        };

        Report report = builder.AnalyzeBigTag(Mp3HdBuilder.TagLimit - 100);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.tag-size-limit");
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.EndsWith("may be cut short.", finding.Message);
    }

    // Under unsynchronization a stretch of FF 00 lies in one run of the file for every two bytes. A node over such a stretch has one range.
    [Theory]
    [InlineData(0x58)]
    [InlineData(0x48)]
    public void A_node_over_an_unsynchronized_stretch_has_no_range_for_each_of_its_runs(byte layerFlags)
    {
        var frames = new byte[2_000_000];
        for (int i = 0; i < frames.Length; i += 2)
        {
            frames[i] = 0xFF;
        }

        byte[] payload = new Mp3HdBuilder { LayerFlags = layerFlags, FrameData = frames }.Payload();
        var stored = new List<byte>(payload.Length * 2);
        foreach (byte b in payload)
        {
            stored.Add(b);
            if (b == 0xFF)
            {
                stored.Add(0);
            }
        }

        byte[] file = [.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame([.. stored], 0x02)), .. Mp3HdBuilder.Audio];

        Report report = Mp3HdBuilder.Analyze(file);

        List<Node> nodes = Walk(Data(report)).ToList();
        Assert.InRange(nodes.Sum(n => (long)(n.Ranges?.Count ?? 0)), 0, 10_000);
        Node layer = At(Data(report), "Lossless Layer");
        Assert.Null(layer.Ranges);
        Assert.InRange(layer.Length, frames.Length * 3 / 2, stored.Count);
    }

    [Fact]
    public void An_appended_file_does_not_change_the_first_ones_sizes()
    {
        byte[] one = [.. Mp3HdBuilder.Tag(Mp3HdBuilder.Frame(new Mp3HdBuilder().Payload())), .. Mp3HdBuilder.Audio];

        Report report = Mp3HdBuilder.Analyze([.. one, .. one]);

        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.size-mismatch");
    }

    [Fact]
    public void The_frame_that_can_be_read_is_the_one_read()
    {
        byte[] payload = new Mp3HdBuilder().Payload();
        byte[] compressed = Mp3HdBuilder.Frame([0, 0, 0, 1, 2, 3], 0x08);

        Report report = Mp3HdBuilder.Analyze([.. Mp3HdBuilder.Tag([.. compressed, .. Mp3HdBuilder.Frame(payload)]), .. Mp3HdBuilder.Audio]);

        Assert.Single(report.Findings, f => f.Code == "mp3hd.duplicate-data");
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.not-decoded");
        Assert.Single(Walk(report.Root), n => n.Name == "Lossless Layer");
    }

    private static List<string> Codes(Report report) => report.Findings.Select(f => f.Code).ToList();

    private static Node Data(Report report) => Walk(report.Root).First(n => n.Name == "Lossless Data");

    private static Node At(Node node, params string[] path) => path.Aggregate(node, (n, name) => n.Children.First(c => c.Name == name));

    private static long Value(Node node, params string[] path) => At(node, path).Value!.AsInteger()!.Value;

    private static IEnumerable<Node> Walk(Node node) => node.Children.SelectMany(Walk).Prepend(node);

    private static byte[] Unsynchronize(byte[] data)
    {
        var output = new List<byte>(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            output.Add(data[i]);
            if (data[i] == 0xFF && (i + 1 == data.Length || data[i + 1] == 0 || data[i + 1] >= 0xE0))
            {
                output.Add(0);
            }
        }

        return [.. output];
    }

    private sealed class LengthSink : IPcmSink
    {
        public List<(long Position, int Length)> Blocks { get; } = [];

        public void Write(PcmBlock block) => Blocks.Add((block.Position, block.Length));

        public void End(long samples)
        {
        }
    }
}
