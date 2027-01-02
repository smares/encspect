using System.Text;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Formats.Dts;

// Decodes the DTS fixtures the core decoder reconstructs with a hashing sink: decoding changes no node, and what it adds to the report (the verification, the decode findings and the
// hash of the PCM) is compared with <name>.decode.json. The hash pins the analyzer's own output for determinism and says nothing about correctness, which crosscheck_dts_pcm.py checks
// against FFmpeg's decoder. The fixtures are FFmpeg's encoder files and the hand-built ones, some with prediction and vector quantization.
public class DtsDecoderFixtureTests
{
    public static TheoryData<string> Names => new()
    {
        "dts/external-ffmpeg-mono-8k-64k.dts",
        "dts/external-ffmpeg-stereo-22k-192k.dts",
        "dts/external-ffmpeg-stereo-44k-256k.dts",
        "dts/external-ffmpeg-5.0-16k-384k.dts",
        "dts/external-ffmpeg-5.1-11k-384k.dts",
        "dts/external-ffmpeg-5.1-48k-768k.dts",
        "dts/subframes-reconstruct-stereo.dts",
        "dts/subframes-reconstruct-five-one.dts",
        "dts/subframes-sum-difference-uneven.dts",
        "dts/zero-bytes-subframes.dts",
        "dts/subframes-huffman.dts",
        "dts/subframes-prediction-vector-quantized.dts",
        "dts/subframes-linear.dts",
        "dts/subframes-five-one.dts",
        "dts/subframes-joint-linear.dts",
        "dts/subframes-joint-later-source.dts",
        "dts/subframes-joint-prediction.dts",
        "dts/14le-subframes.dts",
        "dts/subframes-quantizer-d65.dts",
        "dts/subframes-quantizer-d129.dts",
        "dts/xch.dts",
        "dts/core-joint-xch.dts",
        "dts/xch-tones.dts",
        "dts/xch-coded.dts",
        "dts/xch-not-es.dts",
        "dts/x96.dts",
        "dts/x96-tones.dts",
        "dts/x96-coded.dts",
        "dts/x96-coded-highres.dts",
        "dts/x96-unreadable.dts",
        "dts/x96-lost-frame.dts",
        "dts/xbr-tones.dts",
        "dts/xbr-coded.dts",
        "dts/xbr-coded-xch.dts",
        "dts/xbr-unreadable.dts",
        "dts/xbr-lost-frame.dts",
        "dts/xbr-x96.dts",
        "dts/xbr-x96-above-32.dts",
        "dts/xbr-x96-substream-above-32.dts",
        "dts/xbr-joint-sum-difference.dts",
        "dts/xbr-xch-stereo.dts",
        "dts/xbr-ends.dts",
        "dts/xbr-set-short.dts",
        "dts/xxch.dts",
        "dts/xxch-coded.dts",
        "dts/xxch-sum-difference.dts",
        "dts/xxch-two-sets.dts",
        "dts/xxch-joint.dts",
        "dts/xxch-not-embedded.dts",
        "dts/xxch-side-core.dts",
        "dts/xxch-mask-change.dts",
        "dts/dcadec/derived-dcadec-xxch-71-24-48-2046-core.dts",
        "dts/xxch-nine-channels.dts",
        "dts/xxch-reserved-mask.dts",
        "dts/xxch-core-mask.dts",
        "dts/xxch-repeated-position.dts",
        "dts/xxch-first-unreadable.dts",
        "dts/xxch-xbr.dts",
    };

