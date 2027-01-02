using System.Text.Json;
using Encspect.Formats.MpegAudio;
using Encspect.Host;
using Xunit;

namespace Encspect.Tests.Formats.MpegAudio;

// The habit rules of the MPEG audio parser (MpegAudioParser.Traits.cs) are evaluated on every
// fixture whose manifest states the encoder that wrote it, whatever evidence finally names the
// encoder. A fixture that matches a rule of another encoder is a lookalike, and the rule's
// lookalike evidence line and the table in docs/formats/mpeg-audio.md must list it.
public class TraitLookalikeTests
{
    // The tools whose files a rule is written for, by the start of the manifest's tool (command[0] for generated files, "tool" for the
    // sample kit's); a fixture of one of these is not a lookalike. A remux by ffmpeg of another encoder's file is owned by that encoder.
    private static readonly Dictionary<string, string[]> OwnTools = new(StringComparer.Ordinal)
    {
        ["Shine"] = ["shineenc"],
        ["Xing"] = ["tompg"],
        ["BladeEnc or 8hz-MP3"] = ["bladeenc", "8hz-mp3"],
        ["Fraunhofer"] = ["mp3sEncoder", "acmenc", "MP3 Encoder ACM Wrapper", "iTunes MP3 encoder", "Nero Burning ROM"],
        ["TwoLAME or Xing"] = ["twolame", "tompg"],
    };

    private static readonly Dictionary<string, string> Owned = new(StringComparer.Ordinal)
    {
        ["layer3/external-ffmpeg-shine.mp3"] = "Shine",
        ["layer3/external-ffmpeg-remux-blade.mp3"] = "BladeEnc or 8hz-MP3",
        ["mp3pro/derived-nero-rom-mp3pro-cbr64-level-out-of-range-then-blocks.mp3"] = "Xing",
        ["mp3pro/derived-nero-rom-mp3pro-cbr64-unbuildable-header-then-previous.mp3"] = "Xing",
    };

    // What the table of the docs lists, as "rule: fixture" in order.
    private static readonly string[] Listed =
    [
        "Fraunhofer: layer3/external-flame-cbr128.mp3",
        "Fraunhofer: layer3/external-flame-cbr64.mp3",
        "Fraunhofer: layer3/external-uzura-mixed-48k.mp3",
        "Fraunhofer: layer3/external-velvet-abr160.mp3",
        "Fraunhofer: layer3/external-velvet-cbr128.mp3",
        "Fraunhofer: layer3/external-velvet-piped-cbr128.mp3",
        "Fraunhofer: layer3/external-velvet-vbr2.mp3",
    ];

    [Fact]
    public void FixturesMatchingTheRuleOfAnotherEncoderAreTheListedLookalikes()
    {
        var found = new List<string>();
        foreach ((string rel, string tool) in ManifestFixtures())
        {
            var matched = new List<string>();
            MpegAudioParser.TraitRuleProbe = names => matched.AddRange(names);
            try
            {
                using FileStream stream = File.OpenRead(Fixtures.Mpeg(rel));
                Analyzer.CreateDefault().Analyze(Path.GetFileName(rel), stream, null);
            }
            finally
            {
                MpegAudioParser.TraitRuleProbe = null;
            }

            foreach (string rule in matched.Distinct())
            {
                if (!OwnTools[rule].Any(t => tool.StartsWith(t, StringComparison.Ordinal)) && !(Owned.TryGetValue(rel, out string? owner) && owner == rule))
                {
                    found.Add($"{rule}: {rel}");
                }
            }
        }

        Assert.Equal(Listed, found.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryRuleWithLookalikesHasItsLineAndNoOtherRuleHasOne()
    {
        string[] withLookalikes = [.. Listed.Select(l => l[..l.IndexOf(':', StringComparison.Ordinal)]).Distinct()];
        Assert.Equal(withLookalikes.Order(StringComparer.Ordinal), MpegAudioParser.TraitLookalikes.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheLinesNameTheListedEncodersAndSettings()
    {
        Assert.Equal(
            "Encspect's test files of Uzura3 0.4b (MPEG-1 at 48 kHz, with mixed blocks), FLAME (MPEG-1 at 44.1 kHz, 64 and 128 kbit/s CBR) and Velvet MP3 0.1.2 (MPEG-1 at 44.1 kHz, 128 kbit/s CBR, ABR and VBR) match these habits too",
            MpegAudioParser.TraitLookalikes["Fraunhofer"]);
    }

    [Fact]
    public void DocsListTheLookalikesInTheirRows()
    {
        string docs = File.ReadAllText(Path.Combine(Fixtures.FixtureDirectory, "..", "..", "docs", "formats", "mpeg-audio.md"));
        string[] rows = [.. docs.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("| ", StringComparison.Ordinal))];
        foreach (string entry in Listed)
        {
            int colon = entry.IndexOf(": ", StringComparison.Ordinal);
            string rule = entry[..colon];
            string fixture = Path.GetFileNameWithoutExtension(entry[(colon + 2)..]);
            string? row = rows.FirstOrDefault(r => r.StartsWith($"| {rule} |", StringComparison.Ordinal));
            Assert.NotNull(row);
            Assert.Contains($"`{fixture}`", row, StringComparison.Ordinal);
        }
    }

    // The fixtures under tests/fixtures/mpeg-audio (and the sample kit) whose manifest names the encoder, with its tool.
    private static IEnumerable<(string Path, string Tool)> ManifestFixtures()
    {
        string root = Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio");
        foreach (string p in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (Path.GetExtension(p) is not (".mp1" or ".mp2" or ".mp3"))
            {
                continue;
            }

            string stem = p[..^Path.GetExtension(p).Length];
            string manifest = File.Exists(stem + ".provenance.json") ? stem + ".provenance.json" : stem + ".expected.json";
            if (!File.Exists(manifest))
            {
                continue;
            }

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifest));
            if (!doc.RootElement.TryGetProperty("encoder", out JsonElement encoder))
            {
                continue;
            }

            string tool = encoder.TryGetProperty("tool", out JsonElement t) ? t.GetString()!
                : encoder.GetProperty("command")[0].GetString()!;
            yield return (System.IO.Path.GetRelativePath(root, p).Replace('\\', '/'), tool);
        }
    }
}
