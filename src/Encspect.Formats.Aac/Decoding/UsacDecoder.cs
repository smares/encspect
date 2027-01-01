using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The decoder of Extended HE-AAC (USAC, ISO/IEC 23003-3) (docs/design/usac.md): the parser's walk reads every access unit's arithmetic-coded
// spectra, scalefactors, noise filling levels, stereo tools and TNS into the record the session lends (BlockRecord, UsacFrameDecoder), and this adds the reconstruction. The
// structure follows libxaac (github.com/ittiam-systems/libxaac at 2fbadd5, Apache 2.0, Copyright (C) The Android Open Source Project; THIRD-PARTY-NOTICES.md): the order of the tools, the noise
// generator, complex prediction's MDST estimate and the window transitions. Streams with time-warped MDCT, or MPEG Surround 2-1-2 with stereoConfigIndex 3 and harmonic SBR, are refused.
public sealed class UsacDecoder : IDecoder
{
    // For the tests that compare a damaged stream's decode with the undamaged one: noise filling and SBR's noise floor and sinusoids, whose state a gap restarts, are left out of the output.
    internal bool ForComparison { get; init; }

    // For the same tests where they count what differs: the lines the frequency domain core's noise filling fills keep their level and take no random sign (TCX's keep theirs). A unit after a gap draws its pre-roll's noise first,
    // which the undamaged decode does not, so setting the generators alike at each unit's start cannot align the two.
    internal bool FillsWithoutSigns { get; init; }

    public string Id => DecodeFeed.UsacCodecId;

    public bool DeclaresChecksums => false;

    // Stereo with MPEG Surround 2-1-2 and eSBR at Extended HE-AAC's lowest rates, twice over: decision 5 of docs/design/usac.md, "Per-byte allowance". Silence is covered by the floor.
    public long WorkPerInputByte => 262144;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Shared is not DecodeConfig config)
        {
            throw new InvalidDataException("The parser gave no configuration to decode Extended HE-AAC with");
        }

        if (config.Refusal is { } refusal)
        {
            throw new InvalidDataException(refusal);
        }

        if (config.Usac is not { } usac)
        {
            throw new InvalidDataException("The configuration of the Extended HE-AAC stream is not one its access units can be decoded with");
        }

        return new UsacFrameDecoder(context, config, usac) { ForComparison = ForComparison, FillsWithoutSigns = FillsWithoutSigns };
    }
}
