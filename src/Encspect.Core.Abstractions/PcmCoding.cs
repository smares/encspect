namespace Encspect.Core;

public enum PcmEncoding
{
    SignedInteger,

    // 8-bit WAV and AIFF-C "raw ": the decoder subtracts 128.
    UnsignedInteger,

    Float,

    // G.711, expanded to 16-bit integers.
    ALaw,

    MuLaw,
}

// How the samples of a data chunk are laid out, in terms neutral to the container (WAV's WAVEFORMATEX cannot say big-endian and AIFF's Common Chunk is no
// WAVEFORMATEX). The parser of WAV, Wave64, AIFF or AIFF-C states it in DecodeSetup.Pcm when it starts a session with the decoder "pcm"
// (docs/design/spectral-analysis.md, "WAV, Wave64 and AIFF: a PCM decoder"); every sample frame holds Channels samples one after another.
public sealed record PcmCoding
{
    // The codec ID of the decoder, which parsers of different projects start sessions with.
    public const string CodecId = "pcm";

    // The most channels a container may state for samples read as PCM: what WAV's 16-bit channel field holds. A route refuses more (a sample frame of them could not be
    // held in a slice), as MP4's and Matroska's fields could state up to 2^31 - 1.
    public const int MaxChannels = 65535;

    public required PcmEncoding Encoding { get; init; }

    public required bool IsBigEndian { get; init; }

    // Bits one sample takes in the data, a whole number of bytes: 8, 16, 24, 32 or 64 for integers (the output holds at most 32 bits, so a 64-bit sample is output as its top 32 bits), 32 or 64 for floats, 8 for A-law and mu-law. Other widths are
    // stated as they are and the decoder refuses them (decode.not-possible).
    public required int ContainerBits { get; init; }

    // The widest integer sample the container's specification allows, which the decoder refuses to go past: 64 bits for WAVE, 32 for AIFF.
    public int MaxIntegerBits { get; init; } = 64;

    // The sample rate the container states, or 0 where it states none. A rate over int.MaxValue is stated as int.MaxValue.
    public int SampleRate { get; init; }

    // The speakers of the channels where the container states them.
    public IReadOnlyList<Speaker>? ChannelLayout { get; init; }

    // The width of a sample of the decoder's output, which DecodeSetup.BitsPerSample states: the container's, except that A-law and mu-law are expanded to 16 bits and integers of 64 bits are cut to their top 32.
    public int OutputBits => Encoding is PcmEncoding.ALaw or PcmEncoding.MuLaw ? 16 : Encoding is PcmEncoding.SignedInteger or PcmEncoding.UnsignedInteger ? Math.Min(ContainerBits, 32) : ContainerBits;

    // Bytes of one sample frame in the data.
    public long FrameBytes(int channels) => (long)(ContainerBits / 8) * channels;
}
