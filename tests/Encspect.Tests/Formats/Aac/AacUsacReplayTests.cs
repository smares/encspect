using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

public class AacUsacReplayTests
{
    // The fuzzer's input of seed 433549002, iteration 531833: a unit whose audio pre-roll element carries a UsacConfig of one element switched the setup the unit is read with. The reader that
    // reads the stored unit again starts with that setup, and its scan for a pre-roll configuration took the bits after the cut as one that named four elements: the unit then asked the
    // skeleton for cuts it never stored (an IndexOutOfRangeException under the access unit). A block read again does not scan; whether it rebuilt the decoder is stored with it.
    [Fact]
    public void AReplayedUnitDoesNotScanItsCutPreRollPayloadForAConfiguration()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", "aac-usac-preroll-config-in-a-replayed-skeleton.bin"));
        Report report = Analyzer.CreateDefault().Analyze("replay.mp4", new MemoryStream(file));

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
        TestFiles.CheckInsideParents(report.Root);
    }
}
