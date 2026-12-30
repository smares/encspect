using Encspect.Core;
using Encspect.Formats.Wma;
using Encspect.Formats.Wma.Decoding.Lossless;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The decoder of Windows Media Audio Lossless (docs/design/wma-lossless-decoding.md): the positions of what it writes, the channels of a multichannel stream, and what a gap takes with it.
// The samples against FFmpeg's and Microsoft's are the cross-check's (crosscheck_wma_pcm.py), their hashes the goldens'.
public class WmaLosslessDecoderTests
{
    private sealed class Collect : IPcmSink
    {
        public List<(long First, int[] Values)> Runs { get; } = [];

        public long Samples => Runs.Sum(r => (long)r.Values.Length) / Math.Max(1, Channels);

        public int Channels { get; set; } = 1;

        public void Write(PcmBlock block)
        {
            Channels = block.Channels;
            var all = new int[block.Length * block.Channels];
            for (int c = 0; c < block.Channels; c++)
            {
                block.IntegerChannel(c).CopyTo(all.AsSpan(c * block.Length));
            }

            Runs.Add((block.Position, all));
        }

        public void End(long samples)
        {
        }

        // The stretches of consecutive positions, each as the first position and the samples of channel 0.
        public List<(long First, int[] Samples)> Stretches()
        {
            var stretches = new List<(long First, List<int> Samples)>();
            foreach ((long first, int[] values) in Runs)
            {
                int length = values.Length / Channels;
                if (stretches.Count == 0 || stretches[^1].First + stretches[^1].Samples.Count != first)
                {
                    stretches.Add((first, []));
                }

                stretches[^1].Samples.AddRange(values.Take(length));
            }

            return [.. stretches.Select(s => (s.First, s.Samples.ToArray()))];
        }
    }

