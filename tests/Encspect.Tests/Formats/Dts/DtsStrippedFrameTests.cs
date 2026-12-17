using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Dts;

public class DtsStrippedFrameTests
{
    // The fuzzer's input of seed 799028041, iteration 73307: a Matroska track whose frames are stripped of 8 bytes, with its blocks one right after the other in the file. A frame's position in the
    // records is where its last piece lies less the stripped bytes, so it starts 8 bytes before the end of the frame before it, and the nodes in the last 8 bytes of that frame were placed in the
    // next frame's pieces, in the stripped bytes of the track header, outside their parent. Nodes are placed in the frame they belong to.
    [Fact]
    public void FramesWithStrippedBytesThatFollowOneAnotherInTheFileKeepTheirOwnNodes()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", "dts-matroska-stripped-frames-back-to-back.bin"));
        Report report = Analyzer.CreateDefault().Analyze("stripped.mkv", new MemoryStream(file));

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        TestFiles.CheckInsideParents(report.Root);
    }
}
