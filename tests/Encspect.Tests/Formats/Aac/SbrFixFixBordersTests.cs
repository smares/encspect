using Encspect.Formats.Aac;

namespace Encspect.Tests.Formats.Aac;

// The envelope borders of an SBR frame of class FIXFIX, in the standard grid and the low delay one (4.6.18.3.3, 4.6.19.3.3): NINT(time slots / envelopes) apart. Over 15 time slots (frames of
// 960 or 480 samples) four envelopes start at 0, 4, 8 and 12, as libxaac's 15-slot table has them; rounding each border from e * 15 / 4 would put the third at 11.
public class SbrFixFixBordersTests
{
    [Theory]
    [InlineData(15, 1, new[] { 0 })]
    [InlineData(15, 2, new[] { 0, 8 })]
    [InlineData(15, 4, new[] { 0, 4, 8, 12 })]
    [InlineData(16, 1, new[] { 0 })]
    [InlineData(16, 2, new[] { 0, 8 })]
    [InlineData(16, 4, new[] { 0, 4, 8, 12 })]
    public void EnvelopesAreANearestIntegerOfTheSlotsApart(int slots, int count, int[] expected) =>
        Assert.Equal(expected, Enumerable.Range(0, count).Select(e => Sbr.FixFixBorder(e, slots, count)).ToArray());
}
