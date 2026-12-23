using System.Buffers.Binary;
using System.Reflection;
using Encspect.Core;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// Where decoding starts with a frame whose lpc0 the stream does not state, no sample that depends on the stand-in filter may be measured: the streams are decoded with the mean vector of
// ISO/IEC 23003-3 Table 151 and with another one, and every measured sample must stay within half a step of 16 bits. The vector is changed in place, so these tests run alone.
[CollectionDefinition(nameof(UsacStartUpIndependenceTests), DisableParallelization = true)]
[Collection(nameof(UsacStartUpIndependenceTests))]
public class UsacStartUpIndependenceTests
{
    // Files that start at a unit without a pre-roll, at a frame without lpc0: linear prediction alone and with eSBR, with chains of ACELP frames after the start.
    [Theory]
    [InlineData("xaac-lpd-random-access", 43, 0)]
    [InlineData("xaac-lpd-random-access", 53, 0)]
    [InlineData("xaac-switched-random-access", 42, 0)]
    [InlineData("xaac-switched-random-access", 43, 0)]
    [InlineData("xaac-switched-random-access", 53, 0)]
    // MPEG Surround 2-1-2 on linear prediction: the upmix carries a dependent unit further (MpsUntrusted). The other mean vector changes the fourth and fifth unit by less than the limit, so these
    // rows also name the samples left out: five and six units of 2,048 (4 and 5 without the longer span).
    [InlineData("xaac-mps212-lpd", 43, 10240)]
    [InlineData("xaac-mps212-lpd", 44, 12288)]
    public void NoMeasuredSampleDependsOnTheStandInFilter(string name, int unit, long leftOut)
    {
        byte[] data = From(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name + ".m4a")), unit);
        float[] mean = (float[])typeof(UsacLpd).GetField("MeanLsf", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        float[] stated = [.. mean];
        (Dictionary<long, float[]> blocks, List<(long First, long Length)> held) = Decode(data);
        if (leftOut > 0)
        {
            Assert.Equal(leftOut, held.Sum(h => h.Length));
        }

        Dictionary<long, float[]> other;
        try
        {
            for (int i = 0; i < mean.Length; i++)
            {
                mean[i] = 200f + (380f * i);
            }

            other = Decode(data).Blocks;
        }
        finally
        {
            stated.CopyTo(mean, 0);
        }

        double measured = 0;
        double unmeasured = 0;
        foreach ((long position, float[] samples) in blocks)
        {
            int channels = samples.Length / (name.Contains("switched") || name.Contains("mps") ? 2048 : 1024);
            for (int i = 0; i < samples.Length; i++)
            {
                long at = position + (i / channels);
                double difference = Math.Abs(samples[i] - other[position][i]) * 32768.0;
                if (held.Any(h => at >= h.First && at < h.First + h.Length))
                {
                    unmeasured = Math.Max(unmeasured, difference);
                }
                else
                {
                    measured = Math.Max(measured, difference);
                }
            }
        }

        Assert.True(unmeasured > 100, $"the other mean vector changes nothing ({unmeasured})");
        Assert.True(measured <= 0.5, $"a measured sample changes by {measured} steps of 16 bits");
    }

    // The file's access units from unit on, by its sample tables (one chunk): the sizes move up, the first chunk's offset and the counts follow.
    internal static byte[] From(byte[] file, int unit)
    {
        byte[] data = [.. file];
        int stsz = data.AsSpan().IndexOf("stsz"u8) + 4;
        int count = (int)Read(data, stsz + 8);
        long skipped = 0;
        for (int i = 0; i < unit; i++)
        {
            skipped += Read(data, stsz + 12 + (4 * i));
        }

        data.AsSpan(stsz + 12 + (4 * unit), 4 * (count - unit)).CopyTo(data.AsSpan(stsz + 12));
        Write(data, stsz + 8, (uint)(count - unit));
        int stco = data.AsSpan().IndexOf("stco"u8) + 4;
        Write(data, stco + 8, (uint)(Read(data, stco + 8) + skipped));
        Write(data, data.AsSpan().IndexOf("stts"u8) + 4 + 8, (uint)(count - unit));
        Write(data, data.AsSpan().IndexOf("stsc"u8) + 4 + 12, (uint)(count - unit));
        return data;

        static uint Read(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at));
        static void Write(byte[] bytes, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), value);
    }

    private static (Dictionary<long, float[]> Blocks, List<(long First, long Length)> Held) Decode(byte[] data)
    {
        var blocks = new Dictionary<long, float[]>();
        var held = new List<(long, long)>();
        var decoders = DefaultParsers.Decoders.Select(d => (IDecoder)new Recording(d, held)).ToList();
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = stream => new Sink(stream.Format, blocks), Measure = new MeasureOptions() } };
        analyzer.Analyze("start.m4a", new MemoryStream(data), options);
        return (blocks, held);
    }

    // The decoder, with the positions it leaves out of the measurements (written or not) recorded on the way to the host.
    private sealed class Recording(IDecoder decoder, List<(long, long)> held) : IDecoder
    {
        public string Id => decoder.Id;

        public long WorkPerInputByte => decoder.WorkPerInputByte;

        public bool DeclaresChecksums => decoder.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context)
        {
            foreach (string name in new[] { "_withhold", "_withholdFromMeasurements" })
            {
                FieldInfo field = typeof(DecodeContext).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
                var inner = (Action<long, long, WithholdReason>?)field.GetValue(context);
                field.SetValue(context, (Action<long, long, WithholdReason>)((first, length, reason) =>
                {
                    held.Add((first, length));
                    inner?.Invoke(first, length, reason);
                }));
            }

            return decoder.Open(context);
        }
    }

    private sealed class Sink(PcmFormat format, Dictionary<long, float[]> blocks) : IPcmSink
    {
        public void Write(PcmBlock block)
        {
            byte[] bytes = new byte[CanonicalPcm.ByteCount(block, format.BitsPerSample)];
            CanonicalPcm.Write(block, format.BitsPerSample, bytes);
            float[] samples = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
            blocks[block.Position] = samples;
        }

        public void End(long samples)
        {
        }
    }
}
