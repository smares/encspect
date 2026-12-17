using Encspect.Core;

namespace Encspect.Tests.Formats.MpegAudio;

// The mp3PRO decoder on the joined and damaged streams of docs/design/mp3pro.md, "What is withheld" and "Channels".
public class Mp3ProDecoderTests
{
    private const string Folder = "mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-";

    private static (Report Report, VorbisStreams.RecordingSink Sink) Decode(string name) =>
        VorbisStreams.Decode(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3")), name + ".mp3");

    [Fact]
    public void A_stereo_stream_that_turns_mono_keeps_two_channels_and_decodes_every_frame()
    {
        (Report report, VorbisStreams.RecordingSink sink) = Decode("mono-after-stereo");

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.NotEmpty(sink.Blocks);
        Assert.All(sink.Blocks, b => Assert.Equal(2, b.Channels.Length));
        Assert.Contains(sink.Blocks, b => b.Position >= 80 * 1152);
    }

    [Fact]
    public void A_failed_checksum_inside_an_after_gap_span_leaves_the_span_not_written()
    {
        (_, VorbisStreams.RecordingSink alone) = Decode("gap-span");
        (_, VorbisStreams.RecordingSink withCrc) = Decode("crc-in-gap-span");

        Assert.True(alone.Samples < 79 * 1152, "the lost frame and its span are not written");
        Assert.Equal(alone.Samples, withCrc.Samples);
        Assert.DoesNotContain(withCrc.Blocks, b => b.Position <= 41 * 1152 && b.Position + b.Channels[0].Length > 41 * 1152);
    }
}
