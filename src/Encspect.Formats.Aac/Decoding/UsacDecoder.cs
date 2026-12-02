using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The decoder of xHE-AAC (USAC, ISO/IEC 23003-3) as far as its frequency domain core goes (docs/design/usac.md, pull request 2): the parser's walk reads every access unit's arithmetic-coded
// spectra, scalefactors, noise filling levels, stereo tools and TNS into the record the session lends (BlockRecord, UsacFrameDecoder), and this adds the reconstruction. The
// structure follows libxaac (github.com/ittiam-systems/libxaac at 2fbadd5, Apache 2.0, Copyright (C) The Android Open Source Project; THIRD-PARTY-NOTICES.md): the order of the tools, the noise
// generator, complex prediction's MDST estimate and the window transitions. Streams with eSBR, MPEG Surround 2-1-2, time-warped MDCT or the linear prediction domain core are refused.
public sealed class UsacDecoder : IDecoder
{
    public string Id => DecodeFeed.UsacCodecId;

    public bool DeclaresChecksums => false;

    // The cheapest legitimate case the frequency domain core decodes: see docs/design/usac.md, "As built".
    public long WorkPerInputByte => 32768;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Shared is not DecodeConfig config)
        {
            throw new InvalidDataException("The parser gave no configuration to decode xHE-AAC with");
        }

        if (config.Refusal is { } refusal)
        {
            throw new InvalidDataException(refusal);
        }

        if (config.Usac is not { } usac)
        {
            throw new InvalidDataException("The configuration of the xHE-AAC stream is not one its access units can be decoded with");
        }

        return new UsacFrameDecoder(context, config, usac);
    }
}
