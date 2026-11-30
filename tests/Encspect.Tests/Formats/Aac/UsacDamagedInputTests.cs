using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// USAC access units damaged in the ways the walk names: each is a finding of the parser, never parse.failed, and the file is analyzed to its end.
public class UsacDamagedInputTests
{
    private static byte[] File_(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", name));

    private static Report Analyze(byte[] file) => Analyzer.CreateDefault().Analyze("damaged.m4a", new MemoryStream(file));

    private static long FirstUnit(byte[] file)
    {
        Report report = Analyze(file);
        Node unit = Find(report.Root, "Access Unit")!;
        return unit.Offset;
    }

    private static Node? Find(Node node, string name) => node.Name == name ? node : node.Children.Select(c => Find(c, name)).FirstOrDefault(n => n is not null);

    // The first unit of xhe-aac-config.m4a is independent (bit 0) and its 64th bit says that the SBR header is the default one.
    [Fact]
    public void AFirstUnitThatIsNotIndependentHasNoContextToRead()
    {
        byte[] file = File_("xhe-aac-config.m4a");
        long start = FirstUnit(file);
        file[start] &= 0x7F;

        Report report = Analyze(file);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed");
        Assert.Contains(report.Findings, f => f.Code == "aac.usac-dependent-without-context");
    }

    [Fact]
    public void AnExplicitSbrHeaderThatBuildsNoBandTableIsReported()
    {
        byte[] file = File_("xhe-aac-config.m4a");
        long start = FirstUnit(file);
        file[start + 7] &= 0xFE;

        Report report = Analyze(file);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed");
        Assert.Contains(report.Findings, f => f.Code == "aac.usac-sbr-header-invalid");
    }

    // Bits flipped in the units of encoder-written and hand-built files: whatever they come to, the analysis ends without an unhandled exception.
    [Theory]
    [InlineData("exhale.m4a", "aac")]
    [InlineData("exhale-sbr.m4a", "aac")]
    [InlineData("xhe-aac-config.m4a", "mp4")]
    [InlineData("xhe-aac-mps212.m4a", "mp4")]
    [InlineData("xhe-aac-exhale-layout.m4a", "mp4")]
    public void FlippedBitsNeverFailTheAnalysis(string name, string folder)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, folder, name));
        long start = FirstUnit(file);
        var random = new Random(20261130);
        for (int round = 0; round < 120; round++)
        {
            byte[] damaged = (byte[])file.Clone();
            for (int flip = 0; flip < 1 + (round % 5); flip++)
            {
                long at = start + random.Next((int)Math.Min(damaged.Length - start, 4096));
                damaged[at] ^= (byte)(1 << random.Next(8));
            }

            Report report = Analyze(damaged);
            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed");
        }
    }
}
