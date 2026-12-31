using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Measurement;

// What the measurements say of lost, trimmed and undecoded samples at the edges of a stream (docs/design/samples-definition.md), one case per format that once said otherwise.
public class CrossFormatLossTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));

    private static Report Measure(byte[] file, string name)
    {
        using var stream = new MemoryStream(file);
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        return Analyzer.CreateDefault().Analyze(name, stream, options);
    }

    [Fact]
    public void StandardWmaFramesLostAtTheEndAreLostAndNotTrimmed()
    {
        const string name = "asf/derived-windows-wma92-stereo-44k-128-object-cut.asf";
        StreamInfo stream = Measure(Fixture(name), name).Streams.Single();

        StreamMeasurements m = stream.Measurements!;
        Assert.Equal((4096L, 4096L, 4096L), (stream.LostSamples, m.LostSamples, m.TrimmedSamples));
        Assert.Equal(stream.Samples, m.Samples + m.LostSamples);
    }

    // The file without its last data packet: the last frame is lost, and its end trim (576 samples) is read from what is left of it.
    [Fact]
    public void ALostLastLosslessFrameLosesOnlyWhatLiesBeforeItsEndTrim()
    {
        const string name = "asf/external-windows-wma92lossless-5.1-48k-24.wma";
        byte[] file = Fixture(name);
        int data = file.AsSpan().IndexOf(new Guid("75B22636-668E-11CF-A6D9-00AA0062CE6C").ToByteArray());
        long size = BitConverter.ToInt64(file, data + 16);
        long packets = BitConverter.ToInt64(file, data + 40);
        int packet = (int)((size - 50) / packets);
        StreamInfo stream = Measure(file[..(data + (int)size - packet)], name).Streams.Single();

        StreamMeasurements m = stream.Measurements!;
        Assert.Equal((24000L, 2048L, 576L), (stream.Samples, stream.LostSamples, m.TrimmedSamples));
        Assert.Equal(stream.Samples, m.Samples + m.LostSamples);
    }
}
