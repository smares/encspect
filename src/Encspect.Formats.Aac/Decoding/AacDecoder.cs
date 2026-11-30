using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The decoder of AAC LC, Main and LTP (ISO/IEC 14496-3, subpart 4) at the core's rate: the parser's entropy pass (BlockReader) reads every raw data block's elements into the buffers the
// session lends, and this decoder adds the reconstruction: inverse quantization with the scalefactors, mid/side and intensity stereo, noise substitution, temporal noise
// shaping, and the filter bank (inverse MDCT, windows, overlap-add). The reconstruction follows libxaac (github.com/ittiam-systems/libxaac at 2fbadd5, Apache 2.0, Copyright
// (C) The Android Open Source Project; the notice is in THIRD-PARTY-NOTICES.md) where the specification leaves details to the decoder: the order of the tools, noise
// substitution's generator and its correlation with mid/side stereo, and the TNS filter ranges. It computes in single precision, where libxaac computes in fixed point.
// The stream stores no checksum over its audio, so the decoder runs only where a front end asks for the samples. HE-AAC (SBR) is decoded on top of the
// core (SbrElement) and HE-AAC v2 (parametric stereo) on top of that (PsDecoder); downsampled SBR, AAC SSR, ER AAC SSR and the other ER types and USAC are not (docs/formats/aac.md).
public sealed class AacDecoder : IDecoder
{
    public string Id => DecodeFeed.CodecId;

    public bool DeclaresChecksums => false;

    // HE-AAC v2 at the lowest rate fdkaac writes is the cheapest legitimate case: 12 kbps for 48 kHz of stereo output, about 1,502 bytes a second for 96,000 samples
    // that cost the SBR stage's 400 units and the floor of 22 each, about 27,000 units a byte; silence of AAC LC (6 bytes for 1,024 samples of stereo) needs about 8,200
    // (docs/design/lossy-decoders.md, "Per-byte allowance").
    public long WorkPerInputByte => 32768;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Shared is not DecodeConfig config)
        {
            throw new InvalidDataException("The parser gave no configuration to decode AAC with");
        }

        if (config.Refusal is { } refusal)
        {
            throw new InvalidDataException(refusal);
        }

        bool isLowDelay = config.ObjectType is 23 or 39 && config.FrameLength is 512 or 480;
        bool is960 = config.ObjectType is 2 or 4 or 17 or 19 && config.FrameLength == 960;
        if (config.ObjectType is not (1 or 2 or 4 or 17 or 19 or 23 or 39) || (config.FrameLength != 1024 && !isLowDelay && !is960) || (config.ObjectType is not (23 or 39) && config.FrameLength is not (1024 or 960)))
        {
            throw new InvalidDataException("Only AAC Main with frames of 1,024 samples, LC and LTP with 1,024 or 960, and the error resilient types are decoded");
        }

        if (config.ObjectType is 17 or 19 or 23 && config.IsSbrSignaled)
        {
            throw new InvalidDataException("SBR over ER AAC is not decoded");
        }

        if (config.IsDownsampled && config.ObjectType != 39)
        {
            throw new InvalidDataException("Downsampled SBR (the extension rate equals the core's) is not decoded");
        }

        if (config.SampleRate <= 0)
        {
            throw new InvalidDataException("The sample rate is not known");
        }

        return new FrameDecoder(context, config);
    }
}
