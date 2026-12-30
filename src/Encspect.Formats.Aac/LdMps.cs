using Encspect.Core;
namespace Encspect.Formats.Aac;

// The configuration of low-delay MPEG Surround 2-1-2 in ER AAC ELD (LDSpatialSpecificConfig, ISO/IEC 14496-3 Table 4.201 for where it sits; the fields are ISO/IEC 23003-2 Table B.1's and
// 14496-26 7.26.1.2.1 names them), read as libxaac's ixheaacd_ld_spatial_specific_config does (decoder/ixheaacd_ld_mps_config.c, Apache License 2.0). Only the 2-1-2 tree is read in full.
// SamplingFrequency is 0 where the index is reserved; FrequencyResolution, the tree and the rest are as coded.
internal sealed record LdMpsConfig(int SamplingFrequency, int TimeSlots, int FrequencyResolution, int TreeConfig, int QuantMode, bool HasArbitraryDownmix, int FixedGainDownmix, int TemporalShaping,
    int DecorrelationConfig, int EnvelopeQuantizationMode, bool IsCut)
{
    public const int Tree212 = 7;

    // The parameter bands of bsFreqRes 1 to 7 (ISO/IEC 23003-2 Table B.9, libxaac's ixheaacd_freq_res_table): not those of USAC.
    private static readonly int[] Bands = [0, 23, 15, 12, 9, 7, 5, 4];

    public static int ParameterBandsOf(int resolution) => resolution is >= 1 and <= 7 ? Bands[resolution] : 0;

    public int ParameterBands => ParameterBandsOf(FrequencyResolution);

    // The bands of the filter bank the upmix works in, from the output rate (libxaac ixheaacd_mps_header_decode): 32 below 27,713 Hz, 64 below 55,426 Hz, else 128.
    public int FilterBankBands => SamplingFrequency < 27713 ? 32 : SamplingFrequency < 55426 ? 64 : 128;

    // Whether the frames can be read: the syntax depends on the tree, the bands and the temporal shaping.
    public bool CanReadFrames => !IsCut && TreeConfig == Tree212 && ParameterBands > 0 && TemporalShaping != 3;

    // The LDSpatialSpecificConfig of an LDSacDataFrame's header (ISO/IEC 23003-2 Table B.1), without nodes; other trees than 2-1-2 have further fields, which are not read.
    public static LdMpsConfig Read(ref AacBits bits)
    {
        int index = (int)bits.Read(4);
        int rate = index == 15 ? (int)bits.Read(24) : AacTables.SampleRate(index) ?? 0;
        int slots = (int)bits.Read(5) + 1;
        int resolution = (int)bits.Read(3);
        int tree = (int)bits.Read(4);
        if (tree != Tree212)
        {
            return new LdMpsConfig(rate, slots, resolution, tree, 0, false, 0, 0, 0, 0, IsCut: false);
        }

        int quant = (int)bits.Read(2);
        bool arbitrary = bits.ReadBit();
        int gain = (int)bits.Read(3);
        int shaping = (int)bits.Read(2);
        int decorrelation = (int)bits.Read(2);
        int envelope = shaping == 2 ? (int)bits.Read(1) : 0;
        return new LdMpsConfig(rate, slots, resolution, tree, quant, arbitrary, gain, shaping, decorrelation, envelope, IsCut: false);
    }

    // Why the upmix is not applied to a stream, or null where it is. coreChannels and outputSamples are the core's channel count and a unit's samples per channel after any SBR.
    public string? NotApplied(int coreChannels, int outputSamples, bool isSbrAtCoreRate, bool isSbrDualRate) =>
        TreeConfig != Tree212 && TreeConfig < Tree212 ? $"the tree configuration {TreeConfig}, of more than two output channels"
        : Invalid(coreChannels) is { } invalid ? invalid
        : QuantMode != 0 ? $"bsQuantMode {QuantMode}, the energy dependent quantization"
        : HasArbitraryDownmix ? "arbitrary downmix data"
        : TemporalShaping == 2 ? "guided envelope shaping, for which ISO/IEC 23003-2 does not say which bands it works on"
        : FrameLengthProblem(outputSamples, isSbrAtCoreRate, isSbrDualRate);

    // Why the configuration holds a value the syntax reserves or has no room for, or null. coreChannels is the configuration's channelConfiguration.
    public string? Invalid(int coreChannels) =>
        IsCut ? "a length that cuts its fields short"
        : SamplingFrequency == 0 ? "no sampling frequency (a reserved index, or an explicit rate of 0)"
        : FrequencyResolution == 0 ? "bsFreqRes 0, which is reserved"
        : TreeConfig > Tree212 ? $"bsTreeConfig {TreeConfig}, which is reserved"
        : TreeConfig != Tree212 ? null
        : QuantMode == 3 ? "bsQuantMode 3, which is reserved"
        : TemporalShaping == 3 ? "bsTempShapeConfig 3, which is reserved"
        : DecorrelationConfig == 3 ? "bsDecorrConfig 3, which is reserved"
        : coreChannels != 1 ? "the 2-1-2 tree over a core that is not mono"
        : null;

    // Why the filter bank cannot work with a unit of outputSamples samples per channel, or null. SBR at the core's rate with 64 bands has no stream that shows how it would feed it, and neither
    // has dual-rate SBR with 32 bands: SBR's synthesis has 64, which ISO/IEC 23003-2 Annex B does not say how to divide.
    public string? FrameLengthProblem(int outputSamples, bool isSbrAtCoreRate, bool isSbrDualRate)
    {
        if (TreeConfig != Tree212 || IsCut || SamplingFrequency == 0)
        {
            return null;
        }

        int bands = FilterBankBands;
        return bands == 128 ? "more than 64 filter bank bands"
            : TimeSlots * bands != outputSamples ? $"{TimeSlots} time slots of {Counts.Number(bands)} bands, {Counts.Number(TimeSlots * bands)} samples, where an access unit has {Counts.Number(outputSamples)}"
            : isSbrAtCoreRate && bands == 64 ? "SBR at the core's rate with 64 filter bank bands"
            : isSbrDualRate && bands == 32 ? "dual-rate SBR with 32 filter bank bands"
            : null;
    }
}
