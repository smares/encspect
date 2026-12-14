using Encspect.Core;

namespace Encspect.Formats.Aac;

// The tables of MPEG-D DRC (ISO/IEC 23003-4:2025) the readers use. The prefix codes of the gain deltas (Tables A.4 and A.5) and of the slopes (Table A.7) are format data, each entry as
// (code length in bits, code, value), the gains in eighths of a dB; they were read from libxaac's decoder/drc_src/impd_drc_rom.c (Apache License 2.0, THIRD-PARTY-NOTICES.md) and checked
// entry by entry against Tables A.4, A.5 and A.7 of the specification (docs/development.md).
internal static class MpegDrcTables
{
    // Table A.4: the gain deltas of the regular and fading profiles.
    private static readonly (int Size, int Code, int Eighths)[] DeltaRegular =
    [
        (2, 3, -1), (2, 2, 1), (3, 1, -2), (3, 2, 0), (4, 0, -16), (5, 2, -4), (5, 15, -3), (5, 14, 8), (6, 25, -5), (6, 24, 2), (6, 6, 3), (7, 15, -8), (7, 52, -7), (7, 54, -6),
        (7, 55, 4), (8, 29, 5), (9, 57, -15), (9, 213, -9), (9, 215, 6), (9, 212, 7), (10, 112, -12), (10, 428, -11), (10, 429, -10), (11, 226, -14), (11, 227, -13),
    ];

    // Table A.5: the gain deltas of the clipping prevention and ducking profile.
    private static readonly (int Size, int Code, int Eighths)[] DeltaClipping =
    [
        (3, 7, -1), (4, 12, -5), (4, 9, -4), (4, 5, -3), (4, 3, -2), (4, 1, 0), (4, 11, 1), (5, 17, -7), (5, 14, -6), (5, 5, 2), (5, 4, 3), (5, 8, 4), (5, 0, 5), (5, 13, 6), (5, 15, 7),
        (5, 16, 8), (5, 27, 9), (6, 43, -10), (6, 40, -9), (6, 2, -8), (6, 18, 10), (6, 24, 11), (6, 41, 12), (7, 106, -32), (7, 84, -14), (7, 104, -13), (7, 38, -12), (7, 6, -11),
        (7, 50, 13), (8, 210, -18), (8, 171, -17), (8, 170, -16), (8, 79, -15), (8, 78, 14), (8, 215, 15), (8, 14, 16), (9, 429, -29), (9, 428, -27), (9, 422, -26), (9, 205, -25),
        (9, 206, -22), (9, 423, -21), (9, 31, -20), (9, 204, -19), (10, 60, -28), (10, 414, -24), (10, 415, -23), (11, 122, -31), (11, 123, -30),
    ];

    // Table A.7: the slope codes (the slope values are not needed to read the gains).
    private static readonly (int Size, int Code)[] Slopes =
    [
        (1, 1), (2, 0), (4, 7), (5, 10), (5, 9), (5, 13), (5, 11), (6, 24), (6, 17), (7, 50), (7, 32), (7, 51), (8, 66), (9, 135), (9, 134),
    ];

    // The delta in eighths of a dB that the next bits code, or null where no code of the table matches.
    public static int? ReadGainDelta(ref AacBits bits, int profile)
    {
        (int Size, int Code, int Eighths)[] table = profile == 2 ? DeltaClipping : DeltaRegular;
        int size = 0;
        int code = 0;
        foreach ((int entrySize, int entryCode, int eighths) in table)
        {
            while (size < entrySize)
            {
                code = (code << 1) | (int)bits.Read(1);
                size++;
            }

            if (size == entrySize && code == entryCode)
            {
                return eighths;
            }
        }

        return null;
    }

    // Whether the next bits are a slope code of Table A.7.
    public static bool ReadSlope(ref AacBits bits)
    {
        int size = 0;
        int code = 0;
        foreach ((int entrySize, int entryCode) in Slopes)
        {
            while (size < entrySize)
            {
                code = (code << 1) | (int)bits.Read(1);
                size++;
            }

            if (size == entrySize && code == entryCode)
            {
                return true;
            }
        }

        return false;
    }

