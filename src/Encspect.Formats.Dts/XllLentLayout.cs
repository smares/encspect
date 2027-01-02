using Encspect.Core;

namespace Encspect.Formats.Dts;

// What the walk over a lossless frame stores in the buffers a decode session lends, all integers. The planes are the channels of the channel sets, set after set and
// within a set in coded order. Every plane starts with HeaderInts integers: the constants below, then the quantization indexes of the reflection coefficients of the
// coded channel (8.5.4). Then the frame's n residuals of the coded channel, then the n unsigned values of the least significant part of the original channel with the
// plane's index in its set (8.6.1), zeros where the set has no such part. Width and Adjustment are those of that original channel too, and so are CoreChannel and the
// downmix row. Where the sets have two frequency bands, each channel has a second plane of the same form for band 1, behind the planes of band 0, which holds the
// channel's decimator history too. Where the stream has a core that is reconstructed, the core's planes (LentLayout) follow the lossless ones.
internal static class XllLentLayout
{
    public const int CodedIndex = 0;
    public const int Samples = 1;
    public const int AdaptiveOrder = 2;
    public const int FixedOrder = 3;
    public const int Original = 4;

    // The pair coefficient, on the second channel of a pair; 0 elsewhere.
    public const int PairCoefficient = 5;
    public const int LsbWidth = 6;
    public const int Adjustment = 7;
    public const int FixedLsbWidth = 8;
    public const int Resolution = 9;
    public const int StorageWidth = 10;

    // One more than the core plane added to the original channel of this plane (docs/design/dts-xll-core.md, "Combining core and residual"); 0 where it is not coded against the core.
    public const int CoreChannel = 11;

    // In the first plane: whether the core planes hold this frame's values, and whether the container's check over the frame's packet fails.
    public const int CoreState = 12;
    public const int CoreRead = 1;
    public const int ContainerFailed = 2;

    // The core planes hold the core's own channels, and not XCh's behind them, which the session has.
    public const int ExtensionLost = 4;

    // In a plane of the first set: the channels of the second set whose downmix the first set's channel holds (0 for none), then from DownmixCodes on the row of 9-bit
    // codes of this channel: its scale, and one coefficient for each of those channels (C.9). In a plane of the first or second set, LaterDownmixChannels and
    // LaterDownmixCodes say the same of a third set.
    public const int DownmixChannels = 13;
    public const int LaterDownmixChannels = 14;
    public const int Reflections = 16;
    public const int DownmixCodes = Reflections + XllBandParameters.MaxOrder;
    public const int LaterDownmixCodes = DownmixCodes + XllSupport.MaxChannels;
    // In a plane of band 1: the decimator history of the original channel with the plane's index in its set (8.5.2.4).
    public const int History = LaterDownmixCodes + XllSupport.MaxChannels;
    public const int HistoryLength = 7;
    public const int HeaderInts = History + HistoryLength;

    public static int Stride(int samples) => HeaderInts + (2 * samples);

    // Writes the header integers of every plane and clears the least significant values of the sets without such a part. The sets have parameters, and the buffers
    // one plane for each of their channels, of Stride(samples) integers.
    public static void WriteHeaders(IReadOnlyList<XllSetFacts> sets, int samples, int fixedLsbWidth, in SampleBuffers lent, int band, int firstPlane)
    {
        int plane = firstPlane;
        int before = 0;
        for (int index = 0; index < sets.Count; index++)
        {
            XllSetFacts set = sets[index];
            XllBandParameters parameters = band == 0 ? set.Parameters! : set.Parameters!.Upper!;
            for (int channel = 0; channel < set.Channels; channel++, plane++)
            {
                Span<int> header = lent.Channel(plane)[..HeaderInts];
                header.Clear();
                header[CodedIndex] = channel;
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
                if (index == 0 && sets.Count > 1 && (band == 0 || sets[1].Parameters!.Upper!.IsDownmixReversed))
                {
                    WriteRow(header, DownmixChannels, DownmixCodes, sets[1], set.Channels, channel);
                }

                if (index < 2 && sets.Count > 2 && (band == 0 || sets[2].Parameters!.Upper!.IsDownmixReversed))
                {
                    WriteRow(header, LaterDownmixChannels, LaterDownmixCodes, sets[2], sets[0].Channels + sets[1].Channels, before + channel);
                }

                for (int n = 0; n < XllBandParameters.MaxOrder; n++)
                {
                    header[Reflections + n] = parameters.Reflections[(channel * XllBandParameters.MaxOrder) + n];
                }

                if (parameters.LsbSize == 0)
                {
                    lent.Channel(plane).Slice(HeaderInts + samples, samples).Clear();
                }
            }

            before += set.Channels;
        }
    }

    // The row of a later set's embedded downmix that belongs to one of the channels before it.
    private static void WriteRow(Span<int> header, int count, int codes, XllSetFacts later, int channels, int row)
    {
        if (!later.IsDownmixEmbedded || later.DownmixCodes.Length != channels * (later.Channels + 1))
        {
            return;
        }

        header[count] = later.Channels;
        for (int n = 0; n <= later.Channels; n++)
        {
            header[codes + n] = later.DownmixCodes[(row * (later.Channels + 1)) + n];
        }
    }
}
