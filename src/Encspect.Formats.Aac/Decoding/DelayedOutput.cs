using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// SBR's filter banks and buffers delay the output against the core's, so the start of a block is the output of the block before it (docs/design/damaged-units.md). Where that block was left out,
// the delayed part is left out in the same way: not written after a block that is not written, out of the measurements after one that was left out of them. The reach is the delay in samples at
// the output rate, rounded up (SbrDelayTests pins it), and may be longer than a block.
internal struct DelayedOutput(int reach)
{
    private int _unwritten;
    private int _failed;
    private int _unheaded;

    // The samples at the start of a block that is not to be written, with what is left out of the measurements declared on the context. The block's own reasons are declared by the caller: a
    // block whose unwritten is true is not written at all, and failed and unheaded are the reasons the whole block is left out of the measurements for.
    public int Next(DecodeContext context, long first, int count, bool unwritten, bool failed, bool unheaded)
    {
        if (unwritten)
        {
            _unwritten = reach;
            _failed = Math.Max(0, _failed - count);
            _unheaded = Math.Max(0, _unheaded - count);
            return 0;
        }

        int skip = Math.Min(_unwritten, count);
        if (skip > 0)
        {
            context.Withhold(first, skip, WithholdReason.AfterGap);
        }

        if (!failed && Math.Min(_failed, count) > skip)
        {
            context.WithholdFromMeasurements(first + skip, Math.Min(_failed, count) - skip);
        }

        // A failed checksum comes first, as for the block itself.
        if (!failed && !unheaded && Math.Min(_unheaded, count) > skip)
        {
            context.WithholdFromMeasurements(first + skip, Math.Min(_unheaded, count) - skip, WithholdReason.NoSbrHeader);
        }

        _unwritten = Math.Max(0, _unwritten - count);
        _failed = failed ? reach : Math.Max(0, _failed - count);
        _unheaded = unheaded ? reach : Math.Max(0, _unheaded - count);
        return skip;
    }

    // Moves what is left of each channel of the block to the front of its planar buffer.
    public static void DropStart(float[] planar, int channels, int stride, int count, int skip)
    {
        for (int c = 0; c < channels; c++)
        {
            Array.Copy(planar, (c * stride) + skip, planar, c * stride, count - skip);
        }
    }
}
