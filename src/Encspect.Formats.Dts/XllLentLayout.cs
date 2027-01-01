using Encspect.Core;

namespace Encspect.Formats.Dts;

// What the walk over a lossless frame stores in the buffers a decode session lends, all integers. The planes are the channels of the channel sets, set after set and
// within a set in coded order. Every plane starts with HeaderInts integers: the constants below, then the quantization indexes of the reflection coefficients of the
// coded channel (8.5.4). Then the frame's n residuals of the coded channel, then the n unsigned values of the least significant part of the original channel with the
// plane's index in its set (8.6.1), zeros where the set has no such part. Width and Adjustment are those of that original channel too.
internal static class XllLentLayout
{
    public const int SetChannels = 0;
    public const int CodedIndex = 1;
    public const int SetIndex = 2;
    public const int Samples = 3;
    public const int AdaptiveOrder = 4;
    public const int FixedOrder = 5;
    public const int Original = 6;

    // The pair coefficient, on the second channel of a pair; 0 elsewhere.
    public const int PairCoefficient = 7;
    public const int LsbWidth = 8;
    public const int Adjustment = 9;
    public const int FixedLsbWidth = 10;
    public const int Resolution = 11;
    public const int StorageWidth = 12;
    public const int Reflections = 16;
    public const int HeaderInts = Reflections + XllBandParameters.MaxOrder;

    public static int Stride(int samples) => HeaderInts + (2 * samples);

    // Writes the header integers of every plane and clears the least significant values of the sets without such a part. The sets have parameters, and the buffers
    // one plane for each of their channels, of Stride(samples) integers.
    public static void WriteHeaders(IReadOnlyList<XllSetFacts> sets, int samples, int fixedLsbWidth, in SampleBuffers lent)
    {
        int plane = 0;
        for (int index = 0; index < sets.Count; index++)
        {
            XllSetFacts set = sets[index];
            XllBandParameters parameters = set.Parameters!;
            for (int channel = 0; channel < set.Channels; channel++, plane++)
            {
                Span<int> header = lent.Channel(plane)[..HeaderInts];
                header.Clear();
                header[SetChannels] = set.Channels;
                header[CodedIndex] = channel;
                header[SetIndex] = index;
                header[Samples] = samples;
                header[AdaptiveOrder] = parameters.AdaptiveOrders[channel];
                header[FixedOrder] = parameters.FixedOrders[channel];
                header[Original] = parameters.Order[channel];
                header[PairCoefficient] = (channel & 1) != 0 && channel / 2 < parameters.Pairs.Length ? parameters.Pairs[channel / 2] : 0;
                header[LsbWidth] = parameters.LsbWidths[channel];
                header[Adjustment] = parameters.Adjustments[channel];
                header[FixedLsbWidth] = fixedLsbWidth;
                header[Resolution] = set.Resolution;
                header[StorageWidth] = set.StorageWidth;
                for (int n = 0; n < XllBandParameters.MaxOrder; n++)
                {
                    header[Reflections + n] = parameters.Reflections[(channel * XllBandParameters.MaxOrder) + n];
                }

                if (parameters.LsbSize == 0)
                {
                    lent.Channel(plane).Slice(HeaderInts + samples, samples).Clear();
                }
            }
        }
    }
}
