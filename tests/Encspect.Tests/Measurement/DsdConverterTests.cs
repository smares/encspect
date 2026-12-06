using System.Security.Cryptography;
using Encspect.Core;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Measurement;

// The DSD to PCM converter (docs/design/dsd-to-pcm.md): closed-form signals, the integer arithmetic against a direct computation of the same filters, the
// independence of the block cuts, the edges and the gaps, and the specification of the tables. The tables' own check is scripts/dsd_filters.py --check.
public class DsdConverterTests
{
    private const double Scale = 67108864.0;

    private static DsdPlan Plan(long bitRate = 2_822_400) => DsdPlan.TryCreate(bitRate, out _)!;

    private sealed class Capture
    {
        public SortedDictionary<long, float>[] Channels { get; }

        public List<(long First, long Count, WithholdReason Reason)> Withheld { get; } = [];

        public long Charged { get; set; }

        public DsdConverter Converter { get; }

        public Capture(DsdPlan plan, int channels)
        {
            Channels = new SortedDictionary<long, float>[channels];
            for (int c = 0; c < channels; c++)
            {
                Channels[c] = [];
            }

            Converter = new DsdConverter(plan, channels, CancellationToken.None, (f, n, r) => Withheld.Add((f, n, r)), block =>
            {
                for (int c = 0; c < block.Channels; c++)
                {
                    for (int i = 0; i < block.Length; i++)
                    {
                        Channels[c].Add(block.Position + i, block.Floats[(c * block.Stride) + i]);
                    }
                }

                return true;
            }, units =>
            {
                Charged += units;
                return true;
            });
        }

        public bool Write(long position, byte[][] channels, int from, int length)
        {
            int[] planar = new int[length * channels.Length];
            for (int c = 0; c < channels.Length; c++)
            {
                for (int i = 0; i < length; i++)
                {
                    planar[(c * length) + i] = channels[c][from + i];
                }
            }

            return Converter.Write(position + from, length, length, planar);
        }
    }

    private static byte[] Noise(int length, uint seed)
    {
        var bytes = new byte[length];
        uint state = seed;
        for (int i = 0; i < length; i++)
        {
            state = (state * 1664525) + 1013904223;
            bytes[i] = (byte)(state >> 24);
        }

        return bytes;
    }

    // The filters computed directly on the bits, with the tables' own taps: the reference of the lookups, the delay and the rounding.
    private static Dictionary<long, int> Reference(DsdPlan plan, byte[] bytes, long start = 0)
    {
        int[] half = DsdTables.FirstStageHalves[plan.K - 4];
        int length = half.Length * 2;
        int m = length / 8;
        long[] taps = new long[length];
        for (int t = 0; t < length; t++)
        {
            taps[t] = t < half.Length ? half[t] : half[length - 1 - t];
        }

        int sign(long bit) => ((bytes[bit / 8] >> (int)(7 - (bit % 8))) & 1) != 0 ? 1 : -1;
        var current = new Dictionary<long, long>();
        for (long j = (m - 1) / 2; j + ((m - 1) / 2) < bytes.Length; j++)
        {
            long sum = 0;
            long first = 8 * (j - ((m - 1) / 2));
            for (int t = 0; t < length; t++)
            {
                sum += taps[t] * sign(first + t);
            }

            current[start + j] = (sum + 4) >> 3;
        }

        foreach (int[] side in plan.Sides)
        {
            int h = (2 * side.Length) - 1;
            var next = new Dictionary<long, long>();
            foreach (long center in current.Keys.Where(k => k % 2 == 0))
            {
                bool complete = true;
                long sum = (1L << 29) * current[center];
                for (int o = 1; o <= h && complete; o += 2)
                {
                    if (!current.TryGetValue(center - o, out long left) || !current.TryGetValue(center + o, out long right))
                    {
                        complete = false;
                        break;
                    }

                    sum += (long)side[(o - 1) / 2] * (left + right);
                }

                if (complete)
                {
                    next[center / 2] = (sum + (1L << 29)) >> 30;
                }
            }

            current = next;
        }

        return current.ToDictionary(p => p.Key, p => (int)p.Value);
    }

