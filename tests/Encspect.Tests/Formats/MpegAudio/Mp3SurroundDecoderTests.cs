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
    public void A_failed_element_CRC_withholds_the_rest_of_the_stream()
    {
        StreamMeasurements m = Measure("element-crc-changed");
        (_, VorbisStreams.RecordingSink sink) = Decode("element-crc-changed");

        Assert.Equal(sink.Samples, m.Samples + m.WithheldByReason[WithholdReason.ChecksumFailed]);
        Assert.True(m.WithheldByReason[WithholdReason.ChecksumFailed] > 0);
        Assert.True(m.Samples > 0);
    }

    // A stream that starts without its main data, as one cut out of a longer file: nothing of it is measured, since the smoothing misses the lost frames.
    [Fact]
    public void A_start_without_main_data_leaves_the_stream_out_of_the_measurements()
    {
        const int FrameBytes = 626;
        byte[] whole = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + "external-fhg-moving-voices.mp3"));

        Report report = Analyzer.CreateDefault().Analyze("cut.mp3", new MemoryStream(whole[(40 * FrameBytes)..]), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = new MeasureOptions { Include = MeasurementKinds.Levels } },
        });

        StreamMeasurements m = report.Streams[0].Measurements!;
        Assert.Equal(0, m.Samples);
        Assert.True(m.WithheldByReason[WithholdReason.MainDataUnavailable] > 0);
        Assert.True(m.WithheldByReason[WithholdReason.AfterGap] > 0);
    }

    // Named on its first frames, the stream stays MP3 Surround and 5.1 however long the plain stereo that follows is; a few frames of it after plain ones are not named.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_decision_on_the_first_frames_holds_for_the_report_and_the_decoder(bool surroundFirst)
    {
        byte[] surround = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/external-fhg-surround-cbr.mp3"))[..(12 * 626)];
        byte[] plain = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/external-lame-stereo-music.mp3"));
        byte[] tail = [.. Enumerable.Repeat(plain, 13_000 / 40).SelectMany(b => b)];
        byte[] file = surroundFirst ? [.. surround, .. tail] : [.. tail, .. surround];

        (Report report, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(file, "joined.mp3");

        int channels = surroundFirst ? 6 : 2;
        Assert.Equal(channels, report.Streams[0].Channels);
        Assert.All(sink.Blocks, b => Assert.Equal(channels, b.Channels.Length));
        Assert.Equal(surroundFirst, report.Findings.Any(f => f.Code == "mpeg-audio.mp3-surround"));
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    // The decoder's channels are fixed on the first 106 frames: elements that begin later leave the stream as its stereo downmix, and a finding says so.
    [Fact]
    public void Elements_that_begin_late_leave_the_stream_stereo()
    {
        byte[] file = [.. File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/external-lame-stereo-music.mp3")),
            .. File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + "external-mp3sx-lame-v2-xing.mp3"))];

        (Report report, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(file, "late.mp3");

        Assert.Equal(2, report.Streams[0].Channels);
        Assert.All(sink.Blocks, b => Assert.Equal(2, b.Channels.Length));
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-decoded-as-core" && f.Severity == Severity.Info);
        Assert.Contains("Only the stereo downmix is decoded here", Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround").Message);
    }
}
