using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// Two extensions in one stream, and an extension's data where no encoder writes them (docs/design/mp3-combinations.md).
public class Mp3CombinationTests
{
    public static TheoryData<string> Built => ["mp3pro-then-mp3v", "mp3v-then-mp3pro", "surround-then-mp3v", "surround-in-mpeg2", "mp3v-in-mpeg25",
        "mp3pro-short-then-mp3v", "mp3pro-100-then-mp3v", "mp3v-mono-core-then-mp3pro"];

    [Theory]
    [MemberData(nameof(Built))]
    public void The_report_matches_the_golden_file(string name)
    {
        string fixture = $"mpeg-audio/mp3-combinations/{name}.mp3";
        string actual = Fixtures.ToGoldenJson(fixture, Fixtures.AnalyzeMpeg(fixture));
        string path = Fixtures.MpegCompanion(fixture, ".report.json");

        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    [Theory]
    [MemberData(nameof(Built))]
    public void The_findings_are_those_of_the_manifest(string name)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3-combinations", name + ".expected.json");
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(path));

        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3-combinations/{name}.mp3");

        string[] expected = [.. manifest.RootElement.GetProperty("findings").EnumerateArray().Select(e => e.GetString()!)];
        Assert.Equal(expected.Order(), report.Findings.Where(f => f.Severity != Severity.Info).Select(f => f.Code).Distinct().Order());
    }

    [Theory]
    [InlineData("mp3pro-then-mp3v", "mp3PRO", "40 frames carry MP3+V data in a stream that is mp3PRO")]
    [InlineData("mp3v-then-mp3pro", "mp3PRO", "40 frames carry MP3+V data in a stream that is mp3PRO")]
    [InlineData("surround-then-mp3v", "MP3 Surround", "30 frames carry MP3+V data in a stream that is MP3 Surround")]
    [InlineData("surround-in-mpeg2", null, "20 frames carry MP3 Surround data, which belong to MPEG-1 Layer III")]
    [InlineData("mp3v-in-mpeg25", null, "40 frames carry MP3+V data, which belong to MPEG-1 and MPEG-2 Layer III")]
    [InlineData("mp3pro-short-then-mp3v", "MP3+V", "20 frames carry mp3PRO data in a stream that is MP3+V")]
    [InlineData("mp3pro-100-then-mp3v", "mp3PRO", "30 frames carry MP3+V data in a stream that is mp3PRO")]
    [InlineData("mp3v-mono-core-then-mp3pro", "MP3+V", "30 frames carry mp3PRO data in a stream that is MP3+V; no known encoder writes both. The stream is decoded as the core alone.")]
    public void The_stream_is_named_once_and_the_other_data_are_counted(string name, string? extension, string message)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3-combinations/{name}.mp3");

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mpeg-audio.unexpected-extension");
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains(message, finding.Message);
        Node[] enhancements = [.. report.Root.Children.SelectMany(c => c.Children.TakeWhile(n => n.Name != "Frame")).Where(n => n.Name == "Enhancement")];
        Assert.Equal(extension is null ? [] : [extension], enhancements.Select(e => e.Value!.ToString()!.Replace(" (PlusV)", "")));
    }
}
