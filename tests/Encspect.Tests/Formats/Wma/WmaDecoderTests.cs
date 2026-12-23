using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.Wma;
using Encspect.Formats.Wma.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The decoder of Windows Media Audio versions 1 and 2 (docs/design/wma-standard-decoding.md): the inverse transform against its definition, the positions of what it writes, and what
// a lost frame takes with it. The samples against FFmpeg's are the cross-check's (crosscheck_wma_pcm.py), their hashes the goldens'.
public class WmaDecoderTests
{
    private sealed class RunSink : IPcmSink
    {
        public List<(long First, int Length)> Runs { get; } = [];

        public long Samples => Runs.Sum(r => (long)r.Length);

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
        }

        public void End(long samples)
        {
        }
    }

    private static (Report Report, RunSink Sink) Decode(string name, MeasureOptions? measure = null)
    {
        var sink = new RunSink();
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink, Measure = measure } });
        return (report, sink);
    }

    [Fact]
    public void TheInverseTransformIsTheSumOfTheDescription()
    {
        foreach (int length in new[] { 128, 256, 2048 })
        {
            var random = new Random(length);
            float[] lines = new float[length];
            for (int i = 0; i < length; i++)
            {
                lines[i] = (float)((random.NextDouble() * 2) - 1) * 1000f;
            }

            float[] output = new float[2 * length];
            new InverseMdct(2 * length, -1f / 32768f).Transform(lines, output);
            foreach (int n in new[] { 0, 1, length / 2, length - 1, length, (3 * length / 2) + 3, (2 * length) - 1 })
            {
                double sum = 0;
                for (int q = 0; q < length; q++)
                {
                    sum += lines[q] * Math.Cos(Math.PI / length * (n + 0.5 + (length / 2.0)) * (q + 0.5));
                }

                Assert.True(Math.Abs((-sum / 32768) - output[n]) < 1e-4, $"length {length}, output {n}: {-sum / 32768} against {output[n]}");
            }
        }
    }

    [Fact]
    public void TheLineSpectralPairCodebookHasARowForEachIndex()
    {
        Assert.Equal([8, 16, 16, 16, 16, 16, 16, 16, 8, 8], Tables.LspCodebook.Select(r => r.Length));
        Assert.All(Tables.LspCodebook.SelectMany(r => r), v => Assert.InRange(v, -2f, 2f));
    }

    // The first two frames' output is the start the syntax trims: the decoder writes from the third frame on, and the tail of the last overlap follows the last frame.
    [Fact]
    public void TheOutputStartsAtTheThirdFrameAndEndsWithTheLastOverlapsCompletePart()
    {
        (Report report, RunSink sink) = Decode("asf/external-windows-wma92-cbr-stereo-44k-128.wma");
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal([(4096L, 133_632)], sink.Runs.Select(r => (r.First, r.Length)));
        Assert.Equal(stream.Samples, sink.Samples);
        Assert.Equal(DecodeStatus.Decoded, stream.Verification!.Decoding);
        Assert.Equal(133_632, stream.Verification.DecodedSamples);
    }

    [Fact]
    public void AStreamWithoutBlockSwitchingEndsWithTheLastFrame()
    {
        (Report report, RunSink sink) = Decode("asf/external-ffmpeg-wmav2-stereo-44k-128k.wma");

        // 44 frames without the bit reservoir: only the first is not written (Microsoft's decoder drops one frame there), and there is no tail.
        Assert.Equal([(2048L, 43 * 2048)], sink.Runs.Select(r => (r.First, r.Length)));
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    // Without the bit reservoir the stream's own trim is one frame, as Microsoft's decoder drops: the measured samples are the stream's "Samples", the first frame included.
    [Fact]
    public void WithoutTheBitReservoirTheMeasurementsTrimOneFrame()
    {
        (Report report, _) = Decode("asf/external-ffmpeg-wmav2-stereo-44k-128k.wma", new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal(43 * 2048, stream.Samples);
        Assert.Equal(stream.Samples, stream.Measurements!.Samples);
        Assert.Equal(2048, stream.Measurements.FirstPosition);
    }

    // A frame that fails its syntax is lost; the frame after it decodes for its overlap and the span that depends on the lost frame is withheld (after a gap): the first half frame and
    // half of the first block's overlap, here a block as long as the frame.
    [Fact]
    public void AFrameAfterAGapWithholdsTheOverlapItShapes()
    {
        (Report report, RunSink sink) = Decode("asf/derived-windows-wma92-stereo-44k-128-damaged.asf", new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.True(sink.Runs.Count > 1, "A lost frame leaves a jump in the positions.");
        StreamMeasurements measurements = stream.Measurements!;
        Assert.True(measurements.WithheldSamples > 0);
        Assert.Equal(measurements.WithheldSamples, measurements.WithheldByReason.AfterGap);
        Assert.True(stream.LostSamples > 0);
    }

    // Without the bit reservoir, a stream with one block size: what is written after a lost or short media object is what the whole file holds there, and one frame is withheld, the one
    // that overlaps the lost one. lostFrames is how far the later positions lie before the whole file's (the media objects a lost packet holds are not declared, so the positions
    // close up); a short object is declared by its own first byte and keeps its position.
    [Theory]
    [InlineData("asf/external-windows-wma92-cbr-stereo-44k-128-bufferless.wma", 8, 1, 0, 1, 1)]
    [InlineData("asf/external-windows-wma92-cbr-stereo-44k-128-bufferless.wma", 8, 2, 0, 2, 2)]
    [InlineData("asf/external-msaudio-v2-wma1-stereo-44k-128.wma", 3, 1, 0, 1, 1)]
    [InlineData("asf/external-ffmpeg-wmav1-stereo-44k-128k.wma", 2, 1, 0, 4, 4)]
    [InlineData("asf/external-windows-wma92-cbr-stereo-44k-128-bufferless.wma", 8, 0, 100, 0, 1)]
    public void AfterAGapWithoutTheBitReservoirTheWrittenSamplesAreTheWholeFiles(string name, int packet, int removed, int padded, int lostFrames, int framesGone)
    {
        const int Frame = 2048;
        byte[] whole = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        Dictionary<long, (float, float)> source = Stereo(whole);
        Dictionary<long, (float, float)> damaged = Stereo(Damage(whole, packet, removed, padded));

        // The dropped first frame aside, the frames that are gone and the one after the gap.
        Assert.Equal(source.Count - ((framesGone + 1) * Frame), damaged.Count);
        long gap = damaged.Keys.Order().First(p => !damaged.ContainsKey(p + 1)) + 1;
        foreach ((long position, (float, float) value) in damaged)
        {
            Assert.Equal(source[position < gap ? position : position + (lostFrames * Frame)], value);
        }
    }

    // The fixture's packets from packet on removed, or the padding length of that packet raised, which cuts its media object short.
    private static byte[] Damage(byte[] file, int packet, int removed, int padded)
    {
        Guid data = new("75b22636-668e-11cf-a6d9-00aa0062ce6c");
        Guid properties = new("8cabdca1-a947-11cf-8ee4-00c00c205365");
        int dataAt = file.AsSpan().IndexOf(data.ToByteArray());
        int size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(file.AsSpan().IndexOf(properties.ToByteArray()) + 92));
        int at = dataAt + 50 + (packet * size);
        if (removed > 0)
        {
            byte[] result = [.. file.AsSpan(0, at), .. file.AsSpan(at + (removed * size))];
            BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(dataAt + 16), BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(dataAt + 16)) - (removed * size));
            return result;
        }

        byte[] shortened = [.. file];

        // Error correction data of two bytes, then the length type flags; the padding length follows them and the property flags.
        Assert.Equal(0x82, shortened[at]);
        int width = (shortened[at + 3] >> 3) & 3;
        Assert.Equal(2, width);
        BinaryPrimitives.WriteUInt16LittleEndian(shortened.AsSpan(at + 5), (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(shortened.AsSpan(at + 5)) + padded));
        return shortened;
    }

    private static Dictionary<long, (float, float)> Stereo(byte[] data)
    {
        var sink = new ValueSink();
        using var file = new MemoryStream(data);
        Analyzer.CreateDefault().Analyze("probe.wma", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
        return sink.Values;
    }

    // Two rules of Microsoft's decoder (docs/development.md, "Where our samples differ from Microsoft's", rules 4 and 5): one sample of each that differs by more than 4 x 10^-4 without
    // the rule, where the output here is within 10^-6 of Microsoft's. The position is in the stream's samples.
    [Theory]
    [InlineData("asf/external-windows-wma92-cbr-mono-22k-20-clicks.wma", 2048 + 3458, 0, 0.021455126f)]
    [InlineData("asf/external-windows-wma10pro-cbr-5.1-44k-256-clicks.wma", 2048 + 29860, 1, -0.084108338f)]
    public void ASampleThatMicrosoftsRuleDecidesIsMicrosofts(string name, long position, int channel, float expected)
    {
        var sink = new SampleSink(position, channel);
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));

        Analyzer.CreateDefault().Analyze("probe.wma", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        Assert.InRange(Assert.NotNull(sink.Value), expected - 1e-5f, expected + 1e-5f);
    }

    private sealed class SampleSink(long position, int channel) : IPcmSink
    {
        public float? Value { get; private set; }

        public void Write(PcmBlock block)
        {
            if (position >= block.Position && position < block.Position + block.Length)
            {
                Value = block.Floats[(channel * block.Stride) + (int)(position - block.Position)];
            }
        }

        public void End(long samples)
        {
        }
    }

    private sealed class ValueSink : IPcmSink
    {
        public Dictionary<long, (float, float)> Values { get; } = [];

        public void Write(PcmBlock block)
        {
            for (int i = 0; i < block.Length; i++)
            {
                Values.Add(block.Position + i, (block.Floats[i], block.Floats[block.Stride + i]));
            }
        }

        public void End(long samples)
        {
        }
    }
}