    // The bits that follow the two-bit prefix of a time delta (Table A.6): none for the first, 2 and 3 for the next two, and z (the bits that number twice the most nodes of a frame) for the last.
    public static int TimeDeltaBits(int prefix, int z) => prefix switch { 0 => 0, 1 => 2, 2 => 3, _ => z };

    public static string EffectNames(int effect)
    {
        string[] names = ["Night", "Noisy", "Limited", "LowLevel", "Dialog", "General", "Expand", "Artistic", "Clipping", "Fade", "Duck other", "Duck/Level self"];
        var list = new List<string>();
        for (int bit = 0; bit < names.Length; bit++)
        {
            if ((effect >> bit & 1) != 0)
            {
                list.Add(names[bit]);
            }
        }

        if ((effect & 0xF000) != 0)
        {
            list.Add("reserved");
        }

        return list.Count == 0 ? "0 (none)" : $"0x{effect:X4} ({string.Join(", ", list)})";
    }

    public static string ProfileName(int profile) => profile switch
    {
        0 => "0 (regular)",
        1 => "1 (fading)",
        2 => "2 (clipping prevention and ducking)",
        _ => "3 (constant gain)",
    };

    public static string ConfigExtensionName(int type) => type switch
    {
        0 => "0 (end)",
        1 => "1 (parametric DRC)",
        2 => "2 (version 1)",
        3 => "3 (version 2)",
        4 => "4 (leveling)",
        _ => $"{type} (reserved)",
    };

    public static string MeasurementSystemName(int system) => system switch
    {
        0 => "0 (unknown or other)",
        1 => "1 (EBU R-128)",
        2 => "2 (ITU-R BS.1770-4)",
        3 => "3 (ITU-R BS.1770-4 with pre-processing)",
        4 => "4 (user)",
        5 => "5 (expert or panel)",
        6 => "6 (ITU-R BS.1771-1)",
        <= 11 => $"{system} (reserved, not permitted)",
        _ => $"{system} (reserved)",
    };

    public static string ReliabilityName(int reliability) => reliability switch
    {
        0 => "0 (unknown)",
        1 => "1 (unverified)",
        2 => "2 (not to exceed)",
        _ => "3 (measured and accurate)",
    };

    public static string MethodName(int method) => method switch
    {
        0 => "0 (unknown or other)",
        1 => "1 (program loudness)",
        2 => "2 (anchor loudness)",
        3 => "3 (maximum of the loudness range)",
        4 => "4 (maximum momentary loudness)",
        5 => "5 (maximum short-term loudness)",
        6 => "6 (loudness range)",
        7 => "7 (mixing level)",
        8 => "8 (room type)",
        9 => "9 (short-term loudness)",
        _ => $"{method} (reserved)",
    };

    // The bits of the value that follows a method definition (Table 59).
    public static int MethodWidth(int method) => method switch { 7 => 5, 8 => 2, _ => 8 };

    // The coded value in the unit of its method (Table A.50): loudness in LUFS (the specification writes LKFS), the range in LU, the mixing level in dB SPL, the room type as its index.
    public static double MethodNumber(int method, long coded) => method switch
    {
        6 => coded switch { 0 => 0, <= 128 => coded / 4.0, <= 204 => coded / 2.0 - 32, _ => coded - 134.0 },
        7 => coded + 80,
        8 => coded,
        9 => -116 + coded / 2.0,
        _ => -57.75 + coded / 4.0,
    };

    public static NodeValue MethodValue(int method, long coded) => method switch
    {
        6 => NodeValue.Decimal(MethodNumber(method, coded), 2, "LU"),
        7 => NodeValue.Decimal(MethodNumber(method, coded), 0, "dB SPL"),
        8 => NodeValue.Text(coded switch { 0 => "0 (not indicated)", 1 => "1 (large room, X curve monitor)", 2 => "2 (small room, flat monitor)", _ => "3 (reserved)" }),
        _ => NodeValue.Decimal(MethodNumber(method, coded), 2, "LUFS"),
    };
}
