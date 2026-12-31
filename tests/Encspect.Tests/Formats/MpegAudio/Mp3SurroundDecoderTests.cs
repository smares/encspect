using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// What the MP3 Surround decoder writes and withholds (docs/design/mp3-surround.md, "Steps"). The expected values are the generators' settings and the design's figures.
public class Mp3SurroundDecoderTests
{
    private const string Folder = "mpeg-audio/mp3-surround/";
    private const int Frame = 1152;

    private static (Report Report, VorbisStreams.RecordingSink Sink) Decode(string name) =>
        VorbisStreams.Decode(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3")), name + ".mp3");

    private static StreamMeasurements Measure(string name)
    {
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3"));
        Report report = Analyzer.CreateDefault().Analyze(name + ".mp3", file, new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = new MeasureOptions { Include = MeasurementKinds.Levels }, Output = _ => new VorbisStreams.RecordingSink() },
        });
        return report.Streams[0].Measurements!;
    }

    // A converter's file with a header frame has a first audio frame whose main data begin in that frame, which the decoder keeps for the bit reservoir.
    [Theory]
    [InlineData("external-mp3sx-lame-cbr128-levels", 64512)]
    [InlineData("external-mp3sx-fhg-cbr128-gaps", 41472)]
    [InlineData("external-mp3sx-fhg-vbr-vbri", 42624)]
    [InlineData("external-mp3sx-lame-cbr192-info-gaps", 42624)]
    [InlineData("external-mp3sx-lame-v2-xing", 42624)]
    public void A_stream_with_an_element_in_every_frame_is_written_as_5_1(string name, int written)
    {
        (Report report, VorbisStreams.RecordingSink sink) = Decode(name);

        StreamInfo stream = report.Streams[0];
        Assert.Equal(6, stream.Channels);
        Assert.Equal(ChannelLayouts.FromWaveMask(0x3F, 6), stream.ChannelLayout);
        Assert.Equal(written, sink.Samples);
        Assert.All(sink.Blocks, b => Assert.Equal(6, b.Channels.Length));
        Assert.Equal(written, Measure(name).Samples);
    }

    // The levels of the converter's elements leave the center and the back channels with a part of the downmix.
    [Fact]
    public void Every_channel_of_the_6_holds_a_signal()
    {
        (_, VorbisStreams.RecordingSink sink) = Decode("external-mp3sx-lame-v2-xing");

        for (int c = 0; c < 6; c++)
        {
            Assert.Contains(sink.Blocks.SelectMany(b => b.Channels[c]), v => Math.Abs(v) > 1e-4f);
        }
    }

    // Every frame after a failed element CRC-12 is written and left out of the measurements.
    [Fact]
    public void A_failed_element_CRC_leaves_out_what_depends_on_it()
    {
        StreamMeasurements m = Measure("element-crc-changed");
        (_, VorbisStreams.RecordingSink sink) = Decode("element-crc-changed");

        Assert.Equal(sink.Samples, m.Samples + m.WithheldByReason[WithholdReason.ChecksumFailed]);
        Assert.True(m.WithheldByReason[WithholdReason.ChecksumFailed] > 0);
        Assert.True(m.Samples > 0);
    }

    // A stream that starts without its main data, as one cut out of a longer file: it is measured only once nothing can differ
    // from the whole file's decode.
    [Fact]
    public void A_start_without_main_data_is_left_out_until_the_bounds_agree()
    {
        const int FrameBytes = 626;
        byte[] whole = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + "external-fhg-moving-voices.mp3"));

        Report report = Analyzer.CreateDefault().Analyze("cut.mp3", new MemoryStream(whole[(40 * FrameBytes)..]), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = new MeasureOptions { Include = MeasurementKinds.Levels } },
        });

        StreamMeasurements m = report.Streams[0].Measurements!;
        Assert.True(m.Samples > 0);
        Assert.True(m.WithheldByReason[WithholdReason.MainDataUnavailable] > 0);
        Assert.True(m.WithheldByReason[WithholdReason.AfterGap] > 0);
    }

    // Named on its first frames, the stream stays MP3 Surround and 5.1 however long the plain stereo that follows is; a few frames of it after plain ones are not named.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_decision_on_the_first_frames_holds_for_the_report_and_the_decoder(bool surroundFirst)
    {
        byte[] surround = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/layer3/external-fhg-surround-cbr.mp3"))[..(8 * 626)];
        byte[] plain = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/layer3/external-lame-stereo-music.mp3"));

        // 35 times 231 frames: the 8 elements are fewer than one in 1,000 of all frames.
        byte[] tail = [.. Enumerable.Repeat(plain, 35).SelectMany(b => b)];
        byte[] file = surroundFirst ? [.. surround, .. tail] : [.. tail, .. surround];
        var sink = new ChannelSink();

        Report report = Analyzer.CreateDefault().Analyze("joined.mp3", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        int channels = surroundFirst ? 6 : 2;
        Assert.Equal(channels, report.Streams[0].Channels);
        Assert.Equal([channels], sink.Channels);
        Assert.Equal(surroundFirst, report.Findings.Any(f => f.Code == "mpeg-audio.mp3-surround"));
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    // The element of the converter's Info frame switches channels off, which the decoder applies before the first audio frame; a Xing frame's element is dropped with it,
    // and then the activity starts to fade two sets later: the back channels differ in the first frames (the review's files, up to 69 LSB in frames 2 to 7), and nothing
    // differs after the fade.
    [Fact]
    public void The_element_of_an_Info_frame_is_applied()
    {
        byte[] info = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + "external-mp3sx-lame-cbr128-levels.mp3"));
        byte[] xing = [.. info];
        "Xing"u8.CopyTo(xing.AsSpan(info.AsSpan().IndexOf("Info"u8)));

        float[][] applied = Back(info);
        float[][] dropped = Back(xing);

        Assert.Equal(applied[0].Length, dropped[0].Length);
        double Largest(int from, int to) => Enumerable.Range(0, 2).Max(c => Enumerable.Range(from, to - from).Max(n => Math.Abs(applied[c][n] - dropped[c][n]))) * 32768.0;
        Assert.True(Largest(0, 8 * Frame) > 10, $"{Largest(0, 8 * Frame)}");
        Assert.True(Largest(30 * Frame, applied[0].Length) < 1, $"{Largest(30 * Frame, applied[0].Length)}");

        static float[][] Back(byte[] file)
        {
            (_, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(file, "header.mp3");
            return [.. Enumerable.Range(4, 2).Select(c => sink.Blocks.SelectMany(b => b.Channels[c]).ToArray())];
        }
    }

    private sealed class ChannelSink : IPcmSink
    {
        public HashSet<int> Channels { get; } = [];

        public void Write(PcmBlock block) => Channels.Add(block.Channels);

        public void End(long samples)
        {
        }
    }

    // The decoder's channels are fixed on the first 106 frames: elements that begin later leave the stream as its stereo downmix, and a finding says so.
    [Fact]
    public void Elements_that_begin_late_leave_the_stream_stereo()
    {
        byte[] file = [.. File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/layer3/external-lame-stereo-music.mp3")),
            .. File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + "external-mp3sx-lame-v2-xing.mp3"))];

        (Report report, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(file, "late.mp3");

        Assert.Equal(2, report.Streams[0].Channels);
        Assert.All(sink.Blocks, b => Assert.Equal(2, b.Channels.Length));
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-decoded-as-core" && f.Severity == Severity.Info);
        Assert.Contains("Only the stereo downmix is decoded here", Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround").Message);
    }
}
