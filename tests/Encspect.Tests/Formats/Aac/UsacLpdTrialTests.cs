using Encspect.Core;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;
using Encspect.Tests.Decoding;
using Encspect.Tests.Support;

namespace Encspect.Tests.Formats.Aac;

// The trial decoders of the linear prediction domain core (docs/design/measured-bound.md, "Recursive decoders"): what they end early, and what they never end.
public class UsacLpdTrialTests
{
    private const int Lines = 1024;

    // Speech-like audio with no frame of the other core: after a lost unit the core's filter and memory stay unknown to the end of the six seconds (82,000 samples and more of
    // 94,208 at these units) unless the trial decoders agree.
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public void AfterALostUnitMeasuringStartsAgainOnceTheTrialDecodersAgree(int unit)
    {
        var bench = new DamageBench("xaac-lpd-long.m4a", File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-lpd-long.m4a")), "usac");

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.LostPacket, unit, 0));

        Assert.InRange(outcome.LeftOut, 1, 30_000);
        Assert.True(outcome.LargestInStep <= DamageRule.MaximumLsb, $"{outcome.LargestInStep} LSB off");
    }

    // The trial decoders are built at a loss: a stream without damage charges no trial work.
    [Fact]
    public void AStreamWithoutDamageRunsNoTrials()
    {
        var decoder = new CountingDecoder(new UsacDecoder());
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [.. DefaultParsers.Decoders.Select(d => d is UsacDecoder ? decoder : d)]);

        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-lpd-long.m4a"));
        analyzer.Analyze("xaac-lpd-long.m4a", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink() } });

        Assert.True(decoder.Units > 0);
        Assert.Equal(0, decoder.TrialUnits);
    }

    // Trial decoders agree in silence whatever the core's memory holds, so silence ends no wait.
    [Fact]
    public void SilenceEndsNoWait()
    {
        var lpd = new UsacLpd(Lines, 48000);
        var trial = new UsacLpdTrial(Lines, 48000);
        var output = new float[Lines];
        var tail = new float[Lines];
        int[] silence = UsacLpdWithheldTests.Slot([3, 3, 3, 3], [1024, 0, 0, 0], 0, isFirst: false);
        lpd.DistrustMemory();
        uint seed = 0x3039;
        for (int frame = 0; frame < 200; frame++)
        {
            bool isTried = trial.Prepare(lpd, lpd.TakeDistrusted(), isAtStart: false, isUntrusted: false, afterLpd: frame > 0);
            uint before = seed;
            lpd.Decode(silence, ref seed, frame > 0, tail, false, output);
            // Still running, so the trials have not agreed and the core was never told to trust its state. The first frame builds its memories anew: no trials beside it.
            Assert.Equal(frame > 0, isTried);
            // In the units of 16-bit PCM, as the core writes; the trials compare what the frame decoder scales down.
            // Under the 256 LSB of the blocks the trials do not count.
            Assert.All(output, sample => Assert.InRange(sample, -255f, 255f));
            for (int i = 0; i < output.Length; i++)
            {
                output[i] *= 1f / 32768f;
            }

            if (isTried)
            {
                trial.Compare(silence, before, true, tail, false, output);
            }
        }
    }
}
