using Encspect.Core;

namespace Encspect.Formats.Dts;

// What the walk over a core frame's subframes stores in the buffers a decode session lends (docs/design/lossy-decoders.md, "Lending for lossy frames"), all integers. The
// frame's planes are its primary channels, then the LFE channel where the frame has one (as a plane of its own).
//
// Every plane starts with HeaderInts integers of the frame: [0] primary channels, [1] subframes, [2] nSUBS of the channel, [3] nVQSUB, [4] JOINX, [5] FILTS, [6] SUMF, [7] SUMS,
// [8] AMODE, [9] LFF, [10] HFLAG, [11] SFREQ, [12] RATE, [13] nSUBS of the channel JOINX names (0 where none), [14] 1 where the frame has an LFE plane, [15] XBR (below). The
// planes of XXCH's channels whose downmix was made also hold [16] 1, [17] the index of the scale in DmixTable and, for each plane, [18 + plane] +-(index + 1)
// of the coefficient of the channel into that plane, 0 where none. Then each subframe has
// SubframeInts integers: the subframe's header ([0] SSC + 1 subsubframes, [1] PSC, [2] the RANGE index or -1, [3] the LFE scale factor index or -1), then Meta integers for each of
// the 32 subbands, then Samples integers for each. A subband's meta: [0] ABITS, or Vq (-1) for a subband of high-frequency VQ samples and Joint (-2) for one that joint intensity
// coding copies, [1] PMODE, [2] the 12-bit index of the ADPCM coefficient vector, [3] TMODE, [4] and [5] the scale factors before and after a transient (the square root
// table's values, or 0 where the index is invalid), [6] the index of the joint scale factor (D.3, 0 to 128), [7] the ADJ index (0 to 3). A subband's samples are the quantization
// indexes of the subsubframes in order (8 for each), or the 10-bit index of the VQ vector in the first of them. The LFE plane holds in each subframe's Samples region the
// decimated samples as signed bytes, the first at SubframeHeaderInts + 32 * Meta.
internal static class LentLayout
{
    public const int IsDownmixed = 16;
    public const int DownmixScale = 17;
    public const int DownmixCoefficients = 18;
    public const int HeaderInts = DownmixCoefficients + CoreAudioHeader.MaxChannels;
    public const int Subbands = 32;
    public const int Meta = 8;
    public const int Samples = 32;
    public const int SubframeHeaderInts = 4;
    public const int SubframeInts = SubframeHeaderInts + (Subbands * Meta) + (Subbands * Samples);
    public const int Vq = -1;
    public const int Joint = -2;

    // X96's values follow the core's in the planes of the primary channels, where the session decodes the 96 kHz output: X96HeaderInts integers of the frame ([0] 1 where
    // X96 was read to its end and the values below hold, [1] JOINX96, [2] the seed of the noise), then for each subframe X96Meta
    // integers for each of the 64 subbands and Samples integers for each. A subband's meta: [0] ABITS96, or -1 outside the coded range, [1] PMODE96, [2] the index of the
    // ADPCM vector, [3] the scale factor, [4] 1 + the index of the joint scale factor where the subband is copied, else 0. The samples are the quantization indexes
    // of the subsubframes in order, or the two 10-bit indexes of the vectors of a vector quantized subband in the first two.
    public const int X96HeaderInts = 4;
    public const int X96Subbands = X96Header.Subbands;
    public const int X96Meta = 5;
    public const int X96SubframeInts = X96Subbands * (X96Meta + Samples);

    // XBR's values follow the core's in the planes, and X96's where the session has them, in a frame whose XBR was read (the frame's header integer [15] says so): for each subframe XbrMeta
    // integers for each of the 32 subbands and Samples integers for each. A subband's meta: [0] ABITS of the residual (0 for none), [1] and [2] the scale factors before
    // and after a transient, [3] the transient mode XBR's scale factors follow.
    public const int XbrMeta = 4;
    public const int XbrSubframeInts = Subbands * (XbrMeta + Samples);

    // The frame's header integer [15].
    public const int XbrNone = 0;
    public const int XbrRead = 1;
    public const int XbrUnread = 2;

    public static int Stride(int subframes, bool hasX96 = false, bool hasXbr = false) =>
        HeaderInts + (subframes * SubframeInts) + (hasX96 ? X96HeaderInts + (subframes * X96SubframeInts) : 0) + (hasXbr ? subframes * XbrSubframeInts : 0);

    public static int XbrMetaAt(int subframes, bool hasX96, int subframe, int subband) => Stride(subframes, hasX96) + (subframe * XbrSubframeInts) + (subband * XbrMeta);

    public static int XbrSamplesAt(int subframes, bool hasX96, int subframe, int subband) => Stride(subframes, hasX96) + (subframe * XbrSubframeInts) + (Subbands * XbrMeta) + (subband * Samples);

    public static int X96Start(int subframes) => Stride(subframes);

    public static int X96MetaAt(int subframes, int subframe, int subband) => X96Start(subframes) + X96HeaderInts + (subframe * X96SubframeInts) + (subband * X96Meta);

    public static int X96SamplesAt(int subframes, int subframe, int subband) => X96Start(subframes) + X96HeaderInts + (subframe * X96SubframeInts) + (X96Subbands * X96Meta) + (subband * Samples);

    public static int Subframe(int subframe) => HeaderInts + (subframe * SubframeInts);

    public static int MetaAt(int subframe, int subband) => Subframe(subframe) + SubframeHeaderInts + (subband * Meta);

    public static int SamplesAt(int subframe, int subband) => Subframe(subframe) + SubframeHeaderInts + (Subbands * Meta) + (subband * Samples);

    public static int LfeAt(int subframe) => Subframe(subframe) + SubframeHeaderInts + (Subbands * Meta);
}