    private static (Report Report, Collect Sink) Decode(byte[] data, MeasureOptions? measure = null)
    {
        var sink = new Collect();
        using var file = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("probe.wma", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink, Measure = measure } });
        return (report, sink);
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));

    [Theory]
    [InlineData("asf/external-windows-wma92lossless-stereo-44k-16.wma", 88_200, 2)]
    [InlineData("asf/external-windows-wma92lossless-stereo-44k-24.wma", 88_200, 2)]
    [InlineData("asf/external-windows-wma92lossless-5.1-48k-24.wma", 24_000, 6)]
    public void TheOutputIsEveryFramesSamplesFromThePositionZero(string name, long samples, int channels)
    {
        (Report report, Collect sink) = Decode(Read(name));
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal(samples, stream.Samples);
        Assert.Equal(samples, stream.Verification!.DecodedSamples);
        Assert.Equal(0, sink.Runs[0].First);
        Assert.Equal(samples, sink.Samples);
        Assert.Equal(channels, sink.Channels);
        Assert.False(stream.Verification.IsLossy);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    // The 16-bit file's channels are integers of 16 bits and the 24-bit file's of 24: nothing outside them is written.
    [Fact]
    public void TheSamplesFitTheirWidth()
    {
        (_, Collect sink) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-16.wma"));
        Assert.All(sink.Runs.SelectMany(r => r.Values), v => Assert.InRange(v, short.MinValue, short.MaxValue));
        (_, Collect wide) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-24.wma"));
        Assert.All(wide.Runs.SelectMany(r => r.Values), v => Assert.InRange(v, -(1 << 23), (1 << 23) - 1));
    }

    // The frames the packets before the gap finished are written (frames 0 to 16 of the undamaged file); the packet with the changed sequence number holds a seekable frame, so
    // from it the output equals the undamaged file's (frames 18 and 19), the frames after it are withheld up to the next seekable packet, and from there the output equals
    // the undamaged file's again (frame 30 on). Microsoft's decoder writes exactly these frames (development.md, "WMA Lossless decoding").
    [Fact]
    public void AfterAGapTheFramesUpToTheNextSeekableSubframeAreWithheld()
    {
        (Report report, Collect sink) = Decode(Read("asf/derived-windows-wma92lossless-stereo-44k-16-damaged.asf"), new MeasureOptions());
        (_, Collect whole) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-16.wma"));
        StreamInfo stream = Assert.Single(report.Streams);

        List<(long First, int[] Samples)> stretches = sink.Stretches();
        Assert.Equal(3, stretches.Count);
        int[] undamaged = whole.Stretches()[0].Samples;
        Assert.Equal(undamaged.Take(17 * 2048), stretches[0].Samples);
        Assert.Equal(undamaged.Skip(18 * 2048).Take(2 * 2048), stretches[1].Samples);
        Assert.Equal(undamaged.Skip(30 * 2048), stretches[2].Samples);
        Assert.True(stream.Measurements!.WithheldSamples > 0);
        Assert.Equal(stream.Measurements.WithheldSamples, stream.Measurements.WithheldByReason[WithholdReason.AfterGap]);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "measure.failed");
    }

    // An invalid frame that goes on from the packet before: Microsoft's decoder restarts at the next packet whose seekable bit is set and writes the undamaged file's
    // frames from its first frame (9 here), bit for bit (the Windows run 46742264741 and the cross-check); the frames in between are lost, not read from bits that are no frame start.
    [Fact]
    public void AfterAnInvalidFrameTheOutputResumesAtTheNextSeekablePacket()
    {
        (Report report, Collect sink) = Decode(Read("asf/derived-windows-wma92lossless-stereo-44k-16-header-damaged.asf"));
        (_, Collect whole) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-16.wma"));
        List<(long First, int[] Samples)> stretches = sink.Stretches();
        int[] undamaged = whole.Stretches()[0].Samples;
        Assert.Equal(2, stretches.Count);
        Assert.Equal(undamaged.Take(5 * 2048), stretches[0].Samples);
        Assert.Equal(undamaged.Skip(9 * 2048), stretches[1].Samples);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
    }

    // Two losses in one file: a changed sequence number (packet 3) and an invalid crossing frame later (packet 13). Each resumes at the next packet with a seekable bit, so the output ends
    // with the undamaged file's frames from 39 on, as the file with the second damage alone does.
    [Fact]
    public void AnEarlierLossDoesNotStopTheRestartAfterALaterOne()
    {
        (_, Collect sink) = Decode(Read("asf/derived-windows-wma92lossless-stereo-44k-16-two-damages.asf"));
        (_, Collect whole) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-16.wma"));
        List<(long First, int[] Samples)> stretches = sink.Stretches();
        int[] undamaged = whole.Stretches()[0].Samples;
        Assert.Equal(undamaged.Skip(39 * 2048), stretches[^1].Samples);
        Assert.Equal(undamaged.Take(3 * 2048), stretches[0].Samples.Take(3 * 2048));
    }

    // A changed sequence number in a packet with no seekable frame (the ninth): the decoder waits for the next packet that has one, which is the one after the next (frame 30), where
    // the output equals the undamaged file's (Microsoft's decoder resumes there too, the Windows run of the committed file).
    [Fact]
    public void AfterAGapInAPacketWithoutASeekableFrameTheNextSeekablePacketIsUsed()
    {
        (_, Collect sink) = Decode(Read("asf/derived-windows-wma92lossless-stereo-44k-16-sequence-late.asf"));
        (_, Collect whole) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-16.wma"));
        List<(long First, int[] Samples)> stretches = sink.Stretches();
        int[] undamaged = whole.Stretches()[0].Samples;
        Assert.Equal(2, stretches.Count);
        Assert.Equal(undamaged.Take(23 * 2048), stretches[0].Samples);
        Assert.Equal(undamaged.Skip(30 * 2048), stretches[1].Samples);
    }

    // Sixteen packets missing leave the 4-bit sequence numbers lined up, so only the container shows the loss (asf.object-missing): the frames before it are decoded, the frame that goes on
    // across it is lost, and decoding goes on at the next packet with a seekable bit. Microsoft's decoder writes 47,752 samples (windows-wma-decode.yml, run 48231841678): 512 more at
    // the loss than the analyzer (crosscheck_wma_pcm.py, DAMAGED_EXPLAINED), and the same frames after it.
    [Fact]
    public void AfterSixteenMissingObjectsTheNextSeekablePacketIsUsed()
    {
        (Report report, Collect sink) = Decode(Read("asf/derived-windows-wma92lossless-stereo-44k-16-objects-lost-16.asf"));
        (_, Collect whole) = Decode(Read("asf/external-windows-wma92lossless-stereo-44k-16-latency-enc100.wma"));
        List<(long First, int[] Samples)> stretches = sink.Stretches();
        int[] undamaged = whole.Stretches()[0].Samples;
        Assert.Contains(report.Findings, f => f.Code == "asf.object-missing");
        Assert.Equal(2, stretches.Count);
        Assert.Equal(47_240, sink.Samples);
        Assert.Equal(undamaged.Take(2560), stretches[0].Samples);
        Assert.Equal(undamaged.Skip(43_520).Take(44_680), stretches[1].Samples);
    }

    // Damage anywhere never throws, and what is written is a whole number of frames' samples at frame positions.
    [Theory]
    [InlineData(3_000)]
    [InlineData(30_000)]
    [InlineData(90_000)]
    public void DamagedDataIsAGapAndNeverAnException(int at)
    {
        byte[] data = Read("asf/external-windows-wma92lossless-stereo-44k-16.wma");
        var random = new Random(at);
        for (int i = 0; i < 300; i++)
        {
            data[at + i] = (byte)random.Next(256);
        }

        (Report report, Collect sink) = Decode(data, new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "measure.failed");
        Assert.Equal(stream.Verification!.DecodedSamples, sink.Samples);
        Assert.All(sink.Runs, r => Assert.Equal(0, r.First % 2048));
    }

    // The stored CRC-32 of the Matroska file's Cluster changed: its frames are written as they are and the measurements leave their positions out as "checksum failed".
    [Fact]
    public void AFrameInAClusterWhoseCrcFailsIsWrittenAndWithheldFromTheMeasurements()
    {
        byte[] data = Read("matroska/external-ffmpeg-acm-wma-lossless.mka");
        (Report whole, Collect wholeSink) = Decode(data, new MeasureOptions());
        int cluster = data.AsSpan().IndexOf(new byte[] { 0x1F, 0x43, 0xB6, 0x75 });
        int crc = Array.IndexOf(data, (byte)0xBF, cluster + 4);
        Assert.Equal(0x84, data[crc + 1]);
        data[crc + 2] ^= 0xFF;

        (Report report, Collect sink) = Decode(data, new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(wholeSink.Runs.SelectMany(r => r.Values), sink.Runs.SelectMany(r => r.Values));
        Assert.Equal(Assert.Single(whole.Streams).Samples, stream.Verification!.DecodedSamples);
        Assert.True(stream.Measurements!.WithheldSamples > 0);
        Assert.Equal(stream.Measurements.WithheldSamples, stream.Measurements.WithheldByReason[WithholdReason.ChecksumFailed]);
    }

    // Frame 1's last bit, which says whether another frame follows it, cleared: a decoder leaves the rest of the run unread although the next packet's count places
    // the end of the last frame at its end. What is decoded from there up to the next seekable subframe misses the state of the skipped frames, so the
    // measurements leave it out.
    [Fact]
    public void AfterFramesLeftUnreadTheMeasurementsLeaveOutUpToTheNextSeekableSubframe()
    {
        byte[] data = Read(WmaStream.Lossless);
        byte[] packet = WmaStream.LoadLossless().Objects[0];
        // The bit after the packet header (23 bits), frame 0 (37,493 bits) and frame 1 (36,834 bits).
        int bit = (data.AsSpan().IndexOf(packet) * 8) + 23 + 37_493 + 36_834 - 1;
        data[bit / 8] &= (byte)~(0x80 >> (bit % 8));

        var leftOut = new List<(long, long)>();
        (Report report, _) = Decode(data, new MeasureOptions { LeftOut = (first, length) => leftOut.Add((first, length)) });
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Contains(report.Findings, f => f.Code == "wma.frame-boundary");
        // The frame handed over after the unread ones, at sample 4,096, and no other.
        Assert.Equal((4096L, 2048L), Assert.Single(leftOut.Distinct()));
        Assert.Equal(2048, stream.Measurements!.WithheldByReason[WithholdReason.DamagedData]);
    }

    // Frames handed to the decoder directly, as the walk stores them: a frame of two channels of 2,048 samples.
    private sealed class Direct
    {
        public const int F = 2048;

        public List<(long First, int Length, int Sample)> Written { get; } = [];

        public List<(long First, long Length)> Withheld { get; } = [];

        public List<(long First, long Length)> LeftOut { get; } = [];

        public IFrameDecoder Decoder { get; }

        public List<(string Code, string Message, int Count)> Findings { get; } = [];

        public int[] Record { get; set; } = [];

        public Direct()
        {
            var format = new AudioFormat(0x0163, 2, 44100, 16000, 8192, 16) { ChannelMask = 3 };
            byte[] codec = new byte[18];
            codec[0] = 16;
            codec[2] = 3;
            LosslessParameters parameters = LosslessParameters.Create(format, codec);
            var setup = new DecodeSetup { Stream = new Node("Stream", 0, 1), Channels = 2, BitsPerSample = 16, Shared = parameters };
            var sink = new Marking(this);
            var context = new DecodeContext(setup, CancellationToken.None, (_, code, message, _, count) => Findings.Add((code, message, count)), _ => sink, _ => { }, () => new SampleBuffers(Record, [], 1, Record.Length),
                (first, length, _) => Withheld.Add((first, length)), (first, length, _) => LeftOut.Add((first, length)));
            Decoder = new WmaLosslessDecoder().Open(context);
        }

        public int Decode(long first, bool followsGap = false, bool failsChecksum = false) =>
            Decoder.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, 0), "Frame", first, F) { IsWalked = true, FollowsGap = followsGap, FailsChecksum = failsChecksum });

        private sealed class Marking(Direct owner) : IPcmSink
        {
            public void Write(PcmBlock block) => owner.Written.Add((block.Position, block.Length, block.IntegerChannel(0)[0]));

            public void End(long samples)
            {
            }
        }
    }

    // A frame of one raw PCM subframe: the end trim, one subframe, then its position, length, members, flags, the zero low bits and the samples of both channels.
    private static int[] RawFrame(int sample, bool isRestarted = false)
    {
        var record = new List<int> { 0, 1 | (isRestarted ? LosslessRecordWriter.RestartedFlag : 0), 0, Direct.F, 3, LosslessRecordWriter.RawFlag, 0 };
        record.AddRange(Enumerable.Repeat(sample, Direct.F));
        record.AddRange(Enumerable.Repeat(sample, Direct.F));
        return [.. record];
    }

    // A frame of one subframe that is neither seekable nor raw, with no channel coded: it needs the state a seekable subframe sets.
    private static readonly int[] StatefulFrame = [0, 1, 0, Direct.F, 3, 0, 0, 0, 0];

    // The first subframe of a frame is raw and not seekable and the second is raw and seekable (with parameters: no filters sent, one cascaded filter of order 8 for each channel).
    private static int[] TwoSubframes(int half)
    {
        var record = new List<int> { 0, 2, 0, half, 3, LosslessRecordWriter.RawFlag, 0 };
        record.AddRange(Enumerable.Repeat(5, half * 2));
        record.AddRange([half, half, 3, LosslessRecordWriter.RawFlag | LosslessRecordWriter.SeekableFlag, 0, 0, 1, 8, 0, 1, 8, 0, 0, 1, 0]);
        record.AddRange(Enumerable.Repeat(7, half * 2));
        return [.. record];
    }

    // Samples beyond the depth, here from two zero low bits (10,000 times 4), are limited to the range of 16 bits, as Microsoft's decoder does, and reported once.
    [Fact]
    public void SamplesOutsideTheDepthAreLimitedToItsRangeAndReported()
    {
        int[] record = RawFrame(10000);
        record[6] = 2;
        var direct = new Direct { Record = record };

        Assert.Equal(Direct.F, direct.Decode(0));
        direct.Decoder.Finish(new DecodeEnd(true, 0));

        Assert.Equal(short.MaxValue, direct.Written[^1].Sample);
        (string code, string message, int count) = Assert.Single(direct.Findings);
        Assert.Equal("wma.sample-out-of-range", code);
        Assert.Equal(2 * Direct.F, count);
        // No encoder's input is outside the depth: the frame is damaged, and so is the state the frames up to the next seekable subframe decode from.
        direct.Record = StatefulFrame;
        direct.Decode(Direct.F);
        Assert.Equal([(0L, (long)Direct.F), (Direct.F, Direct.F)], direct.LeftOut);
        Assert.Contains("outside the 16 bits per sample that the stream's header states; the first is at sample position 0 of channel 1", message, StringComparison.Ordinal);
    }

    // A frame of raw samples needs no state, so after a gap it is written whole where it starts in a packet whose seekable bit is set (where Microsoft's decoder restarts),
    // while a frame that needs the state, and a raw frame read from a packet between (with stale sums, from bits that may be no frame start), are withheld.
    [Fact]
    public void AfterAGapAFrameOfRawSamplesInASeekablePacketIsWrittenAndAnyOtherIsWithheld()
    {
        var direct = new Direct { Record = RawFrame(100) };
        Assert.Equal(Direct.F, direct.Decode(0));
        direct.Record = RawFrame(-3, isRestarted: true);

        Assert.Equal(Direct.F, direct.Decode(Direct.F, followsGap: true));
        Assert.Equal(-3, direct.Written[^1].Sample);

        direct.Record = StatefulFrame;
        Assert.Equal(0, direct.Decode(2 * Direct.F));
        Assert.Equal([(2L * Direct.F, (long)Direct.F)], direct.Withheld);
    }

    // Once the stream has restarted at a frame in a seekable packet, a later raw frame in a packet without the bit is written as well (Microsoft's decoder decodes on from the
    // restart); a frame that needs state is withheld while the span after the gap waits, and a raw frame after it is written.
    [Fact]
    public void AfterTheRestartLaterFramesOfRawSamplesAreWrittenWhateverTheirPacket()
    {
        var direct = new Direct { Record = RawFrame(100) };
        direct.Decode(0);
        direct.Record = RawFrame(-3, isRestarted: true);
        Assert.Equal(Direct.F, direct.Decode(Direct.F, followsGap: true));
        direct.Record = RawFrame(-4, isRestarted: true);
        Assert.Equal(Direct.F, direct.Decode(2 * Direct.F));
        Assert.Equal(-4, direct.Written[^1].Sample);

        direct.Record = StatefulFrame;
        Assert.Equal(0, direct.Decode(3 * Direct.F));
        direct.Record = RawFrame(-5, isRestarted: true);
        Assert.Equal(Direct.F, direct.Decode(4 * Direct.F));
    }

    // The feed's latch: a loss waits for a frame in a packet with the seekable bit and, from it on, whatever the later packets' bits are, the stream has restarted. A frame after a
    // failed frame with no loss is not held back at all.
    [Fact]
    public void TheRestartLatchHoldsFromALossUpToTheFirstSeekablePacketAndThenStaysOpen()
    {
        var latch = new SeekablePacketLatch();
        Assert.True(latch.IsRestarted(false));

        latch.Loss();
        Assert.False(latch.IsRestarted(false));
        Assert.True(latch.IsRestarted(true));
        Assert.True(latch.IsRestarted(false));
        Assert.True(latch.IsRestarted(false));

        latch.Loss();
        Assert.False(latch.IsRestarted(false));
    }

    // The frame the review found after a lost packet of a Lossless file: read as raw samples from a packet that is not seekable, it is no frame and is not written.
    [Fact]
    public void AfterAGapAFrameOfRawSamplesInAPacketThatIsNotSeekableIsWithheld()
    {
        var direct = new Direct { Record = RawFrame(100) };
        direct.Decode(0);
        direct.Record = RawFrame(-3);

        Assert.Equal(0, direct.Decode(Direct.F, followsGap: true));
        Assert.Equal([(1L * Direct.F, (long)Direct.F)], direct.Withheld);
        Assert.Single(direct.Written);
    }

    // The failed frame's state reaches the positions up to the first seekable subframe of the frames after it, also where that subframe is not the first of its frame.
    [Fact]
    public void TheSpanOfAFailedFrameEndsAtTheFirstSeekableSubframe()
    {
        var direct = new Direct { Record = RawFrame(1) };
        direct.Decode(0, failsChecksum: true);
        direct.Record = TwoSubframes(Direct.F / 2);

        Assert.Equal(Direct.F, direct.Decode(Direct.F));
        Assert.Equal([(1L * Direct.F, (long)Direct.F / 2)], direct.LeftOut);
        direct.Record = RawFrame(2);
        direct.Decode(2 * Direct.F);
        Assert.Single(direct.LeftOut);
    }

    // The streams of the cases of DecoderWorkTests that hold the costly filters (LosslessFilterStream) are streams the decoder reads whole: frames of 2,048 samples packed as a real file packs them, every
    // channel decoded with the cascaded filters and the multichannel filter, so the cases time the filters and not a stream that stops at its first frame.
    [Theory]
    [InlineData(2, 1, 256, 0)]
    [InlineData(2, 8, 256, 32)]
    [InlineData(6, 1, 8, 32)]
    public void ABuiltStreamOfCostlyFiltersIsDecodedWhole(int channels, int count, int order, int multichannel)
    {
        (Report report, Collect sink) = Decode(LosslessFilterStream.File(channels, new LosslessFilterStream.Filters(count, order, multichannel), 5));
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal(5 * 2048, stream.Samples);
        Assert.Equal(5 * 2048, stream.Verification!.DecodedSamples);
        Assert.Equal(5 * 2048, sink.Samples);
        Assert.Equal(channels, sink.Channels);
        // The stream's residuals are arbitrary, so its samples can leave the depth.
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal) || (f.Code.StartsWith("wma.", StringComparison.Ordinal) && f.Code != "wma.sample-out-of-range") || f.Code is "parse.failed");
    }
}
