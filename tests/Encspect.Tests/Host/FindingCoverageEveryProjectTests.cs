using System.Text.RegularExpressions;

namespace Encspect.Tests.Host;

// Every finding code of every format and tag project, and the host's decode.* codes, is asserted by a test or listed by a fixture's manifest or decode golden, or named
// below with the reason it is not yet. A project added without an entry in Prefixes fails, so that a new project cannot land outside this test.
public partial class FindingCoverageTests
{
    // The prefixes of the codes each project emits (the part of a code before the dot).
    private static readonly Dictionary<string, string[]> Prefixes = new(StringComparer.Ordinal)
    {
        ["Encspect.Formats.Aac"] = ["aac"],
        ["Encspect.Formats.Ac3"] = ["ac-3"],
        ["Encspect.Formats.Aiff"] = ["aiff"],
        ["Encspect.Formats.Alac"] = ["alac"],
        ["Encspect.Formats.Asf"] = ["asf"],
        ["Encspect.Formats.Dts"] = ["dts"],
        ["Encspect.Formats.DtsHd"] = ["dts-hd"],
        ["Encspect.Formats.Flac"] = ["flac"],
        ["Encspect.Formats.Matroska"] = ["matroska"],
        ["Encspect.Formats.MonkeysAudio"] = ["monkeys-audio"],
        ["Encspect.Formats.Mp4"] = ["mp4"],
        ["Encspect.Formats.MpegAudio"] = ["mpeg-audio"],
        ["Encspect.Formats.Musepack"] = ["musepack"],
        ["Encspect.Formats.Ogg"] = ["ogg"],
        ["Encspect.Formats.OptimFrog"] = ["optimfrog"],
        ["Encspect.Formats.Opus"] = ["opus"],
        ["Encspect.Formats.Speex"] = ["speex"],
        ["Encspect.Formats.Tak"] = ["tak"],
        ["Encspect.Formats.TrueHd"] = ["truehd"],
        ["Encspect.Formats.Tta"] = ["tta"],
        ["Encspect.Formats.Vorbis"] = ["vorbis"],
        ["Encspect.Formats.Wav"] = ["wav", "pcm"],
        ["Encspect.Formats.WavPack"] = ["wavpack"],
        ["Encspect.Formats.Wma"] = ["wma"],
        ["Encspect.Tags.Ape"] = ["ape"],
        ["Encspect.Tags.Id3"] = ["id3v1", "id3v2"],
        ["Encspect.Tags.Lyrics3"] = ["lyrics3"],
        ["Encspect.Tags.VorbisComment"] = ["vorbis-comment"],
    };

    // The codes no test, manifest or decode golden asserts yet, each with why (0.5 works the list down): the code, then the reason.

    private static readonly Dictionary<string, string> NotYetCovered = new(StringComparer.Ordinal)
    {
        ["aac.adif-header-invalid"] = "reachable only through a container that hands ADIF to the aac codec parser as a payload (ParseStream), and no production container does; and as a file Adif.Plausible rejects such a header first, so the file is format.unrecognized and the parser never runs",
        ["aac.adif-header-truncated"] = "reachable only through a container that hands ADIF to the aac codec parser as a payload (ParseStream), and no production container does; and as a file Adif.Plausible rejects a header that ends inside a field first, so the file is format.unrecognized and the parser never runs",
        ["aac.store-mismatch"] = "unreachable by input: it checks that the second pass over a raw data block meets the cuts the first pass stored in the same order, and both passes read the same syntax; kept as a guard against a divergence between them, which would be a bug (the SBR, DRC and ELD sites take cuts without the check, so a divergence there would not raise this code)",
        ["pcm.processor-claim-differs"] = "processor claims come from fact chunk text, which only WAV, FLAC, WavPack, Monkey's Audio, OptimFROG and TAK read, and none of them hands its claims to a PCM stream (PCM reaches this parser only from MP4, Matroska and ASF), so no production input reaches it; kept for a container that does",
        ["mpeg-audio.mp3pro-border-mismatch"] = "no committed file raises it: Nero's files keep every frame's first border where the previous frame ended, no single-field change of them reaches it with a readable element (the grid, the frame class and the neighbors' elements were tried), and a cut of the stream leaves the reservoir without the bytes the next element needs; a file from another encoder, or a hand-built one, would (design, step 2 adds the decoder's own test)",
        ["opus.frame-overrun"] = "the same check as libopus's (celt_decoder.c, ec_tell > 8*len); no input is known to raise it (random packets of every configuration and the test vectors, tried when the check was written, never reached it; no test runs them), so it has no test file",
    };

