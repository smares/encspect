using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Opus;

public class OpusChannelModeTests
{
    // One CELT-only, fullband, 20 ms stereo frame (TOC 0xFC) that codes dual stereo without intensity stereo. The encoders tried (libopus through ffmpeg and opusenc) start every
    // stream with a mid/side or intensity stereo frame, so the packet is built: its bytes after the TOC are random ones picked for that coding.
    private static readonly byte[] LeftRightFrame =
    [
        0xFC, 0xE8, 0xD9, 0xE3, 0x2B, 0xC6, 0x44, 0xED, 0x34, 0xFC, 0xDB, 0x13, 0x80, 0x22, 0xFE, 0xF7, 0xC9, 0x81, 0x65, 0x2F, 0xCD, 0xF5, 0x03, 0xE7, 0x7D, 0xC2,
    ];

    [Fact]
    public void AStreamWhoseStereoFramesAreAllLeftRightReadsStereo()
    {
        var head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = 2;
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(12), 48000);
        var tags = new byte[16];
        "OpusTags"u8.CopyTo(tags);
        var builder = new OggBuilder()
            .Page(1, 0, 2, head)
            .Page(1, 0, 0, tags)
            .Page(1, 960, 4, LeftRightFrame);

        Report report = Analyzer.CreateDefault().Analyze("left-right.opus", new MemoryStream(builder.Bytes));

        StreamInfo stream = Assert.Single(report.Streams);
        Node statistics = Fixtures.Resolve(stream.Nodes[0], "Statistics").Single();
        Node coding = Assert.Single(statistics.Children, c => c.Name == "Stereo Coding");
        Assert.StartsWith("1 ", coding.Children.Single(c => c.Name == "Left/right stereo").Value?.ToString(), StringComparison.Ordinal);
        Assert.Equal("Stereo", stream.ChannelMode);
    }
}
