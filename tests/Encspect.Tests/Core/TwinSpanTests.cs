using Encspect.Core;

namespace Encspect.Tests.Core;

// The test the decodes of a span must pass before the audio is measured again (docs/design/measured-bound.md, "Recursive decoders"), at 1,000 samples per second: 100 ms are
// 100 samples.
public class TwinSpanTests
{
    private const int Block = 40;

    // Compares one block: the second twin differs by 2 where apart says so and by 1 elsewhere, the first twin by nothing, and the signal is 10.
    private static int Compare(TwinSpan span, long position, Func<long, bool>? apart = null, bool codesSignal = true, int signal = 10, bool mayEnd = true)
    {
        int[] written = [.. Enumerable.Repeat(signal, Block)];
        int[][] twins = [[.. written], [.. written.Select((value, i) => value + (apart?.Invoke(position + i) == true ? 2 : 1))]];
        return span.Compare(position, 0, Block, codesSignal, mayEnd, written, twins, Block, 1, 1);
    }

    // The position up to which a span fed from start on leaves samples out.
    private static long MeasuredFrom(TwinSpan span, long start, long end, Func<long, bool>? apart = null, bool codesSignal = true)
    {
        long measuredFrom = start;
        for (long at = start; at < end && span.IsOpen; at += Block)
        {
            int left = Compare(span, at, apart, codesSignal);
            if (left > 0)
            {
                measuredFrom = at + left;
            }
        }

        return measuredFrom;
    }

    private static TwinSpan Open()
    {
        var span = new TwinSpan(1000);
        span.Open();
        return span;
    }

    [Fact]
    public void AHundredMillisecondsOfAgreementEndTheSpan()
    {
        TwinSpan span = Open();
        Assert.Equal(1100, MeasuredFrom(span, 1000, 2000));
        Assert.False(span.IsOpen);
    }

    // Apart at sample 90: the 100 ms run from 91 to 190.
    [Fact]
    public void ADifferenceOfAnyTwinStartsTheHundredMillisecondsAgain() => Assert.Equal(191, MeasuredFrom(Open(), 0, 1000, position => position == 90));

    [Fact]
    public void FramesWithoutASignalAndSilenceDoNotCount()
    {
        TwinSpan span = Open();
        Assert.Equal(1000, MeasuredFrom(span, 0, 1000, codesSignal: false));
        for (long at = 1000; at < 2000; at += Block)
        {
            Assert.Equal(Block, Compare(span, at, signal: 0));
        }

        Assert.True(span.IsOpen);
        Assert.Equal(2100, MeasuredFrom(span, 2000, 4000));
    }

    [Fact]
    public void TheSpanGoesOnWhileTheDecoderKnowsOfAMemoryThatDoesNotShow()
    {
        TwinSpan span = Open();
        for (long at = 0; at < 400; at += Block)
        {
            Assert.Equal(Block, Compare(span, at, mayEnd: false));
        }

        Assert.Equal(1, Compare(span, 400));
        Assert.False(span.IsOpen);
    }

    [Fact]
    public void ASecondLossStartsTheSpanAgain()
    {
        TwinSpan span = Open();
        Assert.Equal(80, MeasuredFrom(span, 0, 80));
        span.Open();
        Assert.Equal(180, MeasuredFrom(span, 80, 1000));
    }

    [Fact]
    public void AStreamThatEndsInsideTheSpanIsNotMeasuredToItsEnd()
    {
        TwinSpan span = Open();
        Assert.Equal(80, MeasuredFrom(span, 0, 80));
        Assert.True(span.IsOpen);
    }

    [Fact]
    public void NothingIsLeftOutWithoutALoss() => Assert.Equal(0, Compare(new TwinSpan(1000), 0, _ => true));

    [Fact]
    public void TheTwoDisturbancesAreLoudAndDiffer()
    {
        double[][] both = [.. Enumerable.Range(0, TwinSpan.Twins).Select(twin => Enumerable.Range(0, 320).Select(i => TwinSpan.Disturbance(twin, i)).ToArray())];
        Assert.All(both, one => Assert.True(one.Max() > 0.99 && one.Min() < -0.99));
        Assert.NotEqual(both[0], both[1]);
    }
}
