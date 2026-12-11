using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Musepack;

public class MusepackClaimTests
{
    // An ID3v2 TSSE frame with ffmpeg's muxer version and an APEv2 Encoder item with another name: both name the writer, and the second is reported.
    [Fact]
    public void WritersThatDifferAreReported()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "musepack", "external-mpc2sv8.mpc"));
        byte[] data = [.. TestFiles.Id3v23(("TSSE", "Lavf60.16.100")), .. file, .. TestFiles.ApeText("Encoder", "LAME 3.100")];

        Report report = Analyzer.CreateDefault().Analyze("claims.mpc", new MemoryStream(data));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "musepack.writer-claim-differs");
        Assert.NotNull(finding.Path);
    }
}
