using System.Buffers.Binary;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Decoding;

// The decoder of MPEG audio, Layers I, II and III (MPEG-1, MPEG-2, MPEG-2.5, free format). The parser's entropy pass reads the scalefactors, Huffman codes and sample
// codes of every frame into the buffers the session lends (Layer3Walker, Layer12Scale); this decoder adds the reconstruction: requantization, stereo processing, the
// antialias butterflies, the inverse transforms and the polyphase synthesis. The code follows minimp3 (CC0 1.0, third_party/minimp3). The stream stores no checksum over
// its audio, so the decoder runs only where a front end asks for the samples (docs/design/lossy-decoders.md).
public sealed class MpegDecoder : IDecoder
{
    public string Id => MpegAudioParser.CodecId;

    public bool DeclaresChecksums => false;

    // Bytes per sample fall with the bitrate over the sample rate, so the cheapest frames are the lowest bitrate at the highest rate of a version: MPEG-2 Layer III at 8 kbps and
    // 24 kHz in stereo needs 4,274 units a byte with the Layer III frame charge, 4,418 with a de-emphasis curve (docs/design/lossy-decoders.md, "Per-byte allowance").
    public long WorkPerInputByte => 6144;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Configuration is not { } configuration || configuration.Length < 4)
        {
            throw new InvalidDataException("The stream gives no frame header to configure the decoder with");
        }

        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(configuration.Span));
        if (!header.IsValid)
        {
            throw new InvalidDataException("The stream's first frame header is not valid");
        }

        // A fifth byte of the configuration says that a free-format stream takes the tables of its real bitrate (MpegAudioParser.ConfigurationOf).
        bool usesRealBitrateTables = configuration.Length > 4 && configuration.Span[4] != 0;
        return new FrameDecoder(context, header, context.Setup.Channels, context.Setup.Shared as MultichannelPlan, usesRealBitrateTables);
    }
}
