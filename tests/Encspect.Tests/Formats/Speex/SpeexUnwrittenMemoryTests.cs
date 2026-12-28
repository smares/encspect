using Encspect.Formats.Speex;
using Encspect.Formats.Speex.Decoding;

namespace Encspect.Tests.Formats.Speex;

// The memories that only some frames write: what a frame wrote counts only where the trial decodes agree, said anew by every frame that writes
// (docs/design/measured-bound.md, "Memories of Speex that a trial decoder takes over from the written decode").
public class SpeexUnwrittenMemoryTests
{
    private static int[] Frame(int narrowbandSubmode, int widebandSubmode)
    {
        int[] frame = new int[SpeexLayout.FrameInts];
        frame[SpeexLayout.NarrowbandSubmode] = narrowbandSubmode;
        frame[SpeexLayout.WidebandSubmode] = widebandSubmode;
        return frame;
    }

    [Fact]
    public void AFrameWhoseDecodesPartAfterAgreeingUnsettlesTheNarrowbandsMemoriesAgain()
    {
        var narrowband = new Narrowband(isWideband: false);
        narrowband.Forget();
        narrowband.Confirm(3, isAgreeing: true);
        Assert.False(narrowband.ReadsUnwritten(3, hasLayerAbove: false));

        narrowband.Confirm(3, isAgreeing: false);

        Assert.True(narrowband.ReadsUnwritten(3, hasLayerAbove: false));
    }

    [Fact]
    public void AFrameWhoseDecodesPartAfterAgreeingUnsettlesALayersMemoriesAgain()
    {
        var wideband = new Subband(isUltra: false);
        wideband.Forget();
        wideband.Confirm(Frame(3, 3), isAgreeing: true);
        Assert.False(wideband.ReadsUnwritten(Frame(3, 3), hasLayerAbove: false));

        // Without a narrowband submode, so that only the layer's memories are in question.
        wideband.Confirm(Frame(0, 3), isAgreeing: false);

        Assert.True(wideband.ReadsUnwritten(Frame(0, 3), hasLayerAbove: false));
    }

    // A frame without the layer reads the level of its high band; here nothing else it reads is open.
    [Fact]
    public void TheHighBandsLevelWaitsForDecodesThatAgree()
    {
        var wideband = new Subband(isUltra: false);
        wideband.Forget();

        wideband.Confirm(Frame(3, 3), isAgreeing: false);

        Assert.True(wideband.ReadsUnwritten(Frame(0, 0), hasLayerAbove: false));
    }
}
