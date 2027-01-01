namespace Encspect.Formats.Dts;

// The channel set header of X96 in a core frame (ETSI TS 102 114 6.2.4.2, Tables 6-1 and 6-4): what the syntax of its subframes depends on. Subbands are those of the 64-band
// filter bank, and the channels are the core's.
internal sealed record X96Header(bool IsHighResolution, int FirstSubband, int[] EndSubband, int[] Joinx, int[] Shuff, int[] Bhuff, int[][] Sel)
{
    public const int Subbands = 64;

    // The highest REVNO a decoder reads (Table 6-2); above it the extension is ignored.
    public const int HighestRevision = 8;
}
