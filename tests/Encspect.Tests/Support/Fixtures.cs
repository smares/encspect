using System.Text.RegularExpressions;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Support;

internal static class Fixtures
{
    // A statistic's text as the manifests state it: without the time and share the host writes after a count of lost samples.
    public static string? StatedText(NodeValue? value) => Plain(value is { Note: { } note } ? value.ToString()[..^(note.Length + 3)] : value?.ToString());

    // Report text with its thousands separators taken out, for a test that reads a number back or compares with a manifest, which states
    // numbers plain. SeparatorRulesTests holds the separators themselves.
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Plain(string? text) => text is null ? null : Regex.Replace(text, @"(?<=\d),(?=\d{3}(?!\d))", string.Empty, RegexOptions.CultureInvariant);

    public static string TagDirectory { get; } = Path.Combine(FindRepositoryRoot(), "tests", "fixtures", "tags");

    public static string FixtureDirectory { get; } = Path.Combine(FindRepositoryRoot(), "tests", "fixtures");

    // A fixture of tests/fixtures/mpeg-audio, named by its file or by a path below that folder; a bare name is looked up in the folders of the layers too.
    public static string Mpeg(string name) =>
        new[] { string.Empty, "layer1", "layer2", "layer3" }.Select(folder => Path.Combine(FixtureDirectory, "mpeg-audio", folder, name)).FirstOrDefault(File.Exists)
            ?? Path.Combine(FixtureDirectory, "mpeg-audio", name);

    // Paths relative to tests/fixtures of the MPEG audio, Layer III, Layer II, VBR header, statistics and music fixtures.
    public static TheoryData<string> MpegFixtures()
    {
        var data = new TheoryData<string>();
        string[] extensions = [".mp1", ".mp2", ".mp3"];
        foreach (string directory in new[] { "mpeg-audio", "mpeg-audio/layer1", "mpeg-audio/layer3", "mpeg-audio/mp3pro", "mpeg-audio/mp3v", "mpeg-audio/layer2", "mpeg-audio/vbr", "mpeg-audio/stats", "mpeg-audio/music", "mpeg-audio/emphasis", "mpeg-audio/mp3hd" })
        {
            foreach (string path in Directory.EnumerateFiles(Path.Combine(FixtureDirectory, directory))
                .Where(p => extensions.Contains(Path.GetExtension(p), StringComparer.Ordinal)).Order(StringComparer.Ordinal))
            {
                data.Add($"{directory}/{Path.GetFileName(path)}");
            }
        }

        return data;
    }

    // Paths relative to tests/fixtures of the MP4 and raw AAC fixtures, hand-built and encoder-written.
    public static TheoryData<string> Mp4Fixtures()
    {
        var data = new TheoryData<string>();
        foreach (string name in Mp4FixtureNames())
        {
            data.Add(name);
        }

        return data;
    }

    // Paths relative to tests/fixtures of the Ogg fixtures: every file in tests/fixtures/ogg and its
    // hydrogenaudio folder that has a manifest.
    public static TheoryData<string> OggFixtures()
    {
        var data = new TheoryData<string>();
        foreach (string folder in new[] { "ogg", "ogg/hydrogenaudio" })
        {
            string directory = Path.Combine(FixtureDirectory, folder);
            foreach (string manifest in Directory.EnumerateFiles(directory, "*.expected.json").Order(StringComparer.Ordinal))
            {
                string stem = Path.GetFileName(manifest)[..^".expected.json".Length];
                string file = Directory.EnumerateFiles(directory, stem + ".*").Single(p => !p.EndsWith(".json", StringComparison.Ordinal));
                data.Add($"{folder}/{Path.GetFileName(file)}");
            }
        }

        return data;
    }

