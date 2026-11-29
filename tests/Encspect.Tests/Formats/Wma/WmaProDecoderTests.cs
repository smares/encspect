using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The decoder of Windows Media Audio Professional (docs/design/wma-pro-decoding.md): the positions of what it writes (Microsoft's output rule), the channels of a multichannel
// stream, and what damage takes with it. The samples against FFmpeg's and Microsoft's are the cross-check's (crosscheck_wma_pcm.py), their hashes the goldens'.
public class WmaProDecoderTests
{
    private sealed class RunSink : IPcmSink
    {
        public List<(long First, int Length)> Runs { get; } = [];

        public long Samples => Runs.Sum(r => (long)r.Length);

        public void Write(PcmBlock block)
        {
            if (Runs.Count > 0 && Runs[^1].First + Runs[^1].Length == block.Position)
            {
                Runs[^1] = (Runs[^1].First, Runs[^1].Length + block.Length);
            }
            else
            {
                Runs.Add((block.Position, block.Length));
            }
        }

        public void End(long samples)
        {
        }
    }

    private static (Report Report, RunSink Sink) Decode(byte[] data, MeasureOptions? measure = null)
    {
        var sink = new RunSink();
        using var file = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("probe.wma", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink, Measure = measure } });
        return (report, sink);
    }

    private static (Report Report, RunSink Sink) Decode(string name, MeasureOptions? measure = null) => Decode(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name)), measure);

    // The start trim of the files is a frame, so the output starts at the second frame's position and ends with the last overlap's complete part: the stream's samples.
    [Theory]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-44k-128.wma", 2048L, 132_300, 2)]
    [InlineData("asf/external-windows-wma10pro-cbr-5.1-48k-384.wma", 2048L, 144_000, 6)]
    [InlineData("asf/derived-windows-wma10pro-stereo-44k-128-no-length-prefix.asf", 2048L, 132_300, 2)]
    public void TheOutputIsTheSamplesOfMicrosoftsRule(string name, long first, long samples, int channels)
    {
        (Report report, RunSink sink) = Decode(name);
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal([(first, (int)samples)], sink.Runs.Select(r => (r.First, r.Length)));
        Assert.Equal(samples, stream.Samples);
        Assert.Equal(channels, stream.Channels);
        Assert.Equal(DecodeStatus.Decoded, stream.Verification!.Decoding);
        Assert.Equal(samples, stream.Verification.DecodedSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    [Fact]
    public void TheMeasurementsCoverTheStreamsSamples()
    {
        (Report report, _) = Decode("asf/external-windows-wma10pro-cbr-stereo-44k-128.wma", new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal(stream.Samples, stream.Measurements!.Samples);
        Assert.Equal(0, stream.Measurements.WithheldSamples);
    }

    // Damage anywhere in the data never throws; a frame that fails is a gap, and the frame after it withholds the overlap it shapes.
    [Theory]
    [InlineData(3_000)]
    [InlineData(20_000)]
    [InlineData(47_000)]
    public void DamagedDataIsAGapAndNeverAnException(int at)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf/external-windows-wma10pro-cbr-stereo-44k-128.wma"));
        var random = new Random(at);
        for (int i = 0; i < 700; i++)
        {
            data[at + i] = (byte)random.Next(256);
        }

        (Report report, RunSink sink) = Decode(data, new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.True(stream.Verification!.DecodedSamples <= stream.Samples + stream.LostSamples);
        Assert.Equal(stream.Verification.DecodedSamples, sink.Samples);
        if (stream.LostSamples > 0)
        {
            Assert.True(sink.Runs.Count > 1 || stream.Measurements!.WithheldSamples > 0);
        }
    }

    // A stream cut inside its last media object keeps Microsoft's rule: the frames the object declares are lost, and the part of the last overlap that no subframe changes is still written.
    [Theory]
    [InlineData(1_000, 117_504)]
    [InlineData(20_000, 70_528)]
    public void ACutStreamKeepsTheTailOfItsLastFrame(int cut, long samples)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf/external-windows-wma10pro-cbr-stereo-44k-128.wma"));
        (Report report, RunSink sink) = Decode(data[..^cut]);
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal(samples, stream.Samples);
        Assert.Equal(samples, sink.Samples);
        Assert.Equal(samples, stream.Verification!.DecodedSamples);
    }

    // The first frame after a gap withholds the positions its overlap with the lost frame shapes, F/2 + L/2 of them with L the longest first subframe: between 1,088 and 2,048 here.
    [Fact]
    public void TheFrameAfterAGapWithholdsItsOverlap()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf/external-windows-wma10pro-cbr-stereo-44k-128.wma"));
        var random = new Random(20_000);
        for (int i = 0; i < 700; i++)
        {
            data[20_000 + i] = (byte)random.Next(256);
        }

        (Report report, RunSink sink) = Decode(data, new MeasureOptions());
        StreamMeasurements measurements = Assert.Single(report.Streams).Measurements!;
        int gaps = sink.Runs.Count - 1;

        Assert.True(gaps >= 1);
        Assert.Equal(measurements.WithheldSamples, measurements.WithheldByReason.AfterGap);
        Assert.InRange(measurements.WithheldSamples, 1_088L * gaps, 2_048L * gaps);
    }
}
