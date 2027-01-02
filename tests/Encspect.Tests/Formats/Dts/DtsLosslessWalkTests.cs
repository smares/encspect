using System.Globalization;
using System.Numerics;
using Encspect.Formats.Dts;

namespace Encspect.Tests.Formats.Dts;

// The walk over the band data of a lossless frame (8.5.2, C.8) on hand-built segments, each bound of the walk crossed once. A segment is
// written as its fields, each a value and a width; the fixtures of dts/xll-coded cover whole frames.
public class DtsLosslessWalkTests
{
    // One channel of 24 bits, so coding parameters of 5 bits; no fixed predictor is read by the walk.
    private static XllSetFacts Set(int order = 0, int lsbSize = 0, int lsbWidth = 0, int rate = 48000) =>
        new(1, 24, 24, rate, 1, 0x1, true, true, new XllBandParameters([(byte)order], lsbSize, [(byte)lsbWidth]));

    private static byte[] Bits(params (int Value, int Width)[] fields)
    {
        string text = string.Concat(fields.Select(f => f.Width == 0 ? string.Empty : Convert.ToString(f.Value, 2).PadLeft(f.Width, '0')));
        text = text.PadRight((text.Length + 7) / 8 * 8, '0');
        return [.. Enumerable.Range(0, text.Length / 8).Select(i => byte.Parse(text.AsSpan(i * 8, 8), NumberStyles.BinaryNumber, CultureInfo.InvariantCulture))];
    }

    // Segment type 0, no Rice code, ABIT0 0, then ABIT 3 (linear codes of 4 bits): 8 samples take 6 bytes.
    private static byte[] Linear(int abit = 3, int samples = 8) => Bits([(0, 1), (0, 1), (0, 5), (abit, 5), .. Enumerable.Repeat((1, abit == 0 ? 0 : abit + 1), samples)]);

    // Segment type 0, Rice code without hybrid coding, ABIT0 = ABIT = k.
    private static byte[] Rice(int k, params (int Value, int Width)[] codes) => Bits([(0, 1), (1, 1), (0, 1), (k, 5), (k, 5), .. codes]);

    private static XllWalk Walk(byte[] data, XllSetFacts set, int samples = 8, int crcMode = 0, int segments = 1, params int[] sizes) =>
        Run(data, [set], samples, crcMode, segments, sizes.Length > 0 ? sizes : [data.Length]);

    private static XllWalk Run(byte[] data, XllSetFacts[] sets, int samples, int crcMode, int segments, int[] sizes)
    {
        var common = new XllCommon(sets.Length, data.Length, BitOperations.Log2((uint)segments), BitOperations.Log2((uint)samples), 16, crcMode, false, 8, 0, 0, true);
        return new XllWalker().Walk(data, new XllWalkPlan(sets, common, 0, data.Length, data.Length, sizes, 1), default, CancellationToken.None);
    }

    private static string? Problem(byte[] data, XllSetFacts set, int samples = 8, int crcMode = 0) => Walk(data, set, samples, crcMode).Invalid?.Detail;

    [Fact]
    public void SegmentsThatFitHaveNoProblem()
    {
        Assert.Null(Problem(Linear(), Set()));
        Assert.Null(Problem(Linear(abit: 0), Set()));
        // Codes of 0 bits fill 8 samples of k = 0 with one bits.
        Assert.Null(Problem(Rice(0, [.. Enumerable.Repeat((1, 1), 8)]), Set()));
        // Segment 1 starts with the flag that reuses segment 0's parameters; its 8 codes of 4 bits follow.
        byte[] first = Linear();
        byte[] second = Bits([(1, 1), .. Enumerable.Repeat((1, 4), 8)]);
        Assert.Null(Walk([.. first, .. second], Set(), segments: 2, sizes: [first.Length, second.Length]).Invalid);
    }

    [Fact]
    public void CodesMustEndWhereTheSegmentDoes()
    {
        byte[] data = Linear();
        Assert.Equal("the codes run past its end", Problem(data[..^1], Set()));
        Assert.StartsWith("the codes end 1 byte before the end", Problem([.. data, 0], Set()), StringComparison.Ordinal);
    }

    [Fact]
    public void Part1IsNotLongerThanTheSegment() => Assert.Equal("part 1 is longer than the segment", Problem(Linear(samples: 2), Set(order: 3), samples: 2));

    [Fact]
    public void ARiceValueHasAtMost32Bits() => Assert.Equal("a code holds a value of more than 32 bits", Problem(Rice(31, (0, 2), (1, 1), (0, 31)), Set(), samples: 1));

