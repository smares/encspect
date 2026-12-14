using System.Text;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Ac3;

// Decodes every fixture with an AC-3 stream with a hashing sink: decoding changes no node, and what it adds to the report (the verification, the decode findings and the
// hash of the PCM) is compared with <name>.decode.json (docs/design/lossy-decoders.md, decision 14: the hash pins the analyzer's own output for determinism and says
// nothing about correctness, which crosscheck_ac3_pcm.py checks against liba52 and FFmpeg).
public class Ac3DecoderFixtureTests
{
    private static readonly string[] Folders = ["ac3", "matroska", "mp4", "asf", "wav"];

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
                    if (HasAc3(name))
                    {
                        data.Add(name);
                    }
                }
            }

            return data;
        }
    }

    private static bool IsMedia(string path) => Path.GetExtension(path) is ".ac3" or ".eac3" or ".ec3" or ".mka" or ".mkv" or ".webm" or ".m4a" or ".mp4" or ".asf" or ".wma" or ".wav" or ".w64" or ".rf64";

    private static bool HasAc3(string name) => Fixtures.AnalyzeMpeg(name).Streams.Any(s => s.Codec is "AC-3" or "E-AC-3" && s.Verification is not null);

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


    [Theory]
    [MemberData(nameof(Names))]
    public void DecodingFailsNoPacketOfAFileTheParserReadsWhole(string name)
    {
        (Report report, List<PcmHashSink> sinks) = Decode(name);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.frame-invalid" or "decode.frame-too-large");
        foreach (StreamInfo stream in report.Streams.Where(s => s.Verification is not null))
        {
            StreamVerification verification = stream.Verification!;
            Assert.Equal(DecodeStatus.Decoded, verification.Decoding);
            Assert.True(verification.IsLossy);
            string[] names = [.. verification.Checksums.Select(c => c.Name)];
            Assert.True(stream.Codec is "AC-3" or "E-AC-3" ? names is ["CRC1", "CRC2"] or ["CRC"] : names.Length == 0, $"{name}: the stream declares {string.Join(", ", names)}");
        }

        Assert.Equal(report.Streams.Sum(s => s.Verification?.DecodedSamples ?? 0), sinks.Sum(s => s.Samples));
    }

    // The measurements of a few files, which pin what the decoder's samples give the measurer: the channels' loudness weights (5.1 has the LFE left out), the levels and the cutoff.
    public static TheoryData<string> MeasuredNames => new()
    {
        "ac3/external-ffmpeg-5.1-448k.ac3",
        "ac3/external-ffmpeg-stereo-192k.ac3",
        "ac3/external-ffmpeg-mono-96k.ac3",
        "ac3/coding-ac3-dual-mono.ac3",
        "ac3/ac3-signal-phase-flags.ac3",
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
}
