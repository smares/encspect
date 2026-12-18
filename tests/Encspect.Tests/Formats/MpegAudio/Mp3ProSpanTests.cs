using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The spans of docs/design/mp3pro.md, "What is withheld", checked on the derived fixtures of Nero's mp3PRO 64 kbps file against the decode of the undamaged file. The span a damage
// leaves out ends one frame after the next frame whose elements all code their first envelope and noise floor across frequency (found here by scanning the undamaged file's elements
// with the parser's own scan, not by the decoder's spans) and is at least three frames after a lost frame.
//   - Without a gap (an element's or the core's CRC fails), no noise generator restarts: past the span the output equals the undamaged decode sample for sample, in the whole band.
//     The element that fails here is decoded as read, and its effect fades long before the span ends (the difference is 0.003 of an LSB at frame 45 and none from 75 on, the span ends at 77), so the span is not shown to be
//     too long, only not too short; inside the span the output differs where the damage reaches.
//   - After a gap the noise floor runs from a phase the lost frames moved. Below 6 kHz, which the noise floor does not reach, the output equals the undamaged decode in energy of the difference
//     under 1 (the round-off of the float arithmetic is below -10 dB); in the replicated band the energy of each of four bands, summed over the frames past the span, equals the
//     undamaged decode's within 2 dB (the noise floor's phase moves a band's energy by up to 6 dB in one frame, so the tolerance holds only summed over the frames past the span, and it cannot show a span too long or a state error smaller than that).
public class Mp3ProSpanTests
{
    private const string Source = "mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3";
    private const string Prefix = "mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-";
    private const int Frame = 1152;
    private const double ToleranceDb = 2.0;

    public enum Kind
    {
        Lost,
        ElementCrc,
        CoreCrc,
        NoHeader,
    }

    // Name, frames of the fixture, frames cut off the source's start, kind, the damaged frame, and the frame whose element CRC also fails inside the span (-1 none).
    public static TheoryData<string, int, int, Kind, int, int> Cases() => new()
    {
        { "gap-span", 80, 0, Kind.Lost, 40, -1 },
        { "crc-in-gap-span", 80, 0, Kind.Lost, 40, 41 },
        { "crc-at-gap-span-end", 80, 0, Kind.Lost, 36, 39 },
        { "element-crc-fails", 80, 0, Kind.ElementCrc, 40, -1 },
        { "core-crc-fails", 84, 0, Kind.CoreCrc, 78, -1 },
        { "before-header", 80, 0, Kind.NoHeader, 0, -1 },
        { "cut-mid-stream", 80, 43, Kind.NoHeader, 0, -1 },
    };

