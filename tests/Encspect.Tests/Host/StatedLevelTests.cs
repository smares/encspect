using System.Text;
using System.Text.Json;
using Encspect.Cli;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Host;

public class StatedLevelTests
{
    private static readonly string Lame = Fixture("mpeg-audio/layer3/external-lame-v0-replaygain.mp3");
    private static readonly string Bext = Fixture("wav/built-bext-v2-loudness.wav");

    private static string Fixture(string name) => Path.Combine(Fixtures.FixtureDirectory, name);

    private static StreamInfo Stream(string name) => Assert.Single(Fixtures.AnalyzeMpeg(name).Streams);

    private static (int Code, string Output, string Errors) Run(params string[] args)
    {
        using var stdout = new MemoryStream();
        var stderr = new StringWriter();
        int code = CommandLine.Run(args, stdout, stderr);
        return (code, Encoding.UTF8.GetString(stdout.ToArray()).ReplaceLineEndings("\n"), stderr.ToString());
    }

    [Theory]
    [InlineData(0.005, 1)]
    [InlineData(-0.005, 0)]
    [InlineData(-6.5, -650)]
    [InlineData(1.234, 123)]
    public void HundredthsRoundHalvesUp(double value, int hundredths) => Assert.Equal(hundredths, StatedLevel.Hundredths(value));

    // -2.875 is exact in binary, so formatting it with two decimals would round to even; the tree shows what the record holds.
    [Fact]
    public void TheTreeAndTheRecordRoundAHalfTheSameWay()
    {
        Assert.Equal(-287, StatedLevel.Hundredths(-2.875));
        Assert.Equal("-2.87 dB", NodeValue.Decimal(StatedLevel.Shown(-2.875), 2, "dB", showsSign: true).ToString());
        Assert.Equal(11.9140625, StatedLevel.Shown(11.9140625));
    }

    [Fact]
    public void TheLameTagStatesItsTrackGainAndPeak()
    {
        StreamInfo stream = Stream("mpeg-audio/layer3/external-lame-v0-replaygain.mp3");

        StatedLevel gain = Assert.Single(stream.StatedLevels, l => l.Quantity == StatedQuantity.Gain);
        Assert.Equal(StatedScope.Track, gain.Scope);
        Assert.Equal(-600, gain.Lowest);
        Assert.Equal(new LevelReference(8900, "dB SPL"), gain.Reference);
        Assert.Equal("Radio Replay Gain", gain.Field);
        Assert.Equal("LAME tag", gain.Carrier);
        Assert.NotNull(gain.Path);
        StatedLevel peak = Assert.Single(stream.StatedLevels, l => l.Quantity == StatedQuantity.SamplePeak || l.Quantity == StatedQuantity.Peak);
        Assert.Equal("dBFS", peak.Unit);
        Assert.Equal(-869, peak.Lowest);
    }

    [Fact]
    public void TheBroadcastExtensionStatesItsLoudnessValues()
    {
        IReadOnlyList<StatedLevel> levels = Stream("wav/built-bext-v2-loudness.wav").StatedLevels;

        Assert.Equal(
            [(StatedQuantity.IntegratedLoudness, -2300, "LUFS"), (StatedQuantity.LoudnessRange, 800, "LU"), (StatedQuantity.TruePeak, -100, "dBTP"), (StatedQuantity.MaximumMomentaryLoudness, -1800, "LUFS")],
            levels.Select(l => (l.Quantity, l.Lowest, l.Unit)));
        Assert.All(levels, l => Assert.Equal("bext", l.Carrier));
    }

    [Fact]
    public void ValuesOutsideTheBextRangeGiveNoEntryAndOneFinding()
    {
        Report report = Fixtures.AnalyzeMpeg("wav/built-bext-v2-out-of-range.wav");

        Assert.Empty(Assert.Single(report.Streams).StatedLevels);
        Assert.Contains(report.Findings, f => f.Code == "wav.bext-loudness-out-of-range" && f.Severity == Severity.Warning);
    }

    [Fact]
    public void TheOpusOutputGainIsAppliedByTheDecoder()
    {
        StatedLevel gain = Assert.Single(Stream("ogg/opus-stereo-cbr.opus").StatedLevels);

        Assert.Equal((StatedQuantity.Gain, -150, true), (gain.Quantity, gain.Lowest, gain.IsApplied));
        Assert.Null(gain.Reference);
        Assert.Null(gain.Scope);
    }

    // A loudnessInfoSet states its album entries first; the CSV's column is the stream's (program's), and an EQ set's entry is not the plain one.
    [Fact]
    public void TheCsvColumnsTakeTheProgramsValueBeforeTheAlbums()
    {
        StatedLevel Loudness(int value, StatedScope? scope, int? eqSet = null) =>
            StatedLevel.Single(StatedQuantity.IntegratedLoudness, value, "LUFS", null, scope, "Program Loudness", "loudnessInfoSet", new Node("Field", offset: 0, length: 1), "d")
                with
            { Context = new LoudnessContext(0, 0, eqSet) };

        Assert.Equal(-1800, Summary(Loudness(-1400, StatedScope.Album), Loudness(-900, null, 5), Loudness(-1800, null)).IntegratedLoudness);
        Assert.Equal(-1400, Summary(Loudness(-1400, StatedScope.Album)).IntegratedLoudness);
        Assert.Null(Summary(Loudness(-900, null, 5)).IntegratedLoudness);
    }

