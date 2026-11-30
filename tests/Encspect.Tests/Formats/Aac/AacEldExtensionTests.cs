using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// ISO/IEC 14496-3 Table 4.75 gives an ER AAC ELD stream's SBR data no place in its extension payloads: aac-eld-sbr-border-beyond-slots.bin holds one there (the input the fuzzer broke
// the decoder with), and it is reported without touching the stream's own low delay SBR.
public class AacEldExtensionTests
{
    private static Report Analyze()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", "aac-eld-sbr-border-beyond-slots.bin"));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => new NullSink() } };
        return Analyzer.CreateDefault().Analyze("eld.m4a", new MemoryStream(file, writable: false), options);
    }

    private sealed class NullSink : IPcmSink
    {
        public void Write(PcmBlock block)
        {
        }

        public void End(long samples)
        {
        }
    }

    [Fact]
    public void An_SBR_payload_in_an_extension_payload_is_reported_and_not_decoded_as_the_streams_SBR()
    {
        Report report = Analyze();

        Assert.Contains(report.Findings, f => f.Code == "aac.sbr-in-eld-extension");
        Assert.DoesNotContain(report.Findings, f => f.Code is "aac.ps-signaled-absent" or "decode.failed" or "parse.failed");
    }
}