    // The frames of the undamaged file whose elements all code their first envelope and noise floor across frequency, by the parser's scan of its elements.
    private static bool[] FrequencyCoded(byte[] whole, int frames)
    {
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(whole));
        Node audio = probe.Root.Children.Single(n => n.Name == "MPEG Audio");
        bool isMono = probe.Streams.Single(s => s.Codec is not null).Channels == 1;
        var scan = new Mp3ProScan(22050);
        Node[] elements = audio.Children.Single(n => n.Name == "SBR Elements").Children.Where(n => n.Name == "SBR Element").ToArray();
        for (int i = 0; i < frames; i++)
        {
            Node element = elements[i];
            ByteRange[] ranges = (element.Ranges ?? [new ByteRange(element.Offset, element.Length)]).ToArray();
            byte[] segment = ranges.SelectMany(r => whole.AsSpan((int)r.Offset, (int)r.Length).ToArray()).ToArray();
            SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, isMono);
            scan.Process(i, false, isMono, framing, segment, ranges[0].Offset, ranges.Length > 1 ? ranges : null, 0);
        }

        return Enumerable.Range(0, frames).Select(i => (scan.Records[i].Flags & SbrFlags.FrequencyCoded) != 0).ToArray();
    }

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
    public void Output_past_the_span_equals_the_undamaged_decode(string name, int frames, int skipped, Kind kind, int damaged, int extraCrc)
    {
        byte[] whole = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Source));
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(whole));
        Node[] sourceFrames = probe.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        byte[] undamaged = whole[..(int)sourceFrames[skipped + frames].Offset];
        bool[] coded = FrequencyCoded(whole, skipped + frames);
        (Report _, VorbisStreams.RecordingSink referenceSink) = Decode(undamaged);
        float[][] expected = ByFrame(referenceSink, skipped + frames, out _);

        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Prefix + name + ".mp3"));
        (Report report, VorbisStreams.RecordingSink sink) = Decode(data);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.limit");
        float[][] actual = ByFrame(sink, frames, out bool[] written);
        StreamMeasurements measurements = report.Streams.Single(s => s.Codec is not null).Measurements!;

        // The design's span, computed from the undamaged file's frames: through the frame after the first frequency-coded frame after `from`, at least `minimum` frames long.
        int SpanEnd(int from, int minimum) => Math.Max(from + minimum, Enumerable.Range(from + 1, frames - from - 1).First(j => coded[skipped + j]) + 1);

        int firstWritten = 0;
        int failedFrom = -1;
        int failedTo = -1;
        switch (kind)
        {
            case Kind.Lost or Kind.NoHeader:
                int end = SpanEnd(damaged, kind == Kind.Lost ? 3 : 0);
                for (int i = 0; i < frames; i++)
                {
                    Assert.Equal(i < damaged || i > end, written[i]);
                }

                firstWritten = end + 1;
                long lostFrames = kind == Kind.Lost ? 1 : 0;
                Assert.Equal(lostFrames * Frame, measurements.LostSamples);
                Assert.Equal((end + 1 - damaged - lostFrames) * Frame, measurements.WithheldByReason[WithholdReason.AfterGap] + measurements.WithheldByReason[WithholdReason.MainDataUnavailable]);
                if (extraCrc >= 0 && SpanEnd(extraCrc, 0) > end)
                {
                    failedFrom = end + 1;
                    failedTo = SpanEnd(extraCrc, 0);
                }

                break;
            case Kind.ElementCrc:
                failedFrom = damaged;
                failedTo = SpanEnd(damaged, 0);
                Assert.All(written, w => Assert.True(w));
                break;
            default:
                failedFrom = damaged;
                failedTo = SpanEnd(damaged, 3);
                Assert.All(written, w => Assert.True(w));
                break;
        }

        long failedFrames = failedFrom < 0 ? 0 : failedTo - failedFrom + 1;
        Assert.Equal(failedFrames * Frame, measurements.WithheldByReason[WithholdReason.ChecksumFailed]);

        // Before the damage: the same samples, bit for bit.
        for (int i = 0; i < damaged; i++)
        {
            Assert.True(Equal(actual, expected, i, skipped), $"{name}: frame {i} differs");
        }

        int pastSpan = Math.Max(firstWritten, failedTo + 1);
        Assert.True(frames - pastSpan >= 2, $"{name}: only {frames - pastSpan} frames past the span");
        if (kind is Kind.ElementCrc or Kind.CoreCrc)
        {
            // No gap: no noise generator restarts, so past the span the whole band equals the undamaged decode bit for bit.
            for (int i = pastSpan; i < frames; i++)
            {
                Assert.True(Equal(actual, expected, i, skipped), $"{name}: frame {i} past the span differs");
            }

            if (kind == Kind.ElementCrc)
            {
                // Inside the span the output differs where the damage reaches: the failing frame and the next differ by more than 1 LSB of 16-bit audio.
                for (int i = damaged; i < damaged + 2; i++)
                {
                    Assert.True(MaxDifference(actual, expected, i, skipped) > 1.0 / 32768, $"{name}: frame {i} inside the span does not differ");
                }
            }
            else
            {
                // A failed core CRC-16 does not change the samples the decoder writes: the span is for the measurements only.
                for (int i = damaged; i < pastSpan; i++)
                {
                    Assert.True(Equal(actual, expected, i, skipped), $"{name}: frame {i} differs");
                }
            }

            return;
        }

        // After a gap: below 6 kHz the difference is round-off; in the replicated band the energy per band, summed over the frames past the span, agrees within the tolerance.
        double[] bandsActual = new double[Bands.Length - 1];
        double[] bandsExpected = new double[Bands.Length - 1];
        for (int i = pastSpan; i < frames; i++)
        {
            for (int c = 0; c < 2; c++)
            {
                double low = Energy(Difference(actual[c], expected[c], i * Frame, (skipped + i) * Frame), 0, 6000);
                Assert.True(low < 1.0, $"{name}: frame {i} channel {c} differs below 6 kHz by an energy of {low:F2}");
                for (int b = 0; b < bandsActual.Length; b++)
                {
                    bandsActual[b] += Energy(Window(actual[c], i * Frame), Bands[b], Bands[b + 1]);
                    bandsExpected[b] += Energy(Window(expected[c], (skipped + i) * Frame), Bands[b], Bands[b + 1]);
                }
            }
        }

        for (int b = 0; b < bandsActual.Length; b++)
        {
            double db = 10 * Math.Log10(bandsActual[b] / bandsExpected[b]);
            Assert.True(Math.Abs(db) <= ToleranceDb, $"{name}: the band from {Bands[b]} to {Bands[b + 1]} Hz differs by {db:F2} dB over the frames past the span");
        }

        if (failedFrom >= 0)
        {
            // Inside the span, in the first frame written after the gap, the failed element's tail reaches the core band: it differs there by far more than the round-off.
            Assert.True(Energy(Difference(actual[0], expected[0], failedFrom * Frame, (skipped + failedFrom) * Frame), 0, 6000) > 1000, $"{name}: frame {failedFrom} inside the span does not differ");
        }
    }

    private static readonly double[] Bands = [6000, 10000, 14000, 18000, 22050];

    private static bool Equal(float[][] actual, float[][] expected, int frame, int skipped) =>
        actual[0].AsSpan(frame * Frame, Frame).SequenceEqual(expected[0].AsSpan((skipped + frame) * Frame, Frame)) && actual[1].AsSpan(frame * Frame, Frame).SequenceEqual(expected[1].AsSpan((skipped + frame) * Frame, Frame));

    private static double MaxDifference(float[][] actual, float[][] expected, int frame, int skipped) =>
        Enumerable.Range(0, Frame).Max(i => Math.Max(Math.Abs(actual[0][(frame * Frame) + i] - expected[0][((skipped + frame) * Frame) + i]), Math.Abs(actual[1][(frame * Frame) + i] - expected[1][((skipped + frame) * Frame) + i])));

    private static double[] Window(float[] a, int offset)
    {
        var d = new double[Frame];
        for (int i = 0; i < Frame; i++)
        {
            d[i] = a[offset + i] * 32768.0 * (0.5 - (0.5 * Math.Cos(2 * Math.PI * i / Frame)));
        }

        return d;
    }

    private static double[] Difference(float[] a, float[] b, int offsetA, int offsetB)
    {
        var d = new double[Frame];
        for (int i = 0; i < Frame; i++)
        {
            d[i] = (a[offsetA + i] - b[offsetB + i]) * 32768.0 * (0.5 - (0.5 * Math.Cos(2 * Math.PI * i / Frame)));
        }

        return d;
    }

    private static readonly double[] Cos = Enumerable.Range(0, Frame).Select(i => Math.Cos(2 * Math.PI * i / Frame)).ToArray();
    private static readonly double[] Sin = Enumerable.Range(0, Frame).Select(i => Math.Sin(2 * Math.PI * i / Frame)).ToArray();

    // The energy of a windowed frame's bins from `low` up to `high` Hz at 44,100 Hz.
    private static double Energy(double[] d, double low, double high)
    {
        int first = (int)Math.Ceiling(low / 44100.0 * Frame);
        int last = Math.Min(Frame / 2, (int)Math.Ceiling(high / 44100.0 * Frame) - 1);
        double total = 0;
        for (int k = first; k <= last; k++)
        {
            double re = 0, im = 0;
            for (int i = 0; i < Frame; i++)
            {
                int index = (int)((long)k * i % Frame);
                re += d[i] * Cos[index];
                im -= d[i] * Sin[index];
            }

            total += (re * re) + (im * im);
        }

        return total;
    }
}
