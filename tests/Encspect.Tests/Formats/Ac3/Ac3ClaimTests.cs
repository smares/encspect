using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Ac3;

public class Ac3ClaimTests
{
    // Two TSSE frames that name different encoders: the first is the encoder's claim and the second is reported next to it.
    [Fact]
    public void ASecondEncoderClaimIsReportedAndNotConfirmed()
    {
        byte[] data = [.. TestFiles.Id3v23(("TSSE", "LAME 3.100"), ("TSSE", "Aften 0.0.8")), .. File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ac3", "external-ffmpeg-stereo-192k.ac3"))];

        Report report = Analyzer.CreateDefault().Analyze("claims.ac3", new MemoryStream(data));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "ac-3.encoder-claim");
        Assert.NotNull(finding.Path);
        Assert.Contains("Aften 0.0.8", finding.Message, StringComparison.Ordinal);
    }
}
