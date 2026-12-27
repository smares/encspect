using System.Text.Json;
using Encspect.Core;
using Encspect.Host;
using Xunit;

namespace Encspect.Tests.Host;

public class ReportSummaryTagTests
{
    // The summary's Tags values (the GUI's Tags column and the CSV's) carry the version of a tag the parser read.
    [Fact]
    public void Tags_name_the_version_of_each_parsed_tag()
    {
        ReportSummary summary = ReportSummary.From(Fixtures.AnalyzeMpeg("tags/stack-id3v2-lyrics3-ape-id3v1.mp3"));

        Assert.Equal(["APEv2", "ID3v1", "ID3v2", "Lyrics3 v2"], summary.Tags.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("APE", summary.Tags);
        Assert.DoesNotContain("Lyrics3", summary.Tags);
    }

    private static ReportSummary SummaryOf(string folder, string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, folder, name));
        return ReportSummary.From(Analyzer.CreateDefault().Analyze(name, stream));
    }

    // The tags a container's stream node holds (Ogg's Logical Stream) are the file's tags.
    [Fact]
    public void Tags_list_the_tag_held_by_the_node_a_stream_starts_at()
    {
        Assert.Equal(["Vorbis Comment"], SummaryOf("ogg", "comment-empty.spx").Tags);
    }

    // One entry per tag node: two tags of one kind are listed twice, whether two ID3v2 tags or the Vorbis Comment of each of two chained streams.
    [Fact]
    public void Tags_list_a_repeated_tag_once()
    {
        Assert.Equal(["Vorbis Comment"], SummaryOf("ogg", "chained.ogg").Tags);
        Assert.Equal(["ID3v2"], ReportSummary.From(Fixtures.AnalyzeMpeg("tags/id3v2-two-leading.mp3")).Tags);
    }

    // A tag behind a stream node whose frames are built on demand (FLAC's) is listed, one that holds only the writer's name too.
    [Theory]
    [InlineData("flac", "built-comment-replaygain.flac", new[] { "Vorbis Comment" })]
    [InlineData("flac", "external-11025-stereo.flac", new[] { "Vorbis Comment" })]
    [InlineData("wav", "built-info-list.wav", new[] { "INFO" })]
    [InlineData("wav", "built-bext-v0.wav", new[] { "bext" })]
    [InlineData("aiff", "built-text-chunks.aiff", new[] { "AIFF Text Chunks" })]
    public void Tags_list_the_tags_and_metadata_of_a_format(string folder, string name, string[] tags) => Assert.Equal(tags, SummaryOf(folder, name).Tags);

    // The WAV header that another format stores is not the file's own metadata.
    [Theory]
    [InlineData("monkeys-audio", "external-wav-chunks.ape")]
    [InlineData("wavpack", "external-lossless-16-stereo-chunks.wv")]
    public void Tags_do_not_list_the_chunks_of_a_stored_wav_header(string folder, string name) =>
        Assert.DoesNotContain(SummaryOf(folder, name).Tags, t => t is "INFO" or "bext" or "iXML");

    // Nothing that a stream's leading nodes build on demand is built for the summary: mp3PRO's elements, a seek table.
    [Fact]
    public void Tags_build_no_list_among_the_leading_nodes_of_a_stream()
    {
        var root = new Node("File", 0, 10);
        var lazy = new Node("Elements", 0, 1, null, () => throw new InvalidOperationException("built"));
        var held = new Node("Metadata Block", 1, 1);
        held.Add(new Node("Vorbis Comment", 1, 1) { Kind = NodeKind.Tag });
        root.Add(new Node("Audio", 0, 10, null, () => new BlockedChildren([lazy, held], 1, _ => throw new InvalidOperationException("built"))) { Kind = NodeKind.Stream });

        Assert.Equal(["Vorbis Comment"], ReportSummary.From(new Report("x", root, [])).Tags);
    }

    // The column is what the golden report's tag nodes and, for WAV and AIFF, its metadata chunks give.
    [Fact]
    public void Tags_list_every_tag_of_every_golden_report()
    {
        var failures = new List<string>();
        foreach (string golden in Directory.EnumerateFiles(Fixtures.FixtureDirectory, "*.report.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string stem = golden[..^".report.json".Length];
            using JsonDocument reports = JsonDocument.Parse(File.ReadAllBytes(golden), new JsonDocumentOptions { MaxDepth = 4 * Node.MaxDepth });
            string? file = Directory.EnumerateFiles(Path.GetDirectoryName(stem)!, Path.GetFileName(stem) + ".*")
                .FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == Path.GetFileName(stem) && !p.EndsWith(".json", StringComparison.Ordinal));
            if (file is null || reports.RootElement.GetArrayLength() != 1)
            {
                continue;
            }

            var expected = new List<string>();
            AddTags(reports.RootElement[0].GetProperty("root"), expected, 0, false);
            using FileStream stream = File.OpenRead(file);
            IReadOnlyList<string> listed = ReportSummary.From(Analyzer.CreateDefault().Analyze(Path.GetFileName(file), stream)).Tags;
            if (!expected.Order(StringComparer.Ordinal).SequenceEqual(listed.Order(StringComparer.Ordinal)))
            {
                failures.Add($"{Path.GetRelativePath(Fixtures.FixtureDirectory, file)}: {string.Join(", ", expected)} | {string.Join(", ", listed)}");
            }
        }

        Assert.Empty(failures);
    }

    private static void AddTags(JsonElement node, List<string> names, int depth, bool isChunk)
    {
        string name = node.GetProperty("name").GetString()!;
        string value = node.TryGetProperty("value", out JsonElement element) ? element.ToString() : "";
        string? shown = node.TryGetProperty("kind", out JsonElement kind) && kind.GetString() == "Tag"
            ? name switch
            {
                "APE" => value.StartsWith('1') ? "APEv1" : "APEv2",
                "Lyrics3" => value.StartsWith('1') ? "Lyrics3 v1" : "Lyrics3 v2",
                "Tags" => "Matroska Tags",
                "Content Description Object" or "Extended Content Description Object" or "Metadata Object" or "Metadata Library Object" or "Content Branding Object" => "ASF Metadata",
                _ => name,
            }
            : !isChunk ? null : name switch
            {
                "List Chunk" => value == "INFO" ? "INFO" : null,
                "Broadcast Extension Chunk" => "bext",
                "iXML Chunk" => "iXML",
                "Name Chunk" or "Author Chunk" or "Copyright Chunk" or "Annotation Chunk" or "Comments Chunk" => "AIFF Text Chunks",
                _ => null,
            };
        if (shown is not null && !names.Contains(shown))
        {
            names.Add(shown);
        }

        // The chunks of the file are the children of its RIFF, RF64 or FORM chunk and of that chunk's Further Chunks.
        bool holdsChunks = depth == 1 ? name is "RIFF" or "RIFX" or "RF64" or "BW64" or "Wave64" or "FORM" : isChunk && depth > 1 && name == "Further Chunks";
        if (node.TryGetProperty("children", out JsonElement children))
        {
            foreach (JsonElement child in children.EnumerateArray())
            {
                AddTags(child, names, depth + 1, holdsChunks);
            }
        }
    }
}
