using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// Frames whose CRC-16 fails (docs/design/damaged-units.md): MPEG audio's parser flags a protected frame whose CRC does not match, and its decoder withholds the span
// after it that a gap's reset would withhold too (1,056 samples of Layer III, 480 of Layers I and II), since the decoder keeps the overlap and the synthesis history the
// failed frame left. The measurements leave all of it out as withheld samples ("checksum failed") while the decoded PCM, the verification and the findings stay as they are.
public class MpegAudioDamagedUnitsTests
{
    // The files: the first three are hand-built or made with the encoders that wrote their sources, with the third frame's CRC wrong; the last three are encoder-written
    // files with one frame's stored CRC changed (make_mpeg_ac3_damaged_units_fixtures.py).
    public static TheoryData<string, long> Names => new()
    {
        { "mpeg-audio/mpeg1-layer3-crc-mismatch.mp3", 1152 + 1056 },
        { "mpeg-audio/layer2/crc-mismatch.mp2", 1152 + 480 },
        { "mpeg-audio/damaged-units/layer1-crc-changed.mp1", 384 + 480 },
        { "mpeg-audio/damaged-units/external-twolame-crc-stereo-crc-changed.mp2", 1152 + 480 },
        // The frame after it reads main data out of its bytes, and is left out with it.
        { "mpeg-audio/damaged-units/external-lame-crc-crc-changed.mp3", (2 * 1152) + 1056 },
    };

