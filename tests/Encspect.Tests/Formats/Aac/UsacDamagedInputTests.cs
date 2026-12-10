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
    [InlineData("xhe-aac-mps212-sbr-after-upmix.m4a", "mp4")]
    [InlineData("xhe-aac-mps212-sbr-after-upmix-inter-tes.m4a", "mp4")]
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

    // A finding points at a node the tree keeps, which the host finds by its name, offset and length (the fuzzer requires it): a finding of the walk made over a span that no node has,
    // as the header of an extension element when the element's node holds its payload too, would have none.
    [Theory]
    [MemberData(nameof(UsacFixtureNames))]
    public void EveryFindingOfEveryUsacFixtureHasANodeInTheTree(string name)
    {
        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name))));

        Assert.All(report.Findings, f => Assert.True(f.Path is not null, $"{name}: the node of {f.Code} is not in the tree."));
    }

    // The fuzzer's input of seed 697702048, iteration 84563, cut to 19,500 bytes: an audio pre-roll element that is not the first element, whose finding was made over the element's header
    // and so had no node in the tree, since the element's node holds its payload as well.
    [Fact]
    public void ThePreRollPositionFindingPointsAtANodeOfTheTree()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", "usac-preroll-position-node.bin"));

        Report report = Analyzer.CreateDefault().Analyze("pin.bin", new MemoryStream(file));

        Assert.Contains(report.Findings, f => f.Code == "aac.usac-preroll-position");
        Assert.All(report.Findings, f => Assert.True(f.Path is not null, $"The node of {f.Code} is not in the tree."));
    }

    public static TheoryData<string> UsacFixtureNames()
    {
        var names = new TheoryData<string>();
        foreach (string folder in new[] { "mp4", "aac" })
        {
            foreach (string path in Directory.EnumerateFiles(Path.Combine(Fixtures.FixtureDirectory, folder), "*.m4a").Order(StringComparer.Ordinal))
            {
                string file = Path.GetFileName(path);
                if (file.StartsWith("usac-", StringComparison.Ordinal) || file.StartsWith("xhe-", StringComparison.Ordinal) || file.StartsWith("xaac-", StringComparison.Ordinal) || file.StartsWith("exhale", StringComparison.Ordinal))
                {
                    names.Add(Path.Combine(folder, file));
                }
            }
        }

        return names;
    }
}
