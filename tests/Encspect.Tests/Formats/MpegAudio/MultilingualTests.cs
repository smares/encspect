using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The multilingual channels of the MPEG-2 multichannel extension (docs/formats/mpeg-audio.md, "Multilingual channels") where the frames or the files are damaged or
// incomplete. The fixtures' own reports are in ExtensionBitstreamTests.
public class MultilingualTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "extension", name));

    private static Report Analyze(byte[] main, byte[]? extension = null, VorbisStreams.RecordingSink? sink = null) =>
        Analyzer.CreateDefault().Analyze("test.mp2", new MemoryStream(main), new AnalysisOptions
        {
            Companions = extension is null ? CompanionSource.None : CompanionSource.From(_ => new MemoryStream(extension)),
            Decoding = new DecodeOptions { Output = stream => stream.CodecId == "mpeg-multilingual" ? sink : null },
        });

    private static StreamInfo MultilingualStream(Report report) => report.Streams.Single(s => s.Codec == "MPEG-2 multilingual Layer II");

    // Without the extension bitstream the data that continue in it are absent, not too long: the extension's own finding says so.
    [Fact]
    public void FramesWhoseExtensionIsMissingAreLostWithoutBeingCalledTooLong()
    {
        Report report = Analyze(Fixture("philips-ml-7.mp2"));

        StreamInfo stream = MultilingualStream(report);
        Assert.Equal(stream.Samples, stream.LostSamples);
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.extension-missing");
        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.multilingual-too-long");
    }

    [Fact]
    public void AStreamWhoseEveryFrameWasLostSaysSo()
    {
        Report report = Analyzer.CreateDefault().Analyze("test.mp2", new MemoryStream(Fixture("philips-ml-7.mp2")),
            new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } });

        StreamInfo stream = MultilingualStream(report);
        StreamMeasurements measurements = stream.Measurements!;
        Assert.Equal(MeasurementStatus.NotPossible, measurements.Status);
        Assert.Equal("every frame's data were lost", measurements.Reason);
        Assert.Equal((stream.Samples, 7), (measurements.LostSamples, measurements.Channels));
    }
}
