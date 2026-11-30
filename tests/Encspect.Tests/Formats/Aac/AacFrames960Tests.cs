using Encspect.Core;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// Frames of 960 samples (frameLengthFlag 1, docs/design/lossy-decoders.md, "As built: AAC frames of 960 samples"): the windows and the sample counts of the hand-built files (their output is
// held to libxaac's and FFmpeg's by crosscheck_aac_pcm.py, and the ISO/IEC 14496-26 al960_sbr streams to libxaac's by hand, docs/development.md).
public class AacFrames960Tests
{
    // The rising halves of the windows of 1,920 and 240 samples pair up to one (the power complementary property that lets the overlapped halves reconstruct), for both shapes.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TheWindowsOf960And120LinesAreComplementary(int shape)
    {
        foreach ((float[] rise, int length) in new[] { (Tables.LongRise960[shape], 960), (Tables.ShortRise120[shape], 120) })
        {
            Assert.Equal(length, rise.Length);
            for (int i = 0; i < length; i++)
            {
                Assert.Equal(1.0, (rise[i] * rise[i]) + (rise[length - 1 - i] * rise[length - 1 - i]), 1e-5);
            }
        }
    }

    private sealed class FormatSink : IPcmSink
    {
        public PcmFormat? Format { get; private set; }

        public long Samples { get; private set; }

        public void Open(PcmFormat format) => Format = format;

        public void Write(PcmBlock block) => Samples += block.Length;

        public void End(long samples)
        {
        }
    }

    private static (Report Report, FormatSink Sink) Decode(string name)
    {
        var sink = new FormatSink();
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = stream => { sink.Open(stream.Format); return sink; } } };
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "mp4", name));
        return (Analyzer.CreateDefault().Analyze(name, stream, options), sink);
    }

    // The files' blocks are 960 samples a channel long at the core's rate, 1,920 at the output rate of SBR; a mono core with SBR comes out in two channels (the decoder's rule for a single channel
    // element with SBR, as with parametric stereo).
    [Theory]
    [InlineData("lc-960-windows.m4a", 44100, 1, 12 * 960)]
    [InlineData("lc-960-pair.m4a", 48000, 2, 12 * 960)]
    [InlineData("ltp-960.m4a", 22050, 1, 14 * 960)]
    [InlineData("er-lc-960-plain.m4a", 32000, 1, 12 * 960)]
    [InlineData("er-ltp-960-pair-all-tools.m4a", 48000, 2, 10 * 960)]
    [InlineData("sbr-960-stereo.m4a", 44100, 2, 12 * 1920)]
    [InlineData("ps-960.m4a", 44100, 2, 12 * 1920)]
    [InlineData("sbr-960-crossover.m4a", 44100, 2, 16 * 1920)]
    public void ABlockOf960SamplesDecodesToItsLength(string name, int rate, int channels, int samples)
    {
        (Report report, FormatSink sink) = Decode(name);

        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
        Assert.NotNull(sink.Format);
        Assert.Equal(rate, sink.Format!.SampleRate);
        Assert.Equal(channels, sink.Format.Channels);
        Assert.Equal(samples, sink.Samples);
    }

    // AAC Main's predictor limit is given for 1,024 lines: its blocks of 960 are read and not decoded, and the session says why.
    [Fact]
    public void AacMainWith960SamplesIsReadAndNotDecoded()
    {
        (Report report, FormatSink sink) = Decode("main-960.m4a");

        Assert.Equal(0, sink.Samples);
        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal("AAC Main", stream.Codec);
        Assert.Equal(DecodeStatus.NotPossible, stream.Verification!.Decoding);
        Assert.Contains(report.Findings, f => f.Code == "decode.not-possible" && f.Message.Contains("960", StringComparison.Ordinal));
    }

    // Where the crossover rises, the low band columns the frame before leaves are cleared from the old crossover to the new one, from the column after what its last envelope covered
    // on (libxaac's ixheaacd_rescale_x_overlap; the buffer's first two columns are the generator's offset). Nothing is covered here: the last border of a fresh channel is the frame's end.
    [Theory]
    [InlineData(32)]
    [InlineData(30)]
    public void ARisingCrossoverClearsTheLowBandHistoryAboveTheOldOne(int slots)
    {
        var channel = new SbrChannel(slots);
        Array.Fill(channel.LowRe, 1f);
        Array.Fill(channel.LowIm, 1f);

        channel.ClearRaisedCrossover(10, 13);

        for (int column = 0; column < 8; column++)
        {
            for (int band = 0; band < 64; band++)
            {
                bool cleared = column >= 2 && band is >= 10 and < 13;
                Assert.Equal(cleared ? 0f : 1f, channel.LowRe[(column * 64) + band]);
                Assert.Equal(cleared ? 0f : 1f, channel.LowIm[(column * 64) + band]);
            }
        }

        Assert.All(channel.LowRe.AsSpan(8 * 64).ToArray(), v => Assert.Equal(1f, v));
    }
}
