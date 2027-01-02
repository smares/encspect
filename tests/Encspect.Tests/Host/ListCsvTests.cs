using Encspect.Host;

namespace Encspect.Tests.Host;

// The CSV of a file list: chosen columns, in the command line's words where its CSV has them.
public class ListCsvTests
{
    [Theory]
    [InlineData("mpeg-audio/layer3/external-lame-cbr128-joint.mp3")]
    [InlineData("flac/external-16-6ch.flac")]
    [InlineData("ogg/external-ffmpeg-libopus-bitexact.opus")]
    [InlineData("mp4/cenc-aac.m4a")]
    [InlineData("ac3/joc-atmos.eac3")]
    [InlineData("dts/exss-lbr.dts")]
    public void Every_column_the_command_line_has_too_has_the_same_header_and_text(string fixture)
    {
        Encspect.Core.Report report = Analyzer.CreateDefault().AnalyzeFile(Path.Combine(Fixtures.FixtureDirectory, fixture));
        var cli = new StringWriter();
        ReportCsvWriter.Write([report], cli);
        Dictionary<string, string> expected = Row(cli.ToString(), 1);

        Dictionary<string, string> list = Row(List([(report.Source, ReportSummary.From(report))], SummaryColumns.All), 1);

        string[] shared = [.. list.Keys.Where(expected.ContainsKey)];
        Assert.All(shared, header => Assert.Equal((header, expected[header]), (header, list[header])));

        // The list's own columns are few: the rest of it is shared.
        Assert.Equal(["Name", "Folder", "Size (bytes)", "Modified", "Compression Ratio (%)", "Bit Depth (bits)", "Title", "Artist", "Album", "Album Artist", "Composer", "Genre", "Track", "Disc", "Year", "Tag Differences", "Decoded on"], list.Keys.Except(shared));
    }

    [Fact]
    public void The_path_comes_first_and_the_columns_follow_in_the_order_given()
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "flac", "external-16-stereo-l5.flac");
        ReportSummary summary = ReportSummary.From(Analyzer.CreateDefault().AnalyzeFile(path));

        string[] lines = List([(path, summary)], [SummaryColumns.Find("bit-depth")!, SummaryColumns.Find("encoder")!, SummaryColumns.Find("name")!]).Split("\r\n");

        Assert.Equal("Path,Bit Depth (bits),Encoder,Encoder Confidence,Name", lines[0]);
        Assert.StartsWith(path + ",16,", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(",external-16-stereo-l5.flac", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_without_a_summary_has_its_path_name_and_folder_only()
    {
        string path = Path.Combine("music", "later.flac");

        string[] lines = List([(path, null)], [SummaryColumns.Find("name")!, SummaryColumns.Find("folder")!, SummaryColumns.Find("streams")!, SummaryColumns.Find("findings")!]).Split("\r\n");

        Assert.Equal(path + ",later.flac,music,,,,", lines[1]);
    }

    [Fact]
    public void Text_that_a_spreadsheet_would_read_as_a_formula_is_guarded()
    {
        var summary = new ReportSummary("x", "=HYPERLINK(1)", 1, "+1", 1, 1, 1, 1, null, null, "@x", null, null, null, [], 0, 0, 0)
        {
            Stated = new StatedSummary { Count = 1, TrackGain = -648 },
        };

        string line = List([("=cmd.mp3", summary)], [SummaryColumns.Find("name")!, SummaryColumns.Find("format")!, SummaryColumns.Find("encoder")!, SummaryColumns.Find("stated-track-gain")!]).Split("\r\n")[1];

        Assert.Equal("'=cmd.mp3,'=cmd.mp3,'=HYPERLINK(1),'@x,,-6.48", line);
    }

    private static string List(IEnumerable<(string Path, ReportSummary? Summary)> files, IReadOnlyList<SummaryColumn> columns)
    {
        var writer = new StringWriter();
        ReportCsvWriter.Write(files, columns, writer);
        return writer.ToString();
    }

    // A row's fields by their headers. Quoted fields hold no line break in these files.
    private static Dictionary<string, string> Row(string csv, int line)
    {
        string[] lines = csv.Split("\r\n");
        return Split(lines[0]).Zip(Split(lines[line])).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
    }

    internal static List<string> Split(string line)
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
