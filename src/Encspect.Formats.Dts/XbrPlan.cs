namespace Encspect.Formats.Dts;

// What the walk over XBR's channel sets needs of its frame header (ETSI TS 102 114 6.3.5, 6.3.6): where in the unit the sets' data starts and the component ends (in bytes),
// whether the transient modes of the core are used, each set's size in bytes and the active subbands of each of its channels.
internal sealed record XbrPlan(int DataStart, int End, bool UsesTransientModes, int[] SetSizes, int[][] ActiveSubbands);
