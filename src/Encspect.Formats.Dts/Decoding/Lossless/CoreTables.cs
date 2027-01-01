using Encspect.Core;

namespace Encspect.Formats.Dts.Decoding.Lossless;

// The integer tables of the core under the lossless extension (docs/design/dts-xll-core.md): the constants of CoreTableData and the cosines of C.3.6, which DetMath
// computes once. The arithmetic of the whole core is integers only, so these are the only floating point in this namespace.
internal static class CoreTables
{
    // A real value v as round(v * 2^Shift), with Shift 23 for |v| up to 1, 22 up to 2, 21 up to 4, and so on.
    public readonly record struct Factor(int Value, int Shift);

    // cos((2i + 1)(2k + 1) pi / 32) and cos(i(2k + 1) pi / 16), of the direct transforms of 8 (at [k * 8 + i]).
    public static readonly int[] DirectA8 = Cosines(8, (i, k) => (((2 * i) + 1) * ((2 * k) + 1)) / 32.0);
    public static readonly int[] DirectB8 = Cosines(8, (i, k) => (i * ((2 * k) + 1)) / 16.0);

    // cos((2i + 1)(2k + 1) pi / 16) and cos(i(2k + 1) pi / 8), of the halved transform of 8 (at [k * 4 + i]).
    public static readonly int[] HalvedA4 = Cosines(4, (i, k) => (((2 * i) + 1) * ((2 * k) + 1)) / 16.0);
    public static readonly int[] HalvedB4 = Cosines(4, (i, k) => (i * ((2 * k) + 1)) / 8.0);

    // F_N,g[j] = g / cos((2j + 1) pi / (4N)).
    public static readonly Factor[] Halved8 = Merging(8, 0.5);
    public static readonly Factor[] Merge16 = Merging(16, 0.5);
    public static readonly Factor[] Merge32Core = Merging(32, 0.125);
    public static readonly Factor[] Merge32Wide = Merging(32, 0.5);
    public static readonly Factor[] Merge64 = Merging(64, 0.0625 * Math.Sqrt(2));

    public static Factor Scaled(double value)
    {
        int shift = 23;
        for (double limit = 1; Math.Abs(value) > limit; limit *= 2)
        {
            shift--;
        }

        return new Factor((int)Math.Floor((value * (1L << shift)) + 0.5), shift);
    }

    private static int[] Cosines(int size, Func<int, int, double> turns)
    {
        var table = new int[size * size];
        for (int k = 0; k < size; k++)
        {
            for (int i = 0; i < size; i++)
            {
                table[(k * size) + i] = Scaled(DetMath.Cos(turns(i, k) * Math.PI)).Value;
            }
        }

        return table;
    }

    private static Factor[] Merging(int size, double gain) =>
        [.. Enumerable.Range(0, size).Select(j => Scaled(gain / DetMath.Cos(((2 * j) + 1) * Math.PI / (4 * size))))];
}
