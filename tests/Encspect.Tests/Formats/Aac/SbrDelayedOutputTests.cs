using Encspect.Core;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// SBR's delayed output of a left-out block is left out the same way (DelayedOutput, docs/design/damaged-units.md): the start of the next block, or of the next two where the reach is longer than a
// block (Extended HE-AAC at the ratio 4:1 with harmonic SBR).
public class SbrDelayedOutputTests
{
    private const int Block = 4096;

    private sealed class Spans
    {
        public List<(string, long, long, WithholdReason)> All { get; } = [];

        public DecodeContext Context => new(new DecodeSetup { Stream = new Node("Stream", 0, 1), Channels = 1, BitsPerSample = 16 }, CancellationToken.None, (_, _, _, _, _) => { },
            _ => throw new InvalidOperationException(), _ => { }, null, (first, samples, reason) => All.Add(("unwritten", first, samples, reason)), (first, samples, reason) => All.Add(("unmeasured", first, samples, reason)));
    }

    [Fact]
    public void AfterAnUnwrittenBlockTheReachIsNotWritten()
    {
        var spans = new Spans();
        var delayed = new DelayedOutput(5444);
        Assert.Equal(0, delayed.Next(spans.Context, 0, Block, true, false, false));
        Assert.Equal(Block, delayed.Next(spans.Context, Block, Block, false, false, false));
        Assert.Equal(5444 - Block, delayed.Next(spans.Context, 2 * Block, Block, false, false, false));
        Assert.Equal(0, delayed.Next(spans.Context, 3 * Block, Block, false, false, false));
        Assert.Equal([("unwritten", Block, Block, WithholdReason.AfterGap), ("unwritten", 2 * Block, 5444 - Block, WithholdReason.AfterGap)], spans.All);
    }

    [Theory]
    [InlineData(true, WithholdReason.ChecksumFailed)]
    [InlineData(false, WithholdReason.NoSbrHeader)]
    public void AfterABlockLeftOutOfTheMeasurementsTheReachIsLeftOut(bool failed, WithholdReason reason)
    {
        var spans = new Spans();
        var delayed = new DelayedOutput(962);
        Assert.Equal(0, delayed.Next(spans.Context, 0, 2048, false, failed, !failed));
        Assert.Equal(0, delayed.Next(spans.Context, 2048, 2048, false, false, false));
        Assert.Equal(0, delayed.Next(spans.Context, 4096, 2048, false, false, false));
        Assert.Equal([("unmeasured", 2048, 962, reason)], spans.All);
    }
}
