using System.Globalization;

namespace Encspect.Core;

// A count in running text, with its noun in the singular for one ("1 byte", "2 bytes"), and the one form a number takes in text a person reads:
// thousands separators from 1,000 on. Byte offsets, IDs, codes and the like are written without this class.
public static class Counts
{
    public static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Number(ulong value) => value.ToString("N0", CultureInfo.InvariantCulture);

    // A figure rounded to the given decimals.
    public static string Number(double value, int decimals) => value.ToString("N" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    public static string Of(long count, string singular, string plural) =>
        string.Create(CultureInfo.InvariantCulture, $"{count:N0} {(count == 1 ? singular : plural)}");

    public static string Of(ulong count, string singular, string plural) =>
        string.Create(CultureInfo.InvariantCulture, $"{count:N0} {(count == 1 ? singular : plural)}");

    // The verb that agrees with a count: both forms are constants of the call site.
    public static string Agree(long count, string singular, string plural) => count == 1 ? singular : plural;

    public static string Bytes(long count) => Of(count, "byte", "bytes");

    public static string Bits(long count) => Of(count, "bit", "bits");
}
