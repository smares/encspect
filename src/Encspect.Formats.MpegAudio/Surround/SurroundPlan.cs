using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Surround;

// What the parser hands the MP3 Surround decoder (DecodeSetup.Shared): the stream's scan, whose records settled each frame's decision, and the store its elements are in. The
// feeder sets Current to the record of the frame it is about to decode, -1 where it has none.
internal sealed class SurroundPlan(SurroundScan scan, ByteStore store)
{
    public SurroundScan Scan => scan;

    public ByteStore Store => store;

    public int Current { get; set; } = -1;
}