    [Theory]
    [InlineData(2_822_400)]
    [InlineData(5_644_800)]
    [InlineData(11_289_600)]
    [InlineData(22_579_200)]
    [InlineData(45_158_400)]
    [InlineData(3_072_000)]
    public void TheIntegerFiltersMatchTheDirectComputationOnRandomBits(long bitRate)
    {
        DsdPlan plan = Plan(bitRate);
        byte[] bytes = Noise(40000, 7);
        var capture = new Capture(plan, 1);
        capture.Write(0, [bytes], 0, bytes.Length);
        Dictionary<long, int> expected = Reference(plan, bytes);
        Assert.True(expected.Count > 100);
        Assert.Equal(expected.Keys.Order(), capture.Channels[0].Keys);
        foreach ((long n, int value) in expected)
        {
            Assert.Equal((float)(value / Scale), capture.Channels[0][n]);
        }
    }

    [Fact]
    public void TheOutputsDoNotDependOnWhereBlocksStart()
    {
        DsdPlan plan = Plan();
        byte[] bytes = Noise(20000, 11);
        var whole = new Capture(plan, 1);
        whole.Write(0, [bytes], 0, bytes.Length);
        var cut = new Capture(plan, 1);
        int[] sizes = [1, 7, 4096, 5, 4097, 333, 1, 9000, 12];
        int at = 0;
        for (int i = 0; at < bytes.Length; i++)
        {
            int size = Math.Min(sizes[i % sizes.Length], bytes.Length - at);
            cut.Write(0, [bytes], at, size);
            at += size;
        }

        Assert.Equal(whole.Channels[0].Keys, cut.Channels[0].Keys);
        Assert.Equal(whole.Channels[0].Values, cut.Channels[0].Values);
        Assert.Equal(whole.Withheld.Sum(w => w.Count), cut.Withheld.Sum(w => w.Count));
    }

    [Theory]
    [InlineData((byte)0xFF, 1.0f)]
    [InlineData((byte)0x00, -1.0f)]
    [InlineData((byte)0x55, 0.0f)]
    [InlineData((byte)0xAA, 0.0f)]
    public void ConstantAndAlternatingPatternsConvertToExactValues(byte pattern, float expected)
    {
        foreach (long rate in new long[] { 2_822_400, 22_579_200 })
        {
            DsdPlan plan = Plan(rate);
            byte[] bytes = Enumerable.Repeat(pattern, 4000).ToArray();
            var capture = new Capture(plan, 1);
            capture.Write(0, [bytes], 0, bytes.Length);
            Assert.NotEmpty(capture.Channels[0]);
            Assert.All(capture.Channels[0].Values, v => Assert.Equal(expected, v));
        }
    }

    [Fact]
    public void OneFlippedBitGivesTheCompositeImpulseResponseCenteredOnItsByte()
    {
        DsdPlan plan = Plan();
        byte[] bytes = Enumerable.Repeat((byte)0x55, 3000).ToArray();
        int at = 1500;
        bytes[at] = 0x45;
        var capture = new Capture(plan, 1);
        capture.Write(0, [bytes], 0, bytes.Length);
        long peak = capture.Channels[0].MaxBy(p => Math.Abs(p.Value)).Key;
        Assert.Equal(at / plan.BytesPerOutput, peak);
        Dictionary<long, int> expected = Reference(plan, bytes);
        foreach (KeyValuePair<long, float> p in capture.Channels[0])
        {
            Assert.Equal((float)(expected[p.Key] / Scale), p.Value);
        }

        // A bit in the least significant position of the byte is the last sample in time: the impulse's centre moves by a fraction of a byte, not by a whole one.
        Assert.Contains(capture.Channels[0], p => p.Value != 0);
    }

