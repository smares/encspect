namespace Encspect.Formats.Aac;

// What reading a stream's raw data blocks needs from its configuration: the object type, the
// scalefactor band tables of its sample rate and frame length, the channel elements its channel
// configuration defines, and the rate SBR runs at. Shared by every reader of the stream's blocks,
// so it is never changed.
internal sealed class StreamSetup
{
    private readonly AacConfig _config;

    // The configuration signals SBR (explicitly, not by the blocks' payloads).
    public bool IsSbrSignaled { get; }

    public StreamSetup(AacConfig config)
    {
        _config = config;
        ObjectType = config.ObjectType;
        SampleRate = config.CoreSampleRate;
        int index = SampleRateIndex(config.CoreSampleRate);
        bool is960 = config.CoreFrameLength == 960;
        FrameLength = config.CoreFrameLength;
        LongOffsets = config.CoreFrameLength switch
        {
            512 => BandTables.Long512[index],
            480 => BandTables.Long480[index],
            960 => BandTables.Long960[index],
            _ => BandTables.Long[index],
        };
        ShortOffsets = is960 ? BandTables.Short120[index] : BandTables.Short[index];
        LongBands = LongOffsets.Length - 1;
        ShortBands = is960 ? BandTables.NumShort120[index] : BandTables.NumShort[index];
        LongLines = config.CoreFrameLength;
        IsEr = AacTables.IsErrorResilient(config.ObjectType);
        HasSectionResilience = config.HasSectionResilience;
        HasScalefactorResilience = config.HasScalefactorResilience;
        HasSpectralResilience = config.HasSpectralResilience;
        ErElements = IsEr ? ErElementOrder(config.ChannelConfiguration, config.ObjectType) : [];
        PredictionBands = BandTables.PredictionMax[index];
        ChannelConfiguration = config.ChannelConfiguration;
        Program = config.Elements is { } elements && config.Layout is { } layout ? new PceChannels(layout, elements) : null;
        // SBR's frequency tables are derived at twice the core rate whatever extension rate the
        // configuration states (ISO/IEC 14496-3 4.6.18, SBR's sampling rate); the stated
        // rate only sets the output rate.
        HasLowDelaySbr = config.ObjectType == 39 && config.HasLowDelaySbr;
        LowDelaySbrHeaders = config.LowDelaySbrHeaders;
        HasLowDelaySbrCrc = config.HasLowDelaySbrCrc;
        LowDelaySbrTimeSlots = HasLowDelaySbr ? config.CoreFrameLength / 32 : 0;
        LdMps = config.ObjectType == 39 ? config.LdMps : null;
        HasReadableLdMps = LdMps is { CanReadFrames: true } && config.ChannelConfiguration == 1;
        SbrSampleRate = 2 * config.CoreSampleRate;
        IsSbrSignaled = config.Sbr == true;
        if (config.IsUsac && UsacSetup.CanRead(config))
        {
            Usac = new UsacSetup(config, config.UsacLayout!);
            SampleRate = Usac.CoreSampleRate;
            LongOffsets = Usac.LongOffsets;
            ShortOffsets = Usac.ShortOffsets;
            LongBands = Usac.LongBands;
            ShortBands = Usac.ShortBands;
            LongLines = Usac.CoreFrameLength;
            SbrSampleRate = Usac.CoreSampleRate * 2;
        }

        (ExpectedSce, ExpectedCpe, ExpectedLfe) = config.ChannelConfiguration switch
        {
            1 => (1, 0, 0),
            2 => (0, 1, 0),
            3 => (1, 1, 0),
            4 => (2, 1, 0),
            5 => (1, 2, 0),
            6 => (1, 2, 1),
            7 or 12 or 14 => (1, 3, 1),
            11 => (2, 2, 1),
            _ => (-1, -1, -1),
        };
    }

    // Raw data blocks of these object types are read element by element: AAC Main, LC, SSR and LTP
    // (ISO/IEC 14496-3 4.4.2.1). The scalable and TwinVQ types code their frames otherwise.
    // The error resilient types ER AAC LC, LTP and LD are read where epConfig is 0 (the instances of the error sensitivity categories follow one another in one access unit, 4.5.2.4) and the
    // channel configuration names the elements of er_raw_data_block (Table 4.21); the other epConfigs and the other ER types wait (docs/design/aac-main-ltp-er.md, "What waits").
    public static bool CanRead(AacConfig config) => UsacSetup.CanRead(config) || config.CoreSampleRate > 0 && (config.ObjectType is 1 or 2 or 3 or 4
        || (config.ObjectType is 17 or 19 or 23 or 39 && config.EpConfig == 0 && ErElementOrder(config.ChannelConfiguration, config.ObjectType).Length > 0));

