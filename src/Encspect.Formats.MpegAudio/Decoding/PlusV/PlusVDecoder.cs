using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.MpegAudio.PlusV;

namespace Encspect.Formats.MpegAudio.Decoding;

// The decoder of MP3+V (docs/design/mp3v.md, "Decoder"): the Layer III core of MpegDecoder with the sines and noise bands of the PlusV blocks added as the upper half of the
// spectrum, at twice the core's rate for a half-rate stream (an MPEG-2 core) and at the core's rate for a full-rate one (MPEG-1).
public sealed class PlusVDecoder : IDecoder
{
    // For the cross-check with the reference program, which records its noise: replaces the decoder's own noise bands. The source gets the stream position (in samples at half
    // the output rate) of the first value and fills one buffer per band, each with the band's noise at the level of a sine of amplitude one quarter.
    internal Action<long, double[][]>? NoiseSource { get; init; }

    // For the tests that compare a damaged stream's decode with the undamaged one's: every block starts the sines at phase 0, since no later frame tells what phase the program
    // would have after a loss.
    internal bool ForComparison { get; init; }

    public string Id => "mp3v";

    public bool DeclaresChecksums => false;

    // The smallest frame (24 bytes at 8 kbit/s and a 24 kHz core) with seven noise bands and four sines in stereo needs 16,944 units per byte (docs/design/mp3v.md, "Determinism, work and memory").
    public long WorkPerInputByte => 20480;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Configuration is not { } configuration || configuration.Length < 4 || context.Setup.Shared is not PlusVPlan plan)
        {
            throw new InvalidDataException("The stream gives no frame header or plan to configure the decoder with");
        }

        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(configuration.Span));
        if (!header.IsValid || header.Layer != 3 || header.VersionBits == 0)
        {
            throw new InvalidDataException("The stream's first frame header is not an MPEG-1 or MPEG-2 Layer III one");
        }

        return new PlusVFrameDecoder(context, header, Math.Clamp(context.Setup.Channels, 1, 2), plan, NoiseSource) { ForComparison = ForComparison };
    }
}
