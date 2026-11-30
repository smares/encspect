using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The decoder of Windows Media Audio Lossless (docs/design/wma-lossless-decoding.md): the positions of what it writes, the channels of a multichannel stream, and what a gap takes with it.
// The samples against FFmpeg's and Microsoft's are the cross-check's (crosscheck_wma_pcm.py), their hashes the goldens'.
public class WmaLosslessDecoderTests
{
    private sealed class Collect : IPcmSink
    {
        public List<(long First, int[] Values)> Runs { get; } = [];

        public long Samples => Runs.Sum(r => (long)r.Values.Length) / Math.Max(1, Channels);

        public int Channels { get; set; } = 1;

        public void Write(PcmBlock block)
        {
            Channels = block.Channels;
            var all = new int[block.Length * block.Channels];
            for (int c = 0; c < block.Channels; c++)
            {
                block.IntegerChannel(c).CopyTo(all.AsSpan(c * block.Length));
            }

            Runs.Add((block.Position, all));
        }

        public void End(long samples)
        {
        }

        // The stretches of consecutive positions, each as the first position and the samples of channel 0.
        public List<(long First, int[] Samples)> Stretches()
        {
            var stretches = new List<(long First, List<int> Samples)>();
            foreach ((long first, int[] values) in Runs)
            {
                int length = values.Length / Channels;
                if (stretches.Count == 0 || stretches[^1].First + stretches[^1].Samples.Count != first)
                {
                    stretches.Add((first, []));
                }

                stretches[^1].Samples.AddRange(values.Take(length));
            }

            return [.. stretches.Select(s => (s.First, s.Samples.ToArray()))];
        }
    }

    private static (Report Report, Collect Sink) Decode(byte[] data, MeasureOptions? measure = null)
    {
        var sink = new Collect();
        using var file = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("probe.wma", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink, Measure = measure } });
        return (report, sink);
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));

    [Theory]
    [InlineData("asf/external-windows-wma92lossless-stereo-44k-16.wma", 88_200, 2)]
    [InlineData("asf/external-windows-wma92lossless-stereo-44k-24.wma", 88_200, 2)]
    [InlineData("asf/external-windows-wma92lossless-5.1-48k-24.wma", 24_000, 6)]
    public void TheOutputIsEveryFramesSamplesFromThePositionZero(string name, long samples, int channels)
    {
        (Report report, Collect sink) = Decode(Read(name));
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal(samples, stream.Samples);
        Assert.Equal(samples, stream.Verification!.DecodedSamples);
        Assert.Equal(0, sink.Runs[0].First);
        Assert.Equal(samples, sink.Samples);
        Assert.Equal(channels, sink.Channels);
        Assert.False(stream.Verification.IsLossy);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    // The 16-bit file's channels are integers of 16 bits and the 24-bit file's of 24: nothing outside them is written.
    [Fact]
    public void TheSamplesFitTheirWidth()
    {
        (_, Collect sink) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-16.wma"));
        Assert.All(sink.Runs.SelectMany(r => r.Values), v => Assert.InRange(v, short.MinValue, short.MaxValue));
        (_, Collect wide) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-24.wma"));
        Assert.All(wide.Runs.SelectMany(r => r.Values), v => Assert.InRange(v, -(1 << 23), (1 << 23) - 1));
    }

    // After the gap the decoder withholds whole frames up to the next seekable subframe; from there the output equals the undamaged file's (frame 39 of it here).
    [Fact]
    public void AfterAGapTheFramesUpToTheNextSeekableSubframeAreWithheld()
    {
        (Report report, Collect sink) = Decode(Read("asf/derived-windows-wma92lossless-stereo-44k-16-damaged.asf"), new MeasureOptions());
        (_, Collect whole) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-16.wma"));
        StreamInfo stream = Assert.Single(report.Streams);

        List<(long First, int[] Samples)> stretches = sink.Stretches();
        Assert.Equal(2, stretches.Count);
        int[] undamaged = whole.Stretches()[0].Samples;
        Assert.Equal(undamaged.Take(30_720), stretches[0].Samples);
        Assert.Equal(undamaged.Skip(39 * 2048).Take(8_328), stretches[1].Samples);
        Assert.True(stream.Measurements!.WithheldSamples > 0);
        Assert.Equal(stream.Measurements.WithheldSamples, stream.Measurements.WithheldByReason[WithholdReason.AfterGap]);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "measure.failed");
    }

    // Damage anywhere never throws, and what is written is a whole number of frames' samples at frame positions.
    [Theory]
    [InlineData(3_000)]
    [InlineData(30_000)]
    [InlineData(90_000)]
    public void DamagedDataIsAGapAndNeverAnException(int at)
    {
        byte[] data = Read("asf/external-windows-wma92lossless-stereo-44k-16.wma");
        var random = new Random(at);
        for (int i = 0; i < 300; i++)
        {
            data[at + i] = (byte)random.Next(256);
        }

        (Report report, Collect sink) = Decode(data, new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "measure.failed");
        Assert.Equal(stream.Verification!.DecodedSamples, sink.Samples);
        Assert.All(sink.Runs, r => Assert.Equal(0, r.First % 2048));
    }

    // The stored CRC-32 of the Matroska file's Cluster changed: its frames are written as they are and the measurements leave their positions out as "checksum failed".
    [Fact]
    public void AFrameInAClusterWhoseCrcFailsIsWrittenAndWithheldFromTheMeasurements()
    {
        byte[] data = Read("matroska/external-ffmpeg-acm-wma-lossless.mka");
        (Report whole, Collect wholeSink) = Decode(data, new MeasureOptions());
        int cluster = data.AsSpan().IndexOf(new byte[] { 0x1F, 0x43, 0xB6, 0x75 });
        int crc = Array.IndexOf(data, (byte)0xBF, cluster + 4);
        Assert.Equal(0x84, data[crc + 1]);
        data[crc + 2] ^= 0xFF;

        (Report report, Collect sink) = Decode(data, new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(wholeSink.Runs.SelectMany(r => r.Values), sink.Runs.SelectMany(r => r.Values));
        Assert.Equal(Assert.Single(whole.Streams).Samples, stream.Verification!.DecodedSamples);
        Assert.True(stream.Measurements!.WithheldSamples > 0);
        Assert.Equal(stream.Measurements.WithheldSamples, stream.Measurements.WithheldByReason[WithholdReason.ChecksumFailed]);
    }
}