    // The elements of er_raw_data_block (ISO/IEC 14496-3 Table 4.21 for configurations 1 to 7, which it marks 8 and above reserved; for 11 to 14 the elements Table 1.23 lists in the order received, as libxaac reads them) for a channel configuration, by element ID (0 single channel, 1 channel pair, 3 LFE); empty where the table has none (er_raw_data_block_eld, Table 4.80, lists configurations 1 to 7 only).
    public static int[] ErElementOrder(int channelConfiguration, int objectType) => channelConfiguration > 7 && objectType == 39 ? [] : channelConfiguration switch
    {
        1 => [0],
        2 => [1],
        3 => [0, 1],
        4 => [0, 1, 0],
        5 => [0, 1, 1],
        6 => [0, 1, 1, 3],
        7 => [0, 1, 1, 1, 3],
        11 => [0, 1, 1, 0, 3],
        12 => [0, 1, 1, 1, 3],
        13 => [0, 1, 1, 1, 1, 0, 3, 3, 0, 1, 1, 0, 1, 0, 0, 1],
        14 => [0, 1, 1, 3, 1],
        _ => [],
    };

    // The error resilient syntax (ER AAC LC, LTP and LD): the elements without IDs, in the order of the channel configuration, and the three resilience tools GASpecificConfig switches.
    public bool IsEr { get; }

    // ER AAC ELD (39): er_raw_data_block_eld, whose elements have no instance tag, no window sequence and no pulse or gain control data (Tables 4.80 to 4.84).
    public bool IsEld => ObjectType == 39;

    // USAC (42): access units of UsacFrame() (ISO/IEC 23003-3 Table 21), read element by element in the order of the UsacConfig.
    public bool IsUsac => Usac is not null;

    public UsacSetup? Usac { get; }

    // The setup of a stream whose audio pre-roll element carries a UsacConfig of its own (libxaac reconfigures the decoder with it, and reads the pre-roll units and every unit after
    // them with it); null where the layout cannot be read.
    public StreamSetup? WithUsacLayout(UsacLayout layout)
    {
        (int core, int output, int ratio) = layout.CoreSbrFrameLengthIndex switch
        {
            0 => (768, 768, 0),
            1 => (1024, 1024, 0),
            2 => (768, 2048, 2),
            3 => (1024, 2048, 3),
            4 => (1024, 4096, 1),
            _ => (1024, 1024, 0),
        };
        AacConfig variant = _config with { UsacLayout = layout, CoreFrameLength = core, UsacOutputFrameLength = output, UsacSbrRatio = ratio, UsacSampleRate = layout.SampleRate };
        return UsacSetup.CanRead(variant) ? new StreamSetup(variant) : null;
    }

    // Low delay SBR of ER AAC ELD (4.6.19): its time slots per frame (16 or 15), the headers and CRC flag of the configuration.
    public bool HasLowDelaySbr { get; }

    public IReadOnlyList<SbrHeader> LowDelaySbrHeaders { get; }

    public bool HasLowDelaySbrCrc { get; }

    public int LowDelaySbrTimeSlots { get; }

    public bool HasSectionResilience { get; }

    public bool HasScalefactorResilience { get; }

    public bool HasSpectralResilience { get; }

    // Low-delay MPEG Surround of ER AAC ELD: its configuration, and whether its frames can be read (a 2-1-2 tree over a mono core).
    public LdMpsConfig? LdMps { get; }

    public bool HasReadableLdMps { get; }

    public int[] ErElements { get; }

    // Samples per block and channel: 1024, 960, or for the low delay type 512 or 480.
    public int FrameLength { get; }

    public int ObjectType { get; }

    public int SampleRate { get; }

    public ushort[] LongOffsets { get; }

    public ushort[] ShortOffsets { get; }

    public int LongBands { get; }

    public int ShortBands { get; }

    public int LongLines { get; }

    public int PredictionBands { get; }

    public int ChannelConfiguration { get; }

    // The program config element of the configuration, null without one.
    public PceChannels? Program { get; }

    public int SbrSampleRate { get; }

    // The single channel, channel pair and LFE elements the channel configuration defines, or -1
    // where it leaves them to a program config element (ISO/IEC 14496-3 1.6.3.5, Table 1.23).
    public int ExpectedSce { get; }

    public int ExpectedCpe { get; }

    public int ExpectedLfe { get; }

    // The sampling frequency index whose band tables a rate uses: for a rate stated explicitly, the
    // nearest standard rate's, by the ranges of ISO/IEC 14496-3 Table 4.87, "Sampling frequency mapping".
    public static int SampleRateIndex(int rate) => rate switch
    {
        >= 92017 => 0,
        >= 75132 => 1,
        >= 55426 => 2,
        >= 46009 => 3,
        >= 37566 => 4,
        >= 27713 => 5,
        >= 23004 => 6,
        >= 18783 => 7,
        >= 13856 => 8,
        >= 11502 => 9,
        >= 9391 => 10,
        _ => 11,
    };

    // Where line k of a long window lies, in Hz: lines are spaced by half the sample rate over the
    // lines per window.
    public double LineFrequency(int line) => line * (double)SampleRate / (2.0 * LongLines);
}
