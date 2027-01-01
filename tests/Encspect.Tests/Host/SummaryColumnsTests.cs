using Encspect.Host;

namespace Encspect.Tests.Host;

// The catalog of the columns a file list and an export use.
public class SummaryColumnsTests
{
    // The catalog's ID and the CSV's header of the columns both have.
    private static readonly (string Id, string Header)[] Shared =
    [
        ("format", "Format"), ("streams", "Streams"), ("codec", "Codec"), ("coding-class", "Coding Class"), ("duration", "Duration (s)"), ("samples", "Samples"),
        ("lost-samples", "Lost Samples"), ("bitrate", "Average Bitrate (kbps)"), ("sample-rate", "Sample Rate (Hz)"), ("channel-mode", "Channel Mode"),
        ("channel-layout", "Channel Layout"), ("encoder", "Encoder"), ("written-by", "Writer"), ("processor", "Processor"), ("lossy-part", "Lossy Part"),
        ("correction-file", "Correction File"), ("extension-bitstream", "Extension Bitstream"), ("tags", "Tags"), ("stated-track-gain", "Stated Track Gain (dB)"),
        ("stated-album-gain", "Stated Album Gain (dB)"), ("stated-gain-reference", "Stated Gain Reference"), ("stated-peak", "Stated Peak (dBFS)"),
        ("stated-maximum-true-peak-level", "Stated Maximum True Peak Level (dBTP)"), ("stated-integrated-loudness", "Stated Integrated Loudness (LUFS)"),
        ("stated-loudness-range", "Stated Loudness Range (LU)"), ("stated-dialogue-level", "Stated Dialogue Level (dBFS)"),
    ];

    [Fact]
    public void Every_column_has_a_fixed_kebab_case_id_of_its_own_a_name_and_a_description()
    {
        Assert.Equal(SummaryColumns.All.Count, SummaryColumns.All.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(SummaryColumns.All.Count, SummaryColumns.All.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(SummaryColumns.All, c =>
        {
            Assert.Matches("^[a-z]+(-[a-z]+)*$", c.Id);
            Assert.NotEmpty(c.Name);
            Assert.EndsWith(".", c.Description, StringComparison.Ordinal);
            Assert.Same(c, SummaryColumns.Find(c.Id));
        });
        Assert.Null(SummaryColumns.Find("Name"));
    }

    [Theory]
    [InlineData("mpeg-audio/layer3/external-lame-cbr128-joint.mp3")]
    [InlineData("flac/external-16-6ch.flac")]
    [InlineData("ogg/external-ffmpeg-libopus-bitexact.opus")]
    public void A_column_the_csv_has_too_has_the_same_text(string fixture)
    {
        Encspect.Core.Report report = Analyzer.CreateDefault().AnalyzeFile(Path.Combine(Fixtures.FixtureDirectory, fixture));
        var writer = new StringWriter();
        ReportCsvWriter.Write([report], writer);
        string[] lines = writer.ToString().Split("\r\n");
        List<string> header = Split(lines[0]);
        List<string> row = Split(lines[1]);
        ReportSummary summary = ReportSummary.From(report);

        Assert.All(Shared, pair => Assert.Equal(row[header.IndexOf(pair.Header)], SummaryColumns.Find(pair.Id)!.ValueOf(summary).Text ?? string.Empty));
    }

    [Fact]
    public void The_new_figures_of_a_summary_come_from_the_file_and_its_first_audio_stream()
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "flac/external-16-stereo-l5.flac");
        ReportSummary summary = ReportSummary.From(Analyzer.CreateDefault().AnalyzeFile(path));

        Assert.Equal(new FileInfo(path).Length, summary.Length);
        Assert.Equal(16, summary.BitsPerSample);
        Assert.Equal(Math.Round(summary.AverageBitrate!.Value * 100_000 / (summary.SampleRate!.Value * 2 * 16), 1), summary.CompressionRatio!.Value, 0.05);
        Assert.Null(summary.LastModified);

        ReportSummary unread = ReportSummary.From(FileReports.Unreadable("x", "No."));
        Assert.Null(unread.Length);
        Assert.Null(unread.CompressionRatio);
    }

    // DTS and A-law state a sample size, but their reports no compression ratio.
    [Theory]
    [InlineData("dts/exss-lbr.dts", 24, null)]
    [InlineData("matroska/external-ffmpeg-acm-alaw.mka", 8, null)]
    [InlineData("wavpack/legacy/external-wv300-lossy-b6-fast.wv", 16, 32.7)]
    public void The_compression_ratio_shows_only_where_the_report_states_one(string fixture, int depth, double? ratio)
    {
        ReportSummary summary = ReportSummary.From(Analyzer.CreateDefault().AnalyzeFile(Path.Combine(Fixtures.FixtureDirectory, fixture)));

        Assert.Equal(depth, summary.BitsPerSample);
        Assert.Equal(ratio, summary.CompressionRatio);
    }

    private static List<string> Split(string line)
    {
        var fields = new List<string>();
        var field = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted && c == '"' && i + 1 < line.Length && line[i + 1] == '"')
            {
                field.Append('"');
                i++;
            }
            else if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(c);
            }
        }

        fields.Add(field.ToString());
        return fields;
    }
}