    public static IEnumerable<string> Mp4FixtureNames()
    {
        string[] extensions = [".m4a", ".mp4", ".mov", ".m4b", ".3gp", ".aac", ".loas", ".mp3"];
        foreach (string directory in new[] { "mp4", "mp4/hydrogenaudio", "aac/adts", "aac/latm", "aac", "aac/hydrogenaudio" })
        {
            string path = Path.Combine(FixtureDirectory, directory);
            if (!Directory.Exists(path))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(path)
                .Where(p => extensions.Contains(Path.GetExtension(p), StringComparer.Ordinal)).Order(StringComparer.Ordinal))
            {
                yield return $"{directory}/{Path.GetFileName(file)}";
            }
        }
    }

    public static Report AnalyzeMpeg(string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(FixtureDirectory, name));
        return Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, CompanionOptions(name));
    }

    // A main file whose manifest names a "companion" (the committed correction file, which keeps its own name) is analyzed with it, as its
    // correction file, and one whose manifest has a companion of null with a lookup that finds none; any other fixture is analyzed from a stream,
    // which has no folder to look in.
    public static AnalysisOptions? CompanionOptions(string name)
    {
        string manifest = MpegCompanion(name, ".expected.json");
        if (!File.Exists(manifest) || !File.ReadAllText(manifest).Contains("\"companion\":", StringComparison.Ordinal)
            || !LoadMpegManifest(name).TryGetProperty("companion", out JsonElement companion))
        {
            return null;
        }

        if (companion.ValueKind == JsonValueKind.Null)
        {
            return new AnalysisOptions { Companions = CompanionSource.From(_ => null) };
        }

        // Whatever extension the parser asks for gets the file the manifest names (an .ofr as the companion of an .ofs, say).
        string path = Path.Combine(FixtureDirectory, Path.GetDirectoryName(name)!, companion.GetString()!);
        return new AnalysisOptions { Companions = CompanionSource.From(_ => File.OpenRead(path)) };
    }

    public static string MpegCompanion(string name, string suffix) =>
        Path.Combine(FixtureDirectory, Path.GetDirectoryName(name)!, Path.GetFileNameWithoutExtension(name) + suffix);

    public static JsonElement LoadMpegManifest(string name)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(MpegCompanion(name, ".expected.json")));
        return document.RootElement.Clone();
    }

    public static IEnumerable<string> TagFixtureNames() =>
        Directory.EnumerateFiles(TagDirectory, "*.mp3")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Order(StringComparer.Ordinal);

    public static TheoryData<string> TagFixtures()
    {
        var data = new TheoryData<string>();
        foreach (string name in TagFixtureNames())
        {
            data.Add(name);
        }

        return data;
    }

    public static string PathOf(string name, string extension) => Path.Combine(TagDirectory, name + extension);

    // The report of a fixture of the Wav, Aiff or any format with the decoders on, their output discarded.
    public static Report AnalyzeDecoding(string name)
    {
        using FileStream file = File.OpenRead(Path.Combine(FixtureDirectory, name));
        return Analyzer.CreateDefault().Analyze(Path.GetFileName(name), file, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = 1 << 28, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink() } });
    }

    public static Report Analyze(string name)
    {
        using FileStream stream = File.OpenRead(PathOf(name, ".mp3"));
        return Analyzer.CreateDefault().Analyze(name + ".mp3", stream);
    }

    // The tool version names the build, so golden reports hold a placeholder instead.
    public static string ToJson(Report report) => ToJson(report, ReportFilter.All);

    // The golden report of a fixture: all of the report, less the sections its manifest's "golden_hides" names (as --hide takes them), for the
    // few fixtures whose frames would make the golden megabytes long (the streams-limited ones, which need 65 runs of three frames, and the large test-pack files). The tests
    // that read this are the golden tests of the MPEG, DTS, MP4 and ADTS, Ogg, FLAC and the other lossless formats' fixtures.
    public static string ToGoldenJson(string fileName, Report report)
    {
        JsonElement manifest = LoadMpegManifest(fileName);
        ReportSections hidden = ReportSections.None;
        if (manifest.TryGetProperty("golden_hides", out JsonElement names))
        {
            foreach (JsonElement name in names.EnumerateArray())
            {
                hidden |= ReportFilter.Names[name.GetString()!];
            }
        }

        return ToJson(report, new ReportFilter(hidden));
    }

    private static string ToJson(Report report, ReportFilter filter)
    {
        using var stream = new MemoryStream();
        ReportJsonWriter.Write([report], stream, filter);
        return Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n")
            .Replace($"\"version\": \"{ReportJsonWriter.ToolVersion}\"", "\"version\": \"(build)\"", StringComparison.Ordinal) + "\n";
    }

    public static JsonElement LoadManifest(string name)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(PathOf(name, ".expected.json")));
        return document.RootElement.Clone();
    }

    // Golden files are rewritten instead of compared when ENCSPECT_UPDATE_GOLDEN=1, so an
    // intended output change shows up as a reviewable diff.
    public static bool UpdateGolden => Environment.GetEnvironmentVariable("ENCSPECT_UPDATE_GOLDEN") == "1";

    // "A/B[1]/C": node names separated by "/", with an optional index among same-named
    // siblings. All nodes matching the last segment are returned.
    public static IEnumerable<Node> Resolve(Node start, string path)
    {
        string[] segments = path.Split('/');
        Node current = start;
        int i = 0;
        while (i < segments.Length)
        {
            // A name may hold a slash ("Mid/side stereo"), so a step takes the fewest segments that
            // name a child.
            int end = i;
            (string name, int? index) = ParseSegment(segments[i]);
            Node[] matches = current.Children.Where(c => Plain(c.Name) == Plain(name)).ToArray();
            while (matches.Length == 0 && end + 1 < segments.Length)
            {
                end++;
                (name, index) = ParseSegment(string.Join('/', segments[i..(end + 1)]));
                matches = current.Children.Where(c => Plain(c.Name) == Plain(name)).ToArray();
            }

            if (end == segments.Length - 1 && index is null)
            {
                return matches;
            }

            int pick = index ?? 0;
            if (pick >= matches.Length)
            {
                return [];
            }

            current = matches[pick];
            i = end + 1;
        }

        return [current];
    }

    private static (string Name, int? Index) ParseSegment(string segment)
    {
        int bracket = segment.LastIndexOf('[');
        if (bracket > 0 && segment.EndsWith(']') && int.TryParse(segment[(bracket + 1)..^1], out int index))
        {
            return (segment[..bracket], index);
        }

        return (segment, null);
    }

    public static string FindRepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Encspect.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root above " + AppContext.BaseDirectory);
    }
}
