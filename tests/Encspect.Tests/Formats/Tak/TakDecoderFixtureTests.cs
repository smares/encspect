using System.Text;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;
using Encspect.Tests.Formats.Flac;

namespace Encspect.Tests.Formats.Tak;

// Decodes every TAK fixture with a hashing sink and holds the analyzer to its manifest: for the encoder-written files the samples and the MD5 of the signal
// the encoder was given (decoded_samples, decoded_pcm_md5, written by tak_decoded.py from the signal Takc was given: crosscheck_tak_pcm.py confirms them with the TAK SDK's decoder and FFmpeg), and the decode findings. It also checks
// that decoding changes no node, and compares what decoding adds to the report with <name>.decode.json and, for the encoder-written files, what measuring
// adds with <name>.measure.json. The hand-built files are the encoder-written external-preset-p2.tak with the bytes around its frames changed: their goldens pin what the decoder makes of them.
public class TakDecoderFixtureTests
{
    public static TheoryData<string> Names => TakFixtureTests.Names;

    public static TheoryData<string> DecodedNames
    {
        get
        {
            var data = new TheoryData<string>();
            string directory = Path.Combine(Fixtures.FixtureDirectory, "tak");
            foreach (string manifest in Directory.EnumerateFiles(directory, "external-*.expected.json").Order(StringComparer.Ordinal))
            {
                data.Add("tak/" + Path.GetFileName(manifest)[..^".expected.json".Length] + ".tak");
            }

            return data;
        }
    }

    // The files whose measurements a golden pins: the encoder-written ones, and the one whose stored header states fewer valid bits, whose levels stay on the container's.
    public static TheoryData<string> MeasuredNames
    {
        get
        {
            TheoryData<string> data = DecodedNames;
            data.Add("tak/built-valid-bits-12.tak");
            return data;
        }
    }

    private static void Golden(string name, string suffix, string actual)
    {
        string path = Fixtures.MpegCompanion(name, suffix);
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    private static (Report Report, PcmHashingSink Sink) Decode(string name, MeasureOptions? measure = null)
    {
        var sink = new PcmHashingSink();
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare, Measure = measure } };
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        return (Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options), sink);
    }

    [Theory]
    [InlineData("tak/built-samples-out-of-range-8.tak", 8)]
    [InlineData("tak/built-samples-out-of-range-16.tak", 16)]
    public void SamplesBeyondTheBitDepthAreWrittenAsTheirLowBits(string name, int bits)
    {
        (Report report, _) = Decode(name);

        // Four of the six values at each end of the range in each channel are beyond it; the first is at sample 201 of channel 1. The MD5 object holds the MD5 of the
        // low bits, so the decoder's comparison holds.
        Finding finding = Assert.Single(report.Findings, f => f.Code == "tak.sample-out-of-range");
        Assert.Equal(8, finding.Count);
        Assert.Contains($"outside the {bits} bits per sample that the stream info states; the first is at sample position 201 of channel 1, in the frame", finding.Message, StringComparison.Ordinal);
        Assert.NotNull(finding.Path);
        Assert.True(report.Streams.Single().Verification!.IsVerified);
    }

    [Theory]
    [MemberData(nameof(DecodedNames))]
    public void DecodedAudioMatchesTheManifest(string name)
    {
        JsonElement manifest = Fixtures.LoadMpegManifest(name);
        (Report report, PcmHashingSink sink) = Decode(name);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        var wanted = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (JsonElement item in manifest.GetProperty("decode_findings").EnumerateArray())
        {
            wanted[item.GetProperty("code").GetString()!] = item.TryGetProperty("count", out JsonElement count) ? count.GetInt32() : 1;
        }

        var actual = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (Finding finding in report.Findings.Where(f => f.Code.StartsWith("decode.", StringComparison.Ordinal)))
        {
            actual[finding.Code] = finding.Count;
        }

        Assert.Equal(wanted, actual);
        if (wanted.Count == 0)
        {
            Assert.Equal(manifest.GetProperty("decoded_samples").GetInt64(), sink.Samples);
            Assert.Equal(manifest.GetProperty("decoded_pcm_md5").GetString(), sink.Hash());
            StreamVerification verification = report.Streams.Single().Verification!;
            Assert.Equal(DecodeStatus.Decoded, verification.Decoding);
            Assert.Equal(sink.Samples, verification.DecodedSamples);
            Assert.Equal(report.Streams.Single().Channels, sink.Channels);
            Assert.Equal(report.Streams.Single().SampleRate, sink.SampleRate);
            Assert.Equal(8 * ((report.Streams.Single().BitsPerSample + 7) / 8), sink.Bits);
        }
        else
        {
            Assert.Equal(0, sink.Declared);
        }
    }

    // Cut after its first frame, the file does not hold all the audio its MD5 is of.
    [Fact]
    public void TheMd5OfAFileCutAtAFrameBorderIsNotCompared()
    {
        using var stream = new MemoryStream(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "tak", "external-md5.tak"))[..4247]);
        Report report = Analyzer.CreateDefault().Analyze("cut.tak", stream, new AnalysisOptions { Decoding = new DecodeOptions() });

        StreamInfo cut = report.Streams.Single();
        Assert.Equal(cut.Samples, cut.Verification!.DecodedSamples);
        Assert.Null(cut.Verification.IsVerified);
        Assert.Equal((0, 0), cut.Verification.Checksums.Where(c => c.Name == "MD5").Select(c => (c.Checked, c.Failed)).Single());
        Assert.DoesNotContain(report.Findings, f => f.Code == "tak.md5-mismatch");
    }

    [Fact]
    public void TheMd5ObjectOfTheFileThatHasOneHoldsForTheDecodedAudio()
    {
        (Report report, _) = Decode("tak/external-md5.tak");

        ChecksumTally md5 = report.Streams.Single().Verification!.Checksums.Single(c => c.Name == "MD5");
        Assert.Equal((1, 1, 0), (md5.Stored, md5.Checked, md5.Failed));
        Assert.True(report.Streams.Single().Verification!.IsVerified);
        Assert.DoesNotContain(report.Findings, f => f.Code == "tak.md5-mismatch");
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void DecodingChangesNoNode(string name)
    {
        Report plain = Fixtures.AnalyzeMpeg(name);
        (Report decoded, _) = Decode(name);

        Assert.Equal(Tree(plain.Root), Tree(decoded.Root));
        Assert.DoesNotContain(decoded.Findings, f => f.Code is "parse.failed" or "decode.failed");
    }

    // Name, value, offset, length and children of the first levels and of a sample of the frames: the tree without anything a front end could add.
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
    public void DecodingAddsWhatTheDecodeGoldenHolds(string name)
    {
        (Report report, _) = Decode(name);
        string actual = DecoderFixtureTests.Golden(report);
        string path = Fixtures.MpegCompanion(name, ".decode.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    [Theory]
    [MemberData(nameof(MeasuredNames))]
    public void MeasuringAddsWhatTheMeasureGoldenHolds(string name)
    {
        (Report report, _) = Decode(name, new MeasureOptions());
        string actual = Encspect.Tests.Measurement.MeasurementFixtureTests.Golden(report, Path.GetFileNameWithoutExtension(name));
        string path = Fixtures.MpegCompanion(name, ".measure.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }
}
