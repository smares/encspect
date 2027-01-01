namespace Encspect.Formats.Dts;

// What the frequency band 0 parameters of one channel set sub-header (8.3.2) say that the walk over the band data needs: the adaptive
// predictor order of each channel (the length of part 1 of segment 0, 8.2.6), and the size and widths of the least significant part
// (8.5.2.5). The other parameters are shown in the nodes only.
internal sealed record XllBandParameters(byte[] AdaptiveOrders, int LsbSize, byte[] LsbWidths)
{
    // The bits that one sample of every channel takes in the least significant part.
    public int TotalLsbWidth { get; } = LsbWidths.Sum(w => w);
}
