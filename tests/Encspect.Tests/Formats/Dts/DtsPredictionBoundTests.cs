using Encspect.Formats.Dts.Decoding;

namespace Encspect.Tests.Formats.Dts;

public class DtsPredictionBoundTests
{
    // Joint intensity coding hands a subband's history to another channel (C.3.4), and with it what is unknown of it after a loss.
    [Fact]
    public void ACopiedHistoryIsAsUnknownAsItsSource()
    {
        var bound = new PredictionBound(2);
        bound.Forget();
        bound.Know(0, 5);

        bound.CopyHistory(0, 1, 5, 2.0);
        Assert.True(bound.IsUnknown(0, 5));

        bound.Know(1, 5);
        bound.CopyHistory(0, 1, 5, 2.0);
        Assert.False(bound.IsUnknown(0, 5));
    }
}
