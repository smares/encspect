using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Formats.MpegAudio.Decoding;

// The decoder of MP3 Surround (docs/design/mp3-surround.md, "Synthesis"): the Layer III core of MpegDecoder, its two channels as the downmix, and the six channels the
// elements' levels give it, on the core's own samples, 576 of them later.
public sealed class SurroundDecoder : IDecoder
{
    public string Id => "mp3surround";

    public bool DeclaresChecksums => false;

    // The smallest frame at 48 kHz, 96 bytes at 32 kbit/s, needs about 6,030 units per byte (docs/design/mp3-surround.md, "Cost").
    public long WorkPerInputByte => 8192;

    // Where not 0, the seed of noise at rounding level on the downmix before the synthesis, for the black-box comparison's test of whether a difference comes of the
    // core's precision.
    public int CoreNoiseSeed { get; init; }

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Configuration is not { } configuration || configuration.Length < 4 || context.Setup.Shared is not SurroundPlan plan)
        {
            throw new InvalidDataException("The stream gives no frame header or plan to configure the decoder with");
        }

        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(configuration.Span));
        if (!header.IsValid || header.Layer != 3 || !header.IsMpeg1 || header.SampleRate is not (44100 or 48000))
        {
            throw new InvalidDataException("The stream's first frame header is not an MPEG-1 Layer III one at 44.1 or 48 kHz");
        }

        return new SurroundFrameDecoder(context, header, plan) { CoreNoiseSeed = CoreNoiseSeed };
    }
}
