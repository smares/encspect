namespace Encspect.Formats.Wma;

// The codes of the parts that WMA Professional's 32 kbit/s mode keeps in the extended header (docs/design/wma-pro-decoding.md, "The 32 kbit/s mode"): the three tables of the upper
// band's levels, each code a run and a value, the differences of the coding-domain extension's levels and the noise level of a copy with noise. Measured from Microsoft's encoder and
// decoder as black boxes; scripts/fixtures/windows/wma_pro_32k_tables.json holds the same codes, and the tests compare the two.
internal static class ProLowRateTables
{

    public static ReadOnlySpan<byte> OwnRuns =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 5, 5, 5, 5,
        6, 6, 6, 6, 7, 7, 7, 8, 8, 9, 9, 10, 11, 12,
    ];

    public static ReadOnlySpan<byte> OwnValues =>
    [
        0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 0, 2, 3, 4, 5, 6,
        7, 8, 9, 10, 0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 0, 2,
        3, 4, 5, 6, 7, 8, 9, 0, 2, 3, 4, 5, 0, 2, 3, 4,
        0, 2, 3, 4, 0, 2, 3, 0, 2, 0, 2, 0, 0, 0,
    ];

    public static ReadOnlySpan<uint> OwnCodes =>
    [
        0x1, 0x3, 0x0, 0xB, 0x14, 0x23, 0x43, 0x84,
        0x51, 0x10A, 0x1, 0x3, 0x12, 0x2B, 0x29, 0x102,
        0x200, 0x40F, 0x50C, 0x10B3, 0x4, 0x13, 0x41, 0x8B,
        0xA0, 0x404, 0x285, 0xA1A, 0x42EC, 0x2177, 0xB, 0x15,
        0xA9, 0x206, 0x42D, 0x85C, 0x10BA, 0x2160, 0x42ED, 0x44,
        0x8A, 0x201, 0x42F, 0x101B, 0xA8, 0x155, 0x40E, 0x508,
        0x154, 0x407, 0x101A, 0x2161, 0x405, 0x80C, 0xA1B, 0x287,
        0x10B2, 0x509, 0x2162, 0x858C, 0x42C7, 0x858D,
    ];

    public static ReadOnlySpan<byte> OwnLengths =>
    [
        2, 2, 4, 4, 5, 6, 7, 8, 9, 9, 4, 4, 5, 6, 8, 9,
        10, 11, 13, 13, 5, 5, 7, 8, 10, 11, 12, 14, 15, 14, 6, 7,
        8, 10, 11, 12, 13, 14, 15, 7, 8, 10, 11, 13, 8, 9, 11, 13,
        9, 11, 13, 14, 11, 12, 14, 12, 13, 13, 14, 16, 15, 16,
    ];

    public static ReadOnlySpan<byte> BeforeRuns =>
    [
        0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 2, 2,
        2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 5,
        5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 8, 8, 8, 9, 9, 10,
        10, 11, 11, 12, 12, 13, 14, 15, 15,
    ];

    public static ReadOnlySpan<byte> BeforeValues =>
    [
        0, 2, 3, 4, 5, 6, 7, 0, 2, 3, 4, 5, 6, 7, 0, 2,
        3, 4, 5, 6, 7, 0, 2, 3, 4, 5, 0, 2, 3, 4, 5, 0,
        2, 3, 4, 0, 2, 3, 4, 0, 2, 3, 0, 2, 3, 0, 2, 0,
        2, 0, 2, 0, 2, 0, 0, 0, 1,
    ];

    public static ReadOnlySpan<uint> BeforeCodes =>
    [
        0x0, 0x3, 0xB, 0x2A, 0xAE, 0x2B7, 0xA71, 0x2,
        0x6, 0x25, 0xA0, 0x15F, 0xA76, 0x29C8, 0x7, 0x11,
        0x51, 0x159, 0x579, 0x15ED, 0x57B1, 0x10, 0x26, 0xA5,
        0x2B1, 0xA77, 0x24, 0x4F, 0x14C, 0x53A, 0x15E0, 0x4E,
        0xA1, 0x2B4, 0xAF1, 0xA4, 0x14F, 0x56D, 0x15EE, 0x14D,
        0x2B5, 0xA73, 0x2B0, 0x57A, 0x15E1, 0x56C, 0x14E1, 0x14E0,
        0x14E5, 0x15EF, 0x57B0, 0x2BD9, 0x14E4C, 0x5392, 0x14E4D, 0x14E4E,
        0x14E4F,
    ];

    public static ReadOnlySpan<byte> BeforeLengths =>
    [
        2, 2, 4, 6, 8, 10, 12, 3, 4, 6, 8, 9, 12, 14, 4, 5,
        7, 9, 11, 13, 15, 5, 6, 8, 10, 12, 6, 7, 9, 11, 13, 7,
        8, 10, 12, 8, 9, 11, 13, 9, 10, 12, 10, 11, 13, 11, 13, 13,
        13, 13, 15, 14, 17, 15, 17, 17, 17,
    ];

    public static ReadOnlySpan<byte> InterpolatedRuns =>
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        16, 17, 18, 19, 20, 21, 22, 23, 0, 1, 2, 3, 4, 5, 6, 7,
        8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23,
        24, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14,
        15, 16, 17, 18, 19, 20, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9,
        10, 11, 12, 13, 14, 15, 16, 0, 1, 2, 3, 4, 5, 6, 7, 8,
        9, 10, 11, 12, 0, 1, 2, 3, 4, 5, 6, 7, 8,
    ];

    public static ReadOnlySpan<byte> InterpolatedValues =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 5, 5, 5, 5, 5, 5, 5, 5, 5,
    ];

    public static ReadOnlySpan<uint> InterpolatedCodes =>
    [
        0x11, 0x1B, 0x21, 0x34, 0x1A, 0x71, 0x90, 0xEC,
        0x1DC, 0xDE, 0x1BF, 0x361, 0xE18, 0x94F, 0x2539, 0x3B5F,
        0x1BE0, 0x1B1B, 0x1BE1, 0x3634, 0x76B3, 0xED51, 0xED4B, 0xED4A,
        0x1, 0x0, 0x5, 0x2, 0xC, 0x7, 0xC, 0x39,
        0x4B, 0x95, 0x6E, 0x1DB, 0x251, 0x3BB, 0x362, 0x6C7,
        0xEEA, 0x1C35, 0xD8C, 0x2538, 0xED48, 0xED47, 0xED46, 0xED45,
        0xED44, 0xF, 0x13, 0x20, 0x35, 0x3A, 0x49, 0x91,
        0xEF, 0x1C2, 0x3B4, 0x774, 0x37D, 0xEEB, 0x6F9, 0x3B5B,
        0x3B5C, 0x3B5D, 0x94EE, 0x94ED, 0x94EC, 0x3635, 0xE0, 0x6D,
        0xD9, 0x252, 0x250, 0x387, 0x4A6, 0x360, 0xE1B, 0x253A,
        0x76AE, 0x76AD, 0x94EF, 0xED40, 0xED41, 0xED42, 0xED43, 0xE19,
        0x1C34, 0xDF1, 0x3B5A, 0x3B5E, 0x76AF, 0x76B0, 0x76B1, 0xED4C,
        0xED4D, 0xED4E, 0xED4F, 0xED50, 0x76B2, 0xED52, 0xED53, 0xED54,
        0xED55, 0xED56, 0xED57, 0xED58, 0xED59,
    ];

    public static ReadOnlySpan<byte> InterpolatedLengths =>
    [
        5, 5, 6, 6, 7, 7, 8, 8, 9, 10, 11, 12, 12, 12, 14, 14,
        15, 15, 15, 16, 15, 16, 16, 16, 2, 3, 3, 4, 4, 5, 6, 6,
        7, 8, 9, 9, 10, 10, 12, 13, 12, 13, 14, 14, 16, 16, 16, 16,
        16, 4, 5, 6, 6, 6, 7, 8, 8, 9, 10, 11, 12, 12, 13, 14,
        14, 14, 16, 16, 16, 16, 8, 9, 10, 10, 10, 10, 11, 12, 12, 14,
        15, 15, 16, 16, 16, 16, 16, 12, 13, 14, 14, 14, 15, 15, 15, 16,
        16, 16, 16, 16, 15, 16, 16, 16, 16, 16, 16, 16, 16,
    ];

    public static ReadOnlySpan<sbyte> DifferenceValues =>
    [
        -64, -63, -62, -61, -60, -59, -58, -57, -56, -55, -54, -53, -52, -51, -50, -49,
        -48, -47, -46, -45, -44, -43, -42, -41, -40, -39, -38, -37, -36, -35, -34, -33,
        -32, -31, -30, -29, -28, -27, -26, -25, -24, -23, -22, -21, -20, -19, -18, -17,
        -16, -15, -14, -13, -12, -11, -10, -9, -8, -7, -6, -5, -4, -3, -2, -1,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31,
        32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47,
        48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63,
        64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77, 78, 79,
        80, 81, 82, 83, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95,
        96,
    ];

    public static ReadOnlySpan<uint> DifferenceCodes =>
    [
        0xC7F, 0xC7D, 0xC7B, 0xC79, 0xC77, 0xC75, 0xC73, 0xC71,
        0xC6F, 0xC6D, 0xC6B, 0xC69, 0xC67, 0xC65, 0xC63, 0xC61,
        0xC5F, 0xC5D, 0xC5B, 0xC59, 0xC57, 0xC55, 0xC53, 0xC51,
        0xC4F, 0xC4D, 0xC4B, 0xC49, 0xC47, 0xC45, 0xC43, 0xC41,
        0x1FDD, 0x1FDC, 0xFEF, 0xD75, 0xD74, 0x7F6, 0x735, 0x734,
        0x6BB, 0x1ED, 0x3FA, 0x1E5, 0xF7, 0xDA, 0x1CF, 0xF1,
        0x6C, 0xE3, 0x56, 0x30, 0x6C, 0x1F, 0x3E, 0x34,
        0xE, 0x1E, 0xE, 0x5, 0xC, 0x4, 0x0, 0x4,
        0x5, 0x1, 0x6, 0x4, 0xB, 0x1D, 0x14, 0x37,
        0x1A, 0x3D, 0x72, 0x33, 0x7F, 0xE0, 0x65, 0x6E,
        0x6F, 0x78, 0x79, 0x7A, 0xA8, 0xA9, 0xAA, 0xAB,
        0xAE, 0xAF, 0xF0, 0xF3, 0xF8, 0xF9, 0xFA, 0xFB,
        0xFC, 0xFD, 0x1A8, 0x1A9, 0x1AA, 0x1AB, 0x1AC, 0x1AD,
        0x1AF, 0x1B4, 0x1B5, 0x1B6, 0x1B7, 0x1C2, 0x1C3, 0x1C4,
        0x1C5, 0x1CC, 0x1CE, 0x1F8, 0x1F9, 0x1FA, 0x1FB, 0x1FC,
        0x1FE, 0x1FF, 0xC8, 0xC9, 0xDB, 0x1E4, 0x35C, 0x39B,
        0x1EC, 0xC40, 0xC42, 0xC44, 0xC46, 0xC48, 0xC4A, 0xC4C,
        0xC4E, 0xC50, 0xC52, 0xC54, 0xC56, 0xC58, 0xC5A, 0xC5C,
        0xC5E, 0xC60, 0xC62, 0xC64, 0xC66, 0xC68, 0xC6A, 0xC6C,
        0xC6E, 0xC70, 0xC72, 0xC74, 0xC76, 0xC78, 0xC7A, 0xC7C,
        0xC7E,
    ];

    public static ReadOnlySpan<byte> DifferenceLengths =>
    [
        14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14,
        14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14,
        13, 13, 12, 12, 12, 11, 11, 11, 11, 11, 10, 10, 10, 10, 9, 9,
        9, 8, 8, 8, 7, 7, 6, 6, 6, 5, 5, 5, 4, 4, 4, 3,
        3, 4, 4, 5, 5, 5, 6, 6, 7, 7, 7, 8, 8, 8, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 10, 10, 10, 10, 10, 10,
        11, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14,
        14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14,
        14,
    ];

    public static ReadOnlySpan<sbyte> NoiseLevelValues =>
    [
        -16, -15, -14, -13, -12, -11, -10, -9, -8, -7, -6, -5, -4, -3, -2, -1,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        16,
    ];

    public static ReadOnlySpan<uint> NoiseLevelCodes =>
    [
        0x34AC, 0x1AAA, 0x1A57, 0xCD5, 0x6AB, 0x694, 0x34B, 0x1AB,
        0x19B, 0xD4, 0x6B, 0x68, 0x1B, 0x18, 0x7, 0x2,
        0x0, 0x32, 0x67, 0xCC, 0xD3, 0x1A4, 0x334, 0x354,
        0x66B, 0xCD4, 0xD2A, 0x1AA8, 0x1AAB, 0x34AD, 0x3553, 0x6AA4,
        0x6AA5,
    ];

    public static ReadOnlySpan<byte> NoiseLevelLengths =>
    [
        14, 13, 13, 12, 11, 11, 10, 9, 9, 8, 7, 7, 5, 5, 3, 2,
        1, 6, 7, 8, 8, 9, 10, 10, 11, 12, 12, 13, 13, 14, 14, 15,
        15,
    ];

    public const uint EscapeCode = 0xAB;
    public const int EscapeLength = 8;

    public const uint RestCode = 0xED49;
    public const int RestLength = 16;
}
