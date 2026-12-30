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
}
