using System.Diagnostics;
using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;
using Encspect.Tests.Decoding;
using Encspect.Tests.Host;
using Xunit.Abstractions;

namespace Encspect.Tests.Measurement;

// Holds the measurements to the time per work unit that their budget assumes (docs/design/spectral-analysis.md, "The work budget"): each case's
// time per unit at most twice the FLAC reference's of DecoderWorkTests, for every FFT size, for one channel and for two, and for the case "an
// impulse, then silence". As in DecoderWorkTests, each round times the reference beside the case and the ratio is the median of the rounds'.
// Alone (the ComplexityTests collection) and in the nightly run only. The absolute time per sample of a channel and per unit is printed.
[Collection(nameof(ComplexityTests))]
[Trait("Category", "Nightly")]
public sealed class MeasurementWorkTests(ITestOutputHelper output)
{
    private const int Rounds = 5;

    // The most rounds of a test that goes on while its figure is over the limit.
    private const int MaxRounds = 15;

    // The measurements of steps 1 and 2, which the tests of their weights time without the loudness and the true peak of step 5.
    private const MeasurementKinds SpectrumAndLevels = MeasurementKinds.Spectrum | MeasurementKinds.Levels;

    private const double Factor = 2.0;

    // The least a timed run of Compare lasts, in seconds, and the most times it feeds the signal to get there.
    private const double MinimumRun = 0.15;

    private const int MaxPasses = 16;

