using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding;

namespace Encspect.Tests.Formats.MpegAudio;

// The per-byte allowance must cover the cheapest legitimate Layer III frames at the charge a frame makes (docs/design/lossy-decoders.md, "Per-byte allowance"): the lowest
// bitrate at the highest sample rate of a version, MPEG-2 at 8 kbps and 24 kHz, whose frames of 576 samples are 24 bytes long.
public sealed class MpegAllowanceTests
{
    [Theory]
    [InlineData(2, false, 24)]
    [InlineData(2, true, 24)]
    [InlineData(1, false, 24)]
    [InlineData(2, false, 26)]
    public void TheAllowanceCoversTheCheapestLayer3Frames(int channels, bool deEmphasis, int frameBytes)
    {
        long perSample = DecodeWork.ForSample(4) + FrameDecoder.Layer3StageUnits + (deEmphasis ? DeEmphasis.UnitsPerSample : 0);
        long units = (perSample * 576 * channels) + FrameDecoder.Layer3FrameUnits;

        Assert.True(units <= new MpegDecoder().WorkPerInputByte * frameBytes, $"{units / (double)frameBytes:F0} units a byte against {new MpegDecoder().WorkPerInputByte}");
    }
}
