using Encspect.Formats.Ac3.Decoding;

namespace Encspect.Tests.Formats.Ac3;

// Transient pre-noise processing (A/52:2018 Annex E 3.7.2): the samples before the transient are replaced by a copy of those before the pre-noise, cross-faded at both ends.
public class PreNoiseTests
{
    private static float[] Signal(int count)
    {
        var random = new Random(7);
        var signal = new float[count];
        for (int i = 0; i < count; i++)
        {
            signal[i] = (float)((random.NextDouble() * 2) - 1);
        }

        return signal;
    }

    private static float[] Run(float[] signal, int chunk, (long Location, int Length)[] transients, out int emissions)
    {
        var output = new float[signal.Length];
        int count = 0;
        long next = 0;
        var pre = new PreNoise(1, (first, planar, length) =>
        {
            Assert.Equal(next, first);
            Array.Copy(planar, 0, output, (int)first, length);
            next += length;
            count++;
        }, _ => { });
        foreach ((long location, int length) in transients)
        {
            pre.Add(0, location, length);
        }

        for (int at = 0; at < signal.Length; at += chunk)
        {
            pre.Append(at, signal.AsSpan(at, chunk).ToArray(), chunk);
        }

        pre.Flush();
        Assert.Equal(signal.Length, next);
        emissions = count;
        return output;
    }

    [Theory]
    [InlineData(256)]
    [InlineData(1536)]
    public void A_correction_replaces_the_samples_before_the_transient_with_those_before_the_pre_noise(int chunk)
    {
        float[] signal = Signal(6144);
        const long location = 3000;
        const int length = 50;
        float[] output = Run(signal, chunk, [(location, length)], out _);

        long blockStart = ((location / 256) - 1) * 256;
        long pn = location - blockStart;
        long total = pn + length + 256;
        long start = location - total;
        long source = location - (512 + (2 * pn));
        for (long n = 0; n < signal.Length; n++)
        {
            if (n < start || n >= location)
            {
                Assert.Equal(signal[n], output[n]);
            }
            else if (n >= start + 256 && n < location - 128)
            {
                Assert.Equal(signal[source + (n - start)], output[n]);
            }
        }

        // The fade in is the Hanning window 0.5 * (1 - cos(pi * (n + 0.5) / 256)) between the decoded sample and the copy, the fade out its complement over the last 128 samples.
        const int first = 10;
        float fadeIn = (float)(0.5 * (1.0 - Math.Cos(Math.PI * (first + 0.5) / 256)));
        Assert.Equal((signal[start + first] * (1 - fadeIn)) + (signal[source + first] * fadeIn), output[start + first], 5);
        const int tail = 20;
        float fadeInEnd = (float)(0.5 * (1.0 - Math.Cos(Math.PI * (tail + 0.5) / 128)));
        long last = start + total - 128 + tail;
        Assert.Equal((signal[last] * fadeInEnd) + (signal[source + (last - start)] * (1 - fadeInEnd)), output[last], 5);
    }

    [Fact]
    public void A_transient_in_a_later_frame_waits_for_its_samples_and_the_output_stays_complete()
    {
        float[] signal = Signal(8192);
        float[] early = Run(signal, 1536 / 6, [(6000, 100)], out _);
        float[] late = Run(signal, 8192 / 4, [(6000, 100)], out _);
        Assert.Equal(early, late);
    }

    [Fact]
    public void A_correction_that_needs_samples_that_are_not_there_is_dropped()
    {
        float[] signal = Signal(2048);
        float[] output = Run(signal, 256, [(300, 40), (100000, 40)], out _);
        Assert.Equal(signal, output);
    }

    // The last frame states a transient just past the end: its correction would rewrite samples that are written, and cannot be made.
    [Fact]
    public void A_correction_of_a_transient_past_the_end_holds_no_samples_back()
    {
        float[] signal = Signal(8192);
        float[] output = Run(signal, 256, [(8192 + 64, 40)], out _);
        Assert.Equal(signal, output);
    }

