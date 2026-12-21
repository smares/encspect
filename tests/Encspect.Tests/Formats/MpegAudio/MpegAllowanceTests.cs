using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Host;
using Encspect.Tests.Decoding;

namespace Encspect.Tests.Formats.MpegAudio;

// The per-byte allowance must cover the cheapest legitimate Layer III frames at what the decoder really charges (docs/design/lossy-decoders.md, "Per-byte allowance"): the lowest
// bitrate at the highest sample rate of a version, MPEG-2 at 8 kbps and 24 kHz, whose frames of 576 samples are 24 bytes long (25 padded). The frames are built with a zero side
// information and no main data, which the decoder charges as any other.
public sealed class MpegAllowanceTests
{
    private const int Frames = 40;

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void TheAllowanceCoversTheCheapestLayer3Frames(bool mono, bool deEmphasis, bool padded)
    {
        int frameBytes = padded ? 25 : 24;
        byte[] frame = new byte[frameBytes];
        frame[0] = 0xFF;
        frame[1] = 0xF3; // MPEG-2, Layer III, no CRC
        frame[2] = (byte)(0x14 | (padded ? 0x02 : 0)); // 8 kbps, 24 kHz
        frame[3] = (byte)((mono ? 0xC0 : 0x00) | (deEmphasis ? 0x01 : 0x00));

        var file = new MemoryStream();
        for (int i = 0; i < Frames; i++)
        {
            file.Write(frame);
        }

        var counting = new CountingDecoder(new MpegDecoder());
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
        Report report = analyzer.Analyze("cheapest.mp3", new MemoryStream(file.ToArray()), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new DecoderWorkTests.NullSink() } });

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.limit");
        double perFrame = counting.Units / (double)Frames;
        Assert.True(perFrame >= FrameDecoder.Layer3FrameUnits, $"{perFrame:F0} units a frame: the frames were not decoded");
        Assert.True(counting.Units <= (long)Frames * frameBytes * counting.WorkPerInputByte, $"{perFrame / frameBytes:F0} units a byte against {counting.WorkPerInputByte}");
    }
}