    [Fact]
    public void ThePeriodicPatternOfAFewBytesGivesAPeriodicOutputThatBigIntegerSumsReproduce()
    {
        DsdPlan plan = Plan();
        byte[] pattern = [0xF0, 0x3C, 0x55, 0xA7];
        byte[] bytes = Enumerable.Range(0, 2000).Select(i => pattern[i % 4]).ToArray();
        var capture = new Capture(plan, 1);
        capture.Write(0, [bytes], 0, bytes.Length);
        Dictionary<long, int> expected = Reference(plan, bytes);
        Assert.Equal(expected.Count, capture.Channels[0].Count);
        long[] valid = capture.Channels[0].Keys.ToArray();
        // The pattern repeats every 4 bytes, 2 outputs at 2 bytes an output: the output has period 2 in the middle of the stream.
        long mid = valid[valid.Length / 2];
        Assert.Equal(capture.Channels[0][mid], capture.Channels[0][mid + 2]);
        Assert.Equal(capture.Channels[0][mid + 1], capture.Channels[0][mid + 3]);
        Assert.Equal((float)(expected[mid] / Scale), capture.Channels[0][mid]);
    }

    [Fact]
    public void TheChannelsAreConvertedAlike()
    {
        DsdPlan plan = Plan();
        byte[] a = Noise(5000, 3);
        byte[] b = Noise(5000, 4);
        var both = new Capture(plan, 2);
        both.Write(0, [a, b], 0, 5000);
        var alone = new Capture(plan, 1);
        alone.Write(0, [b], 0, 5000);
        Assert.Equal(alone.Channels[0].Values, both.Channels[1].Values);
    }

    [Fact]
    public void TheEdgesOfAStreamAreWithheldAsFilterEdgeAndTheMiddleIsMade()
    {
        DsdPlan plan = Plan();
        byte[] bytes = Noise(4000, 5);
        var capture = new Capture(plan, 1);
        capture.Write(0, [bytes], 0, bytes.Length);
        capture.Converter.End();
        long first = capture.Channels[0].Keys.First();
        long last = capture.Channels[0].Keys.Last();
        Assert.Equal((plan.SupportBytes + plan.BytesPerOutput - 1) / plan.BytesPerOutput, first);
        Assert.Equal((bytes.Length - 1 - plan.SupportBytes) / plan.BytesPerOutput, last);
        Assert.Equal([(0L, first, WithholdReason.FilterEdge), (last + 1, (bytes.Length / plan.BytesPerOutput) - last - 1, WithholdReason.FilterEdge)], capture.Withheld);
        // About 50 outputs on each side at 176.4 kHz (0.3 ms).
        Assert.InRange(first, 40, 60);
    }

    [Fact]
    public void AGapWithholdsFilterEdgeBeforeItAndAfterGapAfterItAndLosesTheOutputsBetween()
    {
        DsdPlan plan = Plan();
        byte[] bytes = Noise(9000, 6);
        var capture = new Capture(plan, 1);
        capture.Write(0, [bytes], 0, 3000);
        capture.Write(0, [bytes], 6000, 3000);
        capture.Converter.End();
        Assert.Contains(capture.Withheld, w => w.Reason == WithholdReason.AfterGap);
        (long First, long Count, WithholdReason Reason) before = capture.Withheld[1];
        Assert.Equal(WithholdReason.FilterEdge, before.Reason);
        long lastBefore = capture.Channels[0].Keys.TakeWhile(k => k * plan.BytesPerOutput < 3000).Last();
        Assert.Equal(lastBefore + 1, before.First);
        long firstAfter = capture.Channels[0].Keys.First(k => k * plan.BytesPerOutput >= 6000);
        (long First, long Count, WithholdReason Reason) after = capture.Withheld[2];
        Assert.Equal(WithholdReason.AfterGap, after.Reason);
        Assert.Equal(firstAfter, after.First + after.Count);
        Assert.True(capture.Channels[0].Keys.All(k => k * plan.BytesPerOutput < 3000 || k * plan.BytesPerOutput >= 6000));
    }

