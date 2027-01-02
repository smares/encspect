using System.Numerics;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The de-emphasis of the header's emphasis field (docs/formats/mpeg-audio.md, "Decoding"). The streams of a set in tests/fixtures/mpeg-audio/emphasis differ in that field only, so
// the decoded PCM of a flagged stream must be that of its none stream put through the filter, which this test computes from the analog definitions (50/15 microseconds: unity at 0 Hz and
// 15/50 above; CCITT J.17: the inverse of the pre-emphasis whose insertion loss ITU-T J.17 gives as 10 log10((75 + (w / 3000)^2) / (1 + (w / 3000)^2)) dB) with the coefficients
// of DeEmphasis.Create, in the other direct form. The bounds on how close those coefficients come to the analog curves are the standard's: J.17 allows 0.25 dB with the levels
// at 800 Hz made to coincide.
public class MpegDeEmphasisTests
{
    private const int None = 0;
    private const int Microseconds5015 = 1;
    private const int Reserved = 2;
    private const int CcittJ17 = 3;
    private const int FrameSamples = 384;
    private const int SegmentFrames = 6;

    private sealed class Collector : IPcmSink
    {
        public List<float>[] Channels { get; private set; } = [];

        public bool IsContiguous { get; private set; } = true;

        // The position of the first sample written after a gap in the positions (the withheld samples), -1 where there is none.
        public long FirstAfterGap { get; private set; } = -1;

        public void Write(PcmBlock block)
        {
            if (Channels.Length == 0)
            {
                Channels = [.. Enumerable.Range(0, block.Channels).Select(_ => new List<float>())];
            }

            if (block.Position > Channels[0].Count)
            {
                IsContiguous = false;
                FirstAfterGap = block.Position;
                foreach (List<float> channel in Channels)
                {
                    channel.AddRange(new float[block.Position - channel.Count]);
                }
            }

            IsContiguous &= block.Position == Channels[0].Count;
            for (int c = 0; c < block.Channels; c++)
            {
                Channels[c].AddRange(block.Floats.Slice(c * block.Stride, block.Length).ToArray());
            }
        }

        public void End(long samples)
        {
        }
    }

    private static float[][] Decode(string fixture, out Report report) => Decode(fixture, out report, out long firstAfterGap, requireContiguous: true);

