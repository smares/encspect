namespace Encspect.Core;

// The code tables of loudnessInfo() (ISO/IEC 23003-4:2025 Tables A.47 to A.53), which MPEG-D's loudnessInfoSet and MP4's ludt box (ISO/IEC 23003-4 Table I.3) share.
public static class LoudnessInfoTables
{
    // A sample or true peak level of 12 bits in dB relative to full scale (Tables A.47 and A.48); 0 states none.
    public static double PeakNumber(long coded) => 20 - coded / 32.0;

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
        3 => "3 (measured and accurate)",
        _ => $"{reliability} (reserved)",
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

    // The coded value in the unit of its method (Table A.50): loudness in LUFS (the specification writes LKFS), the range in LU, the mixing level in dB SPL, the room type as its index.
    public static double MethodNumber(int method, long coded) => method switch
    {
        6 => coded switch { 0 => 0, <= 128 => coded / 4.0, <= 204 => coded / 2.0 - 32, _ => coded - 134.0 },
        7 => coded + 80,
        8 => coded,
        9 => -116 + coded / 2.0,
        _ => -57.75 + coded / 4.0,
    };

    // Table A.49 gives the mixing level 5 bits and the room type 2, and reserves room type 3; a ludt box stores both in 8, so a higher code is none of the table's.
    public static bool IsReservedValue(int method, long coded) => method switch
    {
        7 => coded > 31,
        8 => coded > 2,
        _ => false,
    };

    public static NodeValue MethodValue(int method, long coded) => method switch
    {
        6 => NodeValue.Decimal(MethodNumber(method, coded), 2, "LU"),
        7 when !IsReservedValue(method, coded) => NodeValue.Decimal(MethodNumber(method, coded), 0, "dB SPL"),
        7 => NodeValue.Text($"{coded} (reserved)"),
        8 => NodeValue.Text(coded switch { 0 => "0 (not indicated)", 1 => "1 (large room, X curve monitor)", 2 => "2 (small room, flat monitor)", _ => $"{coded} (reserved)" }),
        _ => NodeValue.Decimal(MethodNumber(method, coded), 2, "LUFS"),
    };

    // The methods of Table A.50 that are entries of the record. Method 3's value is a level (the upper end of the loudness range, coded as the loudness values are), not a width.
    // The mixing level and room type describe the studio, and the short-term loudness is that of one moment.
    public static StatedQuantity? MeasurementQuantity(int method) => method switch
    {
        1 => StatedQuantity.IntegratedLoudness,
        2 => StatedQuantity.AnchorLoudness,
        3 => StatedQuantity.MaximumLoudnessRange,
        4 => StatedQuantity.MaximumMomentaryLoudness,
        5 => StatedQuantity.MaximumShortTermLoudness,
        6 => StatedQuantity.LoudnessRange,
        _ => null,
    };

    public static string MethodLabel(int method) => method switch
    {
        1 => "Program Loudness",
        2 => "Anchor Loudness",
        3 => "Maximum of Loudness Range",
        4 => "Maximum Momentary Loudness",
        5 => "Maximum Short-Term Loudness",
        6 => "Loudness Range",
        7 => "Mixing Level",
        8 => "Room Type",
        9 => "Short-Term Loudness",
        _ => "Other Loudness",
    };
}