    [Fact]
    public void ASegmentShorterThanTheFiltersReachWithholdsNothingPastItsEnd()
    {
        DsdPlan plan = Plan();
        byte[] bytes = Noise(9000, 9);
        var capture = new Capture(plan, 1);
        capture.Write(0, [bytes], 0, 100);
        capture.Write(0, [bytes], 5000, 3000);
        capture.Converter.End();
        long end = (100 + plan.BytesPerOutput - 1) / plan.BytesPerOutput;
        Assert.All(capture.Withheld.Where(w => w.First < end), w => Assert.True(w.First + w.Count <= end, $"{w} reaches past the segment"));
        Assert.Equal(end, capture.Withheld.Where(w => w.First < end).Sum(w => w.Count));
    }

    [Fact]
    public void AGapThenAFailedUnitLabelsTheEdgeBeforeTheGapAsFilterEdge()
    {
        DsdPlan plan = Plan();
        byte[] bytes = Noise(12000, 10);
        var capture = new Capture(plan, 1);
        capture.Write(0, [bytes], 0, 3000);
        capture.Converter.Damage(5000, 6000);
        capture.Write(0, [bytes], 6000, 3000);
        capture.Converter.End();
        Assert.Contains(capture.Withheld, w => w.Reason == WithholdReason.FilterEdge && w.First * plan.BytesPerOutput < 3000 && w.First * plan.BytesPerOutput > 2500);
        Assert.DoesNotContain(capture.Withheld, w => w.Reason == WithholdReason.ChecksumFailed && w.First * plan.BytesPerOutput < 3000);
    }

    [Fact]
    public void AFailedUnitWithholdsItsOutputsAndTheOnesNextToItAsChecksumFailed()
    {
        DsdPlan plan = Plan();
        byte[] bytes = Noise(9000, 8);
        var capture = new Capture(plan, 1);
        capture.Write(0, [bytes], 0, 3000);
        capture.Converter.Damage(3000, 6000);
        capture.Write(0, [bytes], 6000, 3000);
        capture.Converter.End();
        long checksum = capture.Withheld.Where(w => w.Reason == WithholdReason.ChecksumFailed).Sum(w => w.Count);
        long inside = (6000 - 3000) / plan.BytesPerOutput;
        long expected = inside + (2 * ((plan.SupportBytes + plan.BytesPerOutput - 1) / plan.BytesPerOutput));
        Assert.InRange(checksum, expected - 2, expected + 2);
        Assert.DoesNotContain(capture.Withheld, w => w.Reason == WithholdReason.AfterGap);
    }

    // Memory is bounded whatever the stream's length: after the stages are made, a long stream allocates nothing more. A round sometimes counts a few
    // KB that the converter's code does not allocate (2,176 and 5,768 bytes in CI with AVX2 and AVX-512 disabled, and about one run in 40 locally with AVX2 disabled),
    // so the least of three rounds is bounded tightly: an allocation per block would show in every round, 64 times over. The total of the three is bounded too,
    // since a buffer that grows with the stream allocates only when it doubles, which one round can miss.
    [Fact]
    public void TheConverterAllocatesNothingWhileItRunsWhateverTheLengthOfTheStream()
    {
        DsdPlan plan = Plan(22_579_200);
        byte[] bytes = Noise(1 << 16, 3);
        int[] planar = bytes.Select(b => (int)b).ToArray();
        var converter = new DsdConverter(plan, 2, CancellationToken.None, (_, _, _) => { }, _ => true, _ => true);
        int[] two = [.. planar, .. planar];
        long position = 0;
        converter.Write(position, planar.Length, planar.Length, two);
        position += planar.Length;
        long least = long.MaxValue;
        long total = 0;
        for (int round = 0; round < 3; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++)
            {
                converter.Write(position, planar.Length, planar.Length, two);
                position += planar.Length;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            least = Math.Min(least, allocated);
            total += allocated;
        }

        Assert.InRange(least, 0, 1024);
        Assert.InRange(total, 0, 8192);
        Assert.InRange(plan.StateBytes, 1, 128 * 1024);
    }

