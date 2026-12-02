namespace Encspect.Core;

public enum BlockKind
{
    // Microsoft ADPCM (WAVE format tag 0x0002): blocks with a header per channel, the coefficient pairs the format chunk lists, and 4-bit codes.
    MicrosoftAdpcm,

    // IMA ADPCM as WAVE stores it (format tag 0x0011): blocks with a 4-byte header per channel, then 4-bit codes in groups of 8 samples per channel.
    ImaWav,

    // IMA ADPCM as QuickTime and AIFF-C "ima4" store it: packets of 34 bytes (a 2-byte header and 64 4-bit codes) for each channel, one packet per channel after another.
    ImaQuickTime,

    // GSM 6.10 as 33-byte frames of 160 samples (the format AIFF-C "GSM " and raw .gsm files hold).
    Gsm610,

    // GSM 6.10 as WAVE stores it (format tag 0x0031): blocks of 65 bytes that hold two frames of 260 bits one after the other, 320 samples.
    Gsm610Wav49,
}

// How the blocks of an ADPCM or GSM 6.10 data chunk are laid out (WAV, AIFF-C), for the decoders "adpcm" and "gsm610". The parser states it in DecodeSetup.Block when it
// starts a session; a block holds SamplesPerBlock samples of every channel in BlockBytes bytes, and the last block of the data may be shorter.
public sealed record BlockCoding
{
    public const string AdpcmCodecId = "adpcm";

    public const string GsmCodecId = "gsm610";

    // The most pairs of coefficients a Microsoft ADPCM format chunk lists that the decoder takes (the specification has 7).
    public const int MaxCoefficientPairs = 256;

    public required BlockKind Kind { get; init; }

    public required int Channels { get; init; }

    public int SampleRate { get; init; }

    public required int BlockBytes { get; init; }

    public required int SamplesPerBlock { get; init; }

    // Microsoft ADPCM's coefficient pairs (coefficient 1 and coefficient 2, scaled by 256) as the format chunk lists them; empty for the other kinds.
    public IReadOnlyList<(int First, int Second)> Coefficients { get; init; } = [];

    // Set where the file states a coding of this family that the decoders do not take (the extensible format tag, IMA ADPCM of 3 or 5 bits): the decoder refuses the session with
    // this reason (decode.not-possible), where a layout that is only inconsistent starts no session.
    public string? Refusal { get; init; }

    public string CodecId => Kind is BlockKind.Gsm610 or BlockKind.Gsm610Wav49 ? GsmCodecId : AdpcmCodecId;

    // The samples of each channel that the given bytes of data decode to: whole blocks, and for a last block that the data cuts short, what its header and whole groups of codes
    // give (Microsoft ADPCM: two samples from the header and two for each byte of codes; IMA WAV: one from the header and 8 for each group of 4 bytes per channel;
    // IMA QuickTime: 64 for each whole packet of 34 bytes per channel; GSM 6.10: 160 for each whole frame).
    public long SamplesIn(long bytes)
    {
        if (bytes <= 0 || BlockBytes < 1 || Channels < 1)
        {
            return 0;
        }

        long total = bytes / BlockBytes * SamplesPerBlock;
        return total + SamplesInPartial(bytes % BlockBytes);
    }

    private long SamplesInPartial(long bytes)
    {
        long channels = Channels;
        switch (Kind)
        {
            case BlockKind.MicrosoftAdpcm:
                return bytes < 7 * channels ? 0 : 2 + ((bytes - (7 * channels)) * 2 / channels);
            case BlockKind.ImaWav:
                return bytes < 4 * channels ? 0 : 1 + ((bytes - (4 * channels)) / (4 * channels) * 8);
            case BlockKind.ImaQuickTime:
                return bytes / (34 * channels) * 64;
            case BlockKind.Gsm610:
                return bytes / 33 * 160;
            default:
                return bytes >= 33 ? 160 : 0;
        }
    }
}