    // The CSV's one reference column is true of both gains: an album gain stands beside a track gain only with the same carrier, kind and reference level.
    [Theory]
    [InlineData("Vorbis comment", "R128_ALBUM_GAIN", -2300, 100)]
    [InlineData("Vorbis comment", "REPLAYGAIN_ALBUM_GAIN", -2300, null)]
    [InlineData("APEv2", "R128_ALBUM_GAIN", -2300, null)]
    [InlineData("Vorbis comment", "R128_ALBUM_GAIN", -1800, null)]
    public void TheCsvAlbumGainStandsBesideTheTrackGainOnlyWhereTheyAgree(string carrier, string field, int reference, int? expected)
    {
        static StatedLevel Gain(int value, StatedScope scope, string field, string carrier, int reference) =>
            StatedLevel.Single(StatedQuantity.Gain, value, "dB", new LevelReference(reference, "LUFS"), scope, field, carrier, new Node("Field", offset: 0, length: 1), "d");

        StatedSummary summary = Summary(Gain(-482, StatedScope.Track, "R128_TRACK_GAIN", "Vorbis comment", -2300), Gain(100, StatedScope.Album, field, carrier, reference));

        Assert.Equal((-482, expected), (summary.TrackGain, summary.AlbumGain));
    }

    private static StatedSummary Summary(params StatedLevel[] levels) =>
        ReportSummary.From(new Report("x", new Node("File", offset: 0, length: 1), [], [new StreamInfo { Nodes = [], Codec = "Test", Kind = StreamKind.Audio, StatedLevels = levels }])).Stated!;

    [Fact]
    public void TheListStopsAtItsLimitAndCountsTheRest()
    {
        var node = new Node("Field", offset: 0, length: 1);
        var list = new StatedLevelList();
        for (int i = 0; i < StatedLevel.MaxPerStream + 3; i++)
        {
            list.Add(StatedLevel.Single(StatedQuantity.Gain, i, "dB", null, null, "Field", "Carrier", node, "Description"));
        }

        Assert.Equal(StatedLevel.MaxPerStream, list.Items.Count);
        Assert.Equal(3, list.Omitted);
    }

    [Fact]
    public void TheTextReportListsThemBeforeAnythingIsMeasured()
    {
        (_, string text, _) = Run("--hide", "frames,tags", Bext);

        Assert.Contains("Stated: what the file says about its gain and loudness, not checked here", text, StringComparison.Ordinal);
        Assert.Contains("Integrated Loudness: -23.00 LUFS (Integrated Loudness, bext)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Measured:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheJsonReportWritesExactHundredths()
    {
        (_, string json, _) = Run("--json", Lame);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement first = document.RootElement[0].GetProperty("streams")[0].GetProperty("statedLevels").EnumerateArray().First(e => e.GetProperty("quantity").GetString() == "gain");
        Assert.Equal("-6.00", first.GetProperty("value").GetRawText());
        Assert.Equal("track", first.GetProperty("scope").GetString());
    }

    [Fact]
    public void HideStatedLeavesThemOut()
    {
        (_, string text, _) = Run("--hide", "stated,frames", Lame);
        (_, string json, _) = Run("--json", "--hide", "stated", Lame);
        (_, string measurementsHidden, _) = Run("--json", "--hide", "measurements,tags", Lame);

        Assert.DoesNotContain("Stated:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("statedLevels", json, StringComparison.Ordinal);
        Assert.Contains("statedLevels", measurementsHidden, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCsvRowFillsTheStatedColumns()
    {
        (_, string csv, _) = Run("--csv", Lame);
        (int hiddenCode, string hidden, _) = Run("--csv", "--hide", "stated", Lame);
        (int refused, _, _) = Run("--csv", "--hide", "tags", Lame);

        string[] header = csv.Split('\n')[0].Split(',');
        string[] row = csv.Split('\n')[1].Split(',');
        int at = Array.IndexOf(header, "Stated Levels");
        // Fields before these may hold quoted commas; the columns from here on hold none, so the row is indexed from its end.
        string Value(string name) => row[^(header.Length - Array.IndexOf(header, name))];
        Assert.Equal("Sample Peak (dBFS)", header[at + 9]);
        Assert.Equal("-6.00", Value("Stated Track Gain (dB)"));
        Assert.Equal(string.Empty, Value("Stated Album Gain (dB)"));
        Assert.Equal(CommandLine.Success, hiddenCode);
        string[] emptied = hidden.Split('\n')[1].Split(',');
        Assert.All(emptied[^(header.Length - at)..^(header.Length - at - 9)], v => Assert.Equal(string.Empty, v));
        Assert.NotEqual(CommandLine.Success, refused);
    }
}