    // A frame that failed its checksum leaves its output damaged: a correction of a later transient that copies from it makes the corrected samples depend on it, which are
    // reported before they leave, and one that reads only undamaged samples reports nothing.
    [Theory]
    [InlineData(3000L, true)]
    [InlineData(5400L, false)]
    public void A_correction_that_reads_damaged_samples_reports_what_it_writes(long location, bool depends)
    {
        float[] signal = Signal(6144);
        var spans = new List<(long First, long Samples)>();
        long next = 0;
        long reportedBeforeEmit = -1;
        var pre = new PreNoise(1, (first, planar, length) =>
        {
            Assert.Equal(next, first);
            next += length;
            reportedBeforeEmit = spans.Count == 0 ? -1 : spans[^1].First + spans[^1].Samples;
        }, _ => { }, (first, samples, _) => spans.Add((first, samples)));
        // The damaged frame is [2304, 3840) and the block after it; the correction at 3000 reads [1608, 2560); the one at 5400 reads from 4328 on.
        pre.MarkDamaged(2304, 2304 + 1536 + 256);
        pre.Add(0, location, 50);
        for (int at = 0; at < signal.Length; at += 256)
        {
            pre.Append(at, signal.AsSpan(at, 256).ToArray(), 256);
        }

        pre.Flush();
        long blockStart = ((location / 256) - 1) * 256;
        long total = (location - blockStart) + 50 + 256;
        if (depends)
        {
            // Reported as the samples leave, in pieces that run on from one to the next.
            Assert.Equal(location - total, spans[0].First);
            for (int i = 1; i < spans.Count; i++)
            {
                Assert.Equal(spans[i - 1].First + spans[i - 1].Samples, spans[i].First);
            }

            Assert.Equal(total, spans.Sum(x => x.Samples));
            Assert.True(reportedBeforeEmit >= location - 128);
        }
        else
        {
            Assert.Empty(spans);
        }
    }

    // A correction that reads the output of one that read damaged samples depends on them too, though it reads none of the damaged ones itself; and a transient of a damaged frame
    // makes its correction dependent whatever it reads.
    [Fact]
    public void A_chained_correction_and_a_damaged_transient_report_what_they_write()
    {
        float[] signal = Signal(6144);
        var spans = new List<(long First, long Samples)>();
        var pre = new PreNoise(1, (_, _, _) => { }, _ => { }, (first, samples, _) => spans.Add((first, samples)));
        pre.MarkDamaged(1000, 1500);
        pre.Add(0, 2000, 50);
        pre.Add(0, 2816, 50);
        pre.Add(0, 4500, 50, isDamaged: true);
        for (int at = 0; at < signal.Length; at += 256)
        {
            pre.Append(at, signal.AsSpan(at, 256).ToArray(), 256);
        }

        pre.Flush();
        bool Covered(long position) => spans.Any(x => position >= x.First && position < x.First + x.Samples);
        // [1230, 2000), [2254, 2816) and [4500 - (pn + 50 + 256), 4500), pn = 256 + 4500 % 256 = 404.
        for (long n = 1230; n < 2000; n++) Assert.True(Covered(n), $"{n}");
        for (long n = 2254; n < 2816; n++) Assert.True(Covered(n), $"{n}");
        for (long n = 3790; n < 4500; n++) Assert.True(Covered(n), $"{n}");
        Assert.Equal(770 + 562 + 710, spans.Sum(x => x.Samples));
    }

    // A frame whose own CRC fails is written as silence (Annex E 3.2) and its transient data is not used: the Reach (1,024) samples before it, which that data could have rewritten,
    // are reported as dependent on the failed frame, whatever its damaged fields state, in front of the samples they hold.
    [Fact]
    public void A_silenced_frame_reports_the_reach_before_it_as_dependent()
    {
        float[] signal = Signal(6144);
        var output = new float[signal.Length];
        var spans = new List<(long First, long Samples)>();
        var pre = new PreNoise(1, (first, planar, length) => Array.Copy(planar, 0, output, (int)first, length), _ => { }, (first, samples, _) => spans.Add((first, samples)));
        pre.MarkSilenced([0], 4608, 6144);
        for (int at = 0; at < signal.Length; at += 256)
        {
            pre.Append(at, signal.AsSpan(at, 256).ToArray(), 256);
        }

        pre.Flush();
        Assert.Equal(signal, output);
        Assert.Equal(1024, spans.Sum(x => x.Samples));
        Assert.Equal(3584, spans.Min(x => x.First));
        Assert.Equal(4608, spans.Max(x => x.First + x.Samples));
    }

