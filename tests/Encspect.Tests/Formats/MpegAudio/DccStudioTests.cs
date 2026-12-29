using System.Text.Json;
using Encspect.Core;
using Encspect.Formats.MpegAudio;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// DCC-Studio's .mpp files (docs/formats/dcc-studio.md): the fixtures of tests/fixtures/dcc-studio against their manifests (make_dcc_studio_fixtures.py reads the
// records itself) and goldens, what is and is not taken for such a file, and damaged ones.
public class DccStudioTests
{
    private const string Folder = "dcc-studio";

    private static string Directory => Path.Combine(Fixtures.FixtureDirectory, Folder);

    private static string External44 => Path.Combine(Directory, "external-cro2-44k.mpp");

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (string path in System.IO.Directory.EnumerateFiles(Directory, "*.mpp").Order(StringComparer.Ordinal))
        {
            data.Add($"{Folder}/{Path.GetFileName(path)}");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void ReportMatchesManifest(string name)
    {
        Report report = Fixtures.AnalyzeMpeg(name);
        JsonElement manifest = Fixtures.LoadMpegManifest(name);

        Assert.Equal("DCC-Studio", report.Root.Value?.ToString());
        Node field = report.Root.Children.Single(c => c.Name == "Sample Rate Field");
        Assert.Equal(manifest.GetProperty("rate_field").GetInt32(), field.Value!.AsInteger());
        Assert.Equal(2, field.Length);

        Node[] frames = report.Root.Children.Where(c => c.Name == "MPEG Audio").SelectMany(r => r.Children.Where(c => c.Name == "Frame")).ToArray();
        Assert.Equal(
            manifest.GetProperty("frames").EnumerateArray().Select(f => $"{f[0].GetInt64()}+{f[1].GetInt64()}"),
            frames.Select(f => $"{f.Offset}+{f.Length}"));
        Assert.Equal(
            manifest.GetProperty("findings").EnumerateArray().Select(f => f.GetString()!).Order(StringComparer.Ordinal),
            report.Findings.Where(f => !f.Code.StartsWith("id3", StringComparison.Ordinal)).Select(f => f.Code).Order(StringComparer.Ordinal));
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));

