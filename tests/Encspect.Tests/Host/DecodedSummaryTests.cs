using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Host;

public sealed class DecodedSummaryTests
{
    private static readonly Analyzer Analyzer = Analyzer.CreateDefault();

    [Theory]
    [InlineData("flac/external-16-stereo-l5.flac", "Yes", false)]
    [InlineData("flac/built-md5-mismatch-stored.flac", "No", false)]
    [InlineData("mpeg-audio/layer3/external-lame-vbr-v2.mp3", "", false)]
    [InlineData("measurement/synthetic-short-1000-samples.wav", "No checksum", true)]
    public void A_decoded_file_says_whether_its_checksums_match(string fixture, string verdict, bool isTooShort)
    {
        ReportSummary summary = Decode(Path.Combine(Fixtures.FixtureDirectory, fixture));

        if (verdict.Length > 0)
        {
            Assert.Equal(verdict, Value(summary, "verified").Text);
        }

        Assert.NotEmpty(Value(summary, "verified").Note!);
        if (isTooShort)
        {
            SummaryValue loudness = Value(summary, "integrated-loudness");
            Assert.Equal(("none", true), (loudness.Text, loudness.SortsLast));
            Assert.Contains("shorter than 400 ms", loudness.Note, StringComparison.Ordinal);
        }
        else
        {
            Assert.NotNull(Value(summary, "integrated-loudness").Number);
        }
    }

    [Fact]
    public void An_analysis_without_decoding_has_no_decoded_figures()
    {
        ReportSummary summary = ReportSummary.From(Analyzer.AnalyzeFile(Path.Combine(Fixtures.FixtureDirectory, "flac/external-16-stereo-l5.flac")));

        Assert.Null(summary.Decoded);
        Assert.Null(Value(summary, "verified").Text);
        Assert.Null(Value(summary, "decoded-on").Text);
    }

    [Fact]
    public void Silence_has_no_figures_and_says_why()
    {
        ReportSummary summary = Decode(Silence(seconds: 2));

        Assert.Contains("-70 LUFS", Value(summary, "integrated-loudness").Note, StringComparison.Ordinal);
        Assert.Equal("none", Value(summary, "spectral-cutoff").Text);
        Assert.Equal("none (every sample is 0)", Value(summary, "sample-peak").Note);
    }

    [Fact]
    public void Decoded_figures_can_be_kept_apart_and_put_back()
    {
        ReportSummary summary = Decode(Path.Combine(Fixtures.FixtureDirectory, "flac/external-16-stereo-l5.flac"));
        ReportSummary without = summary with { Decoded = null };

        Assert.Equal(Value(summary, "spectral-cutoff"), Value(without with { Decoded = summary.Decoded }, "spectral-cutoff"));
    }

    [Fact]
    public void The_findings_decoding_added_count_among_the_findings()
    {
        var summary = new ReportSummary("x", null, 1, null, null, null, null, null, null, null, null, null, null, null, [], 1, 0, 2)
        {
            Decoded = new DecodedSummary { AddedErrors = 2, AddedInfos = 1 },
        };

        Assert.Equal("3 errors, 3 infos", Value(summary, "findings").Text);
    }

    private static SummaryValue Value(ReportSummary summary, string column) => SummaryColumns.Find(column)!.ValueOf(summary);

    private static ReportSummary Decode(string path) => ReportSummary.From(Analyzer.AnalyzeFile(path, Options));

    private static ReportSummary Decode(byte[] file) => ReportSummary.From(Analyzer.Analyze("test", new MemoryStream(file), Options));

    private static AnalysisOptions Options => new() { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };

    // A WAV file of 16-bit stereo silence.
    private static byte[] Silence(int seconds)
    {
        int data = seconds * 44100 * 4;
        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        writer.Write("RIFF"u8);
        writer.Write(36 + data);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(44100);
        writer.Write(44100 * 4);
        writer.Write((short)4);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(data);
        writer.Write(new byte[data]);
        return file.ToArray();
    }
}
