using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// What MP3+V (PlusV) fixtures report (docs/design/mp3v.md, "Parser"). The expected values are the generators' settings (make_plusv_fixtures.py, plusv_tool.py)
// and the design's formulas, worked out by hand.
public class PlusVParserTests
{
    private const string Folder = "mpeg-audio/mp3v/";

    private static Report Analyze(string name) => Fixtures.AnalyzeMpeg(Folder + name + ".mp3");

    private static IEnumerable<Node> Walk(Node node)
    {
        yield return node;
        foreach (Node child in node.Children.SelectMany(Walk))
        {
            yield return child;
        }
    }

    private static List<Node> Named(Report report, string name) => Walk(report.Root).Where(n => n.Name == name).ToList();

    private static string Value(Node node, string name) => Fixtures.Plain(Walk(node).First(n => n.Name == name).Value!.ToString()!);

    private static string[] Decisions(Report report) => Named(report, "PlusV Decision").Select(n => n.Value!.ToString()!).ToArray();

    private const string Waiting = "Off: waiting for a fat block";

    private static string Invalid(string why) => "Off: data invalid, " + why;

    [Theory]
    [InlineData("external-plusv-44k-stereo-cbr64", "mpeg-audio.mp3v")]
    [InlineData("handbuilt-plusv-broken-blocks", "mpeg-audio.mp3v-data-invalid")]
    [InlineData("handbuilt-plusv-frame-without-data", "mpeg-audio.mp3v-data-missing")]
    [InlineData("external-plusv-44k-stereo-cbr128", "mpeg-audio.mp3v-data-missing")]
    [InlineData("handbuilt-plusv-starts-with-lean-frames", "mpeg-audio.mp3v-before-fat-block")]
    [InlineData("handbuilt-plusv-fat-block-late", "mpeg-audio.mp3v-fat-block-late")]
    [InlineData("external-plusv-44k-stereo-input-mono-core", "mpeg-audio.mp3v-channels-mismatch")]
    public void A_stream_raises_the_finding_of_its_case_on_a_node_of_the_tree(string name, string code)
    {
        Finding finding = Assert.Single(Analyze(name).Findings, f => f.Code == code);

        Assert.NotNull(finding.Path);
    }

