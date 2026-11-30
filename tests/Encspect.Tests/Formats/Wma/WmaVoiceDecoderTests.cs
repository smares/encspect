using System.Security.Cryptography;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The decoder of Windows Media Audio Voice (docs/design/wma-voice-decoding.md): the positions of what it writes, what a gap takes with it, and that damage never throws. The samples
// against FFmpeg's and Microsoft's are the cross-check's (crosscheck_wma_pcm.py), their hashes the goldens'.
public class WmaVoiceDecoderTests
{
    private sealed class Collect : IPcmSink
    {
        public List<(long First, int Length)> Runs { get; } = [];

        public List<float> Samples { get; } = [];

        public void Write(PcmBlock block)
        {
            if (Runs.Count > 0 && Runs[^1].First + Runs[^1].Length == block.Position)
            {
                Runs[^1] = (Runs[^1].First, Runs[^1].Length + block.Length);
            }
            else
            {
                Runs.Add((block.Position, block.Length));
            }

            Samples.AddRange(block.Floats.Slice(0, block.Length).ToArray());
        }

        public void End(long samples)
        {
        }
    }

    private static (Report Report, Collect Sink) Decode(byte[] data, MeasureOptions? measure = null)
    {
        var sink = new Collect();
        using var file = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("probe.asf", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink, Measure = measure } });
        return (report, sink);
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));

    private static string Hash(IEnumerable<float> samples)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (float sample in samples)
        {
            hash.AppendData(BitConverter.GetBytes(sample));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // Every valid file is written whole from the position 0: the stream's samples, in one run.
    [Theory]
    [InlineData("asf/external-windows-wmavoice-cbr-mono-8k-5.wma", 24_000)]
    [InlineData("asf/external-windows-wmavoice-cbr-mono-16k-16.wma", 48_000)]
    [InlineData("asf/voice-8k-residual.asf", 11_060)]
    [InlineData("asf/voice-16k-independent.asf", 9_539)]
    [InlineData("asf/voice-11k-two-blocks.asf", 8_640)]
    public void TheOutputIsEveryFramesSamplesFromThePositionZero(string name, long samples)
    {
        (Report report, Collect sink) = Decode(Read(name));
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal([(0L, (int)samples)], sink.Runs);
        Assert.Equal(samples, stream.Samples);
        Assert.Equal(samples, stream.Verification!.DecodedSamples);
        Assert.Equal(DecodeStatus.Decoded, stream.Verification.Decoding);
        Assert.True(stream.Verification.IsLossy);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.All(sink.Samples, s => Assert.True(float.IsFinite(s)));
    }

    // One decoder instance serves every analysis: the second decoding of a file gives the first's samples.
    [Fact]
    public void ADecodingKeepsNothingForTheNext()
    {
        var analyzer = Analyzer.CreateDefault();
        byte[] first = Read("asf/external-windows-wmavoice-cbr-mono-8k-5-speech.wma");
        byte[] other = Read("asf/voice-16k-independent.asf");
        string[] hashes = new string[3];
        byte[][] files = [first, other, first];
        for (int i = 0; i < 3; i++)
        {
            var sink = new Collect();
            using var file = new MemoryStream(files[i]);
            analyzer.Analyze("probe.asf", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
            hashes[i] = Hash(sink.Samples);
        }

        Assert.Equal(hashes[0], hashes[2]);
        Assert.NotEqual(hashes[0], hashes[1]);
    }

    // Superframes that do not read are lost: the output has a gap at their positions, and the measurements leave out the samples after it that the decoder cannot rebuild yet.
    [Fact]
    public void AfterAGapTheFirstSuperframesAreWithheldFromTheMeasurements()
    {
        (Report report, Collect sink) = Decode(Read("asf/voice-invalid-superframes.asf"), new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal([(0L, 960), (9120L, 2400)], sink.Runs);
        Assert.True(stream.Measurements!.WithheldSamples > 0);
        Assert.Equal(stream.Measurements.WithheldSamples, stream.Measurements.WithheldByReason[WithholdReason.AfterGap]);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "measure.failed");
    }

    // Damage anywhere never throws, and the output stays finite.
    [Theory]
    [InlineData("asf/external-windows-wmavoice-cbr-mono-8k-5-speech.wma", 4_000)]
    [InlineData("asf/external-windows-wmavoice-cbr-mono-16k-16-speech.wma", 20_000)]
    [InlineData("asf/voice-8k-residual.asf", 1_200)]
    public void DamagedDataIsAGapAndNeverAnException(string name, int at)
    {
        byte[] data = Read(name);
        var random = new Random(at);
        for (int i = 0; i < 200 && at + i < data.Length; i++)
        {
            data[at + i] = (byte)random.Next(256);
        }

        (Report report, Collect sink) = Decode(data, new MeasureOptions());

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "measure.failed");
        Assert.All(sink.Samples, s => Assert.True(float.IsFinite(s)));
        Assert.All(sink.Runs, r => Assert.Equal(0, r.First % 160));
    }
}
