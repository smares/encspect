using Encspect.Core;

namespace Encspect.Formats.MpegAudio;

// The 32-bit MPEG audio frame header (ISO/IEC 11172-3 section 2.4.1.3, ISO/IEC 13818-3 for the
// lower sample rates, and the Fraunhofer MPEG 2.5 extension):
// AAAAAAAA AAABBCCD EEEEFFGH IIJJKLMM, sync, version, layer, protection, bitrate index, sample
// rate index, padding, private, channel mode, mode extension, copyright, original, emphasis.
internal readonly record struct MpegHeader(uint Raw)
{
    private static readonly int[][] SampleRates =
    [
        [11025, 12000, 8000], // version bits 00: MPEG 2.5
        [],
        [22050, 24000, 16000], // 10: MPEG 2
        [44100, 48000, 32000], // 11: MPEG 1
    ];

    private static readonly int[][] Mpeg1Bitrates =
    [
        [],
        [0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448],
        [0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384],
        [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320],
    ];

    private static readonly int[][] Mpeg2Bitrates =
    [
        [],
        [0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256],
        [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160],
        [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160],
    ];

    // Indexed by layer (index 0 unused). Layers II and III of MPEG-2 and 2.5 have the same table and share one instance.
    private static readonly ValueRange[] Mpeg1Ranges = [null!, StepsOf(Mpeg1Bitrates[1]), StepsOf(Mpeg1Bitrates[2]), StepsOf(Mpeg1Bitrates[3])];

    private static readonly ValueRange[] Mpeg2Ranges = CreateMpeg2Ranges();

    public static readonly string[] ChannelModes = ["Stereo", "Joint stereo", "Dual channel", "Mono"];
    private static readonly string[] Emphases = ["None", "50/15 µs", "Reserved", "CCITT J.17"];

    // The bitrate in kbps of a Layer II free-format frame, from the length of the frame (WithFrameLength), where it is known; 0 otherwise. Layer II
    // takes its allocation table from the bitrate per channel (ISO/IEC 11172-3 2.4.3.3.1), which the header's own bitrate index does not give.
    public int FreeKbps { get; init; }

    // The header with the bitrate its frame length gives, for a Layer II free-format frame; any other header is returned as it is.
    // length is the whole frame, padding included.
    public MpegHeader WithFrameLength(int length) =>
        IsFreeFormat && Layer == 2 && length > Padding * SlotSize ? this with { FreeKbps = (int)((long)(length - (Padding * SlotSize)) * SampleRate / 144000) } : this;

    public int VersionBits => (int)(Raw >> 19) & 3;

    public int LayerBits => (int)(Raw >> 17) & 3;

    public bool IsProtected => ((Raw >> 16) & 1) == 0;

    public int BitrateIndex => (int)(Raw >> 12) & 15;

    public int SampleRateIndex => (int)(Raw >> 10) & 3;

    public int Padding => (int)(Raw >> 9) & 1;

    public bool IsPrivate => ((Raw >> 8) & 1) != 0;

    public int ChannelModeBits => (int)(Raw >> 6) & 3;

    public int ModeExtension => (int)(Raw >> 4) & 3;

    public bool IsCopyrighted => ((Raw >> 3) & 1) != 0;

    public bool IsOriginal => ((Raw >> 2) & 1) != 0;

    public int EmphasisBits => (int)Raw & 3;

    // Version 01, layer 00, bitrate index 1111 and sample rate index 11 are reserved.
    public bool IsValid =>
        (Raw & 0xFFE00000) == 0xFFE00000 && VersionBits != 1 && LayerBits != 0 && BitrateIndex != 15 && SampleRateIndex != 3;

    public int Layer => 4 - LayerBits;

    public bool IsMpeg1 => VersionBits == 3;

    public bool IsFreeFormat => BitrateIndex == 0;

    public bool IsMono => ChannelModeBits == 3;

    public int SampleRate => SampleRates[VersionBits][SampleRateIndex];

    public int Bitrate => (IsMpeg1 ? Mpeg1Bitrates : Mpeg2Bitrates)[Layer][BitrateIndex];

    // The bitrates in kbps that the version and layer's table allows, without the free (0) and reserved (15) indexes; one shared
    // instance per table.
    public static ValueRange BitrateRange(bool isMpeg1, int layer) => (isMpeg1 ? Mpeg1Ranges : Mpeg2Ranges)[layer];

    private static ValueRange[] CreateMpeg2Ranges()
    {
        ValueRange layer23 = StepsOf(Mpeg2Bitrates[2]);
        return [null!, StepsOf(Mpeg2Bitrates[1]), layer23, layer23];
    }

    private static ValueRange StepsOf(int[] table) => ValueRange.OfSteps(table.Skip(1).Select(b => (double)b));

    public int SlotSize => Layer == 1 ? 4 : 1;

    // Layer III in MPEG 2 and 2.5 codes one granule per frame instead of two.
    public int Samples => Layer == 1 ? 384 : Layer == 3 && !IsMpeg1 ? 576 : 1152;

    public string VersionName => VersionBits switch
    {
        3 => "MPEG-1",
        2 => "MPEG-2",
        _ => "MPEG-2.5",
    };

    public string LayerName => Layer switch
    {
        1 => "I",
        2 => "II",
        _ => "III",
    };

    public string ChannelMode => ChannelModes[ChannelModeBits];

    public string Emphasis => Emphases[EmphasisBits];

    public string BitrateName => IsFreeFormat ? "free" : $"{Counts.Number(Bitrate)} kbps";

    public string ModeExtensionName
    {
        get
        {
            if (ChannelModeBits != 1)
            {
                return "Not used";
            }

            // Layer III: bit 1 mid/side stereo, bit 0 intensity stereo. Layers I and II: the subband
            // where intensity stereo starts.
            return Layer == 3
                ? ModeExtension switch
                {
                    0 => "None",
                    1 => "Intensity stereo",
                    2 => "Mid/side stereo",
                    _ => "Mid/side and intensity stereo",
                }
                : $"Bands {(ModeExtension + 1) * 4} to 31";
        }
    }

    public string Summary => $"{VersionName} Layer {LayerName}, {BitrateName}, {Counts.Number(SampleRate)} Hz, {ChannelMode}";

    public string StreamName => $"{VersionName} Layer {LayerName}, {Counts.Number(SampleRate)} Hz" + (IsFreeFormat ? ", free format" : string.Empty);

    // Frames of one stream share version, layer, sample rate and whether they are free format.
    public bool IsSameStream(MpegHeader other) =>
        VersionBits == other.VersionBits && LayerBits == other.LayerBits && SampleRateIndex == other.SampleRateIndex && IsFreeFormat == other.IsFreeFormat;

    // Frame length in bytes; a free-format frame's unpadded length comes from the stream.
    public int FrameLength(int freeLength = 0)
    {
        if (IsFreeFormat)
        {
            return freeLength + (Padding * SlotSize);
        }

        if (Layer == 1)
        {
            return ((12 * Bitrate * 1000 / SampleRate) + Padding) * 4;
        }

        int coefficient = Layer == 3 && !IsMpeg1 ? 72 : 144;
        return (coefficient * Bitrate * 1000 / SampleRate) + Padding;
    }

    // The bytes every frame holds, whatever it codes: the header, the CRC, and the Layer III side
    // information or the Layer I and II bit allocation. mpg123 rejects shorter frames.
    public int MinimumLength =>
        4 + (IsProtected ? 2 : 0) + (Layer == 2 ? (Layer2AudioData.AllocationBits(this) + 7) / 8 : CrcCoverage);

    // Bytes after the CRC that the CRC covers, or -1 when not known here. Layer III: the side
    // information (ISO/IEC 11172-3 2.4.1.7 and Table B.5, 13818-3 2.4.2.4). Layer I: the bit allocation,
    // 4 bits per subband and channel up to the intensity stereo bound and per subband after it
    // (11172-3 2.4.2.5, 2.4.2.3 for the bound, Table B.5). Layer II depends on the allocation table and is
    // computed from it (Layer2AudioData), so it is -1 here.
    public int CrcCoverage
    {
        get
        {
            if (Layer == 3)
            {
                return IsMpeg1 ? (IsMono ? 17 : 32) : (IsMono ? 9 : 17);
            }

            if (Layer == 1)
            {
                if (IsMono)
                {
                    return 16;
                }

                int bound = ChannelModeBits == 1 ? (ModeExtension + 1) * 4 : 32;
                return ((bound * 2) + (32 - bound)) * 4 / 8;
            }

            return -1;
        }
    }

    // ISO/IEC 11172-3 2.4.2.3, the table of Layer II bitrates and the modes allowed with them: some bitrates are only
    // allowed with a single channel, others only without.
    public bool IsLayer2BitrateModeAllowed
    {
        get
        {
            if (!IsMpeg1 || Layer != 2 || IsFreeFormat)
            {
                return true;
            }

            return Bitrate switch
            {
                32 or 48 or 56 or 80 => IsMono,
                224 or 256 or 320 or 384 => !IsMono,
                _ => true,
            };
        }
    }
}
