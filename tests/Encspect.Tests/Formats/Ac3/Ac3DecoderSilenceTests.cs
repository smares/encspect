using Encspect.Formats.Ac3.Decoding;

namespace Encspect.Tests.Formats.Ac3;

// Which output slots a silenced substream writes as zeros (Annex E 3.2): those it still owns after the frame's other substreams, as Deliver gives them out.
public class Ac3DecoderSilenceTests
{
    [Fact]
    public void ASilencedIndependentFrameDoesNotSilenceTheSlotsAPassingDependentFrameReplaces()
    {
        Dictionary<int, int> lastOwner = new() { [0] = 0, [1] = 1, [2] = 0, [3] = 1 };

        Assert.Equal([0, 2], Eac3FrameDecoder.SilencedSlots(lastOwner, [0]).Order());
        Assert.Equal([1, 3], Eac3FrameDecoder.SilencedSlots(lastOwner, [1]).Order());
        Assert.Equal([0, 1, 2, 3], Eac3FrameDecoder.SilencedSlots(lastOwner, [0, 1]).Order());
    }
}
