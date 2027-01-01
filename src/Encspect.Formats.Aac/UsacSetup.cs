namespace Encspect.Formats.Aac;

// What reading a USAC stream's access units needs from its UsacConfig (ISO/IEC 23003-3 5.2): the core frame length, the SBR ratio, the elements in order and the band tables of the
// core's rate. Shared by every reader of the stream, so it is never changed.
internal sealed class UsacSetup
{
    // The channel streams a unit may hold (every element's core channels); a configuration with more is not read.
    public const int MaxChannelStreams = 64;

    public UsacSetup(AacConfig config, UsacLayout layout)
    {
        CoreFrameLength = config.CoreFrameLength;
        SbrRatioIndex = config.UsacSbrRatio ?? 0;
        OutputFrameLength = config.UsacOutputFrameLength ?? CoreFrameLength;
        Layout = layout;
        Elements = layout.Elements;
        ConfigExtensions = layout.ConfigExtensions;
        int outputRate = config.UsacSampleRate ?? config.CoreSampleRate;
        SbrSampleRate = outputRate;
        CoreSampleRate = SbrRatioIndex switch
        {
            1 => outputRate / 4,
            2 => (int)((long)outputRate * 3 / 8),
            3 => outputRate / 2,
            _ => outputRate,
        };

        // A core frame of 768 lines is read with the tables of the rate 4/3 above the core's (libxaac, ixheaacd_decode_create).
        // With the SBR ratio 8:3 that is half the output rate, taken from it: through CoreSampleRate, already rounded down, a rate just at a boundary would take the row below.
        int tableRate = CoreFrameLength != 768 ? CoreSampleRate
            : SbrRatioIndex == 2 ? outputRate / 2
            : (int)((long)CoreSampleRate * 4 / 3);
        RateIndex = 0;
        while (RateIndex < UsacTableData.SamplingBoundaries.Length && UsacTableData.SamplingBoundaries[RateIndex] > tableRate)
        {
            RateIndex++;
        }

        LongOffsets = CoreFrameLength == 768 ? UsacTableData.Long768[RateIndex] : BandTables.Long[RateIndex];
        ShortOffsets = CoreFrameLength == 768 ? UsacTableData.Short96[RateIndex] : BandTables.Short[RateIndex];
        LongBands = LongOffsets.Length - 1;
        ShortBands = ShortOffsets.Length - 1;
        foreach (UsacElementLayout element in Elements)
        {
            ChannelStreams += element.Kind switch { "CPE" => element.StereoConfigIndex == 1 ? 1 : 2, "SCE" or "LFE" => 1, _ => 0 };
        }
    }

    public UsacLayout Layout { get; }

    public int CoreFrameLength { get; }

    public int OutputFrameLength { get; }

    // The sbrRatioIndex of the standard: 0 none, 1 for 4:1, 2 for 8:3, 3 for 2:1.
    public int SbrRatioIndex { get; }

    public int CoreSampleRate { get; }

    // The rate SBR's tables are built for: the output rate of the UsacConfig.
    public int SbrSampleRate { get; }

    public int RateIndex { get; }

    public ushort[] LongOffsets { get; }

    public ushort[] ShortOffsets { get; }

    public int LongBands { get; }

    public int ShortBands { get; }

    public IReadOnlyList<UsacElementLayout> Elements { get; }

    public IReadOnlyList<UsacExtensionLayout> ConfigExtensions { get; }

    // The core channels the elements give.
    public int ChannelStreams { get; }

    // The lines of a short window and of the LPD core's frames (a quarter of the core frame).
    public int ShortLength => CoreFrameLength / 8;

    public static bool CanRead(AacConfig config) => config is { IsUsac: true, UsacLayout: { } layout, CoreFrameLength: 768 or 1024 } && config.CoreSampleRate > 0 && config.UsacSbrRatio is not null
        && layout.Elements.Count > 0 && layout.Elements.Sum(e => e.Kind switch { "CPE" => 2, "SCE" or "LFE" => 1, _ => 0 }) <= MaxChannelStreams;
}
