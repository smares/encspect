using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The second channel's spans (docs/design/mp3pro.md, "What is withheld"), on streams joined in the test from Nero's mp3PRO files: stereo frames of the 64 kbps file, 3 mono frames of the
// 32 kbps mono file and 20 stereo frames of the 64 kbps file again, with the last stereo frame before the mono ones damaged. The mono frames leave the second channel's core state alone, so what
// the damage did to it shows at the first stereo frames after them.
public class Mp3ProChannelSpanTests
{
    private const int Frame = 1152;
    private const int Mono = 3;
    private const int After = 20;
    private const int Longest = 41 + Mono + After;

    private static byte[][] FramesOf(string name, int count)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/" + name));
        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(data));
        Node[] frames = report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").Take(count).ToArray();
        return [.. frames.Select(f => data.AsSpan((int)f.Offset, (int)f.Length).ToArray())];
    }

    private static byte[][] Joined(byte[][] before) =>
        [.. before, .. FramesOf("sample-kit/external-nero-rom-mp3pro-mono-cbr32.mp3", Mono), .. FramesOf("sample-kit/external-nero-rom-mp3pro-cbr64.mp3", After)];

    private static (StreamMeasurements Measurements, float[][] Samples, bool[] Written) Decode(IEnumerable<byte[]> frames)
    {
        var sink = new VorbisStreams.RecordingSink();
        using var stream = new MemoryStream([.. frames.SelectMany(f => f)]);
        Report report = Analyzer.CreateDefault().Analyze("joined.mp3", stream, new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = DecodeGoldenCounts.Measure, Output = _ => sink },
        });
        float[][] samples = [new float[Longest * Frame], new float[Longest * Frame]];
        var written = new bool[Longest];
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
        const int damaged = 29;
        byte[][] frames = Joined(FramesOf("sample-kit/external-nero-rom-mp3pro-cbr64.mp3", damaged + 1));
        (_, float[][] expected, _) = Decode(frames);
        (StreamMeasurements measurements, float[][] actual, bool[] written) = Decode(frames.Select((f, i) => i == damaged ? new byte[f.Length] : f));

        // The lost frame has no position: the frames after it are one place earlier.
        for (int i = 0; i < frames.Length - 1; i++)
        {
            if (written[i])
            {
                Same(expected, i < damaged ? i : i + 1, actual, i);
            }
        }

        // Not written: the three mono frames after the gap, and the first three stereo frames after them.
        Assert.Equal(Enumerable.Range(damaged, Mono + 3), Enumerable.Range(0, frames.Length - 1).Where(i => !written[i]));
        Assert.Equal((Mono + 3) * Frame, measurements.WithheldByReason[WithholdReason.AfterGap]);
    }

    [Fact]
    public void AFailedStereoFrameBeforeMonoFramesAlsoWithholdsAtTheNextStereoFrames()
    {
        // Frame 40 of this file is the source's with the protection bit set and a wrong CRC-16 (Nero's frames store none); its audio is the source's.
        const int damaged = 40;
        byte[][] intactFrames = Joined(FramesOf("sample-kit/external-nero-rom-mp3pro-cbr64.mp3", damaged + 1));
        byte[][] frames = Joined(FramesOf("mp3pro/derived-nero-rom-mp3pro-cbr64-core-crc-fails-far-from-frequency-coded.mp3", damaged + 1));
        (StreamMeasurements intact, float[][] expected, _) = Decode(intactFrames);
        Assert.Equal(0, intact.WithheldByReason[WithholdReason.ChecksumFailed]);

        // Then the global_gain of the second channel in the side information, which the CRC covers, so that the frame is decoded with other levels.
        frames[damaged][6 + 12] ^= 0x08;
        (StreamMeasurements measurements, float[][] actual, _) = Decode(frames);

        // The frames left out of the measurements, from the counts of the file cut before each frame.
        var withheld = new bool[frames.Length];
        long before = 0;
        for (int n = damaged; n <= frames.Length; n++)
        {
            long count = n == frames.Length ? measurements.WithheldByReason[WithholdReason.ChecksumFailed] : Decode(frames.Take(n)).Measurements.WithheldByReason[WithholdReason.ChecksumFailed];
            withheld[n - 1] = count > before;
            before = count;
        }

        for (int i = 0; i < frames.Length; i++)
        {
            if (!withheld[i])
            {
                Same(expected, i, actual, i);
            }
        }

        // The failed frame and the three after it, and the first three stereo frames after the mono ones.
        Assert.Equal([.. Enumerable.Range(damaged, 4), .. Enumerable.Range(damaged + 1 + Mono, 3)], Enumerable.Range(0, frames.Length).Where(i => withheld[i]));
    }
}