    private static (Report Report, List<PcmHashSink> Sinks) Decode(string name)
    {
        var sinks = new List<PcmHashSink>();
        var options = new AnalysisOptions
        {
            Decoding = new DecodeOptions
            {
                Measure = DecodeGoldenCounts.Measure,
                Output = stream =>
                {
                    var sink = new PcmHashSink();
                    sink.Format(stream.Format);
                    sinks.Add(sink);
                    return sink;
                },
            },
        };
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        return (Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options), sinks);
    }

    private static string Tree(Node root)
    {
        var text = new StringBuilder();
        Walk(root, 0);
        return text.ToString();

        void Walk(Node node, int depth)
        {
            text.Append(' ', depth).Append(node.Name).Append('|').Append(node.Value).Append('|').Append(node.Offset).Append('+').Append(node.Length).Append('\n');
            IReadOnlyList<Node> children = node.Children;
            for (int i = 0; i < children.Count && i < 200; i++)
            {
                Walk(children[i], depth + 1);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void DecodingChangesNoNode(string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        Report plain = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream);
        (Report decoded, _) = Decode(name);

        Assert.Equal(Tree(plain.Root), Tree(decoded.Root));
    }

    // Every frame the parser walked decodes: no finding of the decode route, and the samples the sink got are those the verification counts.
    [Theory]
    [MemberData(nameof(Names))]
    public void DecodingFailsNoFrameTheParserWalked(string name)
    {
        (Report report, List<PcmHashSink> sinks) = Decode(name);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.frame-invalid" or "decode.frame-too-large");
        StreamInfo stream = Assert.Single(report.Streams);
        StreamVerification verification = stream.Verification!;
        Assert.Equal(DecodeStatus.Decoded, verification.Decoding);
        Assert.True(verification.IsLossy);
        Assert.Equal(stream.Samples - stream.LostSamples, verification.DecodedSamples);
        Assert.Equal(verification.DecodedSamples, sinks.Sum(s => s.Samples));
    }

    // What the report states for a stream is what the measurements keep and skip: measured + lost + withheld (docs/design/samples-definition.md).
    [Theory]
    [MemberData(nameof(Names))]
    public void TheMeasurementsKeepWhatTheReportStates(string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Assert.Single(Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options).Streams);
        StreamMeasurements m = Assert.IsType<StreamMeasurements>(info.Measurements);
        Assert.Equal(info.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
    }

    // The history a copied subband leaves is as unknown as its source's after a gap (C.3.3, C.3.4): channel 2 predicts from it in the last four frames, so all five frames
    // after the gap are withheld. Without that, only the first of them and less than one more would be.
    [Fact]
    public void ACopiedHistoryStaysUnknownAfterAGap()
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts/subframes-joint-lost-prediction.dts"));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Assert.Single(Analyzer.CreateDefault().Analyze("lost.dts", stream, options).Streams);
        StreamMeasurements m = Assert.IsType<StreamMeasurements>(info.Measurements);
        Assert.Equal(4 * 512, m.Samples);
        Assert.Equal(5 * 512, m.WithheldSamples);
    }

    // A frame the decoder cannot use is a gap: the frames after it are withheld for the filter bank's history, and the three counts still add up.
    [Fact]
    public void AFrameThatIsCutLeavesAGapTheCountsKeep()
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "dts/external-ffmpeg-stereo-44k-256k.dts");
        byte[] data = File.ReadAllBytes(path);
        // Overwrite the sync word of the fifth frame.
        int frame = (((data[5] & 3) << 12) | (data[6] << 4) | (data[7] >> 4)) + 1;
        byte[] damaged = [.. data];
        damaged[frame * 4] ^= 0xFF;
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        Report report = Analyzer.CreateDefault().Analyze("damaged.dts", new MemoryStream(damaged), options);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        foreach (StreamInfo info in report.Streams.Where(s => s.Measurements is not null))
        {
            StreamMeasurements m = info.Measurements!;
            Assert.Equal(info.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
            Assert.Equal(1, m.Gaps);
            Assert.Equal(480, m.WithheldSamples);
        }
    }

    // A valid stream of an arrangement the decoder does not know is not damaged: it is reported once as not decoded, and no frame is.
    [Theory]
    [InlineData("dts/amode-10.dts")]
    [InlineData("dts/amode-13.dts")]
    [InlineData("dts/user-defined-arrangement.dts")]
    public void AnArrangementThatIsNotDecodedIsReportedOnce(string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options);
        Assert.Single(report.Findings, f => f.Code == "decode.not-possible");
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.frame-invalid" or "decode.failed" or "parse.failed");
    }

    // One tone per channel: the order and names of the seven channels, and a surround pair from which the center surround is taken out (docs/design/lossy-decoders.md, "DTS XCh").
    // The fixture's PCMR has the ES flag clear or set; the analyzer takes it out either way.
    [Theory]
    [InlineData("dts/xch-tones.dts")]
    [InlineData("dts/xch-not-es.dts")]
    public void EachChannelOfA61StreamCarriesItsOwnTone(string name)
    {
        var sink = new VorbisStreams.RecordingSink();
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        Assert.Equal(
            [Speaker.FrontCenter, Speaker.FrontLeft, Speaker.FrontRight, Speaker.SideLeft, Speaker.SideRight, Speaker.BackCenter, Speaker.LowFrequency],
            Assert.Single(report.Streams).ChannelLayout!);
        // The subbands 1, 3, 5, 7, 9 and 11 of 750 Hz each; the first frame is the filter bank's start.
        double[] frequencies = [1125, 2625, 4125, 5625, 7125, 8625];
        for (int channel = 0; channel < frequencies.Length; channel++)
        {
            float[] samples = [.. sink.Blocks.SelectMany(b => b.Channels[channel]).Skip(1024)];
            double[] levels = [.. frequencies.Select(f => Level(samples, f))];
            Assert.True(levels[channel] > 5e-3, $"channel {channel} has no tone of its own");
            Assert.All(levels.Where((_, i) => i != channel), level => Assert.True(level < levels[channel] / 1000, $"channel {channel} holds another channel's tone"));
        }
    }

    // X96: each primary channel has one tone below 24 kHz from the core's subbands and one above it from X96's subbands, at 96 kHz (docs/design/dts-extension-decoders.md).
    [Fact]
    public void EachChannelOfAn9624StreamCarriesItsOwnTonesUpToTheUpperSubbands()
    {
        var sink = new VorbisStreams.RecordingSink();
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts/x96-tones.dts"));
        Report report = Analyzer.CreateDefault().Analyze("tones.dts", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        StreamInfo info = Assert.Single(report.Streams);
        Assert.Equal((96000, 6), (info.SampleRate, info.Channels));
        // The core's subbands 1, 3, 5, 7 and 9 and X96's 34, 36, 38, 40 and 42, each 750 Hz wide.
        double[] low = [1125, 2625, 4125, 5625, 7125];
        double[] high = [25875, 27375, 28875, 30375, 31875];
        for (int channel = 0; channel < 5; channel++)
        {
            float[] samples = [.. sink.Blocks.SelectMany(b => b.Channels[channel]).Skip(2048)];
            foreach (double[] frequencies in new[] { low, high })
            {
                double[] levels = [.. frequencies.Select(f => Level(samples, f, 96000))];
                Assert.True(levels[channel] > 5e-3, $"channel {channel} has no tone of its own at {frequencies[channel]} Hz");
                Assert.All(levels.Where((_, i) => i != channel), level => Assert.True(level < levels[channel] / 1000, $"channel {channel} holds another channel's tone"));
            }
        }
    }

    // The same frame gives the same noise, whatever was decoded before it (docs/design/dts-extension-decoders.md, decision 2): the file from its fifth frame on, which is
    // decoded from the same frames, has the same samples once the filter bank's and the LFE channel's histories are run in.
    [Fact]
    public void X96NoiseDoesNotDependOnWhatWasDecodedBefore()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts/x96-tones.dts"));
        float[][] Samples(byte[] file)
        {
            var sink = new VorbisStreams.RecordingSink();
            Analyzer.CreateDefault().Analyze("noise.dts", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
            return [.. Enumerable.Range(0, 5).Select(channel => sink.Blocks.SelectMany(b => b.Channels[channel]).ToArray())];
        }

        int frame = data.Length / 6;
        float[][] whole = Samples(data);
        float[][] later = Samples(data[(2 * frame)..]);
        for (int channel = 0; channel < 5; channel++)
        {
            Assert.Equal(whole[channel].Skip((2 * 2048) + 960), later[channel].Skip(960));
        }
    }

    // A frame whose X96 cannot be read is decoded from its core at the doubled rate, and left out of the measurements with the filter bank's history after it.
    [Theory]
    [InlineData("dts/x96-unreadable.dts", 1)]
    [InlineData("dts/x96-lost-frame.dts", 2)]
    public void AFrameWhoseX96CannotBeReadIsNotMeasured(string name, int frames)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Assert.Single(Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options).Streams);
        Assert.Equal(96000, info.SampleRate);
        StreamMeasurements m = Assert.IsType<StreamMeasurements>(info.Measurements);
        // Each frame is 2,048 samples at 96 kHz; the measurements count each span left out as a gap.
        Assert.Equal((0, frames, frames * (2048 + 960)), ((int)m.LostSamples, (int)m.Gaps, (int)m.WithheldSamples));
        Assert.Equal(info.Samples, m.Samples + m.WithheldSamples);
    }

    // XBR adds residuals to the core's subbands, also above those the core codes: each primary channel has one tone of the core (subbands 1, 3, 5, 7 and 9) and one only XBR
    // carries (12, 14, 16, 18 and 20), each 750 Hz wide.
    [Fact]
    public void EachChannelOfAStreamWithXbrCarriesTheTonesOfItsResidual()
    {
        var sink = new VorbisStreams.RecordingSink();
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts/xbr-tones.dts"));
        Analyzer.CreateDefault().Analyze("tones.dts", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        double[] core = [1125, 2625, 4125, 5625, 7125];
        double[] added = [9375, 10875, 12375, 13875, 15375];
        for (int channel = 0; channel < 5; channel++)
        {
            float[] samples = [.. sink.Blocks.SelectMany(b => b.Channels[channel]).Skip(1024)];
            foreach (double[] frequencies in new[] { core, added })
            {
                double[] levels = [.. frequencies.Select(f => Level(samples, f))];
                Assert.True(levels[channel] > 1e-4, $"channel {channel} has no tone of its own at {frequencies[channel]} Hz");
                Assert.All(levels.Where((_, i) => i != channel), level => Assert.True(level < levels[channel] / 100, $"channel {channel} holds another channel's tone"));
            }
        }
    }

    // A unit whose XBR cannot be read is decoded from its core, and left out of the measurements with the filter bank's history after it.
    [Theory]
    [InlineData("dts/xbr-unreadable.dts", 1)]
    [InlineData("dts/xbr-lost-frame.dts", 3)]
    public void AUnitWhoseXbrCannotBeReadIsNotMeasured(string name, int units)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Assert.Single(Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options).Streams);
        StreamMeasurements m = Assert.IsType<StreamMeasurements>(info.Measurements);
        Assert.Equal((0, units, units * (1024 + 480)), ((int)m.LostSamples, (int)m.Gaps, (int)m.WithheldSamples));
        Assert.Equal(info.Samples, m.Samples + m.WithheldSamples);
    }

    // XXCH that is not decoded from the start: the core is, its six channels are the output, and the report says why.
    [Theory]
    [InlineData("dts/xxch-two-sets.dts", "2 channel sets")]
    [InlineData("dts/xxch-joint.dts", "joint intensity")]
    [InlineData("dts/xxch-nine-channels.dts", "more than 8 channels")]
    [InlineData("dts/xxch-reserved-mask.dts", "reserves, mask 0x80000080")]
    [InlineData("dts/xxch-core-mask.dts", "mask, 0x7F, that does not match")]
    [InlineData("dts/xxch-repeated-position.dts", "names a position of the core's")]
    [InlineData("dts/xxch-first-unreadable.dts", "first frames can be read")]
    public void XxchTheDecoderDoesNotReadIsSaidSoAndTheCoreDecoded(string name, string reason)
    {
        var sink = new VorbisStreams.RecordingSink();
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.xxch-not-decoded");
        Assert.Contains(reason, finding.Message, StringComparison.Ordinal);
        Assert.EndsWith("of the core, whose channels hold the extension's downmix.", finding.Message, StringComparison.Ordinal);
        Assert.Equal(6, sink.Blocks[0].Channels.Length);
    }

    // In a stream whose XXCH is decoded, a frame whose XXCH cannot be added is a gap: one of two channel sets, or one that adds other speakers.
    [Theory]
    [InlineData("dts/xxch-sets-change.dts", "2 channel sets", 2, 1)]
    [InlineData("dts/xxch-mask-change.dts", "other speaker positions", 2, 1)]
    public void XxchThatChangesMidStreamLeavesGaps(string name, string reason, int frames, int gaps)
    {
        (Report report, _) = Decode(name);
        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.xxch-not-decoded");
        Assert.Contains(reason, finding.Message, StringComparison.Ordinal);
        Assert.EndsWith("those frames are gaps.", finding.Message, StringComparison.Ordinal);
        AssertLost(name, frames, gaps);
    }

    // Each of the five frames whose XXCH holds a field that cannot be used is a gap.
    [Fact]
    public void XxchWithAFieldThatCannotBeUsedIsAGap() => AssertLost("dts/xxch-bad-fields.dts", 5, 1);

    private static void AssertLost(string name, int frames, int gaps)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Assert.Single(Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options).Streams);
        StreamMeasurements m = Assert.IsType<StreamMeasurements>(info.Measurements);
        Assert.Equal((frames * 1024, gaps, info.Samples), ((int)m.LostSamples, (int)m.Gaps, m.Samples + m.WithheldSamples + m.LostSamples));
        Assert.Equal(m.LostSamples, info.LostSamples);
    }

    // The core of a unit with XXCH holds the downmix of the added channels, so where XXCH cannot be read the unit is a gap.
    [Fact]
    public void AUnitWhoseXxchCannotBeReadIsAGap()
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts/xxch-unreadable.dts"));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Assert.Single(Analyzer.CreateDefault().Analyze("unreadable.dts", stream, options).Streams);
        StreamMeasurements m = Assert.IsType<StreamMeasurements>(info.Measurements);
        Assert.Equal((1024, 1), ((int)m.LostSamples, (int)m.Gaps));
        Assert.Equal(m.LostSamples, info.LostSamples);
        Assert.Equal(info.Samples, m.Samples + m.WithheldSamples + m.LostSamples);
    }

    // XBR of more than 32 active subbands beside X96 in the substream is not read, which is no fault of the data: the core is decoded and measured, and the report says why.
    [Fact]
    public void XbrAboveSubband32BesideX96InTheSubstreamIsSaidSoAndTheCoreMeasured()
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts/xbr-x96-substream-above-32.dts"));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        Report report = Analyzer.CreateDefault().Analyze("above.dts", stream, options);

        Assert.Contains("more than 32 active subbands", Assert.Single(report.Findings, f => f.Code == "dts.xbr-not-decoded").Message, StringComparison.Ordinal);
        StreamInfo info = Assert.Single(report.Streams);
        StreamMeasurements m = Assert.IsType<StreamMeasurements>(info.Measurements);
        Assert.Equal((0L, 0L), ((long)m.WithheldSamples, (long)m.LostSamples));
    }

    // The session may start after the stream's first frame: a broken XCh there still says that the frame's samples are not read, since the session takes XCh out of the pair.
    [Fact]
    public void ABrokenXchInTheFirstFrameSaysThatItsSamplesAreNotRead()
    {
        (Report report, _) = Decode("dts/xch-unreadable-start.dts");
        Assert.EndsWith("The frame's samples are not read. First in the frame at 0x0 (2 times).", Assert.Single(report.Findings, f => f.Message.StartsWith("A subframe", StringComparison.Ordinal)).Message, StringComparison.Ordinal);
    }

    // Beside X96 in the core frame XBR is added to the core's subbands as elsewhere (FFmpeg agrees, crosscheck_dts_pcm.py).
    [Fact]
    public void XbrBesideX96InTheCoreFrameIsAdded()
    {
        static float[][] Samples(string name, out Report report)
        {
            var sink = new VorbisStreams.RecordingSink();
            using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
            report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
            return [.. Enumerable.Range(0, 6).Select(channel => sink.Blocks.SelectMany(b => b.Channels[channel]).ToArray())];
        }

        float[][] with = Samples("dts/xbr-x96.dts", out Report report);
        float[][] without = Samples("dts/x96-tones.dts", out _);
        Assert.DoesNotContain(report.Findings, f => f.Code == "dts.xbr-not-decoded");
        for (int channel = 0; channel < 5; channel++)
        {
            Assert.Equal(4 * 2048, with[channel].Length);
            Assert.NotEqual(without[channel].Take(4 * 2048), with[channel]);
        }
    }

    // A first extension subband above 27 is an error by 6.2.4.4, so the frame's X96 counts as unreadable: where no frame's is readable, the core's rate is delivered.
    [Fact]
    public void AnX96HeaderWithAFirstSubbandAbove27IsNotDecoded()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts/x96-tones.dts"));
        var fields = new List<Node>();
        void Find(Node node)
        {
            if (node.Name == "First Encoded Subband")
            {
                fields.Add(node);
            }

            foreach (Node child in node.Children)
            {
                Find(child);
            }
        }

        foreach (Node root in Assert.Single(Analyzer.CreateDefault().Analyze("x96.dts", new MemoryStream(data), new AnalysisOptions()).Streams).Nodes)
        {
            Find(root);
        }

        Assert.NotEmpty(fields);
        foreach (Node field in fields)
        {
            long first = (field.Offset * 8) + field.BitOffset!.Value;
            for (int i = 0; i < 5; i++)
            {
                byte mask = (byte)(0x80 >> (int)((first + i) % 8));
                ref byte target = ref data[(first + i) / 8];
                target = (28 & (16 >> i)) != 0 ? (byte)(target | mask) : (byte)(target & ~mask);
            }
        }

        Report report = Analyzer.CreateDefault().Analyze("x96.dts", new MemoryStream(data), new AnalysisOptions());

        Assert.Equal(48000, Assert.Single(report.Streams).SampleRate);
        Assert.Contains(report.Findings, f => f.Code == "dts.reserved-value");
    }

    private static double Level(float[] samples, double frequency, int rate = 48000)
    {
        double cosine = 0;
        double sine = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            cosine += samples[i] * Math.Cos(2 * Math.PI * frequency * i / rate);
            sine += samples[i] * Math.Sin(2 * Math.PI * frequency * i / rate);
        }

        return 2 * Math.Sqrt((cosine * cosine) + (sine * sine)) / samples.Length;
    }

    // A damaged XCh frame is a gap in a stream that keeps its seven channels, also at the start of the file; where none of the first four frames holds XCh, the core is decoded.
    [Theory]
    [InlineData("dts/xch-lost-frame.dts", 7, 1024)]
    [InlineData("dts/xch-lost-start.dts", 7, 2048)]
    public void AFrameWithoutItsXchIsAGapOfASixOneStream(string name, int channels, int lost)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Assert.Single(Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options).Streams);
        Assert.Equal(channels, info.Channels);
        StreamMeasurements m = Assert.IsType<StreamMeasurements>(info.Measurements);
        Assert.Equal(lost, m.LostSamples);
        Assert.Equal(info.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
    }

    [Fact]
    public void AStreamThatFindsNoXchAtItsStartIsDecodedAsItsCore()
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts/xch-lost-long-start.dts"));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        IReadOnlyList<StreamInfo> streams = Analyzer.CreateDefault().Analyze("long.dts", stream, options).Streams;
        Assert.Equal([6, 7], streams.Select(s => s.Channels));
        Assert.Equal(5 * 1024, streams[0].Measurements!.Samples);
    }

    // The start waits for XCh that can be read, not for its sync word: where none can, the core is decoded, and of a stream's channels one fewer is measured. The wait is
    // four frames long, ends with the stream, and keeps the gaps among and after the frames it holds (DtsAnalysis.Xch).
    [Theory]
    [InlineData("xch-unreadable", 6, 6 * 1024, 0, 0)]
    [InlineData("xch-unreadable-scales", 6, 6 * 1024, 0, 0)]
    [InlineData("xch-unreadable-bits", 6, 6 * 1024, 0, 0)]
    [InlineData("xch-unreadable-channels", 6, 6 * 1024, 0, 0)]
    [InlineData("xch-unreadable-short", 6, 3 * 1024, 0, 0)]
    [InlineData("xch-unreadable-gaps", 6, (8 * 1024) - 480, 0, 1)]
    [InlineData("xch-unreadable-late-gap", 6, (8 * 1024) - 480, 0, 1)]
    [InlineData("xch-unreadable-start", 7, (6 * 1024) - 480, 2048, 1)]
    [InlineData("xch-unreadable-four", 7, (4 * 1024) - 480, 4096, 1)]
    [InlineData("xch-unreadable-middle", 7, (7 * 1024) - 480, 1024, 1)]
    public void XchThatCannotBeReadIsNotMeasured(string name, int measuredChannels, int measured, int lost, int gaps)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts", name + ".dts"));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Assert.Single(Analyzer.CreateDefault().Analyze(name + ".dts", stream, options).Streams);
        Assert.Equal(7, info.Channels);
        StreamMeasurements m = Assert.IsType<StreamMeasurements>(info.Measurements);
        Assert.Equal((measuredChannels, measured, lost, gaps), (m.Channels, (int)m.Samples, (int)m.LostSamples, (int)m.Gaps));
    }

    // A first frame with XCh that is damaged still says that XCh follows: the stream changes there, and the center surround of the frames after it is taken out of the pair.
    [Fact]
    public void ADamagedFirstXchFrameStartsTheStreamWithXch()
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "dts/xch-begins-damaged.dts"));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        IReadOnlyList<StreamInfo> streams = Analyzer.CreateDefault().Analyze("begins.dts", stream, options).Streams;
        Assert.Equal([(6, 6, 3 * 1024), (7, 7, 5 * 1024)], streams.Select(s => (s.Channels, s.Measurements!.Channels, (int)s.Samples)));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void DecodingAddsWhatTheDecodeGoldenHolds(string name)
    {
        (Report report, List<PcmHashSink> sinks) = Decode(name);
        string actual = Golden(report, sinks);
        string path = Path.Combine(Fixtures.FixtureDirectory, Path.ChangeExtension(name, ".decode.json"));
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    private static string Golden(Report report, List<PcmHashSink> sinks)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("streams");
            int hashed = 0;
            foreach (StreamInfo info in report.Streams.Where(s => s.Verification is not null))
            {
                StreamVerification v = info.Verification!;
                writer.WriteStartObject();
                writer.WriteString("decoding", v.Decoding.ToString());
                writer.WriteNumber("decodedSamples", v.DecodedSamples);
                DecodeGoldenCounts.Write(writer, info);
                if (v.DecodedSamples > 0 && hashed < sinks.Count)
                {
                    writer.WriteString("pcmSha256", sinks[hashed++].Hash());
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("findings");
            foreach (Finding finding in report.Findings.Where(f => f.Code.StartsWith("decode.", StringComparison.Ordinal)))
            {
                writer.WriteStartObject();
                writer.WriteString("code", finding.Code);
                writer.WriteString("severity", finding.Severity.ToString());
                writer.WriteNumber("count", finding.Count);
                writer.WriteString("message", finding.Message);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n") + "\n";
    }
}
