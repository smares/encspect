using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// What MP3 Surround's elements hold, against the values written into the hand-built fixtures (scripts/fixtures/surround_elements.py).
public class Mp3SurroundElementTests
{
    private static readonly string[] Parameters = ["Front Right", "Front Center", "LFE", "Back Left", "Back Right"];

    private static readonly (string Decision, string Reason)[] Reasons =
    [
        ("NoElement", "No element"), ("CrcFailed", "Checksum failed"), ("BadLength", "Wrong length"), ("DataInvalid", "Data invalid"),
        ("NoConfiguration", "No configuration"), ("Unsupported", "Configuration not supported"), ("Waits", "Waits for an independent element"), ("OneChannel", "One channel"),
    ];

    public static TheoryData<string> Built => ["every-code", "configurations", "invalid", "missing"];

    [Theory]
    [MemberData(nameof(Built))]
    public void The_findings_are_those_of_the_manifest(string name)
    {
        using JsonDocument manifest = Manifest(name);

        Report report = Analyze(name);

        string[] expected = [.. manifest.RootElement.GetProperty("findings").EnumerateArray().Select(e => e.GetString()!)];
        Assert.Equal(expected.Order(), report.Findings.Select(f => f.Code).Where(c => c.StartsWith("mpeg-audio.mp3-surround", StringComparison.Ordinal)).Distinct().Order());
    }

    [Theory]
    [MemberData(nameof(Built))]
    public void The_decisions_are_tallied_as_the_manifest_states_them(string name)
    {
        using JsonDocument manifest = Manifest(name);
        string[] decisions = [.. manifest.RootElement.GetProperty("frames").EnumerateArray().Select(f => f.GetProperty("decision").GetString()!)];

        Node statistics = All(Analyze(name).Root).Single(n => n.Name == "Surround Decisions");

        foreach ((string decision, string reason) in Reasons)
        {
            int expected = decisions.Count(d => d == decision);
            Node? node = All(statistics).FirstOrDefault(n => n.Name == reason);
            Assert.Equal(expected == 0 ? null : expected == 1 ? "1 frame" : $"{expected} frames", node?.Value!.ToString());
        }
    }