    [Fact]
    public void TheWorkChargedIsTheTapsOfTheStagesForEveryByteOfEveryChannel()
    {
        DsdPlan plan = Plan();
        byte[] bytes = Noise(8192, 1);
        var capture = new Capture(plan, 2);
        capture.Write(0, [bytes, bytes], 0, bytes.Length);
        // 19 lookups a byte at 2 units and the halfband's 103 nonzero taps over 2 bytes: 89.5 units a byte of a channel.
        Assert.Equal(2L * ((8192L * ((19 * 2 * 2) + 103) + 1) / 2), capture.Charged);
    }

    [Theory]
    [InlineData(2_822_400, 176_400, 16)]
    [InlineData(5_644_800, 176_400, 32)]
    [InlineData(11_289_600, 176_400, 64)]
    [InlineData(22_579_200, 176_400, 128)]
    [InlineData(45_158_400, 176_400, 256)]
    [InlineData(3_072_000, 192_000, 16)]
    [InlineData(4_233_600, 132_300, 32)]
    public void TheOutputRateIsTheOneInTheRangeFrom128To256Kilohertz(long bitRate, int outputRate, int decimation)
    {
        DsdPlan plan = Plan(bitRate);
        Assert.Equal((outputRate, decimation), (plan.OutputRate, plan.Decimation));
    }

    [Theory]
    [InlineData(1_411_200L, "the DSD rate does not convert to a whole output rate")]
    [InlineData(2_822_401L, "the DSD rate does not convert to a whole output rate")]
    [InlineData(90_316_800L, "the DSD rate is above the highest the conversion takes")]
    public void ARateThatDoesNotConvertSaysWhy(long bitRate, string reason)
    {
        Assert.Null(DsdPlan.TryCreate(bitRate, out string? why));
        Assert.Equal(reason, why);
    }

    [Fact]
    public void ThePassbandEdgeIs80KilohertzAt176400AndTheTopRowIs463()
    {
        Assert.Equal(80_000, Plan().PassbandHertz);
        Assert.Equal(87_075, Plan(3_072_000).PassbandHertz);
        Assert.Equal(463, new CutoffGeometry(176_400, 16384, 80_000).SearchTop);
        Assert.Equal(463, new CutoffGeometry(192_000, 16384, 87_075).SearchTop);
        Assert.Equal(506, new CutoffGeometry(176_400, 16384).SearchTop);
    }

    // ---- The tables: the specification, from the integers ----

    private static long[] FullFirst(int k)
    {
        int[] half = DsdTables.FirstStageHalves[k - 4];
        return half.Concat(half.Reverse()).Select(v => (long)v).ToArray();
    }

    private static long[] FullHalfband(int[] side)
    {
        int c = (2 * side.Length) - 1;
        var taps = new long[(2 * c) + 1];
        taps[c] = 1L << 29;
        for (int i = 0; i < side.Length; i++)
        {
            taps[c + 1 + (2 * i)] = side[i];
            taps[c - 1 - (2 * i)] = side[i];
        }

        return taps;
    }

