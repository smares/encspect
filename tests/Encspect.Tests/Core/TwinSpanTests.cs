using Encspect.Core;

namespace Encspect.Tests.Core;

// The test the decodes of a span must pass before the audio is measured again (docs/design/measured-bound.md, "Recursive decoders"), at 1,000 samples per second: 100 ms are
// 100 samples. In blocks of 40, each of the rounds before the last takes 120 samples and the last 100.
public class TwinSpanTests
{
    private const int Block = 40;
    // Two, one more than the decoders set, so that the count is tested and not one disturbance alone.
    private const int Rounds = 2;

    private const int AllRounds = (120 * Rounds) + 100;

    // Compares one block: the second twin differs by 2 where apart says so and by 1 elsewhere, the first twin by nothing, and the signal is 10.
    private static int Compare(TwinSpan span, long position, Func<long, bool>? apart = null, int signal = 1000, bool mayEnd = true, bool codesSignal = true)
    {
        int[] written = [.. Enumerable.Repeat(signal, Block)];
        int[][] twins = [[.. written], [.. written.Select((value, i) => value + (apart?.Invoke(position + i) == true ? 2 : 1))]];
        return span.Compare(position, 0, Block, codesSignal, mayEnd, written, twins, Block, 1, 1);
    }

    // The position up to which a span fed from start on leaves samples out.
    private static long MeasuredFrom(TwinSpan span, long start, long end, Func<long, bool>? apart = null, int signal = 1000, bool codesSignal = true)
    {
        long measuredFrom = start;
        for (long at = start; at < end && span.IsOpen; at += Block)
        {
            int left = Compare(span, at, apart, signal, codesSignal: codesSignal);
            if (left > 0)
            {
                measuredFrom = at + left;
            }
        }

        return measuredFrom;
    }

    private static TwinSpan Open()
    {
        var span = new TwinSpan(1000, Rounds);
        span.Open();
        return span;
    }

    [Fact]
    public void AHundredMillisecondsOfAgreementInEveryRoundEndTheSpan()
    {
        TwinSpan span = Open();
        Assert.Equal(1000 + AllRounds, MeasuredFrom(span, 1000, 2000));
        Assert.False(span.IsOpen);
    }

    // Apart at sample 90: the 100 ms run from 91 to 190.
    [Fact]
    public void ADifferenceOfAnyTwinStartsTheHundredMillisecondsAgain() => Assert.Equal(AllRounds + 80, MeasuredFrom(Open(), 0, 1000, position => position == 90));

    // Loud or not: noise at one rounded level, which decoders in different states can make alike.
    [Fact]
    public void BlocksThatCodeNoSignalDoNotCount()
    {
        TwinSpan span = Open();
        Assert.Equal(1000, MeasuredFrom(span, 0, 1000, codesSignal: false));
        Assert.True(span.IsOpen);
        Assert.Equal(1000 + AllRounds, MeasuredFrom(span, 1000, 3000));
    }

    [Fact]
    public void QuietBlocksDoNotCount()
    {
        TwinSpan span = Open();
        Assert.Equal(1000, MeasuredFrom(span, 0, 1000, signal: 255));
        Assert.True(span.IsOpen);
        Assert.Equal(1000 + AllRounds, MeasuredFrom(span, 1000, 3000, signal: 256));
    }

    // 80 samples count, the quiet pause keeps them, and 20 more make the first round's 100.
    [Fact]
    public void AQuietPauseKeepsWhatAgreedBeforeIt()
    {
        TwinSpan span = Open();
        Assert.Equal(80, MeasuredFrom(span, 0, 80));
        Assert.Equal(480, MeasuredFrom(span, 80, 480, signal: 0));
        Assert.Equal(480 + AllRounds - 80, MeasuredFrom(span, 480, 1000));
    }

    [Fact]
    public void ADifferenceInAQuietPauseStartsAgain()
    {
        TwinSpan span = Open();
        Assert.Equal(80, MeasuredFrom(span, 0, 80));
        Assert.Equal(480, MeasuredFrom(span, 80, 480, position => position == 90, signal: 0));
        Assert.Equal(480 + AllRounds, MeasuredFrom(span, 480, 1000));
    }

    [Fact]
    public void TheSpanGoesOnWhileTheDecoderKnowsOfAMemoryThatDoesNotShow()
    {
        TwinSpan span = Open();
        for (long at = 0; at < 400; at += Block)
        {
            Assert.Equal(Block, Compare(span, at, mayEnd: false));
        }

        Assert.Equal(400 + AllRounds - 80, MeasuredFrom(span, 400, 1000));
    }

    [Fact]
    public void ASecondLossStartsTheSpanAgain()
    {
        TwinSpan span = Open();
        Assert.Equal(80, MeasuredFrom(span, 0, 80));
        span.Open();
        Assert.Equal(80 + AllRounds, MeasuredFrom(span, 80, 1000));
    }

    [Fact]
    public void AStreamThatEndsInsideTheSpanIsNotMeasuredToItsEnd()
    {
        TwinSpan span = Open();
        Assert.Equal(80, MeasuredFrom(span, 0, 80));
        Assert.True(span.IsOpen);
    }

    [Fact]
    public void EachRoundIsAskedForOnceAndItsStepsDiffer()
    {
        TwinSpan span = Open();
        var rounds = new List<int>();
        for (long at = 0; at < 1000 && span.IsOpen; at += Block)
        {
            Compare(span, at);
            if (span.TakeRound(out int round))
            {
                rounds.Add(round);
            }
        }

        Assert.Equal(Enumerable.Range(1, Rounds), rounds);
        int[][] steps = [.. Enumerable.Range(1, 2).Select(round => Enumerable.Range(0, 100).Select(i => TwinSpan.Step(0, round, i, 8)).ToArray())];
        Assert.All(steps, one => Assert.True(one.Min() == -8 && one.Max() == 8));
        Assert.NotEqual(steps[0], steps[1]);
    }

    [Fact]
    public void NothingIsLeftOutWithoutALoss() => Assert.Equal(0, Compare(new TwinSpan(1000, Rounds), 0, _ => true));

    [Fact]
    public void TheTwoDisturbancesAreLoudAndDiffer()
    {
        double[][] both = [.. Enumerable.Range(0, TwinSpan.Twins).Select(twin => Enumerable.Range(0, 320).Select(i => TwinSpan.Disturbance(twin, i)).ToArray())];
        Assert.All(both, one => Assert.True(one.Max() > 0.99 && one.Min() < -0.99));
        Assert.NotEqual(both[0], both[1]);
    }
}
