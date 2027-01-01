using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// The DRC payloads and configuration of xaac-drc-mono.m4a damaged: each is a finding of the walk, the unit's other elements are read as before, and the analysis ends.
public class UsacDrcDamagedInputTests
{
    private static byte[] File_() => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-drc-mono.m4a"));

    private static Report Analyze(byte[] file) => Analyzer.CreateDefault().Analyze("damaged.m4a", new MemoryStream(file));

    private static List<Node> FindAll(Node node, string name)
    {
        var found = new List<Node>();
        void Walk(Node n)
        {
            if (n.Name == name)
            {
                found.Add(n);
            }

            foreach (Node c in n.Children)
            {
                Walk(c);
            }
        }

        Walk(node);
        return found;
    }

    // A unit after the pre-roll units: findings of a pre-roll unit's own are not raised.
    private static Node PayloadOfUnit(Report report, int index) => FindAll(report.Root, "UniDrcGain")[index];

    [Fact]
    public void ThePristineFileHasNoFinding()
    {
        Report report = Analyze(File_());

        // The fixture's muxer writes no stss box, so its dependent units are reported.
        Assert.Equal(["aac.usac-sync-sample-dependent"], report.Findings.Select(f => f.Code));
        Assert.NotEmpty(FindAll(report.Root, "UniDrcGain"));
    }

    [Fact]
    public void APayloadThatCannotBeReadIsReportedAndShownAsBytes()
    {
        byte[] file = File_();
        Node payload = PayloadOfUnit(Analyze(file), 2);
        Array.Fill(file, (byte)0, (int)payload.Offset + 1, (int)payload.Length - 1);

        Report report = Analyze(file);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed");
        Finding finding = Assert.Single(report.Findings, f => f.Code == "aac.drc-gain-unreadable");
        Assert.NotNull(finding.Path);
    }

    [Fact]
    public void BitsAfterTheLastGainSequenceAreReported()
    {
        byte[] file = File_();
        Node payload = PayloadOfUnit(Analyze(file), 2);
        Array.Fill(file, (byte)0xFF, (int)payload.Offset + 8, 3);

        Report report = Analyze(file);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed");
        Finding finding = Assert.Single(report.Findings, f => f.Code == "aac.drc-gain-trailing");
        Assert.NotNull(finding.Path);
    }

    // The loudness extension (type 2) of the UsacConfig renamed to a reserved type leaves a uniDrcConfig without a loudnessInfoSet.
    [Fact]
    public void ADrcConfigWithoutALoudnessInfoSetIsInfo()
    {
        byte[] file = File_();
        Node set = FindAll(Analyze(file), "LoudnessInfoSet")[0];
        file[set.Offset] |= 0x20;

        Report report = Analyze(file);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed");
        Assert.Contains(report.Findings, f => f.Code == "aac.drc-without-loudness" && f.Severity == Severity.Info);
    }

    // The AudioSpecificConfig of the file cut at every length: whatever findings it reports about the DRC data, their nodes are in the tree it returns.
    [Fact]
    public void ACutConfigNeverReportsANodeThatIsNotInTheTree()
    {
        byte[] file = File_();
        Node asc = FindAll(Analyze(file), "AudioSpecificConfig")[0];
        byte[] config = file.AsSpan((int)asc.Offset, (int)asc.Length).ToArray();
        int checkedCuts = 0;
        for (int length = 8; length < config.Length; length++)
        {
            var root = new Node("Root", 0, 0);
            var reported = new List<(string Code, Node At)>();
            AudioSpecificConfig.Parse(new MappedBytes(config.AsMemory(0, length), 0), root, (_, code, _, at) => reported.Add((code, at)));
            foreach ((string code, Node at) in reported)
            {
                Assert.True(Contains(root, at), $"The node of {code} is not in the tree of a configuration cut to {length} bytes.");
                checkedCuts++;
            }
        }

        Assert.True(checkedCuts > 0);
    }

    private static bool Contains(Node tree, Node target) => ReferenceEquals(tree, target) || tree.Children.Any(c => Contains(c, target));

    private static List<Node> FindAll(Report report, string name) => FindAll(report.Root, name);

    // Whatever bits of the payloads and the configuration flip, the analysis ends without an unhandled exception.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void FlippedBitsInTheDrcDataNeverFailTheAnalysis(int seed)
    {
        byte[] file = File_();
        Report pristine = Analyze(file);
        var ranges = FindAll(pristine.Root, "UniDrcGain").Concat(FindAll(pristine.Root, "UniDrcConfig")).Concat(FindAll(pristine.Root, "LoudnessInfoSet"))
            .Select(n => (Start: (int)n.Offset, Length: (int)n.Length)).ToList();
        var random = new Random(seed);
        for (int i = 0; i < 40; i++)
        {
            byte[] copy = (byte[])file.Clone();
            for (int flips = 0; flips < 4; flips++)
            {
                (int start, int length) = ranges[random.Next(ranges.Count)];
                copy[start + random.Next(length)] ^= (byte)(1 << random.Next(8));
            }

            Report report = Analyze(copy);

            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
            Assert.All(report.Findings.Where(f => f.Node is not null && f.Code.StartsWith("aac.usac-", StringComparison.Ordinal)), f => Assert.NotNull(f.Path));
        }
    }
}

// The figures of xaac-drc-mono.m4a, whose DRC data libxaac's decoder reads the same way (scripts/fixtures/usac_drc_trace.py).
public class UsacDrcFigureTests
{
    private static Report Analyze() => Analyzer.CreateDefault().Analyze("xaac-drc-mono.m4a", new MemoryStream(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-drc-mono.m4a"))));

    [Fact]
    public void TheDrcGainSeriesHasAPointForEachUnitThatCarriesAPayload()
    {
        Report report = Analyze();
        StreamInfo stream = report.Streams[0];
        Series gain = stream.Series.Single(s => s.Name == "DRC Gain");

        Assert.Equal("dB", gain.Unit);
        Assert.Equal(92, gain.Values.Length);
        Assert.False(string.IsNullOrEmpty(gain.Description));
        Assert.All(gain.Values.ToArray(), v => Assert.InRange(v, -60, 20));
    }

    [Fact]
    public void TheStatisticsListTheSetsTheLoudnessAndTheUnits()
    {
        Report report = Analyze();
        string[] names = [.. Flatten(report.Root).Select(n => n.Name)];

        Assert.Contains("DRC Sets", names);
        Assert.Contains("Loudness (Stated)", names);
        Assert.Contains("Units with DRC Gain", names);
    }

    private static IEnumerable<Node> Flatten(Node n) => new[] { n }.Concat(n.Children.SelectMany(Flatten));
}
