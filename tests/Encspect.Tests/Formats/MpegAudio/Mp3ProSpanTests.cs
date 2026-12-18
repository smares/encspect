using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The spans of docs/design/mp3pro.md, "What is withheld", checked on the derived fixtures of Nero's mp3PRO 64 kbps file: a frame the decoder loses, or whose checksum fails, or that has no
// header before it, leaves out the frames up to and including the one after the next header frame (the first frame whose elements all code across frequency in this source), but at
// least the three frames after a gap. The output before the damage equals the undamaged file's decode sample for sample. Past the span it equals it in the band below the replicated
// range: the replicated range's noise floor runs from a phase the lost frames moved, so the difference there is noise, set aside by comparing only the bins below 6 kHz.
public class Mp3ProSpanTests
{
    private const string Source = "mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3";
    private const string Prefix = "mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-";
    private const int Frame = 1152;

    // The frames of Nero's file whose elements all code their first envelope and noise floor across frequency, which the first spans of its derived fixtures end at (read from the
    // parser's per-frame records once: the three header frames and the frame 79 the "core-crc-fails" fixture's comment names).
    private static readonly int[] FrequencyCoded = [0, 38, 76, 79];

    // The last frame a span that starts after frame `from` leaves out: through the frame after the next frequency-coded one, and at least `minimum` frames long.
    private static int SpanEnd(int from, int minimum) => Math.Max(from + minimum, FrequencyCoded.First(j => j > from) + 1);

    // Name, frames of the fixture, frames cut off the source's start, first lost frame (-1 none), frames lost-or-withheld as after-gap, and the first and last frame withheld as "checksum failed" (-1 none).
    public static TheoryData<string, int, int, int, int, int, int> Cases() => new()
    {
        { "gap-span", 80, 0, 40, 40, -1, -1 },
        { "crc-in-gap-span", 80, 0, 40, 40, -1, -1 },
        { "crc-at-gap-span-end", 80, 0, 36, 36, 40, SpanEnd(39, 0) },
        { "element-crc-fails", 80, 0, -1, -1, 40, SpanEnd(40, 0) },
        { "core-crc-fails", 84, 0, -1, -1, 78, SpanEnd(78, 3) },
        { "before-header", 80, 0, 0, 0, -1, -1 },
        { "cut-mid-stream", 80, 43, 0, 0, -1, -1 },
    };

    private static (Report Report, VorbisStreams.RecordingSink Sink) Decode(byte[] data)
    {
        var sink = new VorbisStreams.RecordingSink();
        Report report = Analyzer.CreateDefault().Analyze("span.mp3", new MemoryStream(data), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = DecodeGoldenCounts.Measure, Output = _ => sink },
        });
        return (report, sink);
    }

    private static float[][] ByFrame(VorbisStreams.RecordingSink sink, int frames, out bool[] written)
    {
        float[][] samples = [new float[frames * Frame], new float[frames * Frame]];
        written = new bool[frames];
        foreach ((long position, float[][] channels) in sink.Blocks)
        {
            for (int i = 0; i < channels[0].Length && position + i < frames * Frame; i++)
            {
                samples[0][position + i] = channels[0][i];
                samples[1][position + i] = channels[1][i];
                written[(position + i) / Frame] = true;
            }
        }

        return samples;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Output_before_the_damage_and_below_the_replicated_range_after_its_span_equals_the_undamaged_decode(string name, int frames, int skipped, int lostFrom, int firstDamaged, int failedFrom, int failedTo)
    {
        byte[] whole = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Source));
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(whole));
        Node[] sourceFrames = probe.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        (Report _, VorbisStreams.RecordingSink referenceSink) = Decode(whole[..(int)sourceFrames[skipped + frames].Offset]);
        float[][] expected = ByFrame(referenceSink, skipped + frames, out _);

        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Prefix + name + ".mp3"));
        (Report report, VorbisStreams.RecordingSink sink) = Decode(data);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.limit");
        float[][] actual = ByFrame(sink, frames, out bool[] written);
        StreamMeasurements measurements = report.Streams.Single(s => s.Codec is not null).Measurements!;

        // The frames written: all but the lost frame and the span after it (a stream that starts without a header: up to the first header's span).
        int firstWritten = 0;
        if (lostFrom >= 0)
        {
            int minimum = name == "cut-mid-stream" ? 0 : 3;
            int end = name is "before-header" or "cut-mid-stream" ? SpanEnd(name == "before-header" ? 0 : 0, 0) : SpanEnd(lostFrom, minimum);
            if (name == "cut-mid-stream")
            {
                // The source's frame 76 is this stream's frame 33, the first header it holds.
                end = FrequencyCoded.First(j => j > 43) - 43 + 1;
            }

            for (int i = 0; i < frames; i++)
            {
                Assert.Equal(i < lostFrom || i > end, written[i]);
            }

            firstWritten = end + 1;
            long lostFrames = name is "before-header" or "cut-mid-stream" ? 0 : 1;
            Assert.Equal(lostFrames * Frame, measurements.LostSamples);
            Assert.Equal((end + 1 - lostFrom - lostFrames) * Frame, measurements.WithheldByReason[WithholdReason.AfterGap] + measurements.WithheldByReason[WithholdReason.MainDataUnavailable]);
        }
        else
        {
            Assert.All(written, w => Assert.True(w));
        }

        long failedFrames = failedFrom < 0 ? 0 : failedTo - failedFrom + 1;
        Assert.Equal(failedFrames * Frame, measurements.WithheldByReason[WithholdReason.ChecksumFailed]);

        // Before the damage: the same samples, bit for bit.
        for (int i = 0; i < Math.Min(firstDamaged, frames); i++)
        {
            Assert.True(written[i]);
            Assert.True(actual[0].AsSpan(i * Frame, Frame).SequenceEqual(expected[0].AsSpan((skipped + i) * Frame, Frame)) && actual[1].AsSpan(i * Frame, Frame).SequenceEqual(expected[1].AsSpan((skipped + i) * Frame, Frame)), $"{name}: frame {i} differs");
        }

        // Past every span: the band below 6 kHz equals, the rest is the noise floor's phase.
        int compared = 0;
        for (int i = Math.Max(firstWritten, failedTo + 1); i < frames; i++)
        {
            Assert.True(written[i], $"{name}: frame {i} is not written");
            for (int c = 0; c < 2; c++)
            {
                double energy = LowBandEnergy(actual[c], expected[c], i * Frame, (skipped + i) * Frame);
                Assert.True(energy < 1.0, $"{name}: frame {i} channel {c} differs below 6 kHz by an energy of {energy:F2}");
            }

            compared++;
        }

        Assert.True(compared >= 2, $"{name}: only {compared} frames past the span");
    }

    private static double LowBandEnergy(float[] a, float[] b, int offsetA, int offsetB)
    {
        const double Cutoff = 6000.0 / 44100.0;
        int bins = (int)(Cutoff * Frame);
        var d = new double[Frame];
        for (int i = 0; i < Frame; i++)
        {
            double w = 0.5 - (0.5 * Math.Cos(2 * Math.PI * i / Frame));
            d[i] = (a[offsetA + i] - b[offsetB + i]) * 32768.0 * w;
        }

        double total = 0;
        for (int k = 0; k <= bins; k++)
        {
            double re = 0, im = 0;
            for (int i = 0; i < Frame; i++)
            {
                double angle = 2 * Math.PI * k * i / Frame;
                re += d[i] * Math.Cos(angle);
                im -= d[i] * Math.Sin(angle);
            }

            total += (re * re) + (im * im);
        }

        return total;
    }
}
