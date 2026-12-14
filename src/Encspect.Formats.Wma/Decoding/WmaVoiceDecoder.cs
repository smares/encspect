using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding;

// The decoder of Windows Media Audio Voice: the parser's walk (VoiceStream) reads every superframe's fields into the buffers the session lends, and this decoder adds the
// reconstruction that docs/design/wma-voice-decoding.md describes (written without code from FFmpeg's decoder, whose own sources this one never saw): the LSPs, the excitation of
// every frame type, the synthesis filter and the postfilter with its denoise filter. It computes in single precision, with DetMath for every function, so its output is the same
// on every platform. The stream stores no checksum over its audio, so the decoder runs only where a front end asks for the samples. FFmpeg 6.1.1's output is the rule where the
// description is silent; Microsoft's decoder differs from it by 15 to 23 dB, and docs/formats/asf-wma.md records the difference.
public sealed class WmaVoiceDecoder : IDecoder
{
    public string Id => VoiceDecodeFeed.CodecId;

    public bool DeclaresChecksums => false;

    // The declared allowance (docs/design/wma-voice-decoding.md, "Work"): an 8 kHz superframe is charged up to 282,840 units (280,440 without the DC filter, as in the fixtures), so 16,384 a byte holds superframes down to 17.3 bytes at 8 kHz (2.3 kbit/s); at 16 kHz the limit is 17.8 bytes.
    public long WorkPerInputByte => 16384;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Shared is not VoiceParameters parameters)
        {
            throw new InvalidDataException("The parser gave no parameters to decode Windows Media Audio Voice with");
        }

        if (!parameters.IsUsable)
        {
            throw new InvalidDataException(parameters.Issues.Count > 0 ? parameters.Issues[0].Message : "the configuration is not usable");
        }

        return new VoiceFrameDecoder(context, parameters);
    }
}
