using Encspect.Core;

namespace Encspect.Formats.MpegAudio.PlusV;

// What the parser hands the MP3+V decoder (DecodeSetup.Shared): the stream's scan, whose records settled each frame's decision, and the store its blocks are in. The feeder sets
// Current to the record of the frame it is about to decode, -1 where it has none.
internal sealed class PlusVPlan(PlusVScan scan, ByteStore store)
{
    public PlusVScan Scan => scan;

    public ByteStore Store => store;

    public int Current { get; set; } = -1;
}
