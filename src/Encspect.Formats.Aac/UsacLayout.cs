using Encspect.Core;

namespace Encspect.Formats.Aac;

// The shape of a UsacConfig read to its end (ISO/IEC 23003-3 5.2): the coreSbrFrameLengthIndex,
// its elements in order and its configuration extensions. Config is the UsacConfig node.
internal sealed record UsacLayout(Node Config, int CoreSbrFrameLengthIndex, IReadOnlyList<UsacElementLayout> Elements,
    IReadOnlyList<UsacExtensionLayout> ConfigExtensions)
{
    // The UsacConfig's bits up to and including the stream ID extension, all of it where it has none (ISO/IEC 23003-3 6.1.15.2), as their number and then the bits from a byte's first: what a
    // running decoder compares a new configuration with. Two layouts can be equal and these differ.
    public byte[] ComparedBits { get; init; } = [];

    // All of the UsacConfig's bits, laid out like ComparedBits: the bits after the stream ID extension (loudness data) need not be compared, but a decoder may rebuild where they differ.
    public byte[] AllBits { get; init; } = [];

    // The sampling rate the UsacConfig states.
    public int SampleRate { get; init; }

    // The streamIdentifier of the stream ID configuration extension. It chooses nothing of the setup, so it is no part of the equality below; it is part of ComparedBits, from StreamIdBit on.
    public long? StreamId { get; init; }

    // Where the streamIdentifier's 16 bits start within the compared ones, -1 without one.
    public int StreamIdBit { get; init; } = -1;

    // Whether another UsacConfig (an audio pre-roll element's) states the same frame length, rate, elements and extensions.
    public bool Equals(UsacLayout? other) => other is not null && CoreSbrFrameLengthIndex == other.CoreSbrFrameLengthIndex && SampleRate == other.SampleRate
        && Elements.SequenceEqual(other.Elements) && ConfigExtensions.SequenceEqual(other.ConfigExtensions);

    public override int GetHashCode() => HashCode.Combine(CoreSbrFrameLengthIndex, SampleRate, Elements.Count);
}

// One element of UsacDecoderConfig(): its kind ("SCE", "CPE", "LFE" or "EXT"), for a single
// channel or channel pair element its core settings and, with SBR, its SbrConfig defaults and the
// stereoConfigIndex; for an extension element its UsacExtElementConfig().
internal sealed record UsacElementLayout
{
    public required string Kind { get; init; }

    public bool TimeWarpedMdct { get; init; }

    public bool NoiseFilling { get; init; }

    public bool HarmonicSbr { get; init; }

    public bool InterTes { get; init; }

    public bool Pvc { get; init; }

    public long? StartFrequency { get; init; }

    public long? StopFrequency { get; init; }

    public bool DefaultHeaderExtra2 { get; init; }

    // The SbrConfig's default header (usacSbrConfig): the frequency fields, with the standard's defaults for those it leaves out.
    public SbrHeader? DefaultHeader { get; init; }

    public long StereoConfigIndex { get; init; }

    // The Mps212Config of a pair with stereoConfigIndex above 0.
    public UsacMpsConfig? Mps { get; init; }

    public long ExtensionType { get; init; } = -1;

    public long ConfigLength { get; init; }

    public bool HasDefaultLength { get; init; }

    public long DefaultLength { get; init; }

    public bool Fragmented { get; init; }

    // The uniDrcConfig() of a DRC extension element (type 4), where its configuration holds one.
    public MpegDrcConfig? Drc { get; init; }

    // The channels of the channel element whose DRC configuration libfdk-xhe-aac writes as this element's (FdkEncoder.DrcChannels), 0 where it is another.
    public int FdkDrcChannels { get; init; }

    public int Channels => Kind switch { "CPE" => 2, "SCE" or "LFE" => 1, _ => 0 };
}

// One UsacConfigExtension() entry: its type, its length in bytes and, for loudness info, whether
// it holds one loudnessInfo() with one measurement (LoudnessInfoSet.IsSingleMeasurement) and the set itself.
internal sealed record UsacExtensionLayout(long Type, long Length, bool SingleLoudnessMeasurement)
{
    public LoudnessInfoSet? Loudness { get; init; }
}

// The fields of Mps212Config (ISO/IEC 23003-3 5.2): those the syntax of the frames depends on and those the decoder takes (the downmix gain index, the decorrelator configuration, the
// quantization of the envelope reshaping and pseudo left/right).
internal sealed record UsacMpsConfig(int FrequencyResolution, bool HasHighRateMode, bool HasPhaseCoding, int? OttBandsPhase, int ResidualBands, int TemporalShaping, int FixedGainDownmix, int DecorrelationConfig, int EnvelopeQuantizationMode, bool HasPseudoLr)
{
    // The parameter bands of the frequency resolution index (ixheaacd_freq_res_table; 0 is reserved).
    public int ParameterBands => FrequencyResolution is >= 1 and <= 7 ? new[] { 0, 28, 20, 14, 10, 7, 5, 4 }[FrequencyResolution] : 0;

    // The bands the phase differences are sent in: the configured number or one by the parameter bands (ixheaacd_mps_header_decode), and at least the residual's.
    public int PhaseBands(bool residual)
    {
        int bands = OttBandsPhase ?? ParameterBands switch { 4 or 5 => 2, 7 => 3, 10 => 5, 14 => 7, 20 or 28 => 10, _ => 0 };
        return residual ? Math.Max(ResidualBands, bands) : bands;
    }
}
