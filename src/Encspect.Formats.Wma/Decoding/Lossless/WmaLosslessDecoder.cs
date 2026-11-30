using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding.Lossless;

// The decoder of Windows Media Audio Lossless: the parser's walk (LosslessFrameReader) reads every frame's syntax and residuals into the buffers the session lends, and this decoder adds
// the reconstruction that docs/design/wma-lossless-decoding.md describes (written without code from FFmpeg's decoder, whose own sources this one never saw): the cascaded and multichannel
// LMS filters, mid/side, the AC filter, the quantization step and the zero low bits. It is integer only, so its output is exact, and it lives outside the determinism rules of the lossy
// decoders. The stream stores no checksum over its audio, so the decoder runs only where a front end asks for the samples; the samples are the source's, as the supplement checks.
public sealed class WmaLosslessDecoder : IDecoder
{
    public string Id => LosslessDecodeFeed.CodecId;

    public bool DeclaresChecksums => false;

    // The declared allowance (docs/design/wma-lossless-decoding.md, "Cost per sample"): quiet coded frames of Windows Media Encoder 9 need about 1,600 units a byte; digital silence is the floor's.
    public long WorkPerInputByte => 4096;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Shared is not LosslessParameters parameters)
        {
            throw new InvalidDataException("The parser gave no parameters to decode Windows Media Audio Lossless with");
        }

        if (parameters.Unsupported is { } reason)
        {
            throw new InvalidDataException(reason);
        }

        return new LosslessFrameDecoder(context, parameters);
    }
}