    [Theory]
    [MemberData(nameof(Built))]
    public void The_decoded_elements_hold_the_values_written(string name)
    {
        using JsonDocument manifest = Manifest(name);
        JsonElement[] frames = [.. manifest.RootElement.GetProperty("frames").EnumerateArray().Where(f => f.GetProperty("decision").GetString() != "NoElement")];
        Node[] elements = [.. All(Analyze(name).Root).Where(n => n.Name == "Surround Element")];

        Assert.Equal(frames.Length, elements.Length);
        for (int i = 0; i < frames.Length; i++)
        {
            if (frames[i].TryGetProperty("levels", out JsonElement levels))
            {
                for (int set = 0; set < 2; set++)
                {
                    string[] read = [.. Parameters.Select(p => Text(elements[i], "Parameter Block", $"Level Differences, {p}", $"Set {set + 1}"))];
                    Assert.Equal(levels[set].EnumerateArray().Select(e => e.GetString()), read);
                }
            }

            if (frames[i].TryGetProperty("coherence", out JsonElement coherence) && coherence.ValueKind == JsonValueKind.Array)
            {
                for (int set = 0; set < 2; set++)
                {
                    Assert.Equal(coherence[set].GetString(), Text(elements[i], "Coherence", $"Set {set + 1}"));
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Built))]
    public void The_elements_show_the_flags_and_figures_written(string name)
    {
        using JsonDocument manifest = Manifest(name);
        JsonElement[] frames = [.. manifest.RootElement.GetProperty("frames").EnumerateArray().Where(f => f.GetProperty("decision").GetString() != "NoElement")];
        Node[] elements = [.. All(Analyze(name).Root).Where(n => n.Name == "Surround Element")];

        for (int i = 0; i < frames.Length; i++)
        {
            for (int set = 0; set < 2; set++)
            {
                if (frames[i].TryGetProperty("active", out JsonElement active))
                {
                    Assert.Equal(active[set].GetString(), Text(elements[i], "Parameter Block", $"Active Channels, Set {set + 1}"));
                }

                if (frames[i].TryGetProperty("refinement", out JsonElement refinement))
                {
                    // A set with every level in the middle writes no bit, and so has no field.
                    Node? read = elements[i].Children.Single(n => n.Name == "Parameter Block").Children.SingleOrDefault(n => n.Name == $"HasRefinement, Set {set + 1}");
                    Assert.Equal(NodeValue.Boolean(refinement[set].GetBoolean()).ToString(), (read?.Value ?? NodeValue.Boolean(false)).ToString());
                }
            }

            if (frames[i].TryGetProperty("gain", out JsonElement gain))
            {
                Assert.Equal(gain.GetString(), Text(elements[i], "Configuration", "Downmix Gain"));
            }

            if (frames[i].TryGetProperty("converterFlag", out JsonElement flag))
            {
                Assert.Equal(NodeValue.Boolean(flag.GetBoolean()).ToString(), Text(elements[i], "Converter Flag"));
            }
        }
    }

    [Theory]
    [InlineData("configurations", "mpeg-audio.mp3-surround-configuration", Severity.Warning)]
    [InlineData("invalid", "mpeg-audio.mp3-surround-data-invalid", Severity.Warning)]
    [InlineData("invalid", "mpeg-audio.mp3-surround-coherence-invalid", Severity.Info)]
    [InlineData("missing", "mpeg-audio.mp3-surround-waits", Severity.Warning)]
    [InlineData("missing", "mpeg-audio.mp3-surround-late-start", Severity.Info)]
    public void Each_finding_of_the_elements_has_its_severity(string name, string code, Severity severity) =>
        Assert.Equal(severity, Assert.Single(Analyze(name).Findings, f => f.Code == code).Severity);

    [Fact]
    public void Nothing_behind_a_coherence_layer_without_a_size_is_read()
    {
        Node element = All(Analyze("configurations").Root).Where(n => n.Name == "Surround Element")
            .Single(n => All(n).Where(f => f.Name.StartsWith("Layer ", StringComparison.Ordinal)).Select(f => f.Value!.ToString()).SequenceEqual(["parameter block", "coherence", "converter flag"]));

        Assert.Contains(element.Children, c => c.Name == "Coherence");
        Assert.DoesNotContain(element.Children, c => c.Name == "Converter Flag");
    }

    [Fact]
    public void A_waiting_element_shows_no_refinement()
    {
        Node[] elements = [.. All(Analyze("missing").Root).Where(n => n.Name == "Surround Element")];
        Node[] waiting = [.. elements.Where(e => All(e).Any(n => n.Value?.ToString() == "unknown"))];

        Assert.NotEmpty(waiting);
        Assert.All(waiting, e => Assert.DoesNotContain(All(e), n => n.Name.StartsWith("HasRefinement", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_stream_of_waiting_elements_has_no_refinement_figure_and_no_series()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3-surround", "elements-missing.mp3"));
        Node[] frames = [.. All(Analyze("missing").Root).Where(n => n.Name == "Frame")];
        byte[] FrameBytes(int index) => data[(int)frames[index].Offset..(int)(frames[index].Offset + frames[index].Length)];
        // The second frame's element refers to the one before it, which the first frame lacks.
        byte[] waiting = [.. FrameBytes(0), .. Enumerable.Repeat(FrameBytes(1), 12).SelectMany(b => b)];

        Report report = Analyzer.CreateDefault().Analyze("waiting.mp3", new MemoryStream(waiting));

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Contains(stream.CategorySeries, c => c.Name == "Independent Surround Frames");
        Assert.DoesNotContain(stream.CategorySeries, c => c.Name == "Surround Level Refinement");
        Assert.DoesNotContain(All(report.Root), n => n.Name == "Surround Level Refinement");
    }

    [Fact]
    public void Only_the_first_few_layer_lists_are_named()
    {
        Node layers = All(Analyze("configurations").Root).Single(n => n.Name == "Surround Layers");

        Assert.Equal(3, layers.Value!.ToString()!.Count(c => c == ';') - 1);
        Assert.EndsWith(" more", layers.Value!.ToString(), StringComparison.Ordinal);
    }

    private static Report Analyze(string name) => Fixtures.AnalyzeMpeg($"mpeg-audio/mp3-surround/elements-{name}.mp3");

    private static JsonDocument Manifest(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3-surround", $"elements-{name}.expected.json")));

    private static string Text(Node node, params string[] path)
    {
        foreach (string name in path)
        {
            node = node.Children.Single(n => n.Name == name);
        }

        return node.Value!.ToString()!;
    }

    private static IEnumerable<Node> All(Node node) => node.Children.SelectMany(All).Prepend(node);

    [Fact]
    public void The_element_of_an_Info_frame_is_not_described_as_unused()
    {
        Node[] elements = [.. All(Fixtures.AnalyzeMpeg("mpeg-audio/mp3-surround/external-mp3sx-lame-cbr192-info-gaps.mp3").Root).Where(n => n.Name == "Surround Element")];

        Assert.Single(elements, n => n.Description!.Contains("applies the element", StringComparison.Ordinal));
    }
}