    // The positions skipped by withheld samples are zero in the result; firstAfterGap is where the samples after the skip begin.
    private static float[][] Decode(string fixture, out Report report, out long firstAfterGap, bool requireContiguous)
    {
        string path = Fixtures.Mpeg(fixture);
        var sink = new Collector();
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } };
        using FileStream stream = File.OpenRead(path);
        report = Analyzer.CreateDefault().Analyze(Path.GetFileName(path), stream, options);
        Assert.True(sink.IsContiguous || !requireContiguous, fixture);
        firstAfterGap = sink.FirstAfterGap;
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
        return [.. sink.Channels.Select(c => c.ToArray())];
    }

    private static float[][] Decode(string fixture) => Decode(fixture, out _);

    // The coefficients of DeEmphasis.Create, for y[n] = b0 x[n] + b1 x[n - 1] - a1 y[n - 1].
    private static (double B0, double B1, double A1) Section(int emphasis, int rate)
    {
        DeEmphasis.Section section = DeEmphasis.Create(emphasis, rate);
        return (section.B0, section.B1, section.A1);
    }

    private static double Analog(int emphasis, double hertz)
    {
        (double gain, double zero, double pole) = emphasis == CcittJ17 ? (1.0, 1 / (Math.Sqrt(75) * 3000), 1.0 / 3000) : (1.0, 15e-6, 50e-6);
        Complex s = new(0, 2 * Math.PI * hertz);
        return Complex.Abs(gain * (1 + (s * zero)) / (1 + (s * pole)));
    }

    private static double Digital(int emphasis, int rate, double hertz)
    {
        (double b0, double b1, double a1) = Section(emphasis, rate);
        Complex z1 = Complex.Exp(new Complex(0, -2 * Math.PI * hertz / rate));
        return Complex.Abs((b0 + (b1 * z1)) / (1 + (a1 * z1)));
    }

    private static double Decibels(double ratio) => 20 * Math.Log10(ratio);

    // The none stream's samples through the filter that field(frame) names for each frame of frameSamples, the state starting from rest at every change of the field.
    private static float[] Filtered(float[] samples, int rate, int frameSamples, Func<int, int> field)
    {
        var result = new float[samples.Length];
        double x1 = 0;
        double y1 = 0;
        int current = -1;
        for (int n = 0; n < samples.Length; n++)
        {
            int emphasis = field(n / frameSamples);
            int curve = emphasis is Microseconds5015 or CcittJ17 ? emphasis : None;
            if (curve != current)
            {
                (x1, y1, current) = (0, 0, curve);
            }

            if (curve == None)
            {
                result[n] = samples[n];
                continue;
            }

            (double b0, double b1, double a1) = Section(curve, rate);
            double y = (b0 * samples[n]) + (b1 * x1) - (a1 * y1);
            (x1, y1) = (samples[n], y);
            result[n] = (float)y;
        }

        return result;
    }

    private static double Rms(float[] samples, int from, int count)
    {
        double sum = 0;
        for (int n = from; n < from + count; n++)
        {
            sum += (double)samples[n] * samples[n];
        }

        return Math.Sqrt(sum / count);
    }

    private static double LargestDifference(float[] expected, float[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        double largest = 0;
        for (int n = 0; n < expected.Length; n++)
        {
            largest = Math.Max(largest, Math.Abs((double)expected[n] - actual[n]));
        }

        return largest;
    }

    public static TheoryData<string, string, int, int> Sets => new()
    {
        { "emphasis/layer1-steps-44k-none.mp1", "emphasis/layer1-steps-44k-5015.mp1", Microseconds5015, 44100 },
        { "emphasis/layer1-steps-44k-none.mp1", "emphasis/layer1-steps-44k-j17.mp1", CcittJ17, 44100 },
        { "emphasis/layer1-steps-16k-none.mp1", "emphasis/layer1-steps-16k-5015.mp1", Microseconds5015, 16000 },
        { "emphasis/layer1-steps-16k-none.mp1", "emphasis/layer1-steps-16k-j17.mp1", CcittJ17, 16000 },
        { "emphasis/layer1-steps-32k-stereo-none.mp1", "emphasis/layer1-steps-32k-stereo-5015.mp1", Microseconds5015, 32000 },
        { "external-lame-cbr128-no-info.mp3", "emphasis/derived-lame-cbr128-no-info-5015.mp3", Microseconds5015, 44100 },
        { "external-lame-mpeg25-mono.mp3", "emphasis/derived-lame-mpeg25-mono-j17.mp3", CcittJ17, 8000 },
        { "external-twolame-192-stereo.mp2", "emphasis/derived-twolame-192-stereo-5015.mp2", Microseconds5015, 48000 },
    };

    [Theory]
    [MemberData(nameof(Sets))]
    public void AFlaggedStreamIsItsNoneStreamThroughTheFilter(string none, string flagged, int emphasis, int rate)
    {
        float[][] control = Decode(none);
        float[][] result = Decode(flagged);

        Assert.Equal(control.Length, result.Length);
        for (int c = 0; c < control.Length; c++)
        {
            Assert.True(control[c].Any(s => s != 0), "the source holds a signal");
            Assert.True(LargestDifference(control[c], result[c]) > 1e-3, "the filter changes the output");
            Assert.True(LargestDifference(Filtered(control[c], rate, int.MaxValue, _ => emphasis), result[c]) < 1e-6, $"{flagged} channel {c}");
        }
    }

    // The 12 mono frames between stereo ones come out in both channels; the signal of each output channel goes on through the switches, so the filter of each does too.
    [Fact]
    public void AChangeBetweenMonoAndStereoFramesDoesNotRestartTheFilter()
    {
        float[][] none = Decode("emphasis/layer1-steps-32k-switch-none.mp1");
        float[][] result = Decode("emphasis/layer1-steps-32k-switch-j17.mp1");

        Assert.Equal(2, result.Length);
        for (int c = 0; c < 2; c++)
        {
            Assert.True(LargestDifference(Filtered(none[c], 32000, int.MaxValue, _ => CcittJ17), result[c]) < 1e-6, $"channel {c}");
        }
    }

    // A wrong CRC-16 leaves the unit decoded and written (the measurements leave its output out), so the filter goes on through it.
    [Fact]
    public void AFailedCrcDoesNotStopTheFilter()
    {
        float[] none = Decode("emphasis/layer1-steps-44k-crc-none.mp1")[0];
        float[] result = Decode("emphasis/layer1-steps-44k-crc-j17.mp1")[0];

        Assert.True(LargestDifference(Filtered(none, 44100, int.MaxValue, _ => CcittJ17), result) < 1e-6);
    }

    // After a gap the decoder resets its synthesis and withholds the first 480 samples; from there its output is that of the stream without the gap, and the de-emphasis filter has run over the
    // withheld samples, so the written samples are those of the whole stream's filter (the state the withheld span leaves differs from the whole stream's by at most 0.934^144, 5e-5 of its size,
    // after 144 samples). A filter that started at the first written sample would differ by more than 1e-3 there.
    [Fact]
    public void TheFilterHasRunOverTheSamplesAfterAGapThatAreWithheld()
    {
        float[] whole = Decode("emphasis/layer1-steps-44k-none.mp1")[0];
        float[] none = Decode("emphasis/layer1-steps-44k-gap-none.mp1", out _, out long first, requireContiguous: false)[0];
        float[] result = Decode("emphasis/layer1-steps-44k-gap-j17.mp1", out _, out long firstFlagged, requireContiguous: false)[0];

        Assert.Equal(21 * FrameSamples + 480, first);
        Assert.Equal(first, firstFlagged);
        int from = (int)first;
        float[] expected = Filtered(whole, 44100, int.MaxValue, _ => CcittJ17);
        Assert.True(LargestDifference(expected[..(21 * FrameSamples)], result[..(21 * FrameSamples)]) < 1e-6);
        Assert.True(LargestDifference(whole[(from + 144)..], none[(from + 144)..]) < 1e-5, "the stream without the gap and the one with it agree from the 144th written sample");
        Assert.True(LargestDifference(expected[(from + 144)..], result[(from + 144)..]) < 1e-4, "the filter's state is the whole stream's");
        float[] fromRest = Filtered(none[from..], 44100, int.MaxValue, _ => CcittJ17);
        Assert.True(LargestDifference(fromRest[..144], result[from..(from + 144)]) > 1e-3, "a filter started at the first written sample would differ");
    }

    [Fact]
    public void TheReservedValueAppliesNoDeEmphasis()
    {
        float[][] none = Decode("emphasis/layer1-steps-44k-none.mp1");
        float[][] reserved = Decode("emphasis/layer1-steps-44k-reserved.mp1");

        Assert.Equal(none[0], reserved[0]);
    }

    // The field changes every 5 frames through none, 50/15 microseconds, CCITT J.17 and the reserved value; the filter of a frame is the one its header names and starts from rest at a change.
    [Fact]
    public void AChangeOfTheFieldChangesTheFilterAtItsFrameAndStartsItFromRest()
    {
        float[] none = Decode("emphasis/layer1-steps-44k-none.mp1")[0];
        float[] changes = Decode("emphasis/layer1-steps-44k-changes.mp1")[0];
        int[] cycle = [None, Microseconds5015, CcittJ17, Reserved];

        Assert.True(LargestDifference(Filtered(none, 44100, FrameSamples, frame => cycle[(frame / 5) % 4]), changes) < 1e-6);
        // The first five frames and the reserved ones are not touched.
        Assert.Equal(none[..(5 * FrameSamples)], changes[..(5 * FrameSamples)]);
        Assert.Equal(none[(15 * FrameSamples)..(20 * FrameSamples)], changes[(15 * FrameSamples)..(20 * FrameSamples)]);
    }

    // Each tone sits at (subband + 1) * rate / 64 for the subbands 1, 5, 9 and on (a constant subband sample, which the polyphase filterbank passes at a multiple of rate / 64), 6 frames each; the middle three frames of each hold it steady. The gain of the decoded tone
    // is the digital filter's response there, and that response is within 0.25 dB of the analog curve (J.17's tolerance, the levels made to coincide at 800 Hz) up to 0.45 of the sample rate.
    [Theory]
    [InlineData("none", "5015", Microseconds5015, 44100)]
    [InlineData("none", "j17", CcittJ17, 44100)]
    [InlineData("none", "5015", Microseconds5015, 16000)]
    [InlineData("none", "j17", CcittJ17, 16000)]
    public void TheGainOfEachToneIsTheResponseOfTheCurve(string none, string flagged, int emphasis, int rate)
    {
        string stem = rate == 44100 ? "emphasis/layer1-steps-44k-" : "emphasis/layer1-steps-16k-";
        float[] control = Decode(stem + none + ".mp1")[0];
        float[] result = Decode(stem + flagged + ".mp1")[0];

        for (int tone = 0; tone < 8; tone++)
        {
            double hertz = ((4 * tone) + 2) * rate / 64.0;
            int from = ((tone * SegmentFrames) + 3) * FrameSamples;
            double gain = Rms(result, from, 3 * FrameSamples) / Rms(control, from, 3 * FrameSamples);

            Assert.True(Math.Abs(Decibels(gain / Digital(emphasis, rate, hertz))) < 0.02, $"tone {tone} at {hertz:F0} Hz: {Decibels(gain):F3} dB, digital {Decibels(Digital(emphasis, rate, hertz)):F3} dB");
            if (hertz < 0.45 * rate)
            {
                double departure = Decibels(gain / Analog(emphasis, hertz)) - Decibels(Digital(emphasis, rate, 800) / Analog(emphasis, 800));
                Assert.True(Math.Abs(departure) < 0.25, $"tone {tone} at {hertz:F0} Hz: {Decibels(gain):F3} dB, analog {Decibels(Analog(emphasis, hertz)):F3} dB");
            }
        }
    }

    // J.17: "should not depart by more than +-0.25 dB from the theoretical curves when the measured levels at 800 Hz are made to coincide with the theoretical levels"; the
    // 50/15 microseconds curve is held to the same bound, at every sampling frequency MPEG audio has.
    [Theory]
    [InlineData(Microseconds5015)]
    [InlineData(CcittJ17)]
    public void TheDigitalCurveIsWithinTheToleranceOfTheAnalogCurveAtEveryRate(int emphasis)
    {
        foreach (int rate in new[] { 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000 })
        {
            double alignment = Decibels(Digital(emphasis, rate, 800) / Analog(emphasis, 800));
            Assert.InRange(Decibels(Digital(emphasis, rate, 0.001) / Analog(emphasis, 0.001)), -0.25, 0.25);
            for (double hertz = 20; hertz <= 0.45 * rate; hertz *= 1.02)
            {
                double departure = Decibels(Digital(emphasis, rate, hertz) / Analog(emphasis, hertz)) - alignment;
                Assert.True(Math.Abs(departure) < 0.25, $"{rate} Hz rate, {hertz:F0} Hz: {departure:F3} dB");
                if (emphasis == Microseconds5015)
                {
                    // Encspect's own bound, no source gives one: the fit reaches 0.105 dB, so a search that settled on a worse optimum shows.
                    Assert.True(Math.Abs(departure) < 0.12, $"{rate} Hz rate, {hertz:F0} Hz: {departure:F3} dB");
                }
            }
        }
    }

    [Fact]
    public void TheCurvesGiveTheFiguresTheirSourcesState()
    {
        // ITU-T J.17, Table 1/J.17: the pre-emphasis insertion loss in dB; the de-emphasis has the complementary shape with unity gain at 0 Hz (J.17's Note leaves the level open), so its gain is the loss less 18.75 dB.
        (double Hertz, double Loss)[] table = [(0, 18.75), (50, 18.70), (200, 18.06), (400, 16.48), (800, 13.10), (2000, 6.98), (4000, 3.10), (6400, 1.49), (8000, 1.01), (10000, 0.68)];
        foreach ((double hertz, double loss) in table)
        {
            Assert.InRange(Math.Abs(Decibels(Analog(CcittJ17, hertz)) - (loss - 18.75)), 0, 0.006);
        }

        // The Compact Disc's emphasis: a boost of 9.49 dB at 20 kHz, which its de-emphasis undoes.
        Assert.InRange(Math.Abs(Decibels(Analog(Microseconds5015, 20000)) + 9.49), 0, 0.005);
        Assert.InRange(Decibels(Analog(Microseconds5015, 0.001)), -0.001, 0.001);
        Assert.InRange(Decibels(Analog(Microseconds5015, 1e6)), -10.6, -10.4);
    }

    [Fact]
    public void TheHeaderNodeSaysWhatTheDecoderDoes()
    {
        Decode("emphasis/layer1-steps-44k-j17.mp1", out Report report);

        Node emphasis = HeaderEmphasis(report)!;
        Assert.Contains("CCITT J.17", emphasis.Description!, StringComparison.Ordinal);
        Assert.Contains("decoder applies", emphasis.Description!, StringComparison.Ordinal);
        Decode("emphasis/layer1-steps-44k-reserved.mp1", out report);
        Assert.Contains("applies no de-emphasis", HeaderEmphasis(report)!.Description!, StringComparison.Ordinal);
    }

    // The header's field, not the statistic of the same name.
    private static Node? HeaderEmphasis(Report report) => Find(Find(report.Root, "Header")!, "Emphasis");

    private static Node? Find(Node node, string name)
    {
        if (node.Name == name)
        {
            return node;
        }

        foreach (Node child in node.Children)
        {
            if (Find(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
