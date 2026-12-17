using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Pro;

// What the parser hands the mp3PRO decoder (DecodeSetup.Shared): the stream's scan, whose records settled each frame's decision, and the store its element bytes are in. The feeder
// sets Current to the record of the frame it is about to decode.
internal sealed class Mp3ProPlan(Mp3ProScan scan, ByteStore store)
{
    public Mp3ProScan Scan => scan;

    public ByteStore Store => store;

    public int Current { get; set; } = -1;
}
