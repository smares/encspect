using System.Numerics;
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

    // Every sample written, in order, per channel.
    private sealed class SampleSink : IPcmSink
    {
        public List<float>[] Channels { get; } = [[], []];

        public void Write(PcmBlock block)
        {
            for (int c = 0; c < block.Channels; c++)
            {
                Channels[c].AddRange(block.Floats.Slice(c * block.Stride, block.Length));
            }
        }

        public void End(long samples)
        {
        }
    }

    // A committed file whose codec-specific data's last word states another form (0x0000 in place of 0xC042), so that its extended headers are not rebuilt.
    private static byte[] WithoutLayerForm(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        int at = data.AsSpan().IndexOf(new byte[] { 0xE0, 0x00, 0x42, 0xC0 });
        data.AsSpan(at + 2, 2).Clear();
        return data;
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

    // The layer's samples against the project's reference of it (wma_pro_layer.py), which agrees with Microsoft's decoder to single precision: both compute in double precision
    // and write floats, so 10^-6 of full scale holds them.
    [Theory]
    [InlineData("external-windows-wma10pro-cbr-stereo-44k-64.wma")]
    [InlineData("external-windows-wma10pro-vbr-stereo-44k-q10.wma")]
    [InlineData("external-windows-wma10pro-cbr-stereo-48k-48-left.wma")]
    [InlineData("external-windows-wma10pro-cbr-stereo-44k-96-anti.wma")]
    [InlineData("external-windows-wma10pro-vbr-stereo-44k-24-q10-left.wma")]
    [InlineData("derived-windows-wma10pro-layer-copy-noise.asf")]
    [InlineData("derived-windows-wma10pro-layer-exponents.asf")]
    [InlineData("derived-windows-wma10pro-layer-transform.asf")]
    public void TheUpperBandLayerIsTheReferences(string name)
    {
        var sink = new SampleSink();
        using var file = new FileStream(Path.Combine(Fixtures.FixtureDirectory, "asf", name), FileMode.Open, FileAccess.Read);
        Report report = Analyzer.CreateDefault().Analyze(name, file, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
        Assert.All(ProLayerReference.Samples[name], expected => Assert.Equal(expected.Value, sink.Channels[expected.Channel][expected.At], 1e-6));
    }

    private const string NotDecoded = "decode.extended-header-not-decoded";

    private static IEnumerable<Node> All(Node node) => new[] { node }.Concat(node.Children.SelectMany(All));

    // Only what is not rebuilt is reported: a codec-specific data word that states another form, and layer bits that Microsoft's encoder was not seen to write.
    [Theory]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-44k-64.wma", "The stream's codec-specific data, channel count")]
    [InlineData("asf/derived-windows-wma10pro-layer-not-rebuilt.asf", "Their header options or codes are ones Microsoft's encoder was not seen to write.")]
    public void AnExtendedHeaderThatIsNotRebuiltIsReported(string name, string why)
    {
        byte[] data = name.EndsWith(".wma", StringComparison.Ordinal) ? WithoutLayerForm(name) : File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        (Report report, _) = Decode(data);

        Finding finding = Assert.Single(report.Findings, f => f.Code == NotDecoded);
        Node[] headers = [.. All(report.Root).Where(n => n.Name == "Extended Header")];
        Node[] rebuilt = [.. headers.Where(n => n.Children.Any(c => c.Name.StartsWith("Upper Band Layer (", StringComparison.Ordinal)))];
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Empty(rebuilt);
        Assert.Equal(headers.Count(n => n.Value?.ToString() != "none"), finding.Count);
        Node first = All(report.Root).First(n => n.Name == "Frame" && n.Children.SelectMany(All).Any(c => c.Name == "Extended Header" && c.Value?.ToString() != "none"));
        Assert.StartsWith($"{finding.Count} of {headers.Length} decoded subframes have an extended header that is not rebuilt, first in the frame at 0x{first.Offset:X}. ", finding.Message, StringComparison.Ordinal);
        Assert.Contains(why, finding.Message, StringComparison.Ordinal);

        using var file = new MemoryStream(data);
        Assert.DoesNotContain(Analyzer.CreateDefault().Analyze(name, file, new AnalysisOptions()).Findings, f => f.Code == NotDecoded);
    }

    // Only the subframes of frames that decode count; the statistic also counts those read of invalid frames.
    [Fact]
    public void ALostFramesExtendedHeadersAreNotCounted()
    {
        byte[] data = WithoutLayerForm("asf/external-windows-wma10pro-cbr-stereo-44k-64.wma");
        new Random(1).NextBytes(data.AsSpan(12_000, 700));

        (Report report, _) = Decode(data);
        Finding finding = Assert.Single(report.Findings, f => f.Code == NotDecoded);

        Assert.True(Assert.Single(report.Streams).LostSamples > 0);
        static IEnumerable<Node> All(Node node) => new[] { node }.Concat(node.Children.SelectMany(All));
        static int SetHeaders(IEnumerable<Node> frames) => frames.SelectMany(All).Count(n => n.Name == "Extended Header" && n.Value?.ToString() != "none");
        Node[] frames = [.. All(report.Root).Where(n => n.Name == "Frame")];
        Node[] valid = [.. frames.Where(n => n.Value?.ToString()?.StartsWith("invalid", StringComparison.Ordinal) != true)];
        Assert.True(SetHeaders(frames) > SetHeaders(valid), "The damage leaves no extended header in an invalid frame.");
        Assert.Equal(SetHeaders(valid), finding.Count);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
    }

    // Damage anywhere in a file with a layer gives findings, never an exception, and the measurements take the gaps as for any stream.
    [Theory]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-48k-48-left.wma")]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-44k-96-anti.wma")]
    [InlineData("asf/derived-windows-wma10pro-layer-copy-noise.asf")]
    [InlineData("asf/derived-windows-wma10pro-layer-exponents.asf")]
    public void DamagedLayersNeverThrow(string name)
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        var random = new Random(5);
        for (int i = 0; i < 40; i++)
        {
            byte[] data = [.. source];
            // Past the header: single bits, short runs and a cut.
            int at = random.Next(1_000, data.Length - 100);
            if (i % 4 == 3)
            {
                data = data[..at];
            }
            else if (i % 2 == 0)
            {
                data[at] ^= (byte)(1 << random.Next(8));
            }
            else
            {
                random.NextBytes(data.AsSpan(at, 80));
            }

            (Report report, _) = Decode(data, new MeasureOptions());
            Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "measure.failed");
        }
    }

    // A decoder handed a layer whose values are out of range refuses the frame.
    [Theory]
    [InlineData(0, 100)]
    [InlineData(2, 3_000)]
    [InlineData(1, 17)]
    [InlineData(5, -2)]
    public void ALayerOutOfRangeIsRefused(int place, int value)
    {
        ProParameters parameters = Stereo();
        int bands = parameters.BandEdges[0].Length - 1;
        var record = new List<int> { 0, 2048, 1, 3, ProRecordWriter.HasLayer, 0, 0, 3, 1, 0, 0 };
        record.AddRange([0, 1]);
        record.AddRange(Enumerable.Repeat(0, bands));
        record.AddRange([0, 1]);
        record.AddRange(Enumerable.Repeat(0, bands));
        record.AddRange(Enumerable.Repeat(0, 4096));

        // The layer: the start and band count of the first channel, one band of its nine values, and no band for the second channel.
        int at = record.Count;
        record.AddRange([100, 1, 100, 1000, 1, 100, 1, 0, 2, 0, 0, 0, 0]);
        record[at + place] = value;
        int[] values = [.. record];

        var setup = new DecodeSetup { Stream = new Node("Stream", 0, 1), Channels = 2, BitsPerSample = 32, Shared = parameters };
        var context = new DecodeContext(setup, CancellationToken.None, (_, _, _, _, _) => { }, _ => new RunSink(), _ => { }, () => new SampleBuffers(values, [], 1, values.Length));
        IFrameDecoder decoder = new WmaProDecoder().Open(context);

        var frame = new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, 0), "Frame", 0, 2048) { IsWalked = true };

        // The first case leaves the record as it is, which the decoder takes.
        if (place == 0 && value == 100)
        {
            decoder.Decode(frame);
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => decoder.Decode(frame));
        }
    }

    // A channel with an upper band layer is transformed, so it is charged like one that sends lines, with the group's transform on over no band.
    [Fact]
    public void AChannelThatOnlyTheLayerFillsIsChargedItsTransform()
    {
        Assert.Equal(Charged(sent: 3), Charged(sent: 1));

        static long Charged(int sent)
        {
            ProParameters parameters = Stereo();
            int bands = parameters.BandEdges[0].Length - 1;
            var record = new List<int> { 0, 2048, 1, 3, ProRecordWriter.HasLayer, 0, 1, 3, 1, 0, sent, 1, 0, 0 };
            for (int m = 0; m < 2; m++)
            {
                record.AddRange([0, 1]);
                record.AddRange(Enumerable.Repeat(0, bands));
            }

            record.AddRange(Enumerable.Repeat(0, 2048 * BitOperations.PopCount((uint)sent)));
            for (int m = 0; m < 2; m++)
            {
                record.AddRange([100, 1, 100, 1000, 1, 100, 1, 0, 2, 0, 0]);
            }

            int[] values = [.. record];
            long units = 0;
            var setup = new DecodeSetup { Stream = new Node("Stream", 0, 1), Channels = 2, BitsPerSample = 32, Shared = parameters };
            var context = new DecodeContext(setup, CancellationToken.None, (_, _, _, _, _) => { }, _ => new RunSink(), work => units += work, () => new SampleBuffers(values, [], 1, values.Length));
            new WmaProDecoder().Open(context).Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, 0), "Frame", 0, 2048) { IsWalked = true });
            return units;
        }
    }

    private static ProParameters Stereo()
    {
        var format = new AudioFormat(0x0162, 2, 44100, 16000, 8192, 16) { ChannelMask = 3 };
        byte[] codec = new byte[18];
        codec[0] = 16;
        codec[2] = 3;
        codec[14] = 0x20;
        return ProParameters.Create(format, codec);
    }

    [Fact]
    public void OneExtendedHeaderIsWordedAsOne()
    {
        int[] record = [0, 2048, 1, 3, ProRecordWriter.ExtendedHeader, 0, 0, 0];
        var findings = new List<(string Code, string Message, int Count)>();
        var setup = new DecodeSetup { Stream = new Node("Stream", 0, 1), Channels = 2, BitsPerSample = 32, Shared = Stereo() };
        var context = new DecodeContext(setup, CancellationToken.None, (_, code, message, _, count) => findings.Add((code, message, count)), _ => new RunSink(), _ => { }, () => new SampleBuffers(record, [], 1, record.Length));
        IFrameDecoder decoder = new WmaProDecoder().Open(context);

        Assert.Equal(2048, decoder.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, 0x40), "Frame", 0, 2048) { IsWalked = true }));
        decoder.Finish(default);

        (string found, string text, int times) = Assert.Single(findings);
        Assert.Equal((NotDecoded, 1), (found, times));
        Assert.StartsWith("1 of 1 decoded subframe has an extended header that is not rebuilt, in the frame at 0x40. ", text, StringComparison.Ordinal);
    }

    // The level codes the parser reads are those of the tables that were measured (wma_pro_layer_tables.json), and the noise the decoder adds its noise table.
    [Fact]
    public void TheLayersTablesAreTheMeasuredOnes()
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "..", "..", "scripts", "fixtures", "windows", "wma_pro_layer_tables.json");
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
        static string Code(uint code, int length) => Convert.ToString(code, 2).PadLeft(length, '0');

        Assert.Equal(
            document.RootElement.GetProperty("first").EnumerateObject().Select(p => (int.Parse(p.Name, System.Globalization.CultureInfo.InvariantCulture), p.Value.GetString()!)).OrderBy(p => p.Item1),
            Enumerable.Range(0, ProLayerTables.FirstValues.Length).Select(i => ((int)ProLayerTables.FirstValues[i], Code(ProLayerTables.FirstCodes[i], ProLayerTables.FirstLengths[i]))));
        Assert.Equal(
            document.RootElement.GetProperty("difference").EnumerateObject().Select(p => (int.Parse(p.Name, System.Globalization.CultureInfo.InvariantCulture), p.Value.GetString()!)).OrderBy(p => p.Item1),
            Enumerable.Range(0, ProLayerTables.DifferenceValues.Length).Select(i => ((int)ProLayerTables.DifferenceValues[i], Code(ProLayerTables.DifferenceCodes[i], ProLayerTables.DifferenceLengths[i]))));
        Assert.Equal(document.RootElement.GetProperty("noise").EnumerateArray().Select(v => v.GetSingle()), ProLayerNoise.Values.ToArray());
    }

    // The format allows a channel group with no member; the decoder skips it and the frame decodes.
    [Fact]
    public void AChannelGroupWithNoMemberIsSkipped()
    {
        ProParameters parameters = Stereo();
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

    // In the 32 kbit/s mode the stereo part's recursive filters carry a failed frame's signal on, so the measurements leave out as many frames after it as after a lost one.
    [Theory]
    [InlineData("external-windows-wma10pro-cbr-32k-iclicks.wma", 6, 189)]
    [InlineData("external-windows-wma10pro-cbr-32k-sangle.wma", 7, 1_078_803_250)]
    [InlineData("external-windows-wma10pro-cbr-32k-iclicks.wma", 2, 953_303_622)]
    public void TheFramesAfterAFailedOneAreLeftOutInThe32KbitsMode(string name, int packet, int seed)
    {
        var bench = new DamageBench(name, File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", name)), "wma-pro");
        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, packet, seed));
        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }

    // A gap that no frame follows: what waits is not finished as at the end of the stream (22,164 LSB off in the 32 kbit/s mode without that).
    [Fact]
    public void AGapThatNoFrameFollowsIsNotTheStreamsEnd()
    {
        const string name = "external-windows-wma10pro-cbr-32k-vdrums.wma";
        var bench = new DamageBench(name, File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", name)), "wma-pro") { AlsoLost = 2 };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, 3, 1_965_236_499));

        Assert.InRange(outcome.LargestInStep, 0, DamageRule.MaximumLsb);
    }
}
