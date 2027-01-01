namespace Encspect.Formats.Dts.Decoding.Lossless;

// The steps after prediction (8.5.5, 8.6.1), in integers.
internal static class XllAssembly
{
    // Pairwise channel decorrelation: the second channel of a pair adds its coefficient's eighths of the first, rounded.
    public static void Correlate(ReadOnlySpan<int> first, Span<int> second, int coefficient)
    {
        for (int i = 0; i < second.Length; i++)
        {
            second[i] += (int)(((long)coefficient * first[i] + 4) >> 3);
        }
    }

    // The bits the most significant part is shifted by (8.6.1), from the fixed width of the common header, the width of the channel's least significant codes and its
    // bit width adjustment.
    public static int Shift(int fixedWidth, int width, int adjustment) =>
        fixedWidth > 0 ? fixedWidth : width > 0 && adjustment > 0 ? width - 1 + adjustment : width + adjustment;

    public static void Assemble(Span<int> samples, ReadOnlySpan<int> leastSignificant, int shift, int adjustment)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (samples[i] << shift) + (leastSignificant[i] << adjustment);
        }
    }

    // The empty bits of a storage width above the resolution (8.6.1).
    public static void Widen(Span<int> samples, int bits)
    {
        if (bits == 0)
        {
            return;
        }

        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] <<= bits;
        }
    }
}
