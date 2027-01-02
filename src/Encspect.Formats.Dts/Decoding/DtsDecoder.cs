using Encspect.Core;

namespace Encspect.Formats.Dts.Decoding;

// The decoder of the DTS core (ETSI TS 102 114 V1.6.1, docs/design/lossy-decoders.md; the high-frequency vectors' table D.10 is format data, docs/development.md): the entropy pass of the parser (SubframeWalker) reads every
// subframe's side information and quantization indexes into the buffers the session lends, and this decoder adds the reconstruction: inverse quantization, subband prediction, joint
// intensity coding, sum/difference decoding of the front and surround pairs, the 32-band synthesis filter bank the header selects (64 bands for a stream with X96 in the core frame) and the interpolation of the LFE channel. It outputs
// the core's channels at the core's sampling frequency (twice that with X96) in single precision floats, full scale 1.0, and of the extensions XCh's center surround, taken out of the surround pair, XXCH's channels, their downmix taken out of the core's, XBR's residuals and X96's upper subbands. The stream stores no checksum over its audio, so it runs only where a
// front end asks for the samples.
public sealed class DtsDecoder : IDecoder
{
    public string Id => DecodeFeed.CodecId;

    public bool DeclaresChecksums => false;

    // A 5.1 frame costs (22 + 112) x 5 + (22 + 8) + 5 x 5 = 725 units a sample. The smallest frame the syntax allows at 512 samples (NBLKS 15, FSIZE 95: 96 bytes) is about 371,000
    // units, 3,900 a byte, and a 5.1 stream at 48 kHz and the lowest rate, 32 kbps (RATE 0, Table 5-7), needs about 34.8 million units a second against 4,000 bytes: 8,700 a byte.
    // XCh's channel more fits in that (a frame that holds it is over 96 bytes, at most about 4,600 units a byte). X96 doubles the samples and replaces the 32-band bank with the
    // 64-band one: a 5.1 stream at 32 kbps with it needs about 21,900 units a byte, and 24,576 is the next step that covers it. A frame of more samples in fewer bytes (valid
    // syntax, no encoder writes one) can exceed it and stops with decode.limit.
    public long WorkPerInputByte => 24576;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Shared is not DecodeShared shared || shared.Positions.Count != context.Setup.Channels || context.Setup.Channels is < 1 or > 8)
        {
            throw new InvalidDataException("The stream gives no configuration to start the decoder with");
        }

        // The arrangements 10 to 15 and the user defined ones are valid streams whose channel pairs the decoder does not know (docs/formats/dts.md): reported once, not for every frame.
        if (shared.Amode > 9)
        {
            throw new InvalidDataException($"The channel arrangement {shared.Amode} is not decoded");
        }

        return new FrameDecoder(context, shared);
    }
}
