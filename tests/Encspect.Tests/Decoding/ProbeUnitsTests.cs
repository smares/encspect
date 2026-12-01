using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Decoding;

public class ProbeUnitsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void Probe()
    {
        string? directory = Environment.GetEnvironmentVariable("PROBE_DIR");
        if (directory is null) { return; }
        var rows = new List<(string, long, long, double, int)>();
        foreach (string path in Directory.EnumerateFiles(directory).Order())
        {
            byte[] file = File.ReadAllBytes(path);
            var counting = new CountingDecoder(new Encspect.Formats.Aac.Decoding.UsacDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            using var stream = new MemoryStream(file, writable: false);
            Report report = analyzer.Analyze("probe.m4a", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new DecoderWorkTests.NullSink() } });
            rows.Add((Path.GetFileName(path), file.Length, counting.Units, counting.Units / (double)file.Length, report.Findings.Count(f => f.Code.StartsWith("decode.", StringComparison.Ordinal))));
        }

        foreach (var r in rows.OrderByDescending(r => r.Item4).Take(25))
        {
            output.WriteLine($"{r.Item1}: {r.Item2} bytes, {r.Item3:N0} units, {r.Item4:F0} per byte, decode findings {r.Item5}");
        }
    }
}
