using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;

namespace Encspect.Formats.MpegAudio.Decoding;

// The decoder of mp3PRO (docs/design/mp3pro.md, "Parser and decoder"): the MPEG-2 Layer III core of MpegDecoder, whose output feeds the band replication of the stream's elements
// that the parser's scan decided, at twice the core's rate.
public sealed class Mp3ProDecoder : IDecoder
{
    public string Id => "mp3pro";

    public bool DeclaresChecksums => false;

    // The cheapest frames are 8 kbps at 24 kHz in stereo; the band replication adds about 400 units per output sample, so the per-byte allowance is that of the core's times four.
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

        return new Mp3ProFrameDecoder(context, header, Math.Clamp(context.Setup.Channels, 1, 2), plan);
    }
}
