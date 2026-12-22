using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;
using Encspect.Tests.Decoding;
using Encspect.Tests.Formats.Flac;

namespace Encspect.Tests.Formats.WavPack;

// Decodes every WavPack fixture with a hashing sink and holds the analyzer to its manifest: the samples and the MD5 of the canonical
// layout that wavpack_decode.py's decoder gives (which crosscheck_wavpack_fixtures.py confirms with wvunpack and FFmpeg), the verification by
// the rule of docs/design/decoders.md and the findings the decoding adds. It also checks that decoding changes no node, and compares what
// decoding adds to the report with <name>.decode.json.
public class WavPackDecoderFixtureTests
{
    public static TheoryData<string> Names => WavPackFixtureTests.Names;

    private sealed class HashingSink : IPcmSink
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        private int _bits;

        public long Samples { get; private set; }

        public void Format(PcmFormat format) => _bits = format.BitsPerSample;

        public void Write(PcmBlock block)
        {
            var buffer = new byte[CanonicalPcm.ByteCount(block, _bits)];
            CanonicalPcm.Write(block, _bits, buffer);
            _hash.AppendData(buffer);
            Samples += block.Length;
        }

        public void End(long samples)
        {
        }

        public string Hash() => Convert.ToHexStringLower(_hash.GetHashAndReset());
    }

    private static (Report Report, HashingSink Sink) Decode(string name)
    {
        var sink = new HashingSink();
        var options = new AnalysisOptions
        {
            Decoding = new DecodeOptions { Output = stream => { sink.Format(stream.Format); return sink; } },
            Companions = Fixtures.CompanionOptions(name)?.Companions ?? CompanionSource.None,
        };
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        return (Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options), sink);
    }

    [Theory]
    [InlineData("wavpack/built-samples-out-of-range-16.wv", 16)]
    [InlineData("wavpack/built-samples-out-of-range.wv", 24)]
    public void SamplesBeyondTheBytesPerSampleAreWrittenAsTheirLowBits(string name, int bits)
    {
        var sink = new PcmHashingSink();
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare } });

        // The block CRC is over the words before the shift and the MD5 over their low bytes, so both hold.
        Finding finding = Assert.Single(report.Findings, f => f.Code == "wavpack.sample-out-of-range");
        Assert.Contains($"outside the {bits} bits per sample that the bytes per sample hold; the first is at sample position ", finding.Message, StringComparison.Ordinal);
        Assert.NotNull(finding.Path);
        Assert.DoesNotContain(report.Findings, f => f.Code.EndsWith("mismatch", StringComparison.Ordinal));
        Assert.True(report.Streams.Single().Verification!.IsVerified);
        Assert.Equal(Fixtures.LoadMpegManifest(name).GetProperty("decoded_pcm_md5").GetString(), sink.Hash());
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void DecodedAudioAndVerificationMatchTheManifest(string name)
    {
        JsonElement manifest = Fixtures.LoadMpegManifest(name);
        (Report report, HashingSink sink) = Decode(name);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        if (report.Streams.Count == 0)
        {
            Assert.False(manifest.TryGetProperty("verification", out _));
            return;
        }

        JsonElement expected = manifest.GetProperty("verification").GetProperty("verify");
        string decoding = expected.GetProperty("decoding").GetString()!;
        StreamVerification verification = report.Streams.Single().Verification!;
        CheckVerification(expected, verification, decoding == "decoded" ? DecodeStatus.Decoded : DecodeStatus.NotPossible);
        if (decoding == "decoded")
        {
            Assert.Equal(manifest.GetProperty("decoded_samples").GetInt64(), verification.DecodedSamples);
            Assert.Equal(manifest.GetProperty("pcm_samples").GetInt64(), sink.Samples);
            if (manifest.TryGetProperty("decoded_pcm_md5", out JsonElement md5))
            {
                Assert.Equal(md5.GetString(), sink.Hash());
            }
            else
            {
                Assert.Equal(0, sink.Samples);
            }
        }
        else
        {
            Assert.Equal(0, sink.Samples);
        }

        var wanted = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (JsonElement item in manifest.GetProperty("decode_findings").EnumerateArray())
        {
            wanted[item.GetProperty("code").GetString()!] = item.GetProperty("count").GetInt32();
        }

        var actual = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (Finding finding in report.Findings.Where(f => f.Code.StartsWith("decode.", StringComparison.Ordinal) || f.Code is "wavpack.audio-crc-mismatch" or "wavpack.correction-block-missing" or "wavpack.md5-mismatch" or "wavpack.md5-needs-correction-file" or "wavpack.md5-set-too-large" or "wavpack.sample-out-of-range"))
        {
            actual[finding.Code] = finding.Count;
        }

        Assert.Equal(wanted, actual);
    }

    internal static void CheckVerification(JsonElement expected, StreamVerification? actual, DecodeStatus status)
    {
        FlacFixtureTests.CheckVerification(expected, actual, status);
        Assert.Equal(expected.TryGetProperty("isLossy", out JsonElement lossy) && lossy.GetBoolean(), actual!.IsLossy);
        Assert.Equal(expected.TryGetProperty("isCorrected", out JsonElement isCorrected) && isCorrected.GetBoolean(), actual.IsCorrected);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void DecodingChangesNoNode(string name)
    {
        Report plain = Fixtures.AnalyzeMpeg(name);
        (Report decoded, _) = Decode(name);
        Assert.Equal(Tree(plain.Root), Tree(decoded.Root));
    }

    // Name, value, offset, length and children of the first levels and of a sample of the blocks: the tree without anything a front end could add.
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
        string actual = Golden(report);
        string path = Fixtures.MpegCompanion(name, ".decode.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    // The verification of the stream and the findings the decoder and the decode route add.
    private static string Golden(Report report)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            if (report.Streams.SingleOrDefault()?.Verification is { } v)
            {
                writer.WriteStartObject("verification");
                writer.WriteString("decoding", v.Decoding.ToString());
                writer.WriteNumber("decodedSamples", v.DecodedSamples);
                if (v.IsVerified is { } verified)
                {
                    writer.WriteBoolean("isVerified", verified);
                }
                else
                {
                    writer.WriteNull("isVerified");
                }

                if (v.IsLossy)
                {
                    writer.WriteBoolean("isLossy", true);
                }

                if (v.IsCorrected)
                {
                    writer.WriteBoolean("isCorrected", true);
                }

                writer.WriteStartArray("checksums");
                foreach (ChecksumTally tally in v.Checksums)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", tally.Name);
                    writer.WriteNumber("stored", tally.Stored);
                    writer.WriteNumber("checked", tally.Checked);
                    writer.WriteNumber("failed", tally.Failed);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteStartArray("findings");
            foreach (Finding finding in report.Findings.Where(f => f.Code.StartsWith("decode.", StringComparison.Ordinal) || f.Code is "wavpack.audio-crc-mismatch" or "wavpack.correction-block-missing" or "wavpack.md5-mismatch" or "wavpack.md5-needs-correction-file" or "wavpack.md5-set-too-large" or "wavpack.sample-out-of-range"))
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

    // One set of 1,024 mono blocks of 4,096 samples: the planes were copied again for every block (about 2 billion ints), where growing them
    // geometrically copies a few times the set's size. Counted, so the result does not depend on the machine's speed.
    [Fact]
    public void TheGrowthOfASetsPlanesIsLinearInItsSize()
    {
        byte[] file = DecoderWorkTests.WavPackCases.WideSet(1024, 4096);
        var sink = new HashingSink();
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = stream => { sink.Format(stream.Format); return sink; } } };
        Encspect.Formats.WavPack.Decoding.StreamDecoder.PlaneCopies = 0;
        Report report = Analyzer.CreateDefault().Analyze("wide.wv", new MemoryStream(file), options);
        long copies = Encspect.Formats.WavPack.Decoding.StreamDecoder.PlaneCopies;

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.limit");
        Assert.Equal(4096, sink.Samples);
        Assert.InRange(copies, 1, 2L * 1024 * 4096);
    }

    [Fact]
    public void TheExtraCrcFindingPointsAtTheCrcOfTheExtraBitstream()
    {
        (Report report, _) = Decode("wavpack/built-extra-crc-changed.wv");
        Finding finding = Assert.Single(report.Findings, f => f.Code == "wavpack.audio-crc-mismatch");
        Node node = report.Root;
        var names = new List<string>();
        foreach (int index in finding.Path!)
        {
            node = node.Children[index];
            names.Add(node.Name);
        }

        Assert.Equal("CRC", node.Name);
        Assert.Equal(4, node.Length);
        Assert.Equal("Extra Bitstream", names[^3]);
    }
}
