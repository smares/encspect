using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// What is restored and counted where the MP3 stream or the lossless data do not give everything (docs/design/mp3hd.md, "The length"): every sample written in the
// original's range is the one the whole file gives, and the rest is lost.
public class Mp3HdCutTests
{
    // The delay of the transforms, in samples at the start of the decoder's output.
    private const int Delay = 961;

    [Theory]
    [InlineData("external-mp3hd-st44-cbr128.mp3", 0)]
    [InlineData("external-mp3hd-st44-cbr128.mp3", 100)]
    [InlineData("external-mp3hd-chord-st48-vbr2.mp3", 0)]
    [InlineData("external-mp3hd-chord-st48-vbr2.mp3", 100)]
    public void A_cut_stream_writes_nothing_that_the_whole_file_does_not_give(string name, int into)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd", name));
        var whole = new Written();
        Report full = Analyze(file, whole);
        StreamInfo original = Assert.Single(full.Streams);
        List<Node> frames = [.. full.Root.Children.First(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame")];
        Assert.True(frames.Count > 10);
        int restored = 0;
        // A cut after the information frame alone leaves too little to be found as MPEG audio.
        for (int k = 2; k < frames.Count; k++)
        {
            var sink = new Written();
            Report report = Analyze(file[..(int)(frames[k].Offset + into)], sink);
            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
            StreamInfo info = Assert.Single(report.Streams);
            if (info.Codec != "mp3HD")
            {
                continue;
            }

            restored++;
            Assert.Equal(original.Samples, info.Samples);
            long there = 0;
            foreach ((long position, byte[] bytes) in sink.Samples)
            {
                if (position >= Delay && position < Delay + info.Samples)
                {
                    there++;
                    Assert.True(bytes.AsSpan().SequenceEqual(whole.Samples[position]), $"Cut at frame {k}: sample {position} differs.");
                }
            }

            Assert.True(info.LostSamples > 0 || there == info.Samples, $"Cut at frame {k}: {info.LostSamples} lost, {there} of {info.Samples} written.");
            Assert.True(there + info.LostSamples >= info.Samples, $"Cut at frame {k}: {info.LostSamples} lost, {there} of {info.Samples} written.");
        }

        Assert.True(restored > frames.Count / 2);
    }

    [Fact]
    public void A_cut_stream_states_its_lost_samples_under_its_own_statistics()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd", "external-mp3hd-chord-st48-vbr2.mp3"));
        Report report = Analyze(file[..32_000], new Written());

        StreamInfo info = Assert.Single(report.Streams);
        Node statistics = info.Nodes[0].Children.Single(n => n.Name == "Statistics");
        Node lost = statistics.Children.Single(n => n.Name == "Lost Samples");
        Assert.Equal(8353, info.LostSamples);
        Assert.Equal(info.LostSamples, lost.Value!.AsInteger());
        Assert.Equal("8,353 (0.1 s, 69.6 %)", lost.Value.ToString());
    }

    // All that was decoded before the cut is withheld, so the measurement holds no gap; the samples past the last MP3 frame are lost all the same.
    [Fact]
    public void The_measured_line_of_a_cut_stream_states_its_lost_samples()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd", "external-mp3hd-chord-st48-vbr2.mp3"));
        Report report = Analyzer.CreateDefault().Analyze("cut.mp3", new MemoryStream(file[..(file.Length * 9 / 10)]), new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } });

        StreamInfo info = Assert.Single(report.Streams);
        StreamMeasurements measured = info.Measurements!;
        Assert.Equal(0, measured.Gaps);
        Assert.Equal(info.LostSamples, measured.LostSamples);
        Assert.Contains("; 8,353 samples (0.1 s, 69.6 %) lost; ", MeasurementText.Lines(measured, isLossy: false)[0].Text);
    }

    [Fact]
    public void The_start_offset_is_taken_off_the_count()
    {
        // One frame of 1,152 samples and 100 samples.
        var builder = new Mp3HdBuilder { Flags2 = 0x0C, StartOffset = [0x00, 0x20, 0xC8] };

        Assert.Equal(44100 - 1252, Assert.Single(builder.Analyze().Streams).Samples);
    }

    [Fact]
    public void A_count_beyond_the_frames_is_reported_with_the_samples_they_give()
    {
        Report report = new Mp3HdBuilder { Samples = 45000 }.Analyze();

        long samples = Assert.Single(report.Streams).Samples;
        Assert.InRange(samples, 44100, 44999);
        Assert.Contains($"give only {Counts.Number(samples)}.", Assert.Single(report.Findings, f => f.Code == "mp3hd.size-mismatch").Message);
    }

    [Fact]
    public void Without_one_whole_lossless_frame_the_stream_is_the_MP3_stream()
    {
        // The data end inside the second granule of the first frame.
        Report report = new Mp3HdBuilder { FrameData = Mp3HdBuilder.FixtureFrames[..1500] }.Analyze();

        Assert.Equal("MPEG-1 Layer III", Assert.Single(report.Streams).Codec);
        Assert.Contains(report.Findings, f => f.Code == "mp3hd.frame-invalid");
    }

    [Fact]
    public void A_decoded_stream_is_of_variable_bitrate_and_its_ratio_leaves_out_the_frame_without_lossless_data()
    {
        Report report = new Mp3HdBuilder().Analyze();

        StreamInfo info = Assert.Single(report.Streams);
        Assert.True(info.IsVbr);
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.lossless-data");
        Series ratio = info.Series.Single(s => s.Name == "Compression Ratio");
        Assert.Equal(info.Series.Single(s => s.Name == "Bitrate").Values.Length - 1, ratio.Values.Length);
        Assert.True(ratio.Values.ToArray().Min() > 30);
    }

    private static Report Analyze(byte[] file, Written sink) =>
        Analyzer.CreateDefault().Analyze("cut.mp3", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare } });

    private sealed class Written : IPcmSink
    {
        private int _bits;

        public Dictionary<long, byte[]> Samples { get; } = [];

        public IPcmSink Declare(DecodedStream stream)
        {
            _bits = stream.Format.BitsPerSample;
            return this;
        }

        public void Write(PcmBlock block)
        {
            var buffer = new byte[CanonicalPcm.ByteCount(block, _bits)];
            CanonicalPcm.Write(block, _bits, buffer);
            int size = buffer.Length / Math.Max(1, block.Length);
            for (int i = 0; i < block.Length; i++)
            {
                Samples[block.Position + i] = buffer[(i * size)..((i + 1) * size)];
            }
        }

        public void End(long samples)
        {
        }
    }
}
