using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The second channel's spans (docs/design/mp3pro.md, "What is withheld"), on streams joined in the test from Nero's mp3PRO files: 30 stereo frames of the 64 kbps file, 3 mono frames of the
// 32 kbps mono file and 20 stereo frames of the 64 kbps file again, with the last stereo frame before the mono ones damaged. The mono frames leave the second channel's core state alone, so what
// the damage did to it shows at the first stereo frames after them.
public class Mp3ProChannelSpanTests
{
    private const int Frame = 1152;
    private const int Damaged = 29;
    private const int Mono = 3;
    private const int Frames = 30 + Mono + 20;

    private static byte[][] FramesOf(string name, int count)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/sample-kit/" + name));
        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(data));
        Node[] frames = report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").Take(count).ToArray();
        return [.. frames.Select(f => data.AsSpan((int)f.Offset, (int)f.Length).ToArray())];
    }

    private static byte[][] Joined()
    {
        byte[][] stereo = FramesOf("external-nero-rom-mp3pro-cbr64.mp3", 30);
        return [.. stereo, .. FramesOf("external-nero-rom-mp3pro-mono-cbr32.mp3", Mono), .. stereo.Take(20).Select(f => f.ToArray())];
    }

    private static (StreamMeasurements Measurements, float[][] Samples, bool[] Written) Decode(IEnumerable<byte[]> frames)
    {
        var sink = new VorbisStreams.RecordingSink();
        using var stream = new MemoryStream([.. frames.SelectMany(f => f)]);
        Report report = Analyzer.CreateDefault().Analyze("joined.mp3", stream, new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = DecodeGoldenCounts.Measure, Output = _ => sink },
        });
        float[][] samples = [new float[Frames * Frame], new float[Frames * Frame]];
        var written = new bool[Frames];
        foreach ((long position, float[][] channels) in sink.Blocks)
        {
            for (int c = 0; c < 2; c++)
            {
                channels[c].CopyTo(samples[c], (int)position);
            }

            written[position / Frame] = true;
        }

        return (report.Streams.Single(s => s.Codec is not null).Measurements!, samples, written);
    }

    private static void Same(float[][] expected, int expectedFrame, float[][] actual, int actualFrame)
    {
        for (int c = 0; c < 2; c++)
        {
            for (int n = 0; n < Frame; n++)
            {
                float difference = Math.Abs(expected[c][(expectedFrame * Frame) + n] - actual[c][(actualFrame * Frame) + n]);
                Assert.True(difference < 1e-6, $"channel {c} of frame {actualFrame} differs by {difference} at sample {n}");
            }
        }
    }

    [Fact]
    public void ALostStereoFrameBeforeMonoFramesAlsoWithholdsAtTheNextStereoFrames()
    {
        byte[][] frames = Joined();
        (_, float[][] expected, _) = Decode(frames);
        (StreamMeasurements measurements, float[][] actual, bool[] written) = Decode(frames.Select((f, i) => i == Damaged ? new byte[f.Length] : f));

        // The lost frame has no position: the frames after it are one place earlier.
        for (int i = 0; i < Frames - 1; i++)
        {
            if (written[i])
            {
                Same(expected, i < Damaged ? i : i + 1, actual, i);
            }
        }

        // Not written: the three mono frames after the gap, and the first three stereo frames after them.
        Assert.Equal(Enumerable.Range(Damaged, Mono + 3), Enumerable.Range(0, Frames - 1).Where(i => !written[i]));
        Assert.Equal((Mono + 3) * Frame, measurements.WithheldByReason[WithholdReason.AfterGap]);
    }

    [Fact]
    public void AFailedStereoFrameBeforeMonoFramesAlsoWithholdsAtTheNextStereoFrames()
    {
        byte[][] frames = Joined();
        (StreamMeasurements intact, float[][] expected, _) = Decode(frames);
        Assert.Equal(0, intact.WithheldByReason[WithholdReason.ChecksumFailed]);

        // The global_gain of the second channel in the side information, which the core CRC-16 covers: the frame is decoded and written with other levels.
        frames[Damaged] = [.. frames[Damaged]];
        frames[Damaged][6 + 12] ^= 0x08;
        (StreamMeasurements measurements, float[][] actual, _) = Decode(frames);

        // The frames left out of the measurements, from the counts of the file cut before each frame.
        var withheld = new bool[Frames];
        long before = 0;
        for (int n = 1; n <= Frames; n++)
        {
            long count = n == Frames ? measurements.WithheldByReason[WithholdReason.ChecksumFailed] : Decode(frames.Take(n)).Measurements.WithheldByReason[WithholdReason.ChecksumFailed];
            withheld[n - 1] = count > before;
            before = count;
        }

        for (int i = 0; i < Frames; i++)
        {
            if (!withheld[i])
            {
                Same(expected, i, actual, i);
            }
        }

        // The failed frame and the three after it, and the first three stereo frames after the mono ones.
        int[] stereoAgain = [.. Enumerable.Range(30 + Mono, 3)];
        Assert.Equal([.. Enumerable.Range(Damaged, 4), .. stereoAgain], Enumerable.Range(0, Frames).Where(i => withheld[i]));
    }
}