    public static TheoryData<int, int> Cases()
    {
        var data = new TheoryData<int, int>();
        foreach (int channels in new[] { 2, 1 })
        {
            foreach (int rate in new[] { 8000, 22050, 44100, 88200, 176400, 352800 })
            {
                data.Add(rate, channels);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ATimePerUnitWithinTwiceTheFlacReferenceForEveryFftSizeAndChannelCount(int rate, int channels)
    {
        (double ratio, double perUnit, double perSample) = Compare(rate, channels, Signal.Noise);
        output.WriteLine($"{rate} Hz, {FftPlan.SizeFor(rate)} points, {channels} channel(s): {perSample:F2} ns a sample of a channel, {perUnit:F3} ns a unit; ratio to the reference {ratio:F2}");
        Assert.True(ratio <= Factor, $"The spectrum takes {ratio:F2} times the reference's time per unit, at most {Factor} are allowed. A weight is too low.");
    }

    // A stream of 32 channels with a pair (front left and front right, the 30 others unplaced): the pair's bins, mid and side rows and counters come on top of
    // the 32 channels' transforms, which the per-channel weight does not carry. The channels repeat two noise signals to keep the memory of the test small.
    [Theory]
    [InlineData(44100)]
    [InlineData(8000)]
    [InlineData(352800)]
    public void ATimePerUnitWithinTwiceTheFlacReferenceForAPairAmong32Channels(int rate)
    {
        Speaker[] layout = [Speaker.FrontLeft, Speaker.FrontRight, .. Enumerable.Repeat(Speaker.Discrete, 30)];
        (double ratio, double perUnit, double perSample) = Compare(rate, 32, Signal.Noise, layout: layout);
        output.WriteLine($"{rate} Hz, {FftPlan.SizeFor(rate)} points, 32 channels with a pair: {perSample:F2} ns a sample of a channel, {perUnit:F3} ns a unit; ratio to the reference {ratio:F2}");
        Assert.True(ratio <= Factor, $"The spectrum takes {ratio:F2} times the reference's time per unit, at most {Factor} are allowed. A weight is too low.");
    }

    // The same stereo stream with and without a pair (the layout names no front pair): what the pair adds per sample of a channel of it, against its charge.
    [Theory]
    [InlineData(44100)]
    [InlineData(8000)]
    [InlineData(352800)]
    public void ThePairAddsAtMostTheUnitsItIsCharged(int rate)
    {
        (double paired, _, _) = Compare(rate, 2, Signal.Noise, layout: [Speaker.FrontLeft, Speaker.FrontRight]);
        (double unpaired, _, _) = Compare(rate, 2, Signal.Noise, layout: [Speaker.Discrete, Speaker.Discrete]);
        output.WriteLine($"{rate} Hz: ratio to the reference {paired:F2} with the pair, {unpaired:F2} without");
        Assert.True(paired <= Factor);
        Assert.True(paired / unpaired <= 1 + (4.0 * StreamMeasurer.PairWeight / 25), $"The pair makes the run {paired / unpaired:F2} times as slow.");
    }

    // The replicated bands (docs/design/spectral-analysis.md, Step 9) beside the spectrum alone, per sample of the stream, in the reference's units of the round: the
    // charge is StreamMeasurer.ReplicationWeight, and noise is the worst case (every band has signal in every frame, so every pair is tested).
    [Theory]
    [InlineData(8000)]
    [InlineData(22050)]
    [InlineData(24000)]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(88200)]
    [InlineData(96000)]
    [InlineData(176400)]
    [InlineData(192000)]
    [InlineData(352800)]
    public void TheReplicatedBandsAddAtMostTwiceTheirCharge(int rate)
    {
        int[][] data = Data(2, Signal.Noise);
        const MeasurementKinds both = MeasurementKinds.Spectrum | MeasurementKinds.ReplicatedBands;
        for (int warm = 0; warm < 3; warm++)
        {
            RunOnce(rate, 2, data, MeasurementKinds.Spectrum);
            RunOnce(rate, 2, data, both);
        }

        DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
        var added = new List<double>();
        var references = new List<double>();
        for (int round = 0; round < Rounds; round++)
        {
            double reference = DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
            double spectrum = RunOnce(rate, 2, data, MeasurementKinds.Spectrum).Seconds;
            double with = RunOnce(rate, 2, data, both).Seconds;
            added.Add((with - spectrum) * 1e9 / Length);
            references.Add(reference);
        }

        DecoderWorkTests.ReleaseReference();
        double nanoseconds = Median(added);
        double units = nanoseconds / Median(references);
        int charge = StreamMeasurer.ReplicationWeight(FftPlan.SizeFor(rate));
        output.WriteLine($"{rate} Hz, {FftPlan.SizeFor(rate)} points: the replicated bands add {nanoseconds:F1} ns a sample of the stream, {units:F1} units; charged {charge}");
        Assert.True(units <= charge * Factor, $"The replicated bands take {units:F1} units a sample, {charge} are charged: the weight is too low.");
    }

    // The sort of the loudness range's short-term values, the most it ever sorts, against the units it is charged (LoudnessMeter.SortUnits) at
    // the reference's time per unit of the same round.
    [Fact]
    public void TheSortOfTheLoudnessRangeTakesNoMoreThanItsCharge()
    {
        double[] source = new double[LoudnessMeter.MaxExact];
        uint state = 12345;
        for (int i = 0; i < source.Length; i++)
        {
            state = (state * 1664525) + 1013904223;
            source[i] = 1e-7 + (state / (double)uint.MaxValue);
        }

        double[] work = new double[source.Length];
        DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
        var ratios = new List<double>();
        var times = new List<double>();
        for (int round = 0; round < Rounds + 1; round++)
        {
            double reference = DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
            source.CopyTo(work, 0);
            long start = Stopwatch.GetTimestamp();
            LoudnessMeter.SortEnergies(work, work.Length);
            double nanoseconds = Stopwatch.GetElapsedTime(start).TotalSeconds * 1e9;
            if (round > 0)
            {
                ratios.Add(nanoseconds / LoudnessMeter.SortUnits / reference);
                times.Add(nanoseconds / 1e6);
            }
        }

        DecoderWorkTests.ReleaseReference();
        output.WriteLine($"sorting {work.Length} values: {Median(times):F1} ms, ratio to its charge at the reference's time per unit {Median(ratios):F2}");
        Assert.True(Median(ratios) <= Factor, $"The sort takes {Median(ratios):F2} times its charge, at most {Factor} are allowed.");
    }

    // The two cases alternate for five rounds and each is taken at its fastest, so that the first round's warm-up and a busy moment of the machine
    // do not decide the ratio.
    [Fact]
    public void AnImpulseThenSilenceCostsAboutTheSameAsZeros()
    {
        int[][] zeroData = Data(2, Signal.Zeros);
        int[][] impulseData = Data(2, Signal.Impulse);
        RunOnce(48000, 2, zeroData);
        double zeros = double.MaxValue;
        double impulse = double.MaxValue;
        for (int round = 0; round < Rounds; round++)
        {
            zeros = Math.Min(zeros, RunOnce(48000, 2, zeroData).Seconds);
            impulse = Math.Min(impulse, RunOnce(48000, 2, impulseData).Seconds);
        }

        output.WriteLine($"zeros {zeros:F3} s, an impulse then silence {impulse:F3} s, ratio {impulse / zeros:F2}");
        Assert.True(impulse / zeros <= Factor);
    }

    // The levels beside the spectrum at the rates and channel counts where the spectrum alone is slowest per sample.
    // The figure is a small difference of two long times, so a spell in which the machine is slow for one of them can decide it (macos-15-intel read
    // 19 ns, with the spectrum alone at up to twice its usual time): more rounds follow while it is over the limit. A real slowdown stays over it.
    [Theory]
    [InlineData(22050, 1)]
    [InlineData(22050, 2)]
    [InlineData(8000, 1)]
    [InlineData(44100, 1)]
    public void TheLevelsAddAboutTwoNanosecondsToTheSpectrumAtAnyRate(int rate, int channels)
    {
        const double Limit = 8;
        int[][] data = Data(channels, Signal.Noise);
        for (int warm = 0; warm < 3; warm++)
        {
            RunOnce(rate, channels, data, MeasurementKinds.Spectrum);
            RunOnce(rate, channels, data, SpectrumAndLevels);
        }

        double spectrum = double.MaxValue;
        double both = double.MaxValue;
        double perSample = double.MaxValue;
        for (int round = 0; round < Rounds || (perSample >= Limit && round < MaxRounds); round++)
        {
            spectrum = Math.Min(spectrum, RunOnce(rate, channels, data, MeasurementKinds.Spectrum).Seconds);
            both = Math.Min(both, RunOnce(rate, channels, data, SpectrumAndLevels).Seconds);
            perSample = (both - spectrum) * 1e9 / ((long)Length * channels);
        }

        output.WriteLine($"{rate} Hz, {channels} channel(s): the spectrum alone {spectrum * 1e9 / ((long)Length * channels):F2} ns a sample, with the levels {both * 1e9 / ((long)Length * channels):F2}: the levels add {perSample:F2} ns");
        Assert.True(perSample < Limit, $"The levels add {perSample:F2} ns a sample to the spectrum.");
    }

    // The levels alone, with the Int128 accumulators: one and two channels at 16, 24 and 32 bits, noise, a full-scale square wave (every piece
    // scans for runs) and zeros (every piece is silent). The weight of 5 units (the design's estimate was 4) is held to the reference by this test, with the low bits unused per span (the Zeroed signal) in it.
    public static TheoryData<int, int, Signal> LevelsCases()
    {
        var data = new TheoryData<int, int, Signal>();
        foreach (int bits in new[] { 16, 24, 32 })
        {
            foreach (int channels in new[] { 2, 1 })
            {
                data.Add(bits, channels, Signal.Noise);
            }
        }

        data.Add(16, 2, Signal.Square);
        data.Add(24, 2, Signal.Zeros);

        // The low bits unused per span on audio where every span has a count and most blocks change it (the closing of a span is the costly part).
        data.Add(24, 2, Signal.Zeroed);
        data.Add(16, 1, Signal.Zeroed);

        // The silent stretches (step 6): quiet audio with half its samples 0 in runs of 1 to 440 (a probe lands on a zero every few samples and finds a run that
        // is no stretch), stretches of exactly 441 alternating with single samples (every probe finds a stretch), and 16-bit audio in 24 bits as a square wave at
        // 0x7FFF00 and -0x800000 (every piece scans for runs at the extreme of the bits in use).
        data.Add(16, 2, Signal.QuietZeros);
        data.Add(16, 1, Signal.Stretches);
        data.Add(24, 2, Signal.PaddedSquare);
        return data;
    }

    [Theory]
    [MemberData(nameof(LevelsCases))]
    public void TheLevelsTakeAtMostTwiceTheFlacReferencesTimePerUnit(int bits, int channels, Signal signal)
    {
        (double ratio, double perUnit, double perSample) = Compare(44100, channels, signal, MeasurementKinds.Levels, bits);
        output.WriteLine($"levels, {bits} bits, {channels} channel(s), {signal}: {perSample:F2} ns a sample of a channel, {perUnit:F3} ns a unit; ratio to the reference {ratio:F2}");
        Assert.True(ratio <= Factor, $"The levels take {ratio:F2} times the reference's time per unit, at most {Factor} are allowed. The weight is too low.");
    }

    [Fact]
    public void TheLevelsAddLittleToTheSpectrum()
    {
        (double both, _, double perSampleBoth) = Compare(44100, 2, Signal.Noise, SpectrumAndLevels, 16);
        (double spectrum, _, double perSampleSpectrum) = Compare(44100, 2, Signal.Noise, MeasurementKinds.Spectrum, 16);
        output.WriteLine($"spectrum and levels {perSampleBoth:F2} ns a sample of a channel, the spectrum alone {perSampleSpectrum:F2} ns; ratios to the reference {both:F2} and {spectrum:F2}");
        Assert.True(both <= Factor);
    }

    // A crafted Float64 stream of subnormal numbers (the PCM route of step 3 carries them): every arithmetic operation on one costs 20 to 30 times a
    // normal one, so the levels take no part of their sums (below 1e-150); the time per unit stays within twice the FLAC reference's, as normal
    // values' does.
    [Theory]
    [InlineData(1e-310)]
    [InlineData(1e-160)]
    [InlineData(0.5)]
    public void TheLevelsOfDoublesOfAnyMagnitudeTakeAtMostTwiceTheFlacReferencesTimePerUnit(double scale)
    {
        double[] data = [.. MeasurementSignals.Noise(Length, 5).Select(v => v * scale)];
        DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
        for (int warm = 0; warm < 3; warm++)
        {
            RunDoubles(data);
        }

        var ratios = new List<double>();
        var perSamples = new List<double>();
        for (int round = 0; round < Rounds; round++)
        {
            double reference = DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
            (double seconds, long units) = RunDoubles(data);
            ratios.Add(seconds * 1e9 / units / reference);
            perSamples.Add(seconds * 1e9 / Length);
        }

        DecoderWorkTests.ReleaseReference();
        output.WriteLine($"levels of doubles around {scale:E1}: {Median(perSamples):F2} ns a sample, ratio to the reference {Median(ratios):F2}");
        Assert.True(Median(ratios) <= Factor, $"The levels of doubles around {scale:E1} take {Median(ratios):F2} times the reference's time per unit.");
    }

    // The DSD to PCM converter alone, against the units it charges per byte of a channel (docs/design/dsd-to-pcm.md, "Work and memory"): DSD64's first stage and
    // 103-tap halfband, and the longest chains of DSD512 and DSD1024.
    [Theory]
    [InlineData(2_822_400)]
    [InlineData(22_579_200)]
    [InlineData(45_158_400)]
    public void TheDsdConverterTakesAtMostTwiceTheFlacReferencesTimePerUnit(long bitRate)
    {
        DsdPlan plan = DsdPlan.TryCreate(bitRate, out _)!;
        int bytes = 1 << 22;
        int[] planar = new int[bytes];
        uint state = 77;
        for (int i = 0; i < bytes; i++)
        {
            state = (state * 1664525) + 1013904223;
            planar[i] = (int)(state >> 24);
        }

        (double Seconds, long Units) Run()
        {
            long units = 0;
            var converter = new DsdConverter(plan, 1, CancellationToken.None, (_, _, _) => { }, _ => true, u =>
            {
                units += u;
                return true;
            });
            long start = Stopwatch.GetTimestamp();
            converter.Write(0, bytes, bytes, planar);
            return (Stopwatch.GetElapsedTime(start).TotalSeconds, units);
        }

        DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
        Run();
        var ratios = new List<double>();
        for (int round = 0; round < Rounds; round++)
        {
            double reference = DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
            (double seconds, long units) = Run();
            ratios.Add(seconds * 1e9 / units / reference);
        }

        DecoderWorkTests.ReleaseReference();
        output.WriteLine($"DSD at {bitRate} Hz: ratio to the reference {Median(ratios):F2}");
        Assert.True(Median(ratios) <= Factor, $"The DSD converter takes {Median(ratios):F2} times the reference's time per unit, at most {Factor} are allowed. The weight is too low.");
    }

    private static (double Seconds, long Units) RunDoubles(double[] data)
    {
        long units = 0;
        var format = new PcmFormat(44100, 1, 64, SampleFormat.Float64);
        var measurer = new StreamMeasurer(format, new MeasureOptions { Include = MeasurementKinds.Levels }, CancellationToken.None, u =>
        {
            units += u;
            return true;
        });
        long start = Stopwatch.GetTimestamp();
        for (int at = 0; at < Length; at += 4096)
        {
            measurer.Write(new PcmBlock(at, 4096, 1, 4096, data.AsSpan(at, 4096)));
        }

        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        Assert.Null(measurer.Failure);
        Assert.NotNull(measurer.Result(MeasurementStatus.Complete, null).Levels);
        return (seconds, units);
    }

    // The loudness (K-weighting and squares) and the true peak (the Annex 2 filter by oversampling) alone, against the weights of the budget: at the rates
    // where they run in the most common ways, for noise, the worst case of the true peak (nothing can be skipped), a full-scale square wave and zeros.
    public static TheoryData<MeasurementKinds, int, int, Signal> StepFiveCases()
    {
        var data = new TheoryData<MeasurementKinds, int, int, Signal>();
        foreach (int rate in new[] { 8000, 44100, 48000, 96000, 192000 })
        {
            foreach (Signal signal in new[] { Signal.Noise, Signal.Square, Signal.Zeros })
            {
                data.Add(MeasurementKinds.Loudness, rate, 2, signal);
                data.Add(MeasurementKinds.TruePeak, rate, 2, signal);
            }
        }

        data.Add(MeasurementKinds.TruePeak, 48000, 6, Signal.Noise);
        data.Add(MeasurementKinds.Loudness, 48000, 1, Signal.Impulse);
        return data;
    }

    [Theory]
    [MemberData(nameof(StepFiveCases))]
    public void TheLoudnessAndTheTruePeakTakeAtMostTwiceTheFlacReferencesTimePerUnit(MeasurementKinds kind, int rate, int channels, Signal signal)
    {
        (double ratio, double perUnit, double perSample) = Compare(rate, channels, signal, kind);
        output.WriteLine($"{kind}, {rate} Hz, {channels} channel(s), {signal}: {perSample:F2} ns a sample of a channel, {perUnit:F3} ns a unit; ratio to the reference {ratio:F2}");
        Assert.True(ratio <= Factor, $"{kind} takes {ratio:F2} times the reference's time per unit, at most {Factor} are allowed. The weight is too low.");
    }

    [Fact]
    public void AllTheKindsTogetherStayWithinTwiceTheReference()
    {
        (double ratio, double perUnit, double perSample) = Compare(44100, 2, Signal.Noise, MeasurementSets.All);
        output.WriteLine($"everything, 44.1 kHz stereo noise: {perSample:F2} ns a sample of a channel, {perUnit:F3} ns a unit; ratio to the reference {ratio:F2}");
        Assert.True(ratio <= Factor);
    }

    // Blocks of 1, 4, 16 and 64 samples (the smallest FLAC frame is 16; 64 is where the time per unit peaked): the fixed charge per block and measured channel
    // (StreamMeasurer.BlockUnitsPerChannel) keeps the time per unit within the same bound as for blocks of 4,096.
    public static TheoryData<MeasurementKinds, int, int> SmallBlockCases()
    {
        var data = new TheoryData<MeasurementKinds, int, int>();
        foreach (int block in new[] { 1, 4, 16, 64 })
        {
            foreach (int channels in new[] { 1, 2 })
            {
                data.Add(MeasurementKinds.Levels, block, channels);
                data.Add(MeasurementSets.All, block, channels);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SmallBlockCases))]
    public void ABlockOfAFewSamplesTakesAtMostTwiceTheFlacReferencesTimePerUnit(MeasurementKinds kinds, int block, int channels)
    {
        (double ratio, double perUnit, double perSample) = Compare(44100, channels, Signal.Noise, kinds, block: block);
        output.WriteLine($"{kinds}, blocks of {block}, {channels} channel(s): {perSample:F2} ns a sample of a channel, {perUnit:F3} ns a unit; ratio to the reference {ratio:F2}");
        Assert.True(ratio <= Factor, $"Blocks of {block} samples take {ratio:F2} times the reference's time per unit, at most {Factor} are allowed. The charge per block is too low.");
    }

    public enum Signal
    {
        Noise,
        Zeros,
        Impulse,
        Square,

        // Noise whose lowest 3 to 8 bits are zeroed in each block of 512 samples (lossyWAV-like): every span has a count and many change it.
        Zeroed,

        // Samples of 1 and 0 in runs of 1 to 440 zeros (the minimum at 44.1 kHz is 441), then single samples; stretches of exactly 441 zero frames between single samples.
        QuietZeros,
        Stretches,

        // A square wave between 2^(bits - 1) - 256 and -2^(bits - 1): the extremes of audio with 8 low bits unused.
        PaddedSquare,
    }

    private const int Length = 1 << 21;

    private static int[][] Data(int channels, Signal signal, int bits = 16)
    {
        var data = new int[channels][];
        for (int c = 0; c < channels; c++)
        {
            // Beyond 8 channels the signals repeat, to keep the test's memory small.
            if (c >= 8)
            {
                data[c] = data[c % 8];
                continue;
            }

            data[c] = signal switch
            {
                Signal.Noise => MeasurementSignals.ToIntegers(MeasurementSignals.Noise(Length, (uint)(c + 1)), bits),
                Signal.Zeros => new int[Length],
                Signal.Zeroed => MeasurementSpanTests.Zeroed(1, Length, 512, 1 << (bits - 3), (uint)(c + 1))[0],
                Signal.Square => [.. Enumerable.Range(0, Length).Select(i => (i / 200) % 2 == 0 ? (1 << (bits - 1)) - 1 : -(1 << (bits - 1)))],
                Signal.PaddedSquare => [.. Enumerable.Range(0, Length).Select(i => (i / 200) % 2 == 0 ? (1 << (bits - 1)) - 256 : -(1 << (bits - 1)))],
                Signal.QuietZeros => ZeroRuns(Length, 440, (uint)c + 1),
                Signal.Stretches => Stretches(Length, 441),
                _ => Impulse(Length),
            };
        }

        return data;
    }

    // The median of the rounds' ratios of the case's time per unit to the reference's of the same round, and the median time per unit and per sample.
    private static (double Ratio, double PerUnit, double PerSample) Compare(int rate, int channels, Signal signal, MeasurementKinds? kinds = null, int bits = 16, int block = 4096, Speaker[]? layout = null)
    {
        int[][] data = Data(channels, signal, bits);
        DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();

        // Three runs before the timed rounds: the library's vector routines (the scan for samples that are not 0) start as precompiled code and are
        // compiled again once they are hot, which the first two tests of a process would otherwise time.
        double warmSeconds = 0;
        for (int warm = 0; warm < 3; warm++)
        {
            warmSeconds = RunOnce(rate, channels, data, kinds, bits, block: block, layout: layout).Seconds;
        }

        // A run of a few milliseconds (the levels) is decided by one scheduler hiccup or a collection, so each timed run covers the signal as
        // many times as it takes to last MinimumRun, by the last warm-up run's time.
        int passes = (int)Math.Clamp(Math.Ceiling(MinimumRun / warmSeconds), 1, MaxPasses);

        var ratios = new List<double>();
        var perUnits = new List<double>();
        var perSamples = new List<double>();
        for (int round = 0; round < Rounds; round++)
        {
            double reference = DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
            (double seconds, long units, long samples) = RunOnce(rate, channels, data, kinds, bits, passes, block, layout);
            double perUnit = seconds * 1e9 / units;
            ratios.Add(perUnit / reference);
            perUnits.Add(perUnit);
            perSamples.Add(seconds * 1e9 / samples);
        }

        DecoderWorkTests.ReleaseReference();
        return (Median(ratios), Median(perUnits), Median(perSamples));
    }

    private static double Median(List<double> values)
    {
        double[] sorted = [.. values.Order()];
        return sorted[sorted.Length / 2];
    }

    private static (double Seconds, long Units, long Samples) RunOnce(int rate, int channels, int[][] data, MeasurementKinds? kinds = null, int bits = 16, int passes = 1, int block = 4096, Speaker[]? layout = null)
    {
        long units = 0;
        var format = new PcmFormat(rate, channels, bits, SampleFormat.Integer) { ChannelLayout = layout };
        var measurer = new StreamMeasurer(format, new MeasureOptions { Include = kinds }, CancellationToken.None, u =>
        {
            units += u;
            return true;
        });
        int[] planar = new int[channels * block];
        long start = Stopwatch.GetTimestamp();
        for (int pass = 0; pass < passes; pass++)
        {
            for (int at = 0; at < Length; at += block)
            {
                for (int c = 0; c < channels; c++)
                {
                    data[c].AsSpan(at, block).CopyTo(planar.AsSpan(c * block, block));
                }

                measurer.Write(new PcmBlock((long)pass * Length + at, block, channels, block, planar));
            }
        }

        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;

        // The figures at the end (the grid's quantization) cost about 20 ms whatever the stream's length and are not timed.
        StreamMeasurements result = measurer.Result(MeasurementStatus.Complete, null);
        Assert.Null(measurer.Failure);
        Assert.True(kinds is null || (kinds & MeasurementKinds.Spectrum) == 0 || result.Spectrum!.Frames > 0);
        Assert.True(kinds is null || (kinds & MeasurementKinds.Levels) == 0 || result.Levels is not null);
        return (seconds, units, (long)Length * channels * passes);
    }

    private static int[] ZeroRuns(int length, int longest, uint seed)
    {
        var random = new Random((int)seed);
        int[] values = new int[length];
        bool isZero = false;
        for (int i = 0; i < length; isZero = !isZero)
        {
            int run = random.Next(1, longest + 1);
            for (int k = 0; k < run && i < length; k++, i++)
            {
                values[i] = isZero ? 0 : 1 + (random.Next(3) - 1) * (i % 2);
            }
        }

        return values;
    }

    private static int[] Stretches(int length, int minimum)
    {
        int[] values = new int[length];
        for (int i = 0; i < length; i += minimum + 1)
        {
            values[i] = 7;
        }

        return values;
    }

    private static int[] Impulse(int length)
    {
        int[] values = new int[length];
        values[1000] = 30000;
        return values;
    }
}
