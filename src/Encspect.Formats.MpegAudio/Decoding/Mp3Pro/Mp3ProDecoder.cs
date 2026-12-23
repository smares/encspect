using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;

namespace Encspect.Formats.MpegAudio.Decoding;

// The decoder of mp3PRO (docs/design/mp3pro.md, "Parser and decoder"): the MPEG-2 Layer III core of MpegDecoder, whose output feeds the band replication of the stream's elements
// that the parser's scan decided, at twice the core's rate.
public sealed class Mp3ProDecoder : IDecoder
{
    // For tests that compare a damaged stream's samples with the undamaged one's, which leave out of both what a gap changes by design: the noise floor, whose phase differs for good,
    // the smoothing of the chirp factors and the last frame's prediction, which crosses the leading border; both carry
    // what a gap left a frame or two past its span, far below the damage (docs/design/mp3pro.md, "What is withheld").
    internal bool ForComparison { get; init; }

    public string Id => "mp3pro";

    public bool DeclaresChecksums => false;

    // The allowance is derived in docs/design/mp3pro.md, "Per-byte allowance": the densest encodes of Encspect's test files must fit.
    public long WorkPerInputByte => 16384;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Configuration is not { } configuration || configuration.Length < 4 || context.Setup.Shared is not Mp3ProPlan plan)
        {
            throw new InvalidDataException("The stream gives no frame header or plan to configure the decoder with");
        }

        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(configuration.Span));
        if (!header.IsValid || header.Layer != 3 || header.IsMpeg1)
        {
            throw new InvalidDataException("The stream's first frame header is not an MPEG-2 Layer III one");
        }

        return new Mp3ProFrameDecoder(context, header, Math.Clamp(context.Setup.Channels, 1, 2), plan, ForComparison);
    }
}
