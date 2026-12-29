using System.Security.Cryptography;
using Encspect.Core;
using Encspect.Host;
using Encspect.Tests.Support;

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

    // Microsoft's decoder ignores the tilt correction flag of the codec data, and so does this one: a file that sets it decodes as with it cleared.
    [Fact]
    public void TheTiltCorrectionFlagDoesNotChangeTheSamples()
    {
        byte[] data = Read("asf/external-windows-wmavoice-cbr-mono-8k-8-speech.wma");
        // The flags are bytes 18 to 21 of the codec data, after the 18 bytes of the WAVEFORMATEX in the stream's properties; bit 6 is the flag.
        int stream = data.AsSpan().IndexOf(new Guid("f8699e40-5b4d-11cf-a8fd-00805f5c442b").ToByteArray());
        int flags = stream + 54 + 18 + 18;
        Assert.True((data[flags] & 0x40) != 0);
        byte[] cleared = [.. data];
        cleared[flags] &= 0xBF;

        Assert.Equal(Hash(Decode(data).Sink.Samples), Hash(Decode(cleared).Sink.Samples));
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

    // The Matroska file's blocks, three to a Cluster with their own CRC-32, one Cluster of which fails its check: its superframes are written and left out of the measurements as
    // "checksum failed", and so are the following superframes that run on their state, as many as a gap withholds, though those are not "after a gap".
    [Fact]
    public void AFailedClusterWithholdsTheSuperframesAfterItFromTheMeasurements()
    {
        byte[] source = Read("matroska/external-ffmpeg-acm-wma-voice.mka");
        byte[] tracks = Element(source, 0x1654AE6B);
        List<byte[]> blocks = Blocks(source);
        const int perCluster = 3;
        const int failing = 2;

        byte[] Build(bool isFailing)
        {
            var parts = new List<byte[]> { MatroskaBuilder.Info(), tracks };
            for (int c = 0; c * perCluster < blocks.Count; c++)
            {
                var children = new List<byte[]> { MatroskaBuilder.Unsigned(0xE7, (ulong)c * 100) };
                for (int b = c * perCluster; b < Math.Min(blocks.Count, (c + 1) * perCluster); b++)
                {
                    children.Add(MatroskaBuilder.SimpleBlock(1, (b - (c * perCluster)) * 10, blocks[b]));
                }

                byte[] body = MatroskaBuilder.Concat([.. children]);
                uint crc = Crc(body) ^ (isFailing && c == failing ? 0x55u : 0u);
                parts.Add(MatroskaBuilder.Element(0x1F43B675, MatroskaBuilder.Concat([0xBF, 0x84, (byte)crc, (byte)(crc >> 8), (byte)(crc >> 16), (byte)(crc >> 24)], body)));
            }

            return MatroskaBuilder.File([.. parts]);
        }

        (Report whole, Collect wholeSink) = Decode(Build(false), new MeasureOptions());
        (Report report, Collect sink) = Decode(Build(true), new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);
        StreamMeasurements m = stream.Measurements!;

        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.DoesNotContain(whole.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(wholeSink.Samples, sink.Samples);
        Assert.Equal(0, Assert.Single(whole.Streams).Measurements!.WithheldSamples);
        long own = m.WithheldByReason[WithholdReason.ChecksumFailed];
        Assert.True(own > 0);
        Assert.Equal(m.WithheldSamples, own);
        // The cluster's own superframes are some hundreds of samples; the span after them is 0.65 s (at the file's rate) more.
        Assert.True(own > 0.65 * stream.SampleRate, $"{own} samples withheld.");
    }

    // A Cluster that fails its check inside the span a gap leaves unwritten: the superframes after that span still run on the failed one's state, so they are left out of the measurements as
    // "checksum failed" until the trial decoders agree. One block to a Cluster, the file's blocks three times over; the fourth block is cut short, which is the gap.
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void AFailedClusterInsideAGapsWithheldSpanStillWithholdsWhatDependsOnIt(int failing)
    {
        byte[] source = Read("matroska/external-ffmpeg-acm-wma-voice.mka");
        byte[] tracks = Element(source, 0x1654AE6B);
        List<byte[]> blocks = [.. Blocks(source), .. Blocks(source), .. Blocks(source)];

        byte[] Build(bool isFailing)
        {
            var parts = new List<byte[]> { MatroskaBuilder.Info(), tracks };
            for (int c = 0; c < blocks.Count; c++)
            {
                byte[] block = c == 3 ? blocks[c][..(blocks[c].Length / 2)] : blocks[c];
                byte[] body = MatroskaBuilder.Concat(MatroskaBuilder.Unsigned(0xE7, (ulong)c * 100), MatroskaBuilder.SimpleBlock(1, 0, block));
                uint crc = Crc(body) ^ (isFailing && c == failing ? 0x55u : 0u);
                parts.Add(MatroskaBuilder.Element(0x1F43B675, MatroskaBuilder.Concat([0xBF, 0x84, (byte)crc, (byte)(crc >> 8), (byte)(crc >> 16), (byte)(crc >> 24)], body)));
            }

            return MatroskaBuilder.File([.. parts]);
        }

        (Report plain, _) = Decode(Build(false), new MeasureOptions());
        (Report report, _) = Decode(Build(true), new MeasureOptions());
        StreamMeasurements before = Assert.Single(plain.Streams).Measurements!;
        StreamMeasurements m = Assert.Single(report.Streams).Measurements!;

        Assert.True(before.WithheldByReason[WithholdReason.AfterGap] > 0);
        Assert.Equal(0, before.WithheldByReason[WithholdReason.ChecksumFailed]);
        // The span after the gap is withheld in both; with the failed Cluster, what follows the span is left out as depending on it.
        Assert.True(m.WithheldByReason[WithholdReason.ChecksumFailed] > 0, $"failing {failing}: {m.WithheldSamples} against {before.WithheldSamples}");
        Assert.True(m.WithheldSamples >= before.WithheldSamples, $"failing {failing}: {m.WithheldSamples} against {before.WithheldSamples}");
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "measure.failed");
    }

    private static uint Crc(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }

    private static long Vint(byte[] data, ref int at, bool isId)
    {
        int length = System.Numerics.BitOperations.LeadingZeroCount((uint)data[at] << 24) + 1;
        long value = isId ? data[at] : data[at] & ((1 << (8 - length)) - 1);
        for (int i = 1; i < length; i++)
        {
            value = (value << 8) | data[at + i];
        }

        at += length;
        return value;
    }

    // The raw element with the ID, searched among the children of the Segment.
    private static byte[] Element(byte[] file, uint id)
    {
        byte[] pattern = [(byte)(id >> 24), (byte)(id >> 16), (byte)(id >> 8), (byte)id];
        int at = file.AsSpan(0, file.AsSpan().IndexOf(new byte[] { 0x1F, 0x43, 0xB6, 0x75 })).LastIndexOf(pattern);
        int size = at + 4;
        long length = Vint(file, ref size, false);
        return file[at..(size + (int)length)];
    }

    // The media of every SimpleBlock of the file: what follows the track number, timestamp and flags.
    private static List<byte[]> Blocks(byte[] file)
    {
        var blocks = new List<byte[]>();
        int cluster = file.AsSpan().IndexOf(new byte[] { 0x1F, 0x43, 0xB6, 0x75 }) + 4;
        long size = Vint(file, ref cluster, false);
        int end = cluster + (int)size;
        while (cluster < end)
        {
            long id = Vint(file, ref cluster, true);
            long length = Vint(file, ref cluster, false);
            if (id == 0xA3)
            {
                blocks.Add(file[(cluster + 4)..(cluster + (int)length)]);
            }

            cluster += (int)length;
        }

        return blocks;
    }
}
