using Encspect.Core;

namespace Encspect.Formats.Dts.Decoding.Lossless;

// The decoder of the DTS-HD lossless extension (ETSI TS 102 114 V1.6.1, clause 8; docs/design/dts-xll-decoding.md), for streams that need no core: the parser's walk
// (XllWalker) reads every coded bit and stores the residuals and least significant values in the buffers the session lends (XllLentLayout), and this decoder adds the
// reconstruction: fixed and adaptive prediction, pairwise channel decorrelation, the original channel order and the most and least significant parts. It outputs integers of
// the channel sets' storage width. The format stores no checksum over decoded audio, so it runs only where a front end asks for the samples.
public sealed class XllDecoder : IDecoder
{
    public string Id => XllFeed.CodecId;

    public bool DeclaresChecksums => false;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Setup.Shared is XllShape shape && shape.Channels == context.Setup.Channels
            ? new XllFrameDecoder(context, shape)
            : throw new InvalidDataException("The stream gives no configuration to start the decoder with");
    }
}