    private static double Response(long[] taps, double scale, double frequency)
    {
        double c = (taps.Length - 1) / 2.0;
        double sum = 0;
        for (int i = 0; i < taps.Length; i++)
        {
            sum += taps[i] * Math.Cos(2 * Math.PI * frequency * (i - c));
        }

        return sum / scale;
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void EveryStageSumsExactlyToItsScaleAndTheCompositeMeetsTheSpecification(int k)
    {
        long[] first = FullFirst(k);
        Assert.Equal(0, first.Length % 16 - 8);
        Assert.Equal(1L << 29, first.Sum());
        Assert.Equal(0, first.Select((v, i) => i % 2 == 0 ? v : -v).Sum());
        long[][] halfbands = DsdTables.HalfbandSides[k - 4].Select(FullHalfband).ToArray();
        Assert.Equal(k - 3, halfbands.Length);
        foreach (long[] taps in halfbands)
        {
            Assert.Equal(1L << 30, taps.Sum());
            Assert.Equal(3, taps.Length % 4);
        }

        int m = 1 << k;
        double fp = 200.0 / 441.0;
        double H(double x)
        {
            double h = Response(first, 1 << 29, x / m);
            double rate = m / 8.0;
            foreach (long[] taps in halfbands)
            {
                h *= Response(taps, 1 << 30, x / rate);
                rate /= 2;
            }

            return h;
        }

        double ripple = 0;
        for (int i = 0; i <= 2000; i++)
        {
            ripple = Math.Max(ripple, Math.Abs(20 * Math.Log10(Math.Abs(H(fp * i / 2000)))));
        }

        Assert.True(ripple < 0.001, $"ripple {ripple} dB");
        double worst = 0;
        for (int j = 1; j <= m / 2; j++)
        {
            for (int i = 0; i <= 600; i++)
            {
                double x = Math.Min(m / 2.0, j - fp + (2 * fp * i / 600));
                worst = Math.Max(worst, Math.Abs(H(x)));
            }
        }

        double stopband = -20 * Math.Log10(worst);
        Assert.True(stopband >= 139.9, $"stopband {stopband} dB");
        Assert.True(stopband >= DsdTables.StopbandMillidecibels[k - 4] / 1000.0 - 0.5);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void TheWorstInputStaysInsideTheIntegerRangeOfEveryStage(int k)
    {
        long[] first = FullFirst(k);
        double bound = (1L << 26) * 1.0;
        double stage = bound * first.Sum(Math.Abs) / (1L << 29);
        Assert.True(stage < (1L << 29), $"the first stage reaches {stage}");
        long largestSum = 0;
        foreach (long[] taps in DsdTables.HalfbandSides[k - 4].Select(FullHalfband))
        {
            largestSum = (long)(stage * taps.Sum(Math.Abs));
            stage = stage * taps.Sum(Math.Abs) / (1L << 30);
            Assert.True(stage < (1L << 29), $"a halfband reaches {stage}");
            Assert.True(largestSum < long.MaxValue / 2);
        }

        // The input that reaches the first stage's bound: the signs of its taps.
        var plan = Plan(k switch { 4 => 2_822_400, _ => 45_158_400 });
        int m = first.Length / 8;
        byte[] bytes = new byte[m + 20];
        for (int t = 0; t < first.Length; t++)
        {
            if (first[t] > 0)
            {
                bytes[10 + (t / 8)] |= (byte)(0x80 >> (t % 8));
            }
        }

        var capture = new Capture(plan, 1);
        capture.Write(0, [bytes], 0, bytes.Length);
        Dictionary<long, int> expected = Reference(plan, bytes);
        Assert.All(expected.Values, v => Assert.True(Math.Abs(v) < (1L << 29)));
    }

    // The hash of the outputs (as float bits) of two channels of linear congruential noise at DSD64 and DSD512, which MeasurementDeterminismTests pins.
    internal static string RawOutputHash()
    {
        // The hash of the outputs (as integers at 2^26) of two channels of linear congruential noise at DSD64 and DSD512; the same on every platform and in the NativeAOT build.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (long rate in new long[] { 2_822_400, 22_579_200 })
        {
            DsdPlan plan = Plan(rate);
            var capture = new Capture(plan, 2);
            byte[][] channels = [Noise(40000, 21), Noise(40000, 22)];
            capture.Write(0, channels, 0, 40000);
            capture.Converter.End();
            foreach (SortedDictionary<long, float> channel in capture.Channels)
            {
                foreach (float value in channel.Values)
                {
                    hash.AppendData(BitConverter.GetBytes(BitConverter.SingleToInt32Bits(value)));
                }
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
