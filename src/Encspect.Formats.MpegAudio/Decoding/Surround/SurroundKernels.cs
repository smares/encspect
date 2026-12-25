using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Decoding;

// The transforms of MP3 Surround's synthesis: a real Fourier transform of 1,024 points through a complex one of 512 on the pairs of samples, in double precision, with no
// factor forward and the factor 1/1024 backward. An instance holds only tables; the scratch is the caller's.
internal static class SurroundKernels
{
    public const int Length = 1024;
    public const int Bins = (Length / 2) + 1;
    private const int Half = Length / 2;

    private static readonly double[] TwiddleCos = Table(wantsSine: false);
    private static readonly double[] TwiddleSin = Table(wantsSine: true);

    private static double[] Table(bool wantsSine)
    {
        var table = new double[Half];
        for (int k = 0; k < Half; k++)
        {
            DetMath.SinCos(k, Length, out double sin, out double cos);
            table[k] = wantsSine ? sin : cos;
        }

        return table;
    }

    // The spectrum of the input's 1,024 samples, bins 0 to 512. work holds 1,024 doubles.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Forward(ReadOnlySpan<double> input, Span<double> real, Span<double> imaginary, Span<double> work)
    {
        Span<double> re = work[..Half];
        Span<double> im = work.Slice(Half, Half);
        for (int n = 0; n < Half; n++)
        {
            re[n] = input[2 * n];
            im[n] = input[(2 * n) + 1];
        }

        Complex(re, im, inverse: false);
        for (int k = 0; k <= Half; k++)
        {
            int a = k == Half ? 0 : k;
            int b = k == 0 ? 0 : Half - k;
            double evenRe = 0.5 * (re[a] + re[b]);
            double evenIm = 0.5 * (im[a] - im[b]);
            double oddRe = 0.5 * (im[a] + im[b]);
            double oddIm = -0.5 * (re[a] - re[b]);
            double cos = k == Half ? -1.0 : TwiddleCos[k];
            double sin = k == Half ? 0.0 : TwiddleSin[k];

            // X[k] = E[k] + e^(-2 pi i k / 1024) O[k].
            real[k] = evenRe + ((cos * oddRe) + (sin * oddIm));
            imaginary[k] = evenIm + ((cos * oddIm) - (sin * oddRe));
        }
    }

    // The 1,024 real samples of the spectrum's bins 0 to 512, with the factor 1/1024. work holds 1,024 doubles.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Inverse(ReadOnlySpan<double> real, ReadOnlySpan<double> imaginary, Span<double> output, Span<double> work)
    {
        Span<double> re = work[..Half];
        Span<double> im = work.Slice(Half, Half);
        for (int k = 0; k < Half; k++)
        {
            double mirrorRe = real[Half - k];
            double mirrorIm = imaginary[Half - k];
            double evenRe = 0.5 * (real[k] + mirrorRe);
            double evenIm = 0.5 * (imaginary[k] - mirrorIm);
            double differenceRe = 0.5 * (real[k] - mirrorRe);
            double differenceIm = 0.5 * (imaginary[k] + mirrorIm);
            double cos = TwiddleCos[k];
            double sin = TwiddleSin[k];
            double oddRe = (cos * differenceRe) - (sin * differenceIm);
            double oddIm = (cos * differenceIm) + (sin * differenceRe);

            // Z[k] = E[k] + i O[k].
            re[k] = evenRe - oddIm;
            im[k] = evenIm + oddRe;
        }

        Complex(re, im, inverse: true);
        const double Scale = 1.0 / Half;
        for (int n = 0; n < Half; n++)
        {
            output[2 * n] = re[n] * Scale;
            output[(2 * n) + 1] = im[n] * Scale;
        }
    }

    // The complex transform of 512 points, in place, radix 2 with the input in bit-reversed order.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Complex(Span<double> re, Span<double> im, bool inverse)
    {
        for (int i = 1, j = 0; i < Half; i++)
        {
            int bit = Half >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j |= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int size = 2; size <= Half; size <<= 1)
        {
            int step = Length / size;
            for (int start = 0; start < Half; start += size)
            {
                for (int k = 0; k < size / 2; k++)
                {
                    double cos = TwiddleCos[k * step];
                    double sin = inverse ? TwiddleSin[k * step] : -TwiddleSin[k * step];
                    int upper = start + k;
                    int lower = upper + (size / 2);
                    double tre = (re[lower] * cos) - (im[lower] * sin);
                    double tim = (re[lower] * sin) + (im[lower] * cos);
                    re[lower] = re[upper] - tre;
                    im[lower] = im[upper] - tim;
                    re[upper] += tre;
                    im[upper] += tim;
                }
            }
        }
    }
}
