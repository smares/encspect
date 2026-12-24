using System.Text.Json;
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

    // Where the crossover rises, the generator's history columns are zero from the old crossover to the new one (ISO/IEC 14496-3 4.6.18.5, X_Low), in all of them.
    [Theory]
    [InlineData(32, false, 8)]
    [InlineData(30, false, 8)]
    [InlineData(16, true, 2)]
    public void ARisingCrossoverClearsTheLowBandHistoryAboveTheOldOne(int slots, bool lowDelay, int history)
    {
        var channel = new SbrChannel(slots, lowDelay);
        Array.Fill(channel.LowRe, 1f);
        Array.Fill(channel.LowIm, 1f);

        channel.ClearRaisedCrossover(10, 13);

        for (int column = 0; column < history; column++)
        {
            for (int band = 0; band < 64; band++)
            {
                float expected = band is >= 10 and < 13 ? 0f : 1f;
                Assert.Equal(expected, channel.LowRe[(column * 64) + band]);
                Assert.Equal(expected, channel.LowIm[(column * 64) + band]);
            }
        }

        Assert.All(channel.LowRe.AsSpan(history * 64).ToArray(), v => Assert.Equal(1f, v));
    }

    private static StreamInfo Measured(byte[] file, string name)
    {
        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink(), Measure = new MeasureOptions() } });
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "measure.failed");
        return report.Streams.Single();
    }

    // The access unit k of an MP4 fixture, overwritten with bytes that are no raw data block: the parser loses it (a gap).
    private static byte[] WithAGap(string name, int k)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "mp4", name);
        byte[] file = File.ReadAllBytes(path);
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(path, ".expected.json")));
        JsonElement unit = manifest.RootElement.GetProperty("units")[k];
        file.AsSpan(unit[0].GetInt32(), unit[1].GetInt32()).Fill(0xFF);
        return file;
    }

    // The fifth block lost at 960 samples: the block after it is withheld for its overlap (one block: 960 samples, 1,920 with SBR's output rate), and in the LTP file the blocks that predict from
    // the history the gap emptied too (8 blocks: its lags reach 2,047). With SBR the blocks until the envelopes are coded across frequency again, and two more counted from the first block after the gap, are withheld too (3 blocks of 1,920 samples, and with parametric stereo one more).
    // The lost block itself is not decoded (decode.frame-invalid). Nothing else is withheld, and nothing fails.
    [Theory]
    [InlineData("lc-960-windows.m4a", 4, 960)]
    [InlineData("lc-960-pair.m4a", 4, 960)]
    [InlineData("ltp-960.m4a", 4, 7680)]
    [InlineData("sbr-960-stereo.m4a", 4, 5760 + 962)]
    [InlineData("ps-960.m4a", 4, 7680 + 962)]
    public void ABlockLostAt960SamplesWithholdsWhatDependsOnIt(string name, int lost, int withheld)
    {
        StreamInfo stream = Measured(WithAGap(name, lost), name);

        Assert.Equal(withheld, stream.Measurements!.WithheldSamples);
        Assert.Equal(stream.Measurements.WithheldSamples, stream.Measurements.WithheldByReason.AfterGap);
        Assert.Equal(0, stream.Measurements.WithheldByReason.ChecksumFailed);
    }

    // The CRC-10 of SBR payloads that fails in blocks 5 to 7 of a stream of 960 samples: the blocks are written, and the ones that depend on them (until the envelopes are coded across frequency again, and two more) are withheld as "checksum failed".
    [Fact]
    public void ASbrChecksumThatFailsAt960SamplesWithholdsWhatDependsOnIt()
    {
        StreamInfo stream = Measured(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "sbr-960-crc-failed.m4a")), "sbr-960-crc-failed.m4a");

        Assert.Equal((6 * 1920) + 962, stream.Measurements!.WithheldSamples);
        Assert.Equal(stream.Measurements.WithheldSamples, stream.Measurements.WithheldByReason.ChecksumFailed);
        Assert.Equal(0, stream.Measurements.WithheldByReason.AfterGap);
    }
}