    [GeneratedRegex("\"((?:[a-z0-9]+(?:-[a-z0-9]+)*)\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex AnyCode();

    [GeneratedRegex("\"code\": \"([a-z0-9-]+\\.[a-z0-9-]+)\"")]
    private static partial Regex ManifestCodeAny();

    [Fact]
    public void EveryCodeOfEveryProjectIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string src = Path.Combine(root, "src");
        string[] projects = [.. Directory.EnumerateDirectories(src, "Encspect.*").Select(Path.GetFileName).Where(n => n!.StartsWith("Encspect.Formats.", StringComparison.Ordinal) || n.StartsWith("Encspect.Tags.", StringComparison.Ordinal)).Order(StringComparer.Ordinal)!];
        Assert.Equal(Prefixes.Keys.Order(StringComparer.Ordinal), projects);

        static string[] Sources(string dir) => [.. Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];

        // The codes each group emits: a project's own prefixes, and the decode.* codes of the host and of any project.
        var emitted = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach ((string project, string[] prefixes) in Prefixes)
        {
            emitted[project] = [.. Sources(Path.Combine(src, project)).SelectMany(p => AnyCode().Matches(File.ReadAllText(p)).Select(m => m.Groups[1].Value))
                .Where(code => prefixes.Contains(code[..code.IndexOf('.')], StringComparer.Ordinal))];
        }

        emitted["Encspect.Host (decode)"] = [.. Directory.EnumerateDirectories(src, "Encspect.*").SelectMany(Sources)
            .SelectMany(p => AnyCode().Matches(File.ReadAllText(p)).Select(m => m.Groups[1].Value)).Where(code => code.StartsWith("decode.", StringComparison.Ordinal))];
        foreach ((string project, HashSet<string> codes) in emitted)
        {
            Assert.True(codes.Count > 0, $"{project} emits no code the test found.");
        }

        // A code counts where a test names it on a line that does not say the code is absent, or a fixture's manifest, decode golden or report golden lists it as a finding (compared exactly).
        var asserted = new HashSet<string>(StringComparer.Ordinal);
        string tests = Path.Combine(root, "tests", "Encspect.Tests");
        foreach (string path in Sources(tests).Where(p => !Path.GetFileName(p).StartsWith("FindingCoverage", StringComparison.Ordinal)))
        {
            foreach (string line in File.ReadLines(path).Where(l => !l.Contains("DoesNotContain", StringComparison.Ordinal) && !l.Contains("Assert.False", StringComparison.Ordinal)))
            {
                foreach (Match m in AnyCode().Matches(line))
                {
                    asserted.Add(m.Groups[1].Value);
                }
            }
        }

        // A finding in a golden report is raised by the fixture and compared exactly, as one in a manifest or decode golden is.
        const string key = "\"code\": \"";
        foreach (string path in Directory.EnumerateFiles(Fixtures.FixtureDirectory, "*.json", SearchOption.AllDirectories)
            .Where(p => p.EndsWith(".expected.json", StringComparison.Ordinal) || p.EndsWith(".decode.json", StringComparison.Ordinal) || p.EndsWith(".report.json", StringComparison.Ordinal)))
        {
            foreach (string line in File.ReadLines(path).Where(l => l.Contains(key, StringComparison.Ordinal)))
            {
                foreach (Match m in ManifestCodeAny().Matches(line))
                {
                    asserted.Add(m.Groups[1].Value);
                }
            }
        }

        var all = emitted.Values.SelectMany(c => c).ToHashSet(StringComparer.Ordinal);
        string[] missing = [.. all.Where(code => !asserted.Contains(code) && !NotYetCovered.ContainsKey(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No test, manifest or decode golden asserts {missing.Length} codes, and NotYetCovered does not name them: {string.Join(", ", missing)}");
        string[] stale = [.. NotYetCovered.Keys.Where(code => !all.Contains(code) || asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(stale.Length == 0, $"NotYetCovered names codes that are asserted now or no longer emitted: {string.Join(", ", stale)}");
        Assert.All(NotYetCovered.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }
}