    private static (Report Report, string Pcm) Analyze(string name, byte[]? data = null, bool measure = true)
    {
        using Stream stream = data is null ? File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name)) : new MemoryStream(data);
        var sink = new PcmHashingSink();
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare, Measure = measure ? new MeasureOptions() : null } });
        return (report, sink.Hash());
    }

    // The failed frame's samples and the span after it.
    [Theory]
    [MemberData(nameof(Names))]
    public void AFailedFrameAndTheSpanAfterItAreWithheld(string name, long withheld)
    {
        (Report report, _) = Analyze(name);
        StreamInfo stream = report.Streams[0];
        StreamMeasurements m = stream.Measurements!;

        Assert.Equal(1, stream.Verification!.Checksums.Single().Failed);
        Assert.Equal(withheld, m.WithheldSamples);
        Assert.Equal(withheld, m.WithheldByReason[WithholdReason.ChecksumFailed]);
        Assert.Equal(1, m.Gaps);
        Assert.Equal(0, m.LostSamples);
        Assert.Equal(stream.Verification.DecodedSamples, m.Samples + m.WithheldSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed");
    }

    // The file is the undamaged one with a frame's stored CRC changed, which the parser alone sees: the decoded PCM is the undamaged file's.
    [Theory]
    [InlineData("mpeg-audio/external-lame-crc.mp3", "mpeg-audio/damaged-units/external-lame-crc-crc-changed.mp3")]
    [InlineData("mpeg-audio/external-twolame-crc-stereo.mp2", "mpeg-audio/damaged-units/external-twolame-crc-stereo-crc-changed.mp2")]
    [InlineData("mpeg-audio/mpeg1-layer1-crc.mp1", "mpeg-audio/damaged-units/layer1-crc-changed.mp1")]
    public void ChangingACrcChangesNeitherTheDecodedPcmNorTheSamplesDecoded(string undamaged, string damaged)
    {
        (Report before, string beforePcm) = Analyze(undamaged);
        (Report after, string afterPcm) = Analyze(damaged);

        Assert.Equal(beforePcm, afterPcm);
        Assert.Equal(before.Streams[0].Verification!.DecodedSamples, after.Streams[0].Verification!.DecodedSamples);
        Assert.Equal(0, before.Streams[0].Measurements!.WithheldSamples);
        Assert.True(after.Streams[0].Measurements!.WithheldSamples > 0);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void MeasuringTheMeasurementsAddsWhatTheMeasureGoldenHolds(string name, long withheld)
    {
        Assert.True(withheld > 0);
        string actual = Encspect.Tests.Measurement.MeasurementFixtureTests.Golden(Analyze(name).Report, Path.GetFileNameWithoutExtension(name));
        string path = Fixtures.MpegCompanion(name, ".measure.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void WithholdingChangesNeitherTheDecodedSamplesNorTheVerificationNorAFinding(string name, long withheld)
    {
        Assert.True(withheld > 0);
        (Report plain, string plainPcm) = Analyze(name, measure: false);
        (Report measured, string measuredPcm) = Analyze(name);

        Assert.Equal(plainPcm, measuredPcm);
        Assert.Equal(plain.Streams[0].Verification!.DecodedSamples, measured.Streams[0].Verification!.DecodedSamples);
        Assert.True(plain.Streams[0].Verification!.Checksums.SequenceEqual(measured.Streams[0].Verification!.Checksums));
        Assert.Equal(plain.Findings.Select(f => f.Code).Order(), measured.Findings.Where(f => !f.Code.StartsWith("measure.", StringComparison.Ordinal)).Select(f => f.Code).Order());
    }

    // A protected frame that holds its CRC, and an unprotected stream, withhold nothing.
    [Theory]
    [InlineData("mpeg-audio/external-lame-crc.mp3")]
    [InlineData("mpeg-audio/external-lame-cbr128-joint.mp3")]
    [InlineData("mpeg-audio/mpeg1-layer1-crc.mp1")]
    public void FramesWithoutAFailedCheckWithholdNothing(string name)
    {
        (Report report, _) = Analyze(name);
        StreamMeasurements m = report.Streams[0].Measurements!;

        Assert.Equal(0, m.WithheldSamples);
        Assert.Equal(0, m.Gaps);
    }

    // mpeg1-layer1-crc.mp1 is six frames of 256 bytes and 384 samples. The file is the six frames, a gap of 100 bytes and the six again with the CRC of the first of them changed: the first 480 samples after the gap are withheld
    // as after a gap (the frame and 96 of the next), and the 480 after the failed frame count from the same place, so the larger is withheld, not their sum: 384 + 480. The frame
    // before the gap, whose end no header follows, is left out too (384).
    [Fact]
    public void AFailedFrameRightAfterAGapWithholdsTheLargerOfTheTwoSpansNotTheirSum()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mpeg1-layer1-crc.mp1"));
        byte[] data = [.. source, .. Enumerable.Repeat((byte)0x11, 100), .. source];
        data[source.Length + 100 + 4] ^= 0x55;
        (Report report, _) = Analyze("gap.mp1", data);
        StreamMeasurements m = report.Streams[0].Measurements!;

        Assert.Equal(384 + 384 + 480, m.WithheldSamples);
        Assert.Equal(480, m.WithheldByReason.AfterGap);
        Assert.Equal(384, m.WithheldByReason[WithholdReason.DamagedData]);
        Assert.Equal(384, m.WithheldByReason[WithholdReason.ChecksumFailed]);
    }

    // layer1-steps-32k-switch-none.mp1: stereo frames with mono frames in the middle, 192 bytes and 384 samples each, without CRC.
    private const string Switch = "mpeg-audio/emphasis/layer1-steps-32k-switch-none.mp1";
    private const int SwitchFrame = 192;

    private sealed class Samples : IPcmSink
    {
        public Dictionary<(long Position, int Channel), float> Written { get; } = [];

        public void Write(PcmBlock block)
        {
            for (int c = 0; c < block.Channels; c++)
            {
                for (int n = 0; n < block.Length; n++)
                {
                    Written[(block.Position + n, c)] = block.Floats[(c * block.Stride) + n];
                }
            }
        }

        public void End(long samples)
        {
        }
    }

    // The fixture's frames and the index of the last stereo frame before the mono ones.
    private static (byte[][] Frames, int LastStereo) SwitchFrames()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Switch));
        byte[][] frames = [.. data.Chunk(SwitchFrame)];
        int firstMono = Array.FindIndex(frames, f => f[3] >> 6 == 3);
        Assert.True(firstMono > 0 && frames[(firstMono + 2)..].Any(f => f[3] >> 6 != 3), "stereo, then at least two mono frames, then stereo");
        return (frames, firstMono - 1);
    }

    private static Samples DecodedSamples(byte[] data)
    {
        var sink = new Samples();
        using var stream = new MemoryStream(data);
        Analyzer.CreateDefault().Analyze("switch.mp1", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
        return sink;
    }

    // The last stereo frame before the mono ones is lost: the mono frames use up the span after the gap for the first channel only, so the second channel's, whose state the lost
    // frame would have left, is still due at the first stereo frame after them. Every sample written is the undamaged stream's (the lost frame has no position).
    [Fact]
    public void ALostStereoFrameBeforeMonoFramesAlsoWithholdsAtTheNextStereoFrame()
    {
        (byte[][] frames, int lost) = SwitchFrames();
        Samples whole = DecodedSamples([.. frames.SelectMany(f => f)]);
        Samples damaged = DecodedSamples([.. frames.SelectMany((f, i) => i == lost ? new byte[SwitchFrame] : f)]);

        Assert.Equal(whole.Written.Count - (2 * (384 + 480 + 480)), damaged.Written.Count);
        foreach (((long position, int channel), float value) in damaged.Written)
        {
            long at = position < lost * 384 ? position : position + 384;
            Assert.True(Math.Abs(whole.Written[(at, channel)] - value) < 1e-6, $"channel {channel} at {position}");
        }
    }

    // The first count frames of an MPEG-1 Layer III fixture without a VBR header frame, whose first frame reads nothing from a bit reservoir, so the parts join cleanly.
    private static byte[][] Layer3Frames(string name, int count)
    {
        ReadOnlySpan<int> kilobits = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        var frames = new byte[count][];
        int offset = 0;
        for (int i = 0; i < count; i++)
        {
            Assert.True(data[offset] == 0xFF && data[offset + 1] == 0xFB, "an unprotected MPEG-1 Layer III frame");
            int length = (144000 * kilobits[data[offset + 2] >> 4] / 44100) + ((data[offset + 2] >> 1) & 1);
            frames[i] = data[offset..(offset + length)];
            offset += length;
        }

        Assert.True(frames[0][4] == 0 && frames[0][5] >> 7 == 0, "main_data_begin is 0");
        return frames;
    }

    // The same in Layer III, whose overlap is part of the state too: ten stereo frames, six mono and ten stereo ones, the last of the first ten lost.
    [Fact]
    public void ALostStereoLayer3FrameBeforeMonoFramesAlsoWithholdsAtTheNextStereoFrame()
    {
        byte[][] stereo = Layer3Frames("external-lame-stereo-music.mp3", 10);
        byte[][] frames = [.. stereo, .. Layer3Frames("external-fhg-mono-cbr.mp3", 6), .. stereo];
        const int lost = 9;
        Samples whole = DecodedSamples([.. frames.SelectMany(f => f)]);
        Samples damaged = DecodedSamples([.. frames.SelectMany((f, i) => i == lost ? new byte[f.Length] : f)]);

        Assert.Equal(whole.Written.Count - (2 * (1152 + 1056 + 1056)), damaged.Written.Count);
        foreach (((long position, int channel), float value) in damaged.Written)
        {
            long at = position < lost * 1152 ? position : position + 1152;
            Assert.True(Math.Abs(whole.Written[(at, channel)] - value) < 1e-6, $"channel {channel} at {position}");
        }
    }

    // The same frame with a wrong CRC-16 (the fixture's frames with a CRC added, in place of the last two bytes, which no field uses): the measurements leave out the frame,
    // the 480 samples after it, and 480 samples from the first stereo frame after the mono ones.
    [Fact]
    public void AFailedStereoFrameBeforeMonoFramesAlsoWithholdsAtTheNextStereoFrame()
    {
        (byte[][] frames, int failed) = SwitchFrames();
        byte[][] protectedFrames = [.. frames.Select(WithCrc)];
        (Report intact, string intactPcm) = Analyze("switch.mp1", [.. protectedFrames.SelectMany(f => f)]);
        Assert.Equal(0, intact.Streams[0].Verification!.Checksums.Single().Failed);
        Assert.Equal(0, intact.Streams[0].Measurements!.WithheldSamples);

        protectedFrames[failed][4] ^= 0x55;
        (Report report, string pcm) = Analyze("switch.mp1", [.. protectedFrames.SelectMany(f => f)]);

        Assert.Equal(intactPcm, pcm);
        Assert.Equal(1, report.Streams[0].Verification!.Checksums.Single().Failed);
        Assert.Equal(384 + 480 + 480, report.Streams[0].Measurements!.WithheldSamples);
    }

    // The mode of the failed frame may be what is wrong: read as mono, it still leaves the second channel's state as it was before it.
    [Fact]
    public void AFailedFrameReadAsMonoAlsoWithholdsAtTheNextStereoFrame()
    {
        (byte[][] frames, int failed) = SwitchFrames();
        byte[][] protectedFrames = [.. frames.Select(WithCrc)];
        protectedFrames[failed][3] |= 0xC0;

        (Report report, _) = Analyze("switch.mp1", [.. protectedFrames.SelectMany(f => f)]);

        Assert.Equal(1, report.Streams[0].Verification!.Checksums.Single().Failed);
        Assert.Equal(384 + 480 + 480, report.Streams[0].Measurements!.WithheldSamples);
    }

    // Damage of Layer I frames without a CRC-16 that nothing else shows: bytes inserted, so that the frame's end is not where the next header stands; two neighbors that each
    // lost bytes; and a header damaged from two channels to one. Each leaves out at least the frame and the 480 samples after it.
    [Theory]
    [InlineData("inserted")]
    [InlineData("two-short")]
    [InlineData("mode")]
    public void ADamagedLayer1FrameWithoutACrcIsWithheld(string damage)
    {
        (byte[][] frames, int failed) = SwitchFrames();
        byte[][] stereo = frames[..(failed + 1)];
        const int at = 2;
        switch (damage)
        {
            case "inserted":
                stereo[at] = [.. stereo[at][..100], 0, 0, 0, 0, 0, .. stereo[at][100..]];
                break;
            case "two-short":
                stereo[at] = [.. stereo[at][..100], .. stereo[at][103..]];
                stereo[at + 1] = [.. stereo[at + 1][..100], .. stereo[at + 1][103..]];
                break;
            default:
                stereo[at] = [.. stereo[at]];
                stereo[at][3] |= 0xC0;
                break;
        }

        (Report report, _) = Analyze("switch.mp1", [.. stereo.SelectMany(f => f)]);

        // The 480 samples after the frame are "after a gap" instead where sync is lost there too.
        StreamMeasurements m = report.Streams[0].Measurements!;
        Assert.Equal(384 + 480, m.WithheldSamples);
        Assert.Equal(m.WithheldSamples, m.WithheldByReason[WithholdReason.DamagedData] + m.WithheldByReason[WithholdReason.AfterGap]);
        Assert.True(m.WithheldByReason[WithholdReason.DamagedData] >= 384);
    }

    // A byte inserted into a frame of a later layer or with a CRC-16, which covers neither the samples nor the main data: no header follows where the frame ends, so the frame
    // and what reads its bytes are left out, not only what comes after the lost sync.
    [Theory]
    [InlineData("external-ffmpeg-mp2.mp2", 5, -1, 1152)]
    [InlineData("external-twolame-crc-stereo.mp2", 9, -1, 1152)]
    [InlineData("external-lame380w-cbr.mp3", 2, 50, 2 * 1152)]
    public void AFrameWhoseEndNoHeaderFollowsIsLeftOut(string name, int index, int at, int left)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        using var undamaged = new MemoryStream(data);
        Node frame = Analyzer.CreateDefault().Analyze(name, undamaged, new AnalysisOptions()).Streams[0].Nodes.SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame).ElementAt(index);
        int offset = (int)frame.Offset + (at >= 0 ? at : (int)frame.Length / 2);

        (Report report, _) = Analyze(name, [.. data[..offset], 0x55, .. data[offset..]]);

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.sync-lost");
        Assert.Equal(left, report.Streams[0].Measurements!.WithheldByReason[WithholdReason.DamagedData]);
    }

    // Lost headers of a free-format stream: two with a frame between them, the third frame's at the start of the stream, and several in a row. The frame length stays.
    [Theory]
    [InlineData(10, 12)]
    [InlineData(2)]
    [InlineData(5, 6, 7)]
    [InlineData(1)]
    public void LostHeadersDoNotMakeAFreeFormatFrameLonger(params int[] lost)
    {
        const string name = "external-lame-free-format.mp3";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        using var undamaged = new MemoryStream(data);
        Node[] frames = [.. Analyzer.CreateDefault().Analyze(name, undamaged, new AnalysisOptions()).Streams[0].Nodes.SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame)];
        foreach (int index in lost)
        {
            data.AsSpan((int)frames[index].Offset, 4).Clear();
        }

        (Report report, _) = Analyze(name, data);

        Node[] left = [.. report.Streams[0].Nodes.SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame)];
        // A header-like word inside a frame can cost one more frame at the resync; none is as long as two.
        Assert.InRange(left.Length, frames.Length - lost.Length - 1, frames.Length - lost.Length);
        Assert.All(left, f => Assert.True(f.Length <= frames[0].Length + 1));
        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.free-format-length-changed");
    }

    // Mode bits damaged to one channel, in one frame or two, without a CRC-16: the frames are left out in every layer, also where the two differ in their padding.
    [Theory]
    [InlineData("external-cro2-stereo.mp1", 4, 2, 384)]
    [InlineData("external-ffmpeg-mp2.mp2", 6, 1, 1152)]
    [InlineData("external-lame380w-cbr.mp3", 24, 1, 1152)]
    public void AShortRunOfAnotherChannelCountWithoutACrcIsLeftOut(string name, int index, int count, int samples)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        using var undamaged = new MemoryStream(data);
        Node[] frames = [.. Analyzer.CreateDefault().Analyze(name, undamaged, new AnalysisOptions()).Streams[0].Nodes.SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame)];
        foreach (Node frame in frames.Skip(index).Take(count))
        {
            data[frame.Offset + 3] |= 0xC0;
        }

        (Report report, _) = Analyze(name, data);

        Assert.True(report.Streams[0].Measurements!.WithheldByReason[WithholdReason.DamagedData] >= count * samples);
    }

    // The first frames' headers lost: what starts behind them starts late, and its start is left out as after a gap.
    [Theory]
    [InlineData("external-cro2-stereo.mp1", 1)]
    [InlineData("external-ffmpeg-mp2.mp2", 0)]
    [InlineData("mp3-surround/external-fhg-moving-voices-48k-vbr.mp3", 0)]
    public void AStreamThatStartsBehindDamagedFramesLeavesItsStartOut(string name, int index)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        using var undamaged = new MemoryStream(data);
        Node[] frames = [.. Analyzer.CreateDefault().Analyze(name, undamaged, new AnalysisOptions()).Streams[0].Nodes.SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame)];
        data.AsSpan((int)frames[0].Offset, (int)(frames[index].Offset + frames[index].Length - frames[0].Offset)).Clear();

        (Report report, _) = Analyze(name, data);

        Assert.True(report.Streams[0].Measurements!.WithheldByReason.AfterGap > 0);
    }

    // Bytes before a VBR header frame take nothing from the audio: the stream starts with that frame.
    [Theory]
    [InlineData("external-fhg-surround-vbr.mp3")]
    [InlineData("mp3-surround/external-mp3sx-lame-v2-xing.mp3")]
    [InlineData("external-lame3995-vbr.mp3")]
    public void AStreamThatStartsWithItsVbrHeaderFrameStartsWhole(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        using var undamaged = new MemoryStream(data);
        Node first = Walk(Analyzer.CreateDefault().Analyze(name, undamaged, new AnalysisOptions()).Root).First(n => n.Kind == NodeKind.Frame);

        (Report report, _) = Analyze(name, [.. data[..(int)first.Offset], .. new byte[100], .. data[(int)first.Offset..]]);

        Assert.Equal(0L, report.Streams[0].Measurements!.WithheldByReason.AfterGap);
    }

    // A header damaged to one channel is 15 bytes of side information shorter, which shifts where the main data of every frame counted back through it start, whether or not they use its bytes.
    [Fact]
    public void AFrameWhoseMainDataStartBeyondADamagedHeaderIsInDoubt()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "external-lame3995-vbr.mp3"));
        using var undamaged = new MemoryStream(data);
        Node damaged = Walk(Analyzer.CreateDefault().Analyze("lame.mp3", undamaged, new AnalysisOptions()).Root).Where(n => n.Kind == NodeKind.Frame).ElementAt(69);
        data[damaged.Offset + 3] |= 0xC0;

        (Report report, _) = Analyze("lame.mp3", data);

        // The damaged frame, the frames that read through it and the 96 samples of the next one that depend on them.
        Assert.Equal(3456L, report.Streams[0].Measurements!.WithheldByReason.DamagedData);
    }

    // One or two zero bytes after the last frame are padding, as between two frames.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ZeroBytesAfterTheLastFrameTakeNothingFromIt(int zeros)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "external-lame3995-vbr.mp3"));

        (Report report, _) = Analyze("lame.mp3", [.. data, .. new byte[zeros]]);
        (Report undamaged, _) = Analyze("lame.mp3", data);

        Assert.Equal(undamaged.Streams[0].Measurements!.WithheldByReason, report.Streams[0].Measurements!.WithheldByReason);
    }

    // An element's CRC covers only its first bits, so an element can be unreadable while it holds: no checksum failed then.
    [Fact]
    public void TheFrameThatHoldsAnUnreadableMp3ProElementIsLeftOutAsDamaged()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3pro", "external-musicmatch10-mp3pro-44k-cbr32.mp3"));
        data[16126] ^= 0x80;

        (Report report, _) = Analyze("mm.mp3", data);

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-data-invalid");
        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3pro-crc-mismatch");
        Assert.Equal(0L, report.Streams[0].Measurements!.WithheldByReason.ChecksumFailed);
        Assert.NotEqual(0L, report.Streams[0].Measurements!.WithheldByReason.DamagedData);
    }

    // A flipped bit of the bitrate index doubles a frame's length, so that it holds the next one: the frame is cut at the header that stands at the old spacing.
    [Fact]
    public void AFrameThatABitrateBitMakesHoldTheNextOneIsCut()
    {
        const string name = "external-lame380w-cbr.mp3";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        using var undamaged = new MemoryStream(data);
        Node[] frames = [.. Analyzer.CreateDefault().Analyze(name, undamaged, new AnalysisOptions()).Streams[0].Nodes.SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame)];
        data[frames[10].Offset + 2] ^= 0x40;

        (Report report, _) = Analyze(name, data);

        Node[] left = [.. report.Streams[0].Nodes.SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame)];
        Assert.Equal(frames.Select(f => f.Offset), left.Select(f => f.Offset));
    }

    // Silent frames of 160 and 128 kbps (522 and 417 bytes at 44.1 kHz), with a header of 160 kbps inside the first one at the next frame's length: its frame would end where
    // the second frame does, past the one that holds it, so it is audio data and not a swallowed frame.
    [Fact]
    public void AHeaderInAudioDataThatStatesItsFramesOwnLengthDoesNotCutIt()
    {
        static byte[] Silent(byte bitrate, int length) => [0xFF, 0xFB, bitrate, 0x00, .. new byte[length - 4]];
        byte[] holding = Silent(0xA0, 522);
        ((byte[])[0xFF, 0xFB, 0xA0, 0x00]).CopyTo(holding, 417);
        byte[] data = [.. Enumerable.Range(0, 4).SelectMany(_ => Silent(0x90, 417)), .. holding, .. Enumerable.Range(0, 4).SelectMany(_ => Silent(0x90, 417))];

        (Report report, _) = Analyze("silent.mp3", data);

        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.frame-cut");
        Assert.Equal(9, report.Streams[0].Nodes.SelectMany(n => n.Children).Count(n => n.Kind == NodeKind.Frame));
    }

    // The first frame of a stream that follows another has none of its own before it, as the file's first has not.
    [Fact]
    public void AFirstFrameOfALaterStreamThatHoldsTheNextOneIsCut()
    {
        byte[] first = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "external-twolame-mpeg2-mono.mp2"));
        byte[] data = [.. first, .. File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "external-lame-no-reservoir.mp3"))];
        long[] intact = Offsets(Analyze("joined.mp3", data).Report);
        data[first.Length + 2] ^= 0x40;

        Assert.Equal(intact, Offsets(Analyze("joined.mp3", data).Report));

        static long[] Offsets(Report report) => [.. report.Streams.SelectMany(s => s.Nodes).SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame).Select(n => n.Offset)];
    }

    // A mono Layer I frame of 384 kbps with allocation 15 in subband 0 and nothing else. Xing's frames have zero bits where its 16-bit samples would be; samples that are
    // there have ones, and the frame is then read as other decoders read it.
    [Theory]
    [InlineData(0x00, "Forbidden, without samples")]
    [InlineData(0x55, "Forbidden")]
    public void Allocation15IsReadWithoutSamplesOnlyWhereTheirBitsAreZero(byte sample, string value)
    {
        byte[] frame = [0xFF, 0xFF, 0xC0, 0xC0, 0xF0, .. new byte[412]];
        // Past the 128 bits of allocation and the scalefactor: byte 21 starts 4 bits before the second sample.
        frame.AsSpan(21, 20).Fill(sample);
        byte[] data = [.. frame, .. frame, .. frame];

        (Report report, _) = Analyze("allocation.mp1", data);

        Node allocation = Walk(report.Root).First(n => n.Name == "Channel 0");
        Assert.Equal(value, allocation.Value!.ToString());
    }

    // A damaged mp3PRO element lies in the bytes of a frame before the one it belongs to: the frame that holds its start is left out whole, core included.
    [Fact]
    public void TheFrameThatHoldsADamagedMp3ProElementIsLeftOut()
    {
        const string name = "external-musicmatch10-mp3pro-44k-cbr32.mp3";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3pro", name));
        using var undamaged = new MemoryStream(data);
        Report intact = Analyzer.CreateDefault().Analyze(name, undamaged, new AnalysisOptions());
        Node[] elements = [.. Walk(intact.Root).Where(n => n.Name == "SBR Element")];
        data[elements[60].Offset + 4] ^= 0x10;

        (Report report, _) = Analyze(name, data);

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-crc-mismatch");
        Assert.Equal(2304L, report.Streams[0].Measurements!.WithheldByReason[WithholdReason.ChecksumFailed]);
    }

    private static IEnumerable<Node> Walk(Node node) => node.Children.SelectMany(Walk).Prepend(node);

    // The same in the records of a DCC-Studio file: bytes inserted, so that the next record is not where this one ends, and mode bits damaged to one channel.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADamagedRecordWithoutACrcIsLeftOut(bool isInsertion)
    {
        const string name = "dcc-studio/external-cro2-44k.mpp";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        using var undamaged = new MemoryStream(data);
        Node frame = Analyzer.CreateDefault().Analyze(name, undamaged, new AnalysisOptions()).Streams[0].Nodes.SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame).ElementAt(8);
        int offset = (int)frame.Offset;
        byte[] damaged = isInsertion ? [.. data[..(offset + 100)], 0x55, 0x55, 0x55, .. data[(offset + 100)..]] : [.. data[..(offset + 3)], (byte)(data[offset + 3] | 0xC0), .. data[(offset + 4)..]];

        (Report report, _) = Analyze(name, damaged);

        Assert.True(report.Streams[0].Measurements!.WithheldByReason[WithholdReason.DamagedData] >= 384);
    }

    // A frame the parser hands over as in doubt (main data from a frame that cannot be read or across lost sync): the decoders that build on the core leave out what
    // depends on it as "damaged data", not as "checksum failed".
    [Theory]
    [InlineData("mpeg-audio/external-lame-nogap-second.mp3")]
    [InlineData("mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3")]
    [InlineData("mpeg-audio/mp3v/external-plusv-44k-stereo-cbr64.mp3")]
    [InlineData("mpeg-audio/mp3-surround/external-fhg-channels-in-turn.mp3")]
    public void WhatDependsOnAFrameInDoubtIsLeftOutAsDamagedData(string name)
    {
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => new Doubting(d, 8))];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        using Stream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));

        Report report = analyzer.Analyze(Path.GetFileName(name), stream, new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } });

        StreamMeasurements m = report.Streams[0].Measurements!;
        Assert.True(m.WithheldByReason[WithholdReason.DamagedData] > 0);
        Assert.Equal(0, m.WithheldByReason[WithholdReason.ChecksumFailed]);
    }

    // A decoder handed one frame as in doubt. The host has not seen it, so only what the decoder itself leaves out counts.
    private sealed class Doubting(IDecoder real, int frame) : IDecoder
    {
        public string Id => real.Id;

        public long WorkPerInputByte => real.WorkPerInputByte;

        public bool DeclaresChecksums => real.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context) => new Frames(real.Open(context), frame);

        private sealed class Frames(IFrameDecoder frames, int doubtful) : IFrameDecoder
        {
            private int _index;

            public int Decode(in CodedFrame frame) => frames.Decode(_index++ == doubtful ? frame with { IsInDoubt = true } : frame);

            public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => frames.Finish(end);
        }
    }

    // A Layer I frame with protection_bit 0 and the CRC-16 of ISO/IEC 11172-3 2.4.3.1 over the header's last two bytes and the bit allocations (16 bytes a channel).
    private static byte[] WithCrc(byte[] frame)
    {
        int allocation = frame[3] >> 6 == 3 ? 16 : 32;
        Assert.True(frame[^2] == 0 && frame[^1] == 0, "the frame's last two bytes are unused");
        byte[] result = [frame[0], (byte)(frame[1] & 0xFE), frame[2], frame[3], 0, 0, .. frame[4..^2]];
        int crc = 0xFFFF;
        foreach (byte value in (byte[])[result[2], result[3], .. result[6..(6 + allocation)]])
        {
            for (int bit = 7; bit >= 0; bit--)
            {
                bool carry = ((crc >> 15) & 1) != ((value >> bit) & 1);
                crc = (crc << 1) & 0xFFFF;
                crc ^= carry ? 0x8005 : 0;
            }
        }

        result[4] = (byte)(crc >> 8);
        result[5] = (byte)crc;
        return result;
    }
}
