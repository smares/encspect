namespace Encspect.Formats.Aac;

// The tables of the error resilience tools (ISO/IEC 14496-3 subpart 4): the codes of the reversible variable length coding of scalefactors (Tables 4.166 to 4.168), and what the virtual
// codebooks and the Huffman codeword reordering take from the codebooks (Tables 4.151, 4.170 and the pre-sorting priority of 4.6.16.3.3.1). They are format data from the specification.
internal static class ErTables
{
    // Table 4.166: for the indices -7 to 7 (the dpcm value of a scalefactor, whose +7 and -7 announce an escape), the length and the codeword.
    private static readonly (int Length, int Code)[] RvlcCodes =
    [
        (7, 65), (9, 257), (8, 129), (6, 33), (5, 17), (4, 9), (3, 5), (1, 0), (3, 7), (5, 27), (6, 51), (7, 107), (8, 195), (9, 427), (7, 99),
    ];

    // Table 4.167: the asymmetric codewords, which no stream holds, as (length, codeword).
    private static readonly (int Length, int Code)[] RvlcForbidden =
    [
        (6, 50), (7, 96), (9, 256), (8, 194), (7, 98), (6, 52), (9, 426), (8, 212),
    ];

    // Table 4.168: the codewords of the escape values 0 to 53, as (length, codeword).
    private static readonly (int Length, int Code)[] EscapeCodes =
    [
        (2, 2), (2, 0), (3, 6), (3, 2), (4, 14), (5, 31), (5, 15), (5, 13), (6, 61), (6, 29), (6, 25), (6, 24), (7, 120), (7, 56), (8, 242), (8, 114), (9, 486), (9, 230), (10, 974),
        (10, 463), (11, 1950), (11, 1951), (11, 925), (12, 1848), (14, 7399), (13, 3698), (15, 14797),
        (20, 473482), (20, 473483), (20, 473484), (20, 473485), (20, 473486), (20, 473487), (20, 473488), (20, 473489), (20, 473490), (20, 473491), (20, 473492), (20, 473493),
        (20, 473494), (20, 473495), (20, 473496), (20, 473497), (20, 473498), (20, 473499), (20, 473500), (20, 473501), (20, 473502), (20, 473503),
        (19, 236736), (19, 236737), (19, 236738), (19, 236739), (19, 236740),
    ];

    public const int MaxRvlcLength = 9;
    public const int MaxEscapeLength = 20;

    // The result of looking up the bits read so far: not a codeword yet, a forbidden one, or a codeword with its index.
    public const int NoMatch = int.MinValue;
    public const int Forbidden = int.MinValue + 1;

    private static readonly Dictionary<int, int> Rvlc = BuildRvlc();
    private static readonly Dictionary<int, int> Escape = BuildEscape();

    // The dpcm value (-7 to 7) of the RVLC codeword of length bits whose value is code, NoMatch where the bits so far are no codeword, Forbidden where they are an asymmetric one.
    public static int LookUpRvlc(int length, int code) => Rvlc.TryGetValue((length << 12) | code, out int value) ? value : NoMatch;

    // The escape value (0 to 53) of the codeword, or NoMatch.
    public static int LookUpEscape(int length, int code) => Escape.TryGetValue((length << 24) | code, out int value) ? value : NoMatch;

    private static Dictionary<int, int> BuildRvlc()
    {
        var table = new Dictionary<int, int>();
        for (int i = 0; i < RvlcCodes.Length; i++)
        {
            table[(RvlcCodes[i].Length << 12) | RvlcCodes[i].Code] = i - 7;
        }

        foreach ((int length, int code) in RvlcForbidden)
        {
            table[(length << 12) | code] = Forbidden;
        }

        return table;
    }

    private static Dictionary<int, int> BuildEscape()
    {
        var table = new Dictionary<int, int>();
        for (int i = 0; i < EscapeCodes.Length; i++)
        {
            table[(EscapeCodes[i].Length << 24) | EscapeCodes[i].Code] = i;
        }

        return table;
    }

    // The largest absolute value a section of each codebook may hold: the codebooks' own largest (Table 4.151) and, for the virtual codebooks 16 to 31, the limit each sets on the escape
    // codebook 11's 8191 (4.6.16.1; 16 allows no escape value).
    public static readonly int[] LargestValue =
    [
        0, 1, 1, 2, 2, 4, 4, 7, 7, 12, 12, 8191, 0, 0, 0, 0,
        15, 31, 47, 63, 95, 127, 159, 191, 223, 255, 319, 383, 511, 767, 1023, 2047,
    ];

    // Table 4.170: the longest codeword of each codebook in bits (sign bits and escape included), which the segment width of the Huffman codeword reordering is the smaller of and the stream's
    // length_of_longest_codeword.
    public static readonly int[] MaxCodewordLength =
    [
        0, 11, 9, 20, 16, 13, 11, 14, 12, 17, 14, 49, 0, 0, 0, 0,
        14, 17, 21, 21, 25, 25, 29, 29, 29, 29, 33, 33, 33, 37, 37, 41,
    ];

    // The pre-sorting of 4.6.16.3.3.1: codebookPriority, lower first (11, then 31 down to 16, then 9 and 10, 7 and 8, 5 and 6, 3 and 4, 1 and 2).
    public static readonly int[] Priority =
    [
        99, 21, 21, 20, 20, 19, 19, 18, 18, 17, 17, 0, 99, 99, 99, 99,
        16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1,
    ];

    // The codebook whose table decodes a codebook number: 11 for the virtual codebooks.
    public static int Physical(int book) => book >= 16 ? 11 : book;

    public static bool IsSpectral(int book) => book is >= 1 and <= 11 or >= 16 and <= 31;
}