    [Theory]
    [InlineData("handbuilt-plusv-lookalike-sync-alone")]
    [InlineData("handbuilt-plusv-lookalike-one-mixed-frame")]
    public void A_stream_without_a_continued_mixed_frame_is_plain_mp3(string name)
    {
        Report report = Analyze(name);

        Assert.Empty(Named(report, "Enhancement"));
        Assert.Empty(Named(report, "PlusV Frames"));
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("mpeg-audio.mp3v", StringComparison.Ordinal));
    }

    [Fact]
    public void Sines_show_their_frequency_and_levels()
    {
        Report report = Analyze("handbuilt-plusv-sines-alone");
        Node fat = Named(report, "Fat Data Block")[0];

        // (128 + f) / 512 of 44,100 Hz for f = 0, 32, 64 and 100, rounded to the nearest tenth with halves to even.
        Assert.Equal("11025.0 Hz", Value(fat, "Sine 0 Frequency"));
        Assert.Equal("13781.2 Hz", Value(fat, "Sine 1 Frequency"));
        Assert.Equal("16537.5 Hz", Value(fat, "Sine 2 Frequency"));
        Assert.Equal("19638.3 Hz", Value(fat, "Sine 3 Frequency"));

        // Levels of 4 dB steps below a full-scale sine: (4 v - 212) x 0.501716659 dB.
        Assert.Equal("sine 3: -26.1 dB, sine 2: -30.1 dB, sine 1: -34.1 dB, sine 0: -38.1 dB", Value(fat, "Sine Levels 1"));
        Assert.Equal("sine 3: -46.2 dB, sine 2: -50.2 dB, sine 1: -54.2 dB, sine 0: -58.2 dB", Value(fat, "Sine Levels 2"));
        Assert.Equal("mute, mute, mute, mute, mute, mute dB", Value(fat, "Noise Levels 1"));
        Assert.Equal("half-rate", Value(Named(report, "Enhancement")[0], "Mode"));
        Assert.Equal("MP3+V (PlusV)", Named(report, "Enhancement")[0].Value!.ToString());
    }

    [Fact]
    public void Frames_after_a_broken_one_are_read_again_from_the_next_fat_block()
    {
        string[] expected =
        [
            "Decoded", "Decoded", "Decoded", Invalid("a version other than 0"), "Decoded", Invalid("the reserved level step 3"), "Decoded", Invalid("private bit 1 set"),
            "Decoded", Invalid("a block counter out of turn"), "Decoded", Invalid("a block counter out of turn"), "Decoded", Invalid("a block length below 3"),
            "Decoded", Invalid("a block length below 3"), "Decoded", Invalid("a block that ends past the frame's ancillary bytes"), "Decoded",
            Invalid("a block length too short for its fields"), "Decoded", Invalid("padding that is not zero"), "Decoded", Invalid("a fat block that is not first"),
            "Decoded", "Decoded", "Decoded", Invalid("a block fewer than the frame has"), Waiting,
        ];

        Assert.Equal(expected, Decisions(Analyze("handbuilt-plusv-broken-blocks")));
    }

    [Fact]
    public void Lean_frames_after_a_frame_without_data_wait_for_a_fat_block()
    {
        Report report = Analyze("handbuilt-plusv-frame-without-data");

        Assert.Equal(["Decoded", "Decoded", "Decoded", Waiting, Waiting, "Decoded", "Decoded"], Decisions(report));
        Assert.Contains("2 frames wait for a Fat Data Block", report.Findings.Single(f => f.Code == "mpeg-audio.mp3v-data-missing").Message);
    }

    [Theory]
    [InlineData("handbuilt-plusv-lost-frame-576")]
    [InlineData("handbuilt-plusv-lost-frame-384")]
    public void Lean_frames_after_a_lost_mp3_frame_wait_for_a_fat_block(string name)
    {
        Assert.Equal(["Decoded", "Decoded", "Decoded", "Decoded", Waiting, Waiting, "Decoded", "Decoded"], Decisions(Analyze(name)));
    }

    [Fact]
    public void A_stream_cut_from_a_longer_one_waits_for_its_first_fat_block()
    {
        Assert.Equal([Waiting, Waiting, "Decoded", "Decoded"], Decisions(Analyze("handbuilt-plusv-starts-with-lean-frames")));
    }

    [Theory]
    [InlineData("external-plusv-44k-stereo-cbr64", "6 bands", "576 samples", 2)]
    [InlineData("external-plusv-48k-stereo-cbr64", "5 bands", "576 samples", 2)]
    [InlineData("external-plusv-32k-stereo-cbr56", "7 bands", "384 samples", 2)]
    [InlineData("external-plusv-44k-mono-cbr48", "6 bands", "576 samples", 1)]
    public void The_fat_blocks_of_the_encoder_state_its_settings(string name, string bands, string duration, int channels)
    {
        Report report = Analyze(name);
        Node fat = Named(report, "Fat Data Block")[0];

        Assert.Equal(bands, Value(fat, "Noise Bands"));
        Assert.Equal(duration, Value(fat, "Block Duration"));
        Assert.Equal(channels.ToString(System.Globalization.CultureInfo.InvariantCulture), Value(fat, "Channels"));
        // The specification's 4 dB step (a factor of 2 in energy is its 6 dB) in the dB of the levels shown.
        Assert.Equal("2.0 dB", Value(fat, "Level Step"));
        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3v-fat-block-late");
        Assert.All(Decisions(report), d => Assert.StartsWith("Decoded", d));
    }

    [Fact]
    public void The_sines_of_the_encoded_tones_are_within_half_a_frequency_step_of_them()
    {
        Node fat = Named(Analyze("external-plusv-44k-sines-cbr64"), "Fat Data Block")[^1];

        for (int sine = 0; sine < 4; sine++)
        {
            double hertz = double.Parse(Value(fat, $"Sine {sine} Frequency").Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
            double nearest = Math.Round(hertz / 2000) * 2000;
            Assert.InRange(Math.Abs(hertz - nearest), 0, 44100.0 / 1024 + 0.1);
        }
    }

    [Fact]
    public void A_full_rate_stream_states_the_bands_that_are_not_mute()
    {
        Report report = Analyze("external-plusv-44k-full-rate");

        Assert.Equal("full-rate", Value(Named(report, "Enhancement")[0], "Mode"));

        // plusv.exe -b 3 states bands 3 to 5, 15,159 to 19,293 Hz at 44.1 kHz.
        Assert.Equal("15159 to 19293 Hz", Value(report.Root, "PlusV Range").Replace(",", string.Empty, StringComparison.Ordinal));
    }

    // The generators' own count of what they wrote (plusv_manifest.values) against the report.
    [Fact]
    public void Every_fixtures_frames_blocks_and_decisions_are_those_its_generator_wrote()
    {
        int checkedFiles = 0;
        foreach (string path in Directory.GetFiles(Path.Combine(Fixtures.FixtureDirectory, Folder), "*.expected.json"))
        {
            using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
            if (!manifest.RootElement.TryGetProperty("plusv", out System.Text.Json.JsonElement expected))
            {
                continue;
            }

            string name = Path.GetFileName(path)[..^".expected.json".Length];
            Report report = Analyze(name);
            Node statistics = Named(report, "PlusV").Single(n => Walk(n).Any(c => c.Name == "PlusV Decisions"));
            Node decisions = Walk(statistics).Single(n => n.Name == "PlusV Decisions");
            var counted = Walk(decisions).Skip(1).Where(n => n.Name != "Off").ToDictionary(n => n.Name, n => int.Parse(n.Value!.ToString()!.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture));
            var written = expected.GetProperty("decisions").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
            Assert.True(written.Count == counted.Count && !written.Except(counted).Any(), $"{name}: {string.Join(", ", counted)}");
            if (expected.TryGetProperty("fat_blocks", out System.Text.Json.JsonElement fat))
            {
                Assert.True(Value(statistics, "Fat Data Blocks").StartsWith(fat.GetInt32() + " ", StringComparison.Ordinal), $"{name}: fat blocks {Value(statistics, "Fat Data Blocks")}");
                Assert.True(Value(statistics, "Lean Data Blocks").StartsWith(expected.GetProperty("lean_blocks").GetInt32() + " ", StringComparison.Ordinal), $"{name}: lean blocks {Value(statistics, "Lean Data Blocks")}");
                long bytes = Named(report, "PlusV Frame").Sum(n => long.Parse(n.Value!.ToString()!.Split(' ')[0].Replace(",", string.Empty, StringComparison.Ordinal), System.Globalization.CultureInfo.InvariantCulture));
                Assert.True(expected.GetProperty("data_bytes").GetInt64() == bytes, $"{name}: {bytes} bytes");
            }

            checkedFiles++;
        }

        Assert.True(checkedFiles >= 20, $"{checkedFiles} manifests");
    }

    [Fact]
    public void A_frame_cut_or_lost_with_no_resync_at_its_place_makes_the_lean_frames_wait()
    {
        // Frame 3 is cut in its middle and frame 4 is gone, in a stream of three blocks a frame, where the block counter runs on.
        Assert.Equal(["Decoded", "Decoded", "Decoded", Waiting, Waiting, "Decoded", "Decoded"], Decisions(Analyze("handbuilt-plusv-cut-frame-384")));
    }

    private static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3"));

    [Fact]
    public void The_channel_count_is_each_frames_own()
    {
        byte[] data = [.. Bytes("external-plusv-44k-stereo-cbr64"), .. Bytes("external-plusv-44k-mono-cbr48"), .. Bytes("external-plusv-44k-stereo-cbr64")];

        Report report = Analyzer.CreateDefault().Analyze("joined.mp3", new MemoryStream(data));

        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3v-channels-mismatch");
        Assert.DoesNotContain("Off: channels differ", Decisions(report));
    }

    [Fact]
    public void Data_of_another_channel_count_than_the_cores_are_off_in_every_frame()
    {
        Report report = Analyze("external-plusv-44k-stereo-input-mono-core");

        Assert.All(Decisions(report), d => Assert.Equal("Off: channels differ", d));
        Assert.DoesNotContain(Walk(report.Root), n => n.Name == "PlusV Decisions" && Walk(n).Any(c => c.Name == "Decoded"));
    }

    // Frames of plain filler before the first fat block: the evidence may come within the first 100 frames and no later.
    [Theory]
    [InlineData(95, true)]
    [InlineData(101, false)]
    public void The_evidence_is_looked_for_in_the_first_hundred_frames(int before, bool isFound)
    {
        byte[] filler = Bytes("handbuilt-plusv-lookalike-one-mixed-frame")[208..416];
        byte[] data = [.. Enumerable.Range(0, before).SelectMany(_ => filler), .. Bytes("handbuilt-plusv-sines-alone")];

        Report report = Analyzer.CreateDefault().Analyze("late.mp3", new MemoryStream(data));

        Assert.Equal(isFound, report.Findings.Any(f => f.Code == "mpeg-audio.mp3v"));
    }

    [Fact]
    public void Damage_anywhere_gives_findings_and_no_failure()
    {
        Analyzer analyzer = Analyzer.CreateDefault();
        foreach (string name in new[] { "handbuilt-plusv-broken-blocks", "handbuilt-plusv-steps", "external-plusv-32k-stereo-cbr56" })
        {
            byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3"));
            var random = new Random(20261224);
            for (int i = 0; i < 150; i++)
            {
                byte[] mutant = i % 3 == 0 ? data[..random.Next(1, data.Length)] : [.. data];
                for (int k = 0; k < 1 + (i % 7); k++)
                {
                    int at = random.Next(mutant.Length);
                    mutant[at] ^= (byte)(1 << random.Next(8));
                }

                Report report = analyzer.Analyze("mutant.mp3", new MemoryStream(mutant));

                Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
                Assert.All(report.Findings, f => Assert.NotNull(f.Node));
            }
        }
    }

    // A block of 63 bytes of the sync word over and over in every frame: what the scan reads of a segment is bounded.
    [Fact]
    public void Segments_full_of_sync_words_are_plain_mp3()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + "handbuilt-plusv-lookalike-sync-alone.mp3"));
        byte[] sync = [0xD6, 0x53, 0xD6, 0xFD];
        for (int frame = 0; frame < source.Length; frame += 208)
        {
            for (int i = 21; i + 4 <= 208; i += 4)
            {
                sync.CopyTo(source, frame + i);
            }
        }

        Report report = Analyzer.CreateDefault().Analyze("sync.mp3", new MemoryStream(source));

        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("mpeg-audio.mp3v", StringComparison.Ordinal) || f.Code == "parse.failed");
    }
}
