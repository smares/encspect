using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding.Mp3Pro;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The pseudo-stereo's width after a restart (docs/design/mp3pro.md, "What is withheld"): the frames until it is within 1/16,384 of any width a kept state could have are reported, and left out of the measurements.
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
            Assert.True(frames < 60, "the width does not settle");
        }

        Assert.InRange(frames, 10, 25);
        Assert.False(pseudo.Process(input, 3, left, right));
    }

    // The narrower targets are reached from the widest width slowly (about 30 seconds for index 1, whose target is 0), and at once from 0: only the two ends agreeing tells.
    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 1100, 1180)]
    [InlineData(2, 980, 1060)]
    [InlineData(3, 20, 35)]
    public void The_span_after_a_restart_lasts_until_both_ends_agree(int width, int fewest, int most)
    {
        var pseudo = new Mp3ProPseudoStereo(44100, 1152);
        var input = new double[1152];
        var left = new double[1152];
        var right = new double[1152];
        pseudo.Reset();
        int frames = 0;
        while (pseudo.Process(input, width, left, right))
        {
            frames++;
            Assert.True(frames < 3000, "the width does not settle");
        }

        Assert.InRange(frames, fewest, most);
    }

    // A frame whose element the decoder could not use has width 0 only for want of it: it ends nothing.
    [Fact]
    public void A_frame_whose_width_is_not_stated_does_not_end_the_span()
    {
        var pseudo = new Mp3ProPseudoStereo(44100, 1152);
        var input = new double[1152];
        var left = new double[1152];
        var right = new double[1152];
        pseudo.Reset();
        for (int i = 0; i < 40; i++)
        {
            Assert.True(pseudo.Process(input, 0, left, right, isStated: false));
        }

        Assert.True(pseudo.Process(input, 3, left, right));
        Assert.True(pseudo.Process(input, 3, left, right));
    }

    // A frame lost to a level out of range, or read from a unit that failed its checksum, may have had another width in an undamaged decode, so the settling starts from it; a frame that is off in the
    // stream itself starts none.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_damaged_frame_starts_the_settling(bool isStated, bool isDamaged)
    {
        var pseudo = new Mp3ProPseudoStereo(44100, 1152);
        var input = new double[1152];
        var left = new double[1152];
        var right = new double[1152];
        for (int i = 0; i < 40; i++)
        {
            Assert.False(pseudo.Process(input, 3, left, right));
        }

        Assert.False(pseudo.Process(input, 0, left, right, isStated: false));
        for (int i = 0; i < 40; i++)
        {
            pseudo.Process(input, 3, left, right);
        }

        Assert.True(pseudo.Process(input, isStated ? 3 : 0, left, right, isStated, isDamaged));
        Assert.True(pseudo.Process(input, 3, left, right));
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
        Assert.InRange(sink.Samples - m.Samples, 2304, 30 * 2304);
    }
}
