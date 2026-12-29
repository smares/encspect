using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;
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

    private static void Same(float[][] expected, int expectedFrame, float[][] actual, int actualFrame, int from = 0)
    {
        for (int c = 0; c < 2; c++)
        {
            for (int n = from; n < Frame; n++)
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
                Same(expected, i < damaged ? i : i + 1, actual, i, i > 0 && !written[i - 1] ? Mp3ProSpanTests.Delayed : 0);
            }
        }

        // Not written: the three mono frames after the gap, and the first four stereo frames after them, one more than without mono frames between.
        Assert.Equal(Enumerable.Range(damaged, Mono + 4), Enumerable.Range(0, frames.Length - 1).Where(i => !written[i]));
        Assert.Equal(((Mono + 4) * Frame) + Mp3ProSpanTests.Delayed, measurements.WithheldByReason[WithholdReason.AfterGap]);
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
            withheld[n - 1] = count - before is not (0 or Mp3ProSpanTests.Delayed);
            before = count;
        }

        for (int i = 0; i < frames.Length; i++)
        {
            if (!withheld[i])
            {
                Same(expected, i, actual, i);
            }
        }

        // The failed frame and the three after it, and the first four stereo frames after the mono ones, one more than the failed frame's own count.
        Assert.Equal([.. Enumerable.Range(damaged, 4), .. Enumerable.Range(damaged + 1 + Mono, 4)], Enumerable.Range(0, frames.Length).Where(i => withheld[i]));
    }

    private const string Stereo = "sample-kit/external-nero-rom-mp3pro-cbr64.mp3";
    private const string MonoFile = "sample-kit/external-nero-rom-mp3pro-mono-cbr32.mp3";

    // The first 50 frames of Nero's file with every element written afresh, all of them coded across frequency (frame 30's is out of range, after the frames used here).
    private const string Rewritten = "mp3pro/derived-nero-rom-mp3pro-cbr64-level-out-of-range-then-blocks.mp3";

    private static byte[] Bytes(IEnumerable<byte[]> frames) => [.. frames.SelectMany(f => f)];

    // The bytes of each mp3PRO element of a stream, as offsets in it, in file order: one for each of its frames in these files.
    private static int[][] Elements(byte[] data)
    {
        Report report = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(data));
        Node elements = report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Single(n => n.Name == "SBR Elements");
        return [.. elements.Children.Where(n => n.Name == "SBR Element")
            .Select(n => (n.Ranges ?? [new ByteRange(n.Offset, n.Length)]).SelectMany(r => Enumerable.Range((int)r.Offset, (int)r.Length)).ToArray())];
    }

    // The stream's frames with one element changed; fixCrc then stores the CRC that the changed bits give.
    private static byte[][] Change(byte[][] frames, int[][] elements, int element, bool isMono, bool fixCrc, Action<byte[]> change)
    {
        byte[] data = Bytes(frames);
        int[] at = elements[element];
        byte[] segment = [.. at.Select(p => data[p])];
        change(segment);
        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, isMono);
        if (fixCrc && framing.HasElement && framing.SegmentBits >= framing.BodyBit + 9)
        {
            int computed = Mp3ProElement.Crc(segment, framing).Computed;
            for (int i = 0; i < 7; i++)
            {
                int bit = framing.BodyBit + 1 + i;
                segment[bit >> 3] = (byte)((segment[bit >> 3] & ~(0x80 >> (bit & 7))) | (((computed >> (6 - i)) & 1) << (7 - (bit & 7))));
            }
        }

        for (int i = 0; i < at.Length; i++)
        {
            data[at[i]] = segment[i];
        }

        int offset = 0;
        return [.. frames.Select(f => data.AsSpan((offset += f.Length) - f.Length, f.Length).ToArray())];
    }

    // The stream with the header flag of every element but the last one that has it cleared (the first is a stereo frame's, the others mono frames'), so that nothing before that one has a header.
    private static byte[][] WithOnlyTheLastHeader(byte[][] frames)
    {
        byte[] data = Bytes(frames);
        int[][] elements = Elements(data);
        int[] headers = [.. Enumerable.Range(0, elements.Length).Where(i => (data[elements[i][0]] & 0x20) != 0)];
        foreach (int element in headers[..^1])
        {
            frames = Change(frames, elements, element, isMono: element != headers[0], fixCrc: true, s => s[0] &= unchecked((byte)~0x20));
        }

        return frames;
    }

    // The frame's element CRC fails; its audio is the intact one's.
    private static byte[][] WithBadElementCrc(byte[][] frames, int frame)
    {
        int[][] elements = Elements(Bytes(frames));
        return Change(frames, elements, frame - (frames.Length - elements.Length), isMono: false, fixCrc: false, s =>
        {
            int bit = Mp3ProElement.Frame(s.AsSpan(0, 4), s.Length, false).BodyBit + 1;
            s[bit >> 3] ^= (byte)(0x80 >> (bit & 7));
        });
    }

    // The frames with the first bit flip of one element (its CRC stored again) that puts a level of the first channel out of range, which loses the frame and keeps the decoder's state.
    private static byte[][] WithLevelOutOfRange(byte[][] frames, int frame)
    {
        int[][] elements = Elements(Bytes(frames));
        int element = frame - (frames.Length - elements.Length);
        for (int bit = 24; bit < 8 * elements[element].Length; bit++)
        {
            int flipped = bit;
            byte[][] changed = Change(frames, elements, element, isMono: false, fixCrc: true, s => s[flipped >> 3] ^= (byte)(0x80 >> (flipped & 7)));
            SbrRecord record = Mp3ProSpanTests.Records(Bytes(changed), changed.Length)[frame];
            if (record.Reason == SbrReason.Range && record.KeepsDecoderState)
            {
                return changed;
            }
        }

        throw new InvalidOperationException("No bit of the element puts a level out of range");
    }

    // The frames (by their place in the output) left out of the measurements for the reason, not only for the delayed output of the frame before, from the counts of the file cut after each frame.
    private static int[] LeftOut(byte[][] frames, WithholdReason reason, int from)
    {
        var result = new List<int>();
        long before = Decode(frames.Take(from)).Measurements.WithheldByReason[reason];
        for (int n = from + 1; n <= frames.Length; n++)
        {
            long count = Decode(frames.Take(n)).Measurements.WithheldByReason[reason];
            if (count - before is not (0 or Mp3ProSpanTests.Delayed))
            {
                result.Add(n - 1);
            }

            before = count;
        }

        return [.. result];
    }

    // A failed element CRC of a stereo frame before mono ones: the second channel's references descend from the failed values until a stereo frame codes across frequency. The next stereo
    // frame coded across frequency and the one after it are left out, since the failed frame, itself coded across frequency, does not stand for it.
    [Fact]
    public void AFailedStereoElementBeforeMonoFramesAlsoLeavesOutTheNextStereoFrames()
    {
        byte[][] before = WithBadElementCrc(FramesOf(Rewritten, 21), 20);
        byte[][] frames = [.. before, .. FramesOf(MonoFile, Mono), .. FramesOf(Stereo, 43).Skip(38)];

        Assert.Equal([20, 21, 22, 23, 24, 25, 26, 27], LeftOut(frames, WithholdReason.ChecksumFailed, 20));
    }

    // The frame after a left-out stereo frame takes its output through the band replication's delay, whatever its channels.
    [Fact]
    public void AMonoFrameAfterAStereoFrameLeftOutForTheSecondChannelIsLeftOutToo()
    {
        byte[][] before = WithBadElementCrc(FramesOf(Rewritten, 21), 20);
        byte[][] mono = FramesOf(MonoFile, Mono);
        byte[][] frames = [.. before, .. mono, .. FramesOf(Stereo, 41).Skip(38), .. mono];

        Assert.Equal([20, 21, 22, 23, 24, 25, 26, 27], LeftOut(frames, WithholdReason.ChecksumFailed, 20));
    }

    // A level out of range right after a gap keeps the core's state: the second channel's count of the frames the core's state reaches goes on through the lost frame.
    [Fact]
    public void ALevelOutOfRangeAfterAGapDoesNotStretchTheSecondChannelsSpan()
    {
        byte[][] frames = WithLevelOutOfRange(FramesOf(Rewritten, 29), 23);
        frames[20] = new byte[frames[20].Length];
        (_, _, bool[] written) = Decode(frames);

        // The lost frame has no position, and the core needs one more to fill its reservoir; then the frame after the gap, the frame out of range and the next are not written.
        Assert.Equal([20, 21, 22, 23], Enumerable.Range(0, frames.Length - 1).Where(i => !written[i]));
    }

    // A level out of range in a frame whose core CRC-16 fails does not end the core's span: the frames it reaches are still left out.
    [Fact]
    public void ALevelOutOfRangeInAFrameWithAFailedCoreCrcKeepsTheCoresSpan()
    {
        byte[][] failed = FramesOf("mp3pro/derived-nero-rom-mp3pro-cbr64-core-crc-fails-far-from-frequency-coded.mp3", 41);
        byte[][] frames = [.. WithLevelOutOfRange(failed, 40), .. FramesOf(MonoFile, 4)];

        // The first frame after the lost one is not written; the core's span still reaches the two after it.
        Assert.Equal([42, 43, 44], LeftOut(frames, WithholdReason.ChecksumFailed, 40));
    }

    // A lost stereo frame before mono frames, all before the first accepted header: the mono frames use up the first channel's span, not the second's.
    [Fact]
    public void ALostStereoFrameBeforeTheFirstHeaderStillWithholdsAtTheNextStereoFrames()
    {
        byte[][] stereo = FramesOf(Stereo, 10);
        byte[][] frames = WithOnlyTheLastHeader([.. stereo, .. FramesOf(MonoFile, Mono), .. stereo.Skip(1).Take(5), .. stereo]);
        frames[9] = new byte[frames[9].Length];
        (_, _, bool[] written) = Decode(frames);

        Assert.Equal(Enumerable.Range(9, Mono + 4), Enumerable.Range(0, frames.Length - 1).Where(i => !written[i]));
    }

    // The frames that settle after the first accepted header are counted for the second channel on stereo frames: a header in a mono frame leaves the first stereo frames to them.
    [Fact]
    public void TheSettlingFramesAfterTheFirstHeaderAreAlsoCountedOnStereoFrames()
    {
        byte[][] headerless = FramesOf(Stereo, 5);
        headerless = Change(headerless, Elements(Bytes(headerless.Concat(FramesOf(Stereo, 50).Skip(5)).ToArray())), 0, isMono: false, fixCrc: true, s => s[0] &= unchecked((byte)~0x20));
        byte[][] frames = [.. headerless, .. FramesOf(MonoFile, Mono), .. FramesOf(Stereo, 10)];

        // The five frames without a header, the header's mono frame and the one after it, and two stereo frames.
        Assert.Equal(((5 + 2 + 2) * 1152) + (2 * Mp3ProSpanTests.Delayed), Decode(frames).Measurements.WithheldByReason[WithholdReason.NoSbrHeader]);

        // A mono frame after the first of those two stereo frames takes its output through the band replication's delay.
        byte[][] tail = [.. headerless, .. FramesOf(MonoFile, Mono), .. FramesOf(Stereo, 3), .. FramesOf(MonoFile, Mono)];
        Assert.Equal(((5 + 2 + 1 + 1) * 1152) + (2 * Mp3ProSpanTests.Delayed), Decode(tail).Measurements.WithheldByReason[WithholdReason.NoSbrHeader]);
    }
}
