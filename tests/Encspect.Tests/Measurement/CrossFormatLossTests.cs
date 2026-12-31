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

    [Fact]
    public void TrueHdUnitsLostBeforeTheFirstReadableOneAreMeasuredAsLost()
    {
        const string name = "fuzz/truehd-lossless-checks-of-a-stream-whose-first-unit-is-not-readable.bin";
        StreamInfo stream = Measure(Fixture(name), name).Streams.Single();

        Assert.Equal((120L, 120L), (stream.LostSamples, stream.Measurements!.LostSamples));
    }

    [Fact]
    public void AStreamWhoseFramesAreAllRefusedSaysSoAndNotThatTheMeasuringStopped()
    {
        const string name = "tta/built-seek-table-past-end.tta";
        StreamInfo stream = Measure(Fixture(name), name).Streams.Single();
        StreamMeasurements m = stream.Measurements!;

        Assert.Equal((MeasurementStatus.NotPossible, "every frame's data were lost"), (m.Status, m.Reason));
        Assert.Equal((46080L, 46080L), (stream.LostSamples, m.LostSamples));
    }

    // A wrong CRC-32 of the Tracks puts the Audio element's figures in doubt, which nothing else checks for native PCM.
    [Fact]
    public void NativePcmUnderAFailingCrcOverTracksIsWithheld()
    {
        string path = Directory.GetFiles(Path.Combine(Fixtures.FixtureDirectory, "matroska"), "external-ffmpeg-pcm-*.mka").Order(StringComparer.Ordinal).First();
        byte[] file = File.ReadAllBytes(path);
        int tracks = file.AsSpan().LastIndexOf<byte>([0x16, 0x54, 0xAE, 0x6B]);
        int crc = tracks + file.AsSpan(tracks).IndexOf<byte>([0xBF, 0x84]);
        file[crc + 2] ^= 1;
        Report report = Measure(file, "damaged.mka");

        StreamMeasurements m = report.Streams.Single().Measurements!;
        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(0, m.Samples);
        Assert.True(m.WithheldByReason[WithholdReason.ChecksumFailed] > 0);
    }

    // The same for a CRC-32 inside the Audio element, which covers only what follows it there. It takes the place of the sampling frequency, and the Tracks' own CRC-32 is made void.
    [Fact]
    public void NativePcmUnderAFailingCrcInsideTheAudioElementIsWithheld()
    {
        string path = Directory.GetFiles(Path.Combine(Fixtures.FixtureDirectory, "matroska"), "external-ffmpeg-pcm-*.mka").Order(StringComparer.Ordinal).First();
        byte[] file = File.ReadAllBytes(path);
        int tracks = file.AsSpan().LastIndexOf<byte>([0x16, 0x54, 0xAE, 0x6B]);
        file[tracks + file.AsSpan(tracks).IndexOf<byte>([0xBF, 0x84])] = 0xEC;
        int channels = tracks + file.AsSpan(tracks).IndexOf<byte>([0x9F, 0x81]);
        int rate = tracks + file.AsSpan(tracks).IndexOf<byte>([0xB5, 0x88]);
        Assert.Equal(channels + 3, rate);
        byte[] count = file[channels..rate];
        new byte[] { 0xBF, 0x84, 1, 2, 3, 4, 0xEC, 0x82, 0, 0 }.CopyTo(file, channels);
        count.CopyTo(file, channels + 10);
        Report report = Measure(file, "damaged.mka");

        StreamMeasurements m = report.Streams.Single().Measurements!;
        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(0, m.Samples);
        Assert.True(m.WithheldByReason[WithholdReason.ChecksumFailed] > 0);
    }

    [Fact]
    public void AHugeSamplingFrequencyIsNotPrintedInHundredsOfDigits()
    {
        string path = Directory.GetFiles(Path.Combine(Fixtures.FixtureDirectory, "matroska"), "external-ffmpeg-pcm-*.mka").Order(StringComparer.Ordinal).First();
        byte[] file = File.ReadAllBytes(path);
        int rate = file.AsSpan().IndexOf<byte>([0xB5, 0x88]);
        System.Buffers.Binary.BinaryPrimitives.WriteDoubleBigEndian(file.AsSpan(rate + 2), -1e200);
        Report report = Measure(file, "rate.mka");

        Assert.Contains(report.Findings, f => f.Message.Contains("-1E+200 Hz", StringComparison.Ordinal));
        Assert.All(report.Findings, f => Assert.True(f.Message.Length < 500));
    }
}
