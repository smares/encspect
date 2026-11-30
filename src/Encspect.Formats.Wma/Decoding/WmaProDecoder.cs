using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding;

// The decoder of Windows Media Audio Professional: the parser's walk (ProFrameReader) reads every frame's syntax into the buffers the session lends, and this decoder adds the
// reconstruction that docs/design/wma-pro-decoding.md describes (written without code from FFmpeg's decoder, whose own sources this one never saw): the channel transforms, the
// scale factors and the dequantization, the inverse transform and the windows and overlap of subframes of different sizes. It computes in single precision, with DetMath for every
// table, so its output is the same on every platform. The stream stores no checksum over its audio, so the decoder runs only where a front end asks for the samples. Microsoft's
// decoder is the reference for the output (the samples are those of its output rule), and docs/formats/asf-wma.md lists where this one follows FFmpeg's choice because no file
// settles Microsoft's.
public sealed class WmaProDecoder : IDecoder
{
    public string Id => ProDecodeFeed.CodecId;

    public bool DeclaresChecksums => false;

    // The declared allowance (docs/design/wma-pro-decoding.md, "Cost per sample"): the files at quality 10 come within 10% of 2,048 units a byte over the whole file.
    public long WorkPerInputByte => 4096;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Shared is not ProParameters parameters)
        {
            throw new InvalidDataException("The parser gave no parameters to decode Windows Media Audio Professional with");
        }

        if (parameters.Unsupported is { } reason)
        {
            throw new InvalidDataException(reason);
        }

        return new ProFrameDecoder(context, parameters);
    }
}
