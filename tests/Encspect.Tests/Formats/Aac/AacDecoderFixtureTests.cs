using System.Text;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// Decodes every fixture with an AAC Main, LC or LTP stream, or an ER AAC LC, LTP or LD one, with a hashing sink: decoding changes no node, and what it adds to the report (the verification, the decode findings and the
// hash of the PCM) is compared with <name>.decode.json (docs/design/lossy-decoders.md, decision 14: the hash pins the analyzer's own output for determinism and says
// nothing about correctness, which crosscheck_aac_pcm.py checks against FFmpeg).
public class AacDecoderFixtureTests
{
    private static readonly string[] Folders = ["aac", "mp4", "matroska", "measurement"];

    public static TheoryData<string> Names
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (string folder in Folders)
            {
                string directory = Path.Combine(Fixtures.FixtureDirectory, folder);
                foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Where(IsMedia).Order(StringComparer.Ordinal))
                {
                    string name = folder + "/" + Path.GetRelativePath(directory, file).Replace('\\', '/');
                    if (HasDecodedAac(name))
                    {
                        data.Add(name);
                    }
                }
            }

            return data;
        }
    }

    private static bool IsMedia(string path) => Path.GetExtension(path) is ".aac" or ".adts" or ".mka" or ".mkv" or ".webm" or ".m4a" or ".mp4" or ".mp3";

    private static bool HasDecodedAac(string name) => Fixtures.AnalyzeMpeg(name).Streams.Any(s => IsAac(s.Codec));

    private static bool IsAac(string? codec) => codec is "xHE-AAC (USAC)" or "AAC LC" or "AAC Main" or "AAC LTP" or "ER AAC LC" or "ER AAC LTP" or "ER AAC LD" or "ER AAC ELD" or "ER AAC ELD with SBR" || codec?.StartsWith("ER AAC ELD with ", StringComparison.Ordinal) == true || codec?.StartsWith("HE-AAC", StringComparison.Ordinal) == true;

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

    [Theory]
    [MemberData(nameof(Names))]
    public void DecodingChangesNoNode(string name)
    {
        Report plain = Fixtures.AnalyzeMpeg(name);
        (Report decoded, _) = Decode(name);

        Assert.Equal(Tree(plain.Root), Tree(decoded.Root));
    }

    // SBR's high frequency generator compares each frame's inverse filtering modes with the frame before's (4.6.18.6.2, Table 4.194), so a frame's modes are stored after the generator has read the
    // previous ones. Stored before it, the chirp factors are looked up with the frame's own modes as the previous ones and the PCM of these files leaves FFmpeg's by 0.8 and 0.9 % of its RMS instead of agreeing to the last
    // digits (crosscheck_he_aac_pcm.py, docs/development.md, "AAC decoding").
    [Theory]
    [InlineData("aac/apple-he-m4a-cbr-mono44.m4a", "869a72b31e25927ca23a69ae15b4bee9124ee979ac93f2a5d2fbdc985400290f")]
    [InlineData("aac/sample-kit/external-qaac-he-cbr64-adts.aac", "d04799d2a09b90699821aff9139b9f0b0db9b3505d4ccd9c5f13a95f794d8a57")]
    public void TheGeneratorReadsTheInverseFilteringModesOfTheFrameBefore(string name, string hash)
    {
        (_, List<PcmHashSink> sinks) = Decode(name);

        Assert.Equal(hash, Assert.Single(sinks).Hash());
    }

    // Name, value, offset, length and children of the first levels and of a sample of the packets.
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

    // A decoder fails no block the parser read whole: every block decodes, or is a gap the parser reported (a cut or broken one) or HE-AAC's, which is not decoded yet.
    [Theory]
    [MemberData(nameof(Names))]
    public void DecodingFailsNoPacketOfAFileTheParserReadsWhole(string name)
    {
        (Report report, List<PcmHashSink> sinks) = Decode(name);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.frame-too-large");
        foreach (StreamInfo stream in report.Streams.Where(s => IsAac(s.Codec) && s.Verification is not null))
        {
            StreamVerification verification = stream.Verification!;
            // A stream that signals SBR only in its blocks (an LC stream with SBR payloads) is HE-AAC to the decoder, which does not decode it yet.
            Assert.Contains(verification.Decoding, new[] { DecodeStatus.Decoded, DecodeStatus.NotPossible });
            Assert.True(verification.IsLossy);
            Assert.DoesNotContain(verification.Checksums, c => c.Covers == ChecksumCoverage.DecodedAudio);
            Assert.NotEqual(true, verification.IsVerified);
        }

        Assert.Equal(report.Streams.Sum(s => s.Verification?.DecodedSamples ?? 0), sinks.Sum(s => s.Samples));
    }

    // The decoder decides implicit SBR on the blocks the report counts: the stream has the samples the report states, the first block that counts deciding (a first frame that fails its CRC is
    // no evidence). The blocks with no SBR payload of a stream decided as HE-AAC are lost and not decoded: the first block alone is written in the first, and in the second the first block is
    // written as the core upsampled, as it comes before the first header, and so are the frames after it (left out of the measurements, no hole).
    [Theory]
    [InlineData("aac/adts/sbr-in-first-block-only.aac", 10 * 2048, 1 * 2048)]
    [InlineData("aac/adts/sbr-after-first-frame-failing-crc.aac", 10 * 2048, 10 * 2048)]
    [InlineData("aac/adts/sbr-in-all-but-first-block.aac", 10 * 1024, 10 * 1024)]
    [InlineData("aac/adts/sbr-in-frames-failing-crc.aac", 12 * 1024, 12 * 1024)]
    public void TheDecoderDecidesOnTheBlocksTheReportCounts(string name, long samples, long decoded)
    {
        (Report report, List<PcmHashSink> sinks) = Decode(name);

        StreamInfo info = Assert.Single(report.Streams);
        Assert.Equal(samples, info.Samples);
        Assert.Equal(decoded, info.Verification!.DecodedSamples);
        Assert.Equal(decoded, sinks.Sum(s => s.Samples));
    }

    // The inter-channel coherence streams (docs/design/spectral-analysis.md, Step 8): FAAC 1.40.0 states an intensity stereo bound, and the figures read through the analyzer's decoder.
    public static TheoryData<string> MeasuredNames => new()
    {
        "aac/faac-1.40-pink-equal-adts.aac",
        "aac/faac-1.40-pink-side-12-db-adts.aac",
        // ADTS with a program config element: the positions are stated, so the loudness is measured.
        "aac/faac-3.2-6.0-adts.aac",
    };

    [Theory]
    [MemberData(nameof(MeasuredNames))]
    public void MeasuringAddsWhatTheMeasureGoldenHolds(string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options);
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

    [Theory]
    [MemberData(nameof(Names))]
    public void DecodingAddsWhatTheDecodeGoldenHolds(string name)
    {
        (Report report, List<PcmHashSink> sinks) = Decode(name);
        string actual = Golden(report, sinks);
        string path = Fixtures.MpegCompanion(name, ".decode.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    // The verification of every stream that has one, with the hash of the PCM it decoded to, and the findings the decoder and the decode route add.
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

    // The fixture exchanges the instance tags of the two back list elements in the program config elements of FAAC 3.2's 7.1: the side pair is then the element that comes
    // second in the block, and the back pair the first, so the two pairs of channels change places.
    [Fact]
    public void ChannelsFollowTheTagsOfAProgramConfigElement()
    {
        static List<float[]> Channels(params string[] path)
        {
            var sink = new VorbisStreams.RecordingSink();
            using FileStream stream = File.OpenRead(Path.Combine([Fixtures.FixtureDirectory, .. path]));
            Analyzer.CreateDefault().Analyze(path[^1], stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
            return [.. Enumerable.Range(0, 8).Select(c => sink.Blocks.SelectMany(b => b.Channels[c]).ToArray())];
        }

        List<float[]> written = Channels("aac", "faac-3.2-7.1-adts.aac");
        List<float[]> swapped = Channels("aac", "adts", "faac-3.2-7.1-tags-swapped.aac");

        int[] from = [0, 1, 2, 5, 6, 3, 4, 7];
        Assert.All(from, (source, channel) => Assert.Equal(written[source], swapped[channel]));
        Assert.NotEqual(written[3], written[5]);
    }

    // FAAC 3.2's 7.1 with the instance tag of one channel pair element of its third block changed: to one the program config element does not list, and to the other pair's.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnElementTheProgramConfigElementDoesNotListOrHoldsTwiceIsReported(bool isRepeated)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "faac-3.2-7.1-adts.aac"));
        var analyzer = Analyzer.CreateDefault();
        Report written = analyzer.Analyze("faac.aac", new MemoryStream(data), new AnalysisOptions());
        Assert.DoesNotContain(written.Findings, f => f.Code == "aac.element-not-listed");
        Node block = Nodes(written.Root).Where(n => n.Name == "Raw Data Block").ElementAt(2);
        List<Node> tags = [.. block.Children.Where(n => n.Name == "CPE").Select(n => n.Children.First(c => c.Name == "Element Instance Tag"))];
        long target = (tags[^1].Offset * 8) + tags[^1].BitOffset!.Value;
        long source = (tags[0].Offset * 8) + tags[0].BitOffset!.Value;
        for (int i = 0; i < 4; i++)
        {
            int bit = isRepeated ? data[(source + i) / 8] >> (int)(7 - ((source + i) % 8)) & 1 : 1;
            int mask = 0x80 >> (int)((target + i) % 8);
            data[(target + i) / 8] = (byte)(bit == 1 ? data[(target + i) / 8] | mask : data[(target + i) / 8] & ~mask);
        }

        Finding finding = Assert.Single(analyzer.Analyze("faac.aac", new MemoryStream(data), new AnalysisOptions()).Findings, f => f.Code == "aac.element-not-listed");
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains("13818-7:2006 8.5.3.2", finding.Message);
        Assert.Equal(block.Children.Last(n => n.Name == "CPE").Offset, finding.Node!.Offset);
    }

    private static IEnumerable<Node> Nodes(Node node) => node.Children.SelectMany(Nodes).Prepend(node);
}
