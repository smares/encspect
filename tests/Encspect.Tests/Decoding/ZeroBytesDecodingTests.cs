using System.Text.Json;
using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Decoding;

// A fixture whose manifest lists zero bytes between frames (ADTS, AC-3 and DTS, docs/formats/aac.md, ac3.md, dts.md: "Zero bytes between frames") decodes to what the
// same file without those bytes decodes to: the stream goes on past them, so the decoder gets no gap and nothing is withheld or lost.
public class ZeroBytesDecodingTests
{
    public static TheoryData<string> Names
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (string directory in new[] { "aac/adts", "ac3", "dts" })
            {
                string path = Path.Combine(Fixtures.FixtureDirectory, directory);
                foreach (string manifest in Directory.EnumerateFiles(path, "*.expected.json").Order(StringComparer.Ordinal))
                {
                    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest));
                    bool hasGaps = document.RootElement.TryGetProperty("gaps", out JsonElement gaps) && gaps.GetArrayLength() > 0;
                    if (document.RootElement.TryGetProperty("zero_bytes", out _) && !hasGaps)
                    {
                        string stem = Path.GetFileName(manifest)[..^".expected.json".Length];
                        data.Add($"{directory}/{Path.GetFileName(Directory.EnumerateFiles(path, stem + ".*").Single(p => !p.EndsWith(".json", StringComparison.Ordinal)))}");
                    }
                }
            }

            return data;
        }
    }

    private static (Report Report, string[] Hashes, long Samples) Decode(string name, byte[] data)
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
        using var input = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), input, options);
        return (report, [.. sinks.Select(s => s.Hash())], sinks.Sum(s => s.Samples));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheDecodedSamplesAreThoseOfTheFileWithoutTheZeroBytes(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        JsonElement manifest = Fixtures.LoadMpegManifest(name);
        var stripped = new List<byte>(data.Length);
        long at = 0;
        foreach (JsonElement run in manifest.GetProperty("zero_bytes").EnumerateArray())
        {
            stripped.AddRange(data.AsSpan((int)at, (int)(run[0].GetInt64() - at)).ToArray());
            at = run[0].GetInt64() + run[1].GetInt64();
        }

        stripped.AddRange(data.AsSpan((int)at).ToArray());

        (Report with, string[] withHashes, long withSamples) = Decode(name, data);
        (Report without, string[] withoutHashes, long withoutSamples) = Decode(name, [.. stripped]);

        Assert.Equal(withoutHashes, withHashes);
        Assert.Equal(withoutSamples, withSamples);
        Assert.Equal(without.Streams.Select(s => (s.Samples, s.LostSamples)), with.Streams.Select(s => (s.Samples, s.LostSamples)));
        Assert.All(with.Streams, s =>
        {
            var m = s.Measurements as StreamMeasurements;
            Assert.Equal(0, m?.WithheldSamples ?? 0);
        });
        // A run of up to two zero bytes, or the longer padding of a stream that keeps its frames at a constant distance.
        static bool IsZeroBytes(Finding finding) => finding.Code.EndsWith(".zero-bytes-between-frames", StringComparison.Ordinal) || finding.Code == "dts.frame-padding";
        Assert.DoesNotContain(without.Findings, IsZeroBytes);
        Assert.Contains(with.Findings, IsZeroBytes);
        Assert.DoesNotContain(with.Findings, f => f.Code.EndsWith(".sync-lost", StringComparison.Ordinal));
    }
}
