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

    // A converter's file with a VBR header begins with frames whose main data are not there, and is trimmed as its LAME or VBRI tag says.
    [Theory]
    [InlineData("external-mp3sx-fhg-cbr128-gaps", 41472, 41472)]
    [InlineData("external-mp3sx-fhg-vbr-vbri", 40320, 37978)]
    [InlineData("external-mp3sx-lame-cbr192-info-gaps", 40320, 37978)]
    [InlineData("external-mp3sx-lame-v2-xing", 40320, 37978)]
    public void A_stream_with_an_element_in_every_frame_is_written_as_5_1(string name, int written, int measured)
    {
        (Report report, VorbisStreams.RecordingSink sink) = Decode(name);

        StreamInfo stream = report.Streams[0];
        Assert.Equal(6, stream.Channels);
        Assert.Equal(ChannelLayouts.FromWaveMask(0x3F, 6), stream.ChannelLayout);
        Assert.Equal(written, sink.Samples);
        Assert.All(sink.Blocks, b => Assert.Equal(6, b.Channels.Length));
        Assert.Equal(measured, Measure(name).Samples);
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
}
