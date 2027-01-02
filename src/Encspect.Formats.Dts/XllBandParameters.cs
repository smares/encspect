namespace Encspect.Formats.Dts;

// What the frequency band 0 parameters of one channel set sub-header (8.3.2) say: what the walk over the band data needs (the adaptive predictor order of each channel,
// the length of part 1 of segment 0, 8.2.6, and the size and widths of the least significant part, 8.5.2.5) and what the decoder reconstructs from. Channels are
// those of the stream (coded order), except that the widths and adjustments are by original channel (8.6.1).
internal sealed record XllBandParameters(byte[] AdaptiveOrders, int LsbSize, byte[] LsbWidths)
{
    // The most taps of an adaptive predictor: the order has 4 bits.
    public const int MaxOrder = 16;

    // The order of the fixed predictor of each channel without an adaptive one, 0 for none (8.5.3).
    public byte[] FixedOrders { get; init; } = [];

    // The quantization indexes of the reflection coefficients, MaxOrder for each channel (8.5.4).
    public sbyte[] Reflections { get; init; } = [];

    // The pairwise decorrelation coefficient of each pair, 0 for a pair without one (8.5.5).
    public int[] Pairs { get; init; } = [];

    // nOrigChanOrder: the original position of each coded channel; the identity without pairwise decorrelation.
    public byte[] Order { get; init; } = [];

    // The bits removed from each original channel's samples in authoring (8.6.1).
    public byte[] Adjustments { get; init; } = [];

    // False where the original channel order is no permutation or a reflection coefficient index has no entry in the table of 8.5.4.
    public bool IsValid { get; init; } = true;

    // The parameters of frequency band 1 where the set has two; null with one. Its least significant part and bit width adjustment are read for the walk and not
    // reconstructed (XllSupport).
    public XllBandParameters? Upper { get; init; }

    // Of frequency band 1: it states a least significant part or a bit width adjustment.
    public bool HasUnreadTools { get; init; }

    // Of frequency band 1: false where the set's embedded downmix is not to be reversed in it (bEmbDMixInExtBand).
    public bool IsDownmixReversed { get; init; } = true;

    // The bits that one sample of every channel takes in the least significant part.
    public int TotalLsbWidth { get; } = LsbWidths.Sum(w => w);
}