        Assert.Equal(manifest.GetProperty("sample_rate").GetInt32(), report.Streams[0].SampleRate);
        Assert.All(report.Streams, stream =>
        {
            Assert.Equal("MPEG-1 Layer I", stream.Codec);
            Assert.Equal(name.Contains("mono", StringComparison.Ordinal) ? 1 : 2, stream.Channels);
            Assert.Equal(384, stream.AverageBitrate);
            Assert.False(stream.IsVbr);
        });
    }

    [Fact]
    public void ARecordOf420BytesHoldsItsFrameAndFourFillingBytes()
    {
        Node region = Fixtures.AnalyzeMpeg($"{Folder}/external-cro2-44k.mpp").Root.Children.Single(c => c.Name == "MPEG Audio");

        Node[] filling = region.Children.Where(c => c.Name == "Record Filling").ToArray();
        Node[] frames = region.Children.Where(c => c.Name == "Frame").ToArray();
        Assert.Equal(frames.Length, filling.Length);
        Assert.All(frames.Zip(filling), pair => Assert.Equal((416L, pair.First.End, 4L), (pair.First.Length, pair.Second.Offset, pair.Second.Length)));
        Assert.All(frames.Zip(frames.Skip(1)), pair => Assert.Equal(420, pair.Second.Offset - pair.First.Offset));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void ReportMatchesGoldenFile(string name)
    {
        string actual = Fixtures.ToGoldenJson(name, Fixtures.AnalyzeMpeg(name));
        string path = Fixtures.MpegCompanion(name, ".report.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    // The decoder reads the frames where the records have them: the PCM is that of the same frames as a Layer I stream, and the decode golden pins it.
    [Theory]
    [MemberData(nameof(Names))]
    public void DecodedAudioIsThatOfTheUnpackedFrames(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        (Report report, PcmHashSink mpp) = Decode("file.mpp", file);
        (Report plain, PcmHashSink unpacked) = Decode("file.mp1", Unpacked(name));

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.All(report.Streams, stream => Assert.Equal(DecodeStatus.Decoded, stream.Verification!.Decoding));
        // A lost or cut record is a gap in the .mpp, after which the samples that depend on the lost frame are withheld; the unpacked stream has no gap.
        if (name.Contains("sync-lost", StringComparison.Ordinal) || name.Contains("record-short", StringComparison.Ordinal) || name.Contains("record-cut", StringComparison.Ordinal) || name.Contains("record-lost", StringComparison.Ordinal))
        {
            Assert.InRange(report.Streams[0].Verification!.DecodedSamples, 1, plain.Streams[0].Verification!.DecodedSamples - 1);
        }
        else
        {
            Assert.Equal(plain.Streams.Select(x => x.Verification!.DecodedSamples), report.Streams.Select(x => x.Verification!.DecodedSamples));
            Assert.Equal(unpacked.Hash(), mpp.Hash());
        }

        string actual = $"{{\n  \"decodedSamples\": {report.Streams[0].Verification!.DecodedSamples},\n  \"pcmSha256\": \"{mpp.Hash()}\"\n}}\n";
        string path = Fixtures.MpegCompanion(name, ".decode.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    [Fact]
    public void NoOtherFixtureIsTakenForADccStudioFile()
    {
        Analyzer analyzer = Analyzer.CreateDefault();
        string[] others = [.. System.IO.Directory.EnumerateFiles(Fixtures.FixtureDirectory, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p) is not (".json" or ".md" or ".mpp") && !Path.GetFileName(p).StartsWith("dcc-studio-", StringComparison.Ordinal))];

        Assert.True(others.Length > 1000);
        Assert.All(others, path => Assert.NotEqual("DCC-Studio", analyzer.DetectFormat(path)));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheFramesAloneAreMpegAudio(string name)
    {
        using var stream = new MemoryStream(Unpacked(name));
        Assert.Equal("MPEG Audio", Analyzer.CreateDefault().DetectFormat("file.mp1", stream));
    }

    // Recognized by its bytes, whatever the extension says (.mpp is also Musepack's old one).
    [Theory]
    [InlineData("file.mpp")]
    [InlineData("file.mp1")]
    [InlineData("file.mpc")]
    [InlineData("file")]
    public void TheExtensionDoesNotMatter(string source)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(External44));
        Assert.Equal("DCC-Studio", Analyzer.CreateDefault().DetectFormat(source, stream));
    }

    // A file cut after a few records is still found; one that holds no whole frame is not. length counts from the rate field.
    [Theory]
    [InlineData(2 + 416, true)]
    [InlineData(2 + 418, true)]
    [InlineData(2 + 420, true)]
    [InlineData(2 + 420 + 100, true)]
    [InlineData(2 + 840, true)]
    [InlineData(2 + 1260 + 3, true)]
    [InlineData(2 + 415, false)]
    [InlineData(2, false)]
    public void ACutFileIsFoundWhileItHoldsAWholeFrame(int length, bool isFound)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(External44)[..length]);
        Assert.Equal(isFound, Analyzer.CreateDefault().DetectFormat("file", stream) == "DCC-Studio");
    }

    // At 48 kHz a record is the frame alone: a padding bit on the last one states four bytes past the end of the file.
    [Fact]
    public void APaddingBitOnTheLastRecordDoesNotReadPastTheFile()
    {
        using var stream = new MemoryStream(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", "dcc-studio-padding-bit-on-the-last-record.bin")));
        Assert.Equal("DCC-Studio", Analyzer.CreateDefault().DetectFormat("file", stream));
    }

    // A rate field that disagrees needs three records; one that is no rate is never a DCC-Studio file.
    [Theory]
    [InlineData(48, 2, false)]
    [InlineData(48, 3, true)]
    [InlineData(32, 3, true)]
    [InlineData(22, 8, false)]
    [InlineData(0x2C00, 8, false)]
    public void TheRateFieldIsOneOfThree(int field, int records, bool isFound)
    {
        byte[] data = File.ReadAllBytes(External44)[..(2 + (records * 420))];
        (data[0], data[1]) = ((byte)field, (byte)(field >> 8));
        using var stream = new MemoryStream(data);
        Assert.Equal(isFound, Analyzer.CreateDefault().DetectFormat("file", stream) == "DCC-Studio");
    }

    // Bytes lost from a 44.1 kHz record, one to four, in its frame or its filling: the frame is not measured, and what is measured is the undamaged decode's
    // within 4 LSB of 16 bits (docs/design/damaged-units.md).
    [Theory]
    [InlineData(1, 100)]
    [InlineData(1, 300)]
    [InlineData(2, 100)]
    [InlineData(3, 100)]
    [InlineData(4, 300)]
    [InlineData(3, 415)]
    [InlineData(2, 417)]
    public void BytesLostFromARecordAreNotMeasured(int count, int at)
    {
        byte[] original = File.ReadAllBytes(External44);
        const int Record = 10;
        int from = 2 + (Record * 420) + at;
        byte[] damaged = [.. original.AsSpan(0, from), .. original.AsSpan(from + count)];

        Dictionary<long, float> reference = Measured(original).Streams[0];
        (Report report, List<Dictionary<long, float>> streams) = Measured(damaged);
        Dictionary<long, float> samples = Assert.Single(streams);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.Contains(report.Findings, f => f.Code is "dcc-studio.record-short" or "mpeg-audio.frame-cut");
        // The cut frame's samples and those that depend on it are left out, and no others.
        Assert.InRange(samples.Count, reference.Count - (3 * 384), reference.Count - 384);
        Assert.All(samples, x => Assert.InRange(Math.Abs(x.Value - reference[x.Key]), 0f, 4f / 32768));
    }

    // What can be lost at the start of a stream inside continued audio: the first record or two of the file, the first record of a stream of another rate, or bytes
    // inside the last record before the end of the data. Every measured sample is the undamaged decode's within 4 LSB of 16 bits (docs/design/damaged-units.md).
    // The files start in the middle of the fixtures' signal, so they are loud from their first sample.
    [Theory]
    [InlineData("first-lost")]
    [InlineData("two-first-lost")]
    [InlineData("later-rate-first-lost")]
    [InlineData("later-rate-second-lost")]
    [InlineData("later-rate-first-short")]
    [InlineData("last-short")]
    [InlineData("last-short-before-id3v1")]
    public void WhatIsMeasuredAfterALossAtAStartOrAnEndIsTheUndamagedDecodes(string damage)
    {
        const int Skipped = 10, Kept = 30;
        byte[] first = Records("external-cro2-44k.mpp", Skipped, Kept, 420);
        byte[] second = Records("external-cro2-48k.mpp", Skipped, Kept, 384);
        List<Dictionary<long, float>> references = [Measured(first).Streams[0], Measured(second).Streams[0]];
        Assert.InRange(references.Min(r => r.Where(x => x.Key < 480).Max(x => Math.Abs(x.Value))), 0.05f, 1f);

        int stream = damage.StartsWith("later", StringComparison.Ordinal) ? 1 : 0;
        byte[] damaged = stream == 1 ? [.. first, .. second.AsSpan(2)] : [.. first];
        int start = stream == 1 ? first.Length : 2;
        int record = stream == 1 ? 384 : 420;
        // The positions of the damaged stream's first decoded frame and of the records after it, in the undamaged stream.
        int offset = 0;
        switch (damage)
        {
            case "first-lost":
            case "later-rate-first-lost":
                damaged.AsSpan(start, 2).Clear();
                offset = 1;
                break;
            case "two-first-lost":
                damaged.AsSpan(start, 2).Clear();
                damaged.AsSpan(start + record, 2).Clear();
                offset = 2;
                break;
            case "later-rate-second-lost":
                // The first record alone is no chain of three frames, so the stream starts at the third.
                damaged.AsSpan(start + record, 2).Clear();
                offset = 2;
                break;
            case "later-rate-first-short":
                damaged = [.. damaged.AsSpan(0, start + 100), .. damaged.AsSpan(start + 103)];
                offset = 1;
                break;
            default:
                int at = damaged.Length - record + 100;
                damaged = [.. damaged.AsSpan(0, at), .. damaged.AsSpan(at + 3)];
                if (damage.EndsWith("id3v1", StringComparison.Ordinal))
                {
                    damaged = [.. damaged, .. "TAG"u8, .. new byte[124], 255];
                }

                break;
        }

        (Report report, List<Dictionary<long, float>> streams) = Measured(damaged);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.Equal(stream + 1, streams.Count);
        AssertUndamaged(references[stream], streams[stream], offset * 384, Kept * 384);
    }

    // The same in a plain MPEG audio file, in each layer: a stream that follows another and whose first frame's header is damaged starts as after a gap.
    [Theory]
    [InlineData("external-cro2-stereo.mp1", 384)]
    [InlineData("external-twolame-joint-pink-b192.mp2", 1152)]
    [InlineData("external-lame-no-reservoir.mp3", 1152)]
    [InlineData("external-lame-mpeg2-vbr.mp3", 576)]
    public void ALaterStreamThatLostItsFirstFrameIsMeasuredAsAfterAGap(string name, int frameSamples)
    {
        const int Skipped = 4;
        byte[] second = Frames(name, Skipped, 30);
        byte[] first = Frames("external-cro2-dual.mp1", 0, 8);
        Dictionary<long, float> reference = Measured(second).Streams[0];
        byte[] damaged = [.. first, .. second];
        damaged.AsSpan(first.Length, 4).Clear();

        (_, List<Dictionary<long, float>> streams) = Measured(damaged);

        Assert.Equal(2, streams.Count);
        AssertUndamaged(reference, streams[1], frameSamples, reference.Count);
    }

    // What is measured of a stream whose first decoded sample is the undamaged one's sample at offset: the same within 4 LSB, and at most three frames' less of it.
    private static void AssertUndamaged(Dictionary<long, float> reference, Dictionary<long, float> samples, int offset, int total)
    {
        Assert.InRange(samples.Count, total - offset - (4 * 1152), total - offset);
        float worst = samples.Max(x => Math.Abs(x.Value - reference[x.Key + offset]));
        Assert.InRange(worst, 0f, 4f / 32768);
    }

    private static byte[] Records(string name, int skipped, int count, int record)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Directory, name));
        return [.. file.AsSpan(0, 2), .. file.AsSpan(2 + (skipped * record), count * record)];
    }

    // Audio frames of an MPEG audio fixture, without the header frame a Layer III file may start with.
    private static byte[] Frames(string name, int skipped, int count)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        using var stream = new MemoryStream(file);
        Node region = Analyzer.CreateDefault().Analyze(name, stream).Root.Children.Single(c => c.Name == "MPEG Audio");
        return [.. region.Children.Where(c => c.Name == "Frame").Skip(skipped).Take(count).SelectMany(f => file.AsSpan((int)f.Offset, (int)f.Length).ToArray())];
    }

    // The measured samples of channel 0 by position, of each decoded stream: those written and not withheld from the measurements.
    private static (Report Report, List<Dictionary<long, float>> Streams) Measured(byte[] data)
    {
        var sinks = new List<VorbisStreams.RecordingSink>();
        var withheld = new List<List<(long From, long To)>>();
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => d.Id == "mpeg-audio" ? new Recording(d, withheld) : d)];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        using var stream = new MemoryStream(data);
        Report report = analyzer.Analyze("file", stream, new AnalysisOptions
        {
            Decoding = new DecodeOptions
            {
                Output = _ =>
                {
                    sinks.Add(new VorbisStreams.RecordingSink());
                    return sinks[^1];
                },
            },
        });
        Assert.Equal(sinks.Count, withheld.Count);
        List<Dictionary<long, float>> streams = [.. sinks.Select(s => VorbisStreams.ByPosition(s))];
        foreach ((Dictionary<long, float> samples, List<(long From, long To)> spans) in streams.Zip(withheld))
        {
            foreach ((long from, long to) in spans)
            {
                for (long at = from; at < to; at++)
                {
                    samples.Remove(at);
                }
            }
        }

        return (report, streams);
    }

    private sealed class Recording(IDecoder real, List<List<(long From, long To)>> withheld) : IDecoder
    {
        public string Id => real.Id;

        public long WorkPerInputByte => real.WorkPerInputByte;

        public bool DeclaresChecksums => real.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context)
        {
            var spans = new List<(long From, long To)>();
            withheld.Add(spans);
            return real.Open(new DecodeContext(context.Setup, context.CancellationToken, context.AddFinding, context.DeclareOutput, context.AddWork,
                () => context.LentBuffers, context.Withhold, (position, samples, reason) =>
                {
                    spans.Add((position, position + samples));
                    context.WithholdFromMeasurements(position, samples, reason);
                }));
        }
    }

    // The channel mode is no part of what makes frames one stream, so a file that changes between two channels and one reads as the Layer I stream of its frames does.
    [Theory]
    [InlineData("external-cro2-44k.mpp", "external-cro2-mono.mpp")]
    [InlineData("external-cro2-mono.mpp", "external-cro2-44k.mpp")]
    public void AChangeBetweenOneChannelAndTwoIsReadAsInAPlainStream(string first, string second)
    {
        byte[] file = [.. File.ReadAllBytes(Path.Combine(Directory, first)), .. File.ReadAllBytes(Path.Combine(Directory, second)).AsSpan(2)];
        byte[] frames = [.. Enumerable.Range(0, (file.Length - 2) / 420).SelectMany(i => file.AsSpan(2 + (i * 420), 416).ToArray())];
        (Report report, PcmHashSink mpp) = Decode("file.mpp", file);
        (Report plain, PcmHashSink stream) = Decode("file.mp1", frames);

        using var sniffed = new MemoryStream(file);
        Assert.Equal("DCC-Studio", Analyzer.CreateDefault().DetectFormat("file", sniffed));
        Assert.Equal(plain.Findings.Select(f => f.Code), report.Findings.Select(f => f.Code));
        Assert.Equal(plain.Streams.Single().Samples, report.Streams.Single().Samples);
        Assert.Equal(stream.Hash(), mpp.Hash());
    }

    // At 48 kHz a record has no room for a padding slot: the bit is reported, and the frame keeps the record's bytes and is decoded.
    [Fact]
    public void APaddingBitWhereTheRecordHasNoSlotIsReportedAndTheFrameIsRead()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Directory, "external-cro2-48k.mpp"));
        data[2 + 384 + 2] |= 2;
        (Report report, _) = Decode("file.mpp", data);

        Assert.Equal("dcc-studio.padding-bit-set", Assert.Single(report.Findings).Code);
        Node region = report.Root.Children.Single(c => c.Name == "MPEG Audio");
        Assert.All(region.Children.Where(c => c.Name == "Frame"), f => Assert.Equal(384, f.Length));
        Assert.Equal(report.Streams[0].Samples, report.Streams[0].Verification!.DecodedSamples);
    }

    // Forced on bytes that are no such file: findings at most, never an exception or a hang.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(5000)]
    public void ForcedOnOtherBytesItOnlyReports(int length)
    {
        var data = new byte[length];
        new Random(7).NextBytes(data);
        using var stream = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("file", stream, new AnalysisOptions { ForcedFormat = "DCC-Studio" });

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    private static byte[] Unpacked(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        return Fixtures.LoadMpegManifest(name).GetProperty("frames").EnumerateArray().SelectMany(f =>
        {
            byte[] frame = file.AsSpan(f[0].GetInt32(), f[1].GetInt32()).ToArray();
            // A padding bit that a record at 32 or 48 kHz has no room for would make the frame a cut one in a stream.
            if ((frame[2] & 0x0C) != 0)
            {
                frame[2] &= 0xFD;
            }

            return frame;
        }).ToArray();
    }

    private static (Report Report, PcmHashSink Sink) Decode(string source, byte[] data)
    {
        var sink = new PcmHashSink();
        using var stream = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze(source, stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = decoded => { sink.Format(decoded.Format); return sink; } } });
        return (report, sink);
    }
}
