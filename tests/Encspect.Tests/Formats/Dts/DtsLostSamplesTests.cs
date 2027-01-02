using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Dts;

// The report's lost samples are the positions the measurements skip as lost, and the same whether or not the stream is decoded: over every DTS fixture, so that a way of losing
// a frame that the parser does not count shows.
public class DtsLostSamplesTests
{
    [Fact]
    public void TheReportCountsWhatTheMeasurementsLose()
    {
        var analyzer = Analyzer.CreateDefault();
        var differences = new List<string>();
        int compared = 0;
        string folder = Path.Combine(Fixtures.FixtureDirectory, "dts");
        foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p) is ".dts" or ".dtshd" or ".cpt" or ".wav").Order(StringComparer.Ordinal))
        {
            using FileStream stream = File.OpenRead(path);
            var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
            IReadOnlyList<StreamInfo> streams = analyzer.Analyze(Path.GetFileName(path), stream, options).Streams;
            stream.Position = 0;
            long[] undecoded = [.. analyzer.Analyze(Path.GetFileName(path), stream).Streams.Select(s => s.LostSamples)];
            if (!undecoded.SequenceEqual(streams.Select(s => s.LostSamples)))
            {
                differences.Add($"{Path.GetRelativePath(folder, path)}: {string.Join(", ", undecoded)} without decoding, {string.Join(", ", streams.Select(s => s.LostSamples))} with it");
            }

            foreach ((StreamInfo info, int index) in streams.Select((s, i) => (s, i)))
            {
                // A stream without a gap in what was measured has its lost units decoded all the same (a header that runs past its data over a whole core).
                if (info.Measurements is not { Gaps: > 0 } m)
                {
                    continue;
                }

                compared++;
                if (m.LostSamples != info.LostSamples)
                {
                    differences.Add($"{Path.GetRelativePath(folder, path)} {index}: {info.LostSamples} in the report, {m.LostSamples} measured");
                }
            }
        }

        Assert.True(compared > 20, $"Only {compared} streams with lost samples.");
        Assert.True(differences.Count == 0, string.Join("\n", differences));
    }
}
