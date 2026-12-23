using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding.Mp3Pro;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The pseudo-stereo's width after a restart (docs/design/mp3pro.md, "What is withheld"): the frames until it is within 1/1,024 of its target are reported, and left out of the measurements.
public class Mp3ProPseudoStereoTests
{
    [Fact]
    public void Only_a_restarted_width_settles()
    {
        var pseudo = new Mp3ProPseudoStereo(44100, 1152);
        var input = new double[1152];
        var left = new double[1152];
        var right = new double[1152];
        Assert.False(pseudo.Process(input, 3, left, right));
        pseudo.Reset();
        int frames = 0;
        while (pseudo.Process(input, 3, left, right))
        {
            frames++;
            Assert.True(frames < 40, "the width does not settle");
        }

        Assert.InRange(frames, 10, 25);
        Assert.False(pseudo.Process(input, 3, left, right));
    }

    [Fact]
    public void The_frames_after_a_gap_in_a_pseudo_stereo_stream_are_written_and_not_measured_until_the_width_settles()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3pro/external-musicmatch10-mp3pro-48k-cbr32.mp3"));
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(data));
        Node frame = probe.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ElementAt(20);
        Array.Clear(data, (int)frame.Offset, (int)frame.Length);
        var sink = new VorbisStreams.RecordingSink();
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = DecodeGoldenCounts.Measure, Output = _ => sink } };
        Report report = Analyzer.CreateDefault().Analyze("cut.mp3", new MemoryStream(data), options);

        StreamMeasurements m = report.Streams.Single().Measurements!;
        Assert.InRange(sink.Samples - m.Samples, 2304, 25 * 2304);
    }
}
