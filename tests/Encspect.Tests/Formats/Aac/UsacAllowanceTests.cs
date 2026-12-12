using Encspect.Core;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;
using Encspect.Tests.Decoding;

namespace Encspect.Tests.Formats.Aac;

// Decision 5 of docs/design/usac.md: the allowance covers the costliest committed encoder files at the lowest rates xHE-AAC is written at, with a factor of two.
public sealed class UsacAllowanceTests
{
    // The lowest rates the allowance is held to: 12 kbit/s for a stereo stream and 8 kbit/s for a mono one.
    [Theory]
    [InlineData("xaac-mps212.m4a", 1_500)]
    [InlineData("xaac-esbr-4-1.m4a", 1_500)]
    [InlineData("xaac-esbr-2-1.m4a", 1_500)]
    [InlineData("xaac-esbr-pvc-mode3.m4a", 1_000)]
    [InlineData("xaac-esbr-pvc-mono.m4a", 1_000)]
    [InlineData("exhale-sbr.m4a", 1_500)]
    [InlineData("xaac-lpd.m4a", 1_000)]
    [InlineData("xaac-switched.m4a", 1_500)]
    public void The_allowance_covers_the_costliest_files_at_the_lowest_rates_twice(string file, int bytesPerSecond)
    {
        var decoder = new CountingDecoder(new UsacDecoder());
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [decoder]);
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", file));

        Report report = analyzer.Analyze(file, new MemoryStream(data, writable: false),
            new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new DecoderWorkTests.NullSink() } });

        StreamInfo info = Assert.Single(report.Streams);
        double unitsPerSecond = decoder.Units / info.Duration;
        double perByte = unitsPerSecond / bytesPerSecond;
        Assert.True(perByte * 2 <= new UsacDecoder().WorkPerInputByte, $"{perByte:F0} units a byte at {bytesPerSecond} bytes a second ({unitsPerSecond / 1e6:F1} million units a second)");
    }
}