    [Fact]
    public void AnIsolatedSampleLiesInPart2()
    {
        // Hybrid Rice coding with isolated samples of 4 bits: 6 samples after 2 of part 1; 1 isolated sample at position 7.
        byte[] data = Bits((0, 1), (1, 1), (1, 1), (3, 5), (0, 5), (0, 5), (1, 1), (1, 1), (1, 3), (7, 3));
        Assert.Equal("an isolated sample is past the end of the segment", Problem(data, Set(order: 2)));
    }

    [Fact]
    public void AHybridRiceSegmentThatFitsHasNoProblem()
    {
        // 16 samples of k = 1, one of them listed at position 9 (in 4 bits) and coded linearly in 8 bits; the others are 0 ("10").
        byte[] data = Bits(
            [(0, 1), (1, 1), (1, 1), (7, 5), (1, 5), (1, 5), (1, 4), (9, 4), .. Enumerable.Repeat((2, 2), 9), (255, 8), .. Enumerable.Repeat((2, 2), 6)]);
        Assert.Null(Problem(data, Set(), samples: 16));
    }

    // A first set at 32 kHz gives a second one at 48 kHz segments of 12 samples, in which the width of a hybrid code's positions is not known.
    [Fact]
    public void HybridCodesOfASegmentOfNoPowerOfTwoSamplesAreNotJudged()
    {
        byte[] hybrid = Bits((0, 1), (1, 1), (1, 1), (7, 5), (1, 5), (1, 5), (0, 8));
        XllWalk walk = Run([.. Linear(), .. hybrid], [Set(rate: 32000), Set(rate: 48000)], 8, 0, 1, [Linear().Length, hybrid.Length]);
        Assert.Null(walk.Invalid);
    }

    [Fact]
    public void TheLeastSignificantPartFitsItsSize()
    {
        // 8 samples of 2 bits take 2 bytes.
        byte[] data = [.. Linear(), 0, 0];
        Assert.Null(Problem(data, Set(lsbSize: 2, lsbWidth: 2)));
        Assert.Equal("the codes of the least significant part run past its size", Problem(data[..^1], Set(lsbSize: 1, lsbWidth: 2)));
        Assert.Contains("do not hold the least significant part", Problem([0, 0], Set(lsbSize: 3, lsbWidth: 2)), StringComparison.Ordinal);
    }

    [Fact]
    public void TheCrcAtTheEndOfTheMostSignificantPartIsCompared()
    {
        byte[] msb = Linear();
        int crc = Crc16.Compute(msb);
        byte[] data = [.. msb, (byte)(crc >> 8), (byte)crc];
        Assert.Equal(new XllWalk(null, null, 1, 1, 0) { Codings = new XllCodings(0, 0, 1) }, Walk(data, Set(), crcMode: 1));
        data[3] ^= 1;
        XllWalk walk = Walk(data, Set(), crcMode: 1);
        Assert.Null(walk.Invalid);
        Assert.Equal((0, 0), (walk.CrcFailure!.Value.Segment, walk.CrcFailure.Value.Set));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AnEmptyLeastSignificantPartMayHaveItsOwnCrc(int crcMode)
    {
        byte[] msb = Linear();
        int crc = Crc16.Compute(msb);
        byte[] one = [.. msb, (byte)(crc >> 8), (byte)crc];
        byte[] two = [.. one, 0xFF, 0xFF];
        Assert.Equal(new XllWalk(null, null, 1, 1, 0) { Codings = new XllCodings(0, 0, 1) }, Walk(one, Set(), crcMode: crcMode));
        Assert.Equal(new XllWalk(null, null, 1, 1, 0) { Codings = new XllCodings(0, 0, 1) }, Walk(two, Set(), crcMode: crcMode));
        two[3] ^= 1;
        XllWalk walk = Walk(two, Set(), crcMode: crcMode);
        Assert.Null(walk.Invalid);
        Assert.NotNull(walk.CrcFailure);
        // Two other bytes behind the CRC-16 are not the CRC-16 of an empty part.
        Assert.NotNull(Walk([.. one, 0, 0], Set(), crcMode: crcMode).Invalid);
    }

    [Fact]
    public void ALaterSetsSegmentsScaleWithItsRate()
    {
        XllSetFacts first = Set();
        Assert.Null(Run([.. Linear(), .. Linear(samples: 16)], [first, Set(rate: 96000)], 8, 0, 1, [Linear().Length, Linear(samples: 16).Length]).Invalid);
        XllWalk walk = Run([.. Linear(), 0], [first, Set(rate: 44100)], 8, 0, 1, [Linear().Length, 1]);
        Assert.Contains("no whole number", walk.Invalid!.Value.Detail, StringComparison.Ordinal);
    }
}
