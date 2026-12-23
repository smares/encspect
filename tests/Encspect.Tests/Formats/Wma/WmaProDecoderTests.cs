using Encspect.Core;
using Encspect.Formats.Wma;
using Encspect.Formats.Wma.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The decoder of Windows Media Audio Professional (docs/design/wma-pro-decoding.md): the positions of what it writes (Microsoft's output rule), the channels of a multichannel
// stream, and what damage takes with it. The samples against FFmpeg's and Microsoft's are the cross-check's (crosscheck_wma_pcm.py), their hashes the goldens'.
public class WmaProDecoderTests
{
    private sealed class RunSink : IPcmSink
    {
        public List<(long First, int Length)> Runs { get; } = [];

        public long Samples => Runs.Sum(r => (long)r.Length);

        public void Write(PcmBlock block)
        {
            if (Runs.Count > 0 && Runs[^1].First + Runs[^1].Length == block.Position)
            {
                Runs[^1] = (Runs[^1].First, Runs[^1].Length + block.Length);
            }
            else
            {
                Runs.Add((block.Position, block.Length));
            }
        }

        public void End(long samples)
        {
        }
    }

    private static (Report Report, RunSink Sink) Decode(byte[] data, MeasureOptions? measure = null)
    {
        var sink = new RunSink();
        using var file = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("probe.wma", file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink, Measure = measure } });
        return (report, sink);
    }

    private static (Report Report, RunSink Sink) Decode(string name, MeasureOptions? measure = null) => Decode(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name)), measure);

    // The start trim of the files is a frame, so the output starts at the second frame's position and ends with the last overlap's complete part: the stream's samples.
    [Theory]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-44k-128.wma", 2048L, 132_300, 2)]
    [InlineData("asf/external-windows-wma10pro-cbr-5.1-48k-384.wma", 2048L, 144_000, 6)]
    [InlineData("asf/derived-windows-wma10pro-stereo-44k-128-no-length-prefix.asf", 2048L, 132_300, 2)]
    public void TheOutputIsTheSamplesOfMicrosoftsRule(string name, long first, long samples, int channels)
    {
        (Report report, RunSink sink) = Decode(name);
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal([(first, (int)samples)], sink.Runs.Select(r => (r.First, r.Length)));
        Assert.Equal(samples, stream.Samples);
        Assert.Equal(channels, stream.Channels);
        Assert.Equal(DecodeStatus.Decoded, stream.Verification!.Decoding);
        Assert.Equal(samples, stream.Verification.DecodedSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    // Sixteen missing objects that the container alone shows (the sequence numbers line up again) and that lose no declared frame: the decoder is still told of the gap, so the tail before it is
    // written (6,144 samples and the 960 of the tail: Microsoft's decoder writes the same 7,104, windows-wma-decode.yml run 48231841678), the frames after it are not joined to the ones
    // before, and as many samples as that tail are withheld after it (docs/design/samples-definition.md, question 9 (d)).
    [Fact]
    public void AGapOnlyTheContainerShowsEndsTheRunWithItsTail()
    {
        (_, RunSink sink) = Decode("asf/derived-windows-wma10pro-stereo-44k-256-objects-lost-16.asf");
        Assert.Equal(2, sink.Runs.Count);
        Assert.Equal(7_104, sink.Runs[0].Length);
        Assert.True(sink.Runs[1].First > sink.Runs[0].First + sink.Runs[0].Length);

        // The last packet's 1,228 samples less the 960 withheld: the end of the undamaged decode's output (the positions are those of the coded stage, which do not jump over a loss; the
        // values are held by crosscheck_wma_pcm.py against the undamaged file's samples, which this test cannot read).
        Assert.Equal(268, sink.Runs[1].Length);
    }

    [Fact]
    public void TheMeasurementsCoverTheStreamsSamples()
    {
        (Report report, _) = Decode("asf/external-windows-wma10pro-cbr-stereo-44k-128.wma", new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal(stream.Samples, stream.Measurements!.Samples);
        Assert.Equal(0, stream.Measurements.WithheldSamples);
    }

    // Damage anywhere in the data never throws; a frame that fails is a gap, and the frame after it withholds the overlap it shapes.
    [Theory]
    [InlineData(3_000)]
    [InlineData(20_000)]
    [InlineData(47_000)]
    public void DamagedDataIsAGapAndNeverAnException(int at)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf/external-windows-wma10pro-cbr-stereo-44k-128.wma"));
        var random = new Random(at);
        for (int i = 0; i < 700; i++)
        {
            data[at + i] = (byte)random.Next(256);
        }

        (Report report, RunSink sink) = Decode(data, new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.True(stream.Verification!.DecodedSamples <= stream.Samples + stream.LostSamples);
        Assert.Equal(stream.Verification.DecodedSamples, sink.Samples);
        if (stream.LostSamples > 0)
        {
            Assert.True(sink.Runs.Count > 1 || stream.Measurements!.WithheldSamples > 0);
        }
    }

    // A stream cut inside its last media object keeps Microsoft's rule: the frames the object declares are lost, and the part of the last overlap that no subframe changes is still written.
    [Theory]
    [InlineData(1_000, 117_504)]
    [InlineData(20_000, 70_528)]
    public void ACutStreamKeepsTheTailOfItsLastFrame(int cut, long samples)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf/external-windows-wma10pro-cbr-stereo-44k-128.wma"));
        (Report report, RunSink sink) = Decode(data[..^cut]);
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Equal(samples, stream.Samples);
        Assert.Equal(samples, sink.Samples);
        Assert.Equal(samples, stream.Verification!.DecodedSamples);
    }

    // The first frame after a gap withholds the positions its overlap with the lost frame shapes, F/2 + L/2 of them with L the longest first subframe: between 1,088 and 2,048 here.
    [Fact]
    public void TheFrameAfterAGapWithholdsItsOverlap()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf/external-windows-wma10pro-cbr-stereo-44k-128.wma"));
        var random = new Random(20_000);
        for (int i = 0; i < 700; i++)
        {
            data[20_000 + i] = (byte)random.Next(256);
        }

        (Report report, RunSink sink) = Decode(data, new MeasureOptions());
        StreamMeasurements measurements = Assert.Single(report.Streams).Measurements!;
        int gaps = sink.Runs.Count - 1;

        Assert.True(gaps >= 1);
        Assert.Equal(measurements.WithheldSamples, measurements.WithheldByReason.AfterGap);
        Assert.InRange(measurements.WithheldSamples, 1_088L * gaps, 2_048L * gaps);
    }

    // The stored CRC-32 of the file's only Cluster changed: its frames are written as they are, and the measurements leave every position out as "checksum failed".
    [Fact]
    public void AFrameInAClusterWhoseCrcFailsIsWrittenAndWithheldFromTheMeasurements()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "matroska/external-ffmpeg-acm-wma-pro.mka"));
        (Report whole, RunSink wholeSink) = Decode(data, new MeasureOptions());
        int cluster = Array.IndexOf(data, (byte)0x1F);
        while (!(data[cluster + 1] == 0x43 && data[cluster + 2] == 0xB6 && data[cluster + 3] == 0x75))
        {
            cluster = Array.IndexOf(data, (byte)0x1F, cluster + 1);
        }

        int crc = Array.IndexOf(data, (byte)0xBF, cluster + 4);
        Assert.Equal(0x84, data[crc + 1]);
        data[crc + 2] ^= 0xFF;

        (Report report, RunSink sink) = Decode(data, new MeasureOptions());
        StreamInfo stream = Assert.Single(report.Streams);

        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(wholeSink.Runs, sink.Runs);
        Assert.Equal(Assert.Single(whole.Streams).Samples, stream.Verification!.DecodedSamples);
        Assert.True(stream.Measurements!.WithheldSamples > 0);
        Assert.Equal(stream.Measurements.WithheldSamples, stream.Measurements.WithheldByReason[WithholdReason.ChecksumFailed]);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed" or "decode.frame-invalid");
    }

    // The extended header's bits are not decoded, which the report says once per stream, and only where the file has them and is decoded.
    [Theory]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-44k-64.wma", true)]
    [InlineData("asf/external-windows-wma10pro-vbr-stereo-44k-q10.wma", true)]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-44k-128.wma", false)]
    public void AnExtendedHeaderIsReportedAsNotDecoded(string name, bool isExpected)
    {
        const string Code = "decode.extended-header-not-decoded";
        (Report report, _) = Decode(name);
        Finding[] found = [.. report.Findings.Where(f => f.Code == Code)];

        if (!isExpected)
        {
            Assert.Empty(found);
            return;
        }

        static IEnumerable<Node> All(Node node) => new[] { node }.Concat(node.Children.SelectMany(All));
        Node[] headers = [.. All(report.Root).Where(n => n.Name == "Extended Header")];
        Finding finding = Assert.Single(found);
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Equal(headers.Count(n => n.Value?.ToString() != "none"), finding.Count);
        Node first = All(report.Root).First(n => n.Name == "Frame" && n.Children.SelectMany(All).Any(c => c.Name == "Extended Header" && c.Value?.ToString() != "none"));
        Assert.StartsWith($"{finding.Count} of {headers.Length} decoded subframes have an extended header, first in the frame at 0x{first.Offset:X};", finding.Message, StringComparison.Ordinal);

        using var file = new FileStream(Path.Combine(Fixtures.FixtureDirectory, name), FileMode.Open, FileAccess.Read);
        Assert.DoesNotContain(Analyzer.CreateDefault().Analyze(name, file, new AnalysisOptions()).Findings, f => f.Code == Code);
    }

    // Only the subframes of frames that decode count; the statistic also counts those read of invalid frames.
    [Fact]
    public void ALostFramesExtendedHeadersAreNotCounted()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf/external-windows-wma10pro-cbr-stereo-44k-64.wma"));
        new Random(1).NextBytes(data.AsSpan(12_000, 700));

        (Report report, _) = Decode(data);
        Finding finding = Assert.Single(report.Findings, f => f.Code == "decode.extended-header-not-decoded");

        Assert.True(Assert.Single(report.Streams).LostSamples > 0);
        static IEnumerable<Node> All(Node node) => new[] { node }.Concat(node.Children.SelectMany(All));
        static int SetHeaders(IEnumerable<Node> frames) => frames.SelectMany(All).Count(n => n.Name == "Extended Header" && n.Value?.ToString() != "none");
        Node[] frames = [.. All(report.Root).Where(n => n.Name == "Frame")];
        Node[] valid = [.. frames.Where(n => n.Value?.ToString()?.StartsWith("invalid", StringComparison.Ordinal) != true)];
        Assert.True(SetHeaders(frames) > SetHeaders(valid), "The damage leaves no extended header in an invalid frame.");
        Assert.Equal(SetHeaders(valid), finding.Count);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
    }

    [Fact]
    public void OneExtendedHeaderIsWordedAsOne()
    {
        var format = new AudioFormat(0x0162, 2, 44100, 16000, 8192, 16) { ChannelMask = 3 };
        byte[] codec = new byte[18];
        codec[0] = 16;
        codec[2] = 3;
        codec[14] = 0x20;
        ProParameters parameters = ProParameters.Create(format, codec);
        int[] record = [0, 2048, 1, 3, ProRecordWriter.ExtendedHeader, 0, 0, 0];
        var findings = new List<(string Code, string Message, int Count)>();
        var setup = new DecodeSetup { Stream = new Node("Stream", 0, 1), Channels = 2, BitsPerSample = 32, Shared = parameters };
        var context = new DecodeContext(setup, CancellationToken.None, (_, code, message, _, count) => findings.Add((code, message, count)), _ => new RunSink(), _ => { }, () => new SampleBuffers(record, [], 1, record.Length));
        IFrameDecoder decoder = new WmaProDecoder().Open(context);

        Assert.Equal(2048, decoder.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, 0x40), "Frame", 0, 2048) { IsWalked = true }));
        decoder.Finish(default);

        (string found, string text, int times) = Assert.Single(findings);
        Assert.Equal(("decode.extended-header-not-decoded", 1), (found, times));
        Assert.StartsWith("1 of 1 decoded subframe has an extended header, in the frame at 0x40; its bits are not decoded.", text, StringComparison.Ordinal);
    }

    // The format allows a channel group with no member; the decoder skips it and the frame decodes.
    [Fact]
    public void AChannelGroupWithNoMemberIsSkipped()
    {
        var format = new AudioFormat(0x0162, 2, 44100, 16000, 8192, 16) { ChannelMask = 3 };
        byte[] codec = new byte[18];
        codec[0] = 16;
        codec[2] = 3;
        codec[14] = 0x20;
        ProParameters parameters = ProParameters.Create(format, codec);
        Assert.Null(parameters.Unsupported);
        int[] record = [0, 2048, 1, 3, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0];
        long work = 0;
        var sink = new RunSink();
        var setup = new DecodeSetup { Stream = new Node("Stream", 0, 1), Channels = 2, BitsPerSample = 32, Shared = parameters };
        var context = new DecodeContext(setup, CancellationToken.None, (_, _, _, _, _) => { }, _ => sink, units => work += units, () => new SampleBuffers(record, [], 1, record.Length));
        IFrameDecoder decoder = new WmaProDecoder().Open(context);

        int written = decoder.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, 0), "Frame", 0, 2048) { IsWalked = true });

        Assert.Equal(2048, written);
        Assert.Equal(2048, sink.Samples);
        Assert.True(work > 0);
    }

    // A stereo stream of 2,048-sample frames with subframes of 256 samples, as a decoder is handed one: the record of a frame whose first subframe sends no coefficients (so no channel
    // has sent a set yet when the next one codes), and in which every later subframe of both channels sends its lines (all zero) and a scale factor set, except that the first channel
    // keeps its last set (mode 2) in the subframes keepMask names (bit k for subframe k, from 1).
    private static int[] KeepRecord(ProParameters parameters, int keepMask)
    {
        int bands = parameters.BandEdges[3].Length - 1;
        var record = new List<int> { 0, 2048, 8 };
        record.AddRange([3, 3, 0, 0, 0]);
        for (int k = 1; k < 8; k++)
        {
            record.AddRange([3, 3, k * 256, 0, 3, 1, 0, 0]);
            if ((keepMask & (1 << k)) != 0)
            {
                record.Add(2);
            }
            else
            {
                record.AddRange([0, 1]);
                record.AddRange(Enumerable.Repeat(0, bands));
            }

            record.AddRange([0, 1]);
            record.AddRange(Enumerable.Repeat(0, bands));
            record.AddRange(Enumerable.Repeat(0, 512));
        }

        return [.. record];
    }

    // Scale factors kept from before a gap (docs/design/wma-pro-decoding.md, "Scale factors"): the frame after the gap withholds F/2 + L/2 = 1,152 positions for its first subframes of 256, and
    // a subframe whose channel keeps a set that none of its subframes in the frame has sent yet (the first subframe sends no coefficients, so the channel's first set is not sent in the
    // frame when the second one codes) withholds its window of 2L = 512 samples, which starts L/2 before the subframe's start in the output (F/2 + start - L/2): 1,152 to 1,664 for
    // the second subframe. A channel that sent a set earlier in the frame keeps its own: a keep in the third subframe after a set in the second withholds nothing.
    [Theory]
    [InlineData(0b0, 1_152)]
    [InlineData(0b10, 1_664)]
    [InlineData(0b100, 1_152)]
    public void ASubframeThatKeepsScaleFactorsFromBeforeAGapWithholdsItsWindow(int keepMask, long withheld)
    {
        var format = new AudioFormat(0x0162, 2, 44100, 16000, 8192, 16) { ChannelMask = 3 };
        byte[] codec = new byte[18];
        codec[0] = 16;
        codec[2] = 3;
        codec[14] = 0x20;
        ProParameters parameters = ProParameters.Create(format, codec);
        Assert.Null(parameters.Unsupported);
        int[] record = KeepRecord(parameters, 0);
        var spans = new List<(long First, long Length, WithholdReason Reason)>();
        var sink = new RunSink();
        var setup = new DecodeSetup { Stream = new Node("Stream", 0, 1), Channels = 2, BitsPerSample = 32, Shared = parameters };
        var context = new DecodeContext(setup, CancellationToken.None, (_, _, _, _, _) => { }, _ => sink, _ => { }, () => new SampleBuffers(record, [], 1, record.Length),
            (first, length, reason) => spans.Add((first, length, reason)));
        IFrameDecoder decoder = new WmaProDecoder().Open(context);
        var bytes = new MappedBytes(ReadOnlyMemory<byte>.Empty, 0);

        // The frame before the gap sends every set; the frame after it is declared to follow a gap, as the host does after a lost frame.
        Assert.Equal(2048, decoder.Decode(new CodedFrame(bytes, "Frame", 0, 2048) { IsWalked = true }));
        Assert.Empty(spans);
        record = KeepRecord(parameters, keepMask);
        decoder.Decode(new CodedFrame(bytes, "Frame", 4096, 2048) { IsWalked = true, FollowsGap = true });

        Assert.All(spans, s => Assert.Equal(WithholdReason.AfterGap, s.Reason));
        Assert.Equal([(4096L, withheld)], spans.Select(s => (s.First, s.Length)));
    }

    // Two gaps close together: the frame after the first keeps scale factors from before it in every subframe, so the windows of its last subframes (which reach past the frame) are
    // withheld, and the tail of the overlap that the second gap makes the decoder write lies in that window and stays withheld.
    [Fact]
    public void TheTailWrittenBeforeASecondGapKeepsTheMarksOfTheLastFramesSubframes()
    {
        var format = new AudioFormat(0x0162, 2, 44100, 16000, 8192, 16) { ChannelMask = 3 };
        byte[] codec = new byte[18];
        codec[0] = 16;
        codec[2] = 3;
        codec[14] = 0x20;
        ProParameters parameters = ProParameters.Create(format, codec);
        Assert.Null(parameters.Unsupported);
        int[] record = KeepRecord(parameters, 0);
        var spans = new List<(long First, long Length, WithholdReason Reason)>();
        var sink = new RunSink();
        var setup = new DecodeSetup { Stream = new Node("Stream", 0, 1), Channels = 2, BitsPerSample = 32, Shared = parameters };
        var context = new DecodeContext(setup, CancellationToken.None, (_, _, _, _, _) => { }, _ => sink, _ => { }, () => new SampleBuffers(record, [], 1, record.Length),
            (first, length, reason) => spans.Add((first, length, reason)));
        IFrameDecoder decoder = new WmaProDecoder().Open(context);
        var bytes = new MappedBytes(ReadOnlyMemory<byte>.Empty, 0);

        decoder.Decode(new CodedFrame(bytes, "Frame", 0, 2048) { IsWalked = true });
        record = KeepRecord(parameters, 0b1111_1110);
        decoder.Decode(new CodedFrame(bytes, "Frame", 4096, 2048) { IsWalked = true, FollowsGap = true });
        spans.Clear();
        record = KeepRecord(parameters, 0);
        decoder.Decode(new CodedFrame(bytes, "Frame", 8192, 2048) { IsWalked = true, FollowsGap = true });

        // The tail is written at 6,144 (896 samples); the windows of the fifth to the eighth subframe reach past the frame's 2,048 positions and cover all of it.
        long covered = Enumerable.Range(0, 896).Count(i => spans.Any(s => 6144 + i >= s.First && 6144 + i < s.First + s.Length));
        Assert.Equal(896, covered);
    }
}