    // The reach is cut at the start of the stream.
    [Fact]
    public void The_reach_before_a_silenced_frame_stops_at_the_start_of_the_stream()
    {
        float[] signal = Signal(2048);
        var spans = new List<(long First, long Samples)>();
        var pre = new PreNoise(1, (first, planar, length) => { }, _ => { }, (first, samples, _) => spans.Add((first, samples)));
        pre.MarkSilenced([0], 512, 2048);
        for (int at = 0; at < signal.Length; at += 256)
        {
            pre.Append(at, signal.AsSpan(at, 256).ToArray(), 256);
        }

        pre.Flush();
        Assert.Equal(512, spans.Sum(x => x.Samples));
        Assert.Equal(0, spans.Min(x => x.First));
        Assert.Equal(512, spans.Max(x => x.First + x.Samples));
    }

    // A correction of the frame before, with intact data, may write into the silenced frame: the samples there stay zero.
    [Fact]
    public void A_correction_does_not_write_into_a_silenced_frame()
    {
        float[] signal = Signal(6144);
        for (int n = 4608; n < 6144; n++)
        {
            signal[n] = 0f;
        }

        var output = new float[signal.Length];
        var pre = new PreNoise(1, (first, planar, length) => Array.Copy(planar, 0, output, (int)first, length), _ => { });
        pre.MarkSilenced([0], 4608, 6144);
        // The transient at 4700 lies in block 18, so pn = 4700 - 17 * 256 = 348 and the correction writes [4046, 4700), 92 samples of it inside the silenced frame.
        pre.Add(0, 4700, 50);
        for (int at = 0; at < signal.Length; at += 256)
        {
            pre.Append(at, signal.AsSpan(at, 256).ToArray(), 256);
        }

        pre.Flush();
        Assert.NotEqual(signal[4100..4600], output[4100..4600]);
        Assert.All(output[4608..6144], x => Assert.Equal(0f, x));
    }

    // The reach stops at a gap: a run that starts after one begins at its first sample, and the reach before a silenced frame two blocks into it is clipped there.
    [Fact]
    public void The_reach_before_a_silenced_frame_stops_at_a_gap()
    {
        float[] signal = Signal(2048);
        var spans = new List<(long First, long Samples)>();
        var pre = new PreNoise(1, (first, planar, length) => { }, _ => { }, (first, samples, _) => spans.Add((first, samples)));
        for (int at = 0; at < 1024; at += 256)
        {
            pre.Append(at, signal.AsSpan(at, 256).ToArray(), 256);
        }

        pre.Flush();
        pre.MarkSilenced([0], 6144, 7680);
        for (int at = 5632; at < 7680; at += 256)
        {
            pre.Append(at, signal.AsSpan(at - 5632, 256).ToArray(), 256);
        }

        pre.Flush();
        Assert.Equal(512, spans.Sum(x => x.Samples));
        Assert.Equal(5632, spans.Min(x => x.First));
        Assert.Equal(6144, spans.Max(x => x.First + x.Samples));
    }

    // After a gap a correction copies from before it, which is not there: an undamaged decode makes it, so what it would write is left out, and so is what a correction reads
    // of that (docs/design/measured-bound.md). The lost frame may have held a correction of its own, which reaches back Reach samples before it.
    [Theory]
    [InlineData("LostUnit", 2)]
    [InlineData("LostUnit", 10)]
    [InlineData("FlippedUnit", 8)]
    public void WhatIsMeasuredAroundADamagedFrameIsTheUndamagedDecode(string kind, int unit)
    {
        var bench = new DamageBench("eac3-signal-transient.eac3", File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ac3", "eac3-signal-transient.eac3")), "e-ac-3");
        DamageOutcome outcome = bench.Apply(new Damage(Enum.Parse<DamageKind>(kind), unit, unit * 31));
        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }
}
