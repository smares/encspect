using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Dts;

public class DtsStrippedFrameTests
{
    // The fuzzer's input of seed 799028041, iteration 73307: a Matroska track whose frames are stripped of 8 bytes, with its blocks one right after the other in the file. A frame's position in the
    // records is where its last piece lies less the stripped bytes, so it starts 8 bytes before the end of the frame before it, and the nodes in the last 8 bytes of that frame were placed in the
    // next frame's pieces, in the stripped bytes of the track header, outside their parent. Nodes are placed in the frame they belong to.
    // The same for findings, which point to a field in the last bytes of a frame (a joint intensity source), and for a group with no bits at the end of a frame, which lies after the last byte
    // of the frame's own piece.
    [Theory]
    [InlineData("dts-matroska-stripped-frames-back-to-back.bin")]
    [InlineData("dts-matroska-stripped-finding-in-the-last-bytes-of-a-frame.bin")]
    [InlineData("dts-matroska-stripped-empty-group-at-the-end-of-a-frame.bin")]
    public void FramesWithStrippedBytesThatFollowOneAnotherInTheFileKeepTheirOwnNodes(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", name));
        Report report = Analyzer.CreateDefault().Analyze("stripped.mkv", new MemoryStream(file));

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
        TestFiles.CheckInsideParents(report.Root);
    }
}
