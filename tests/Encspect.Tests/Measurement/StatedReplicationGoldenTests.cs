using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Measurement;

// The measured start of the replicated band beside the stated one (decision S32 of docs/design/spectral-analysis.md), in a golden of one file of each mechanism:
// HE-AAC's and mp3PRO's SBR crossover and E-AC-3's spectral extension crossover.
public class StatedReplicationGoldenTests
{
    [Theory]
    [InlineData("aac/sample-kit/external-winamp-fhgaac-he-cbr64-adts.aac")]
    [InlineData("mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3")]
    [InlineData("ac3/eac3-signal-spx-long.eac3")]
    public void TheMeasurementsHoldTheStatedStart(string name)
    {
        string file = Path.Combine(Fixtures.FixtureDirectory, name);
        using FileStream stream = File.OpenRead(file);
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(file), stream, new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } });

        Assert.NotNull(report.Streams[0].Measurements!.Spectrum!.ReplicatedBands!.Stated);
        string actual = MeasurementFixtureTests.Golden(report, Path.GetFileNameWithoutExtension(name));
        string path = Path.ChangeExtension(file, ".measure.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }
}
