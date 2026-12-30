using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

public class MpegLostSamplesTests
{
    // The junk before the first frame has no sample rate, so the time takes it from the first frame.
    [Fact]
    public void The_time_of_lost_samples_after_leading_junk_is_at_the_frames_sample_rate()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "leading-junk.mp3"));
        using var bytes = new MemoryStream(file[..(file.Length * 7 / 10)]);
        Report report = Analyzer.CreateDefault().Analyze("leading-junk.mp3", bytes);

        StreamInfo info = Assert.Single(report.Streams);
        Node lost = info.Nodes[0].Children.Single(n => n.Name == "Statistics").Children.Single(n => n.Name == "Lost Samples");
        Assert.Equal(44_100, info.SampleRate);
        Assert.StartsWith("1,152 (less than 0.1 s, ", lost.Value!.ToString(), StringComparison.Ordinal);
    }

    // An ASF file of one Layer III frame to a media object, whose frames have no bit reservoir (main_data_begin 0), so only the container shows that a frame is lost.
    // The frames of an MPEG-1 stream are held until the first 106 are read; a loss among them reaches the decoder as one after them does.
    [Theory]
    [InlineData(30)]
    [InlineData(70)]
    public void A_frame_the_container_lost_among_the_held_frames_withholds_the_audio_after_it(int lost)
    {
        byte[] mp3 = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "external-shine-music.mp3"));
        var frames = new List<byte[]?>();
        for (int at = 0; at < mp3.Length;)
        {
            // 128 kbps at 44.1 kHz: 417 bytes, one more where the padding bit is set. The last frame is cut.
            int length = 417 + ((mp3[at + 2] >> 1) & 1);
            frames.Add(mp3[at..Math.Min(at + length, mp3.Length)]);
            at += length;
        }

        frames[lost] = null;
        byte[] properties = AsfBuilder.StreamProperties(1, 0x55, 2, 44100, 16000, 1, 0, [1, 0, 2, 0, 0, 0, 0xA1, 1, 1, 0, 0x71, 5]);
        byte[] file = AsfBuilder.Padded(properties, 24 + 418, frames);

        using var bytes = new MemoryStream(file);
        Report report = Analyzer.CreateDefault().Analyze("lost.asf", bytes, new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } });

        Assert.Contains(report.Findings, f => f.Code == "asf.object-missing");
        StreamMeasurements measurements = Assert.Single(report.Streams).Measurements!;
        Assert.True(measurements.WithheldByReason[WithholdReason.AfterGap] > 0);
    }

    // Every frame of the file fails its CRC-16, so no block is measured; the frame whose header is destroyed is lost all the same.
    [Fact]
    public void A_frame_lost_where_every_written_sample_is_withheld_counts_as_lost()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "external-plugger-flags.mp3"));
        int at = 0;
        using (var intact = new MemoryStream(file))
        {
            Node audio = Analyzer.CreateDefault().Analyze("intact.mp3", intact).Root.Children.Single(n => n.Name == "MPEG Audio");
            at = (int)audio.Children.Where(n => n.Name == "Frame").ElementAt(10).Offset;
        }

        file.AsSpan(at, 4).Clear();
        using var bytes = new MemoryStream(file);
        Report report = Analyzer.CreateDefault().Analyze("lost.mp3", bytes, new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } });

        StreamInfo stream = Assert.Single(report.Streams);
        StreamMeasurements measurements = stream.Measurements!;
        Assert.Equal(0, measurements.Samples);
        Assert.True(measurements.LostSamples > 0);
        Assert.Equal(stream.Samples, measurements.Samples + measurements.WithheldSamples + measurements.LostSamples);
    }
}
