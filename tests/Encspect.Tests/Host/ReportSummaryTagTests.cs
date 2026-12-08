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
    public void Tags_list_a_repeated_tag_once_per_tag()
    {
        Assert.Equal(["Vorbis Comment", "Vorbis Comment"], SummaryOf("ogg", "chained.ogg").Tags);
        Assert.Equal(["ID3v2", "ID3v2"], ReportSummary.From(Fixtures.AnalyzeMpeg("tags/id3v2-two-leading.mp3")).Tags);
    }
}
