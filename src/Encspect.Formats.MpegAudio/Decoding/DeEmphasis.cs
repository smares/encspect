using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Decoding;

// The de-emphasis the header's emphasis field names (ISO/IEC 11172-3 2.4.2.3, ISO/IEC 13818-3 for the lower sampling frequencies): 01 is 50/15 microseconds, 11 is CCITT J.17,
// 00 is none and 10 is reserved, which names no curve and applies none. Each curve is a first-order analog filter, and the decoder realizes it as a first-order digital section
// whose zero and pole are fitted to the analog magnitude at the stream's sample rate (below), not taken from a bilinear transform: a first-order section designed through
// one prewarp frequency departs from J.17's curve by more than J.17's own tolerance below 44.1 kHz.
//
//   50/15 microseconds: H(s) = (1 + s * 15 us) / (1 + s * 50 us), unity at 0 Hz and 15 / 50 (about -10.5 dB) at high frequencies. The field's definition in ISO/IEC 11172-3
//   2.4.2.3 gives the curve by its two time constants. Check: the pre-emphasis of the same time constants boosts 20 kHz by 9.49 dB, the figure the Compact Disc's article
//   in Wikipedia gives.
//   CCITT J.17: the pre-emphasis insertion loss is 10 log10((75 + (w / 3000)^2) / (1 + (w / 3000)^2)) dB, 18.75 dB at 0 Hz and 0 dB at high frequencies (ITU-T Recommendation
//   J.17, Table 1 gives the values), and the de-emphasis network is to have the complementary curve: its shape is the inverse, realized by the minimum-phase
//   H(s) = (1 + s / (sqrt(75) * 3000)) / (1 + s / 3000). J.17's Note leaves the level of the network to other Recommendations, so the level is a convention here: unity at 0 Hz,
//   as 50/15 microseconds has it, so that the de-emphasis lowers the high frequencies by up to 18.75 dB and raises none (the shape of the response is the inverse's, 18.75 dB lower).
//   J.17 allows the measured curves a departure of at most 0.25 dB from the theoretical ones with the levels at 800 Hz made to coincide.
//
// The fit: H(z) = G (1 - q z^-1) / (1 - p z^-1) with G set so that the gain at 800 Hz, the frequency at which J.17 aligns the levels of its tolerance, is the analog one, and the
// zero q and the pole p chosen to minimize the largest departure of the digital magnitude from the analog one over 128 frequencies spaced geometrically from 20 Hz to 0.45 of the sampling frequency. The search is two nested golden-section
// searches, run once per process for each curve and sampling frequency the first time a frame names it (the sections are kept in a static table), over double-precision arithmetic
// and DetMath only, so it gives the same coefficients on every platform.
//
// The arithmetic of the filter is in double precision and the state is the transposed direct form II's one value for each channel.
internal static class DeEmphasis
{
    // The header's emphasis field values that name a curve.
    public const int Microseconds5015 = 1;
    public const int CcittJ17 = 3;

    // The work units per sample of each channel: the three coefficients of the first-order section, one unit per tap (DecodeWork.PerTap).
    public const long UnitsPerSample = 3 * DecodeWork.PerTap;

    private const int GridPoints = 128;
    private const double LowestHertz = 20.0;
    private const double AlignmentHertz = 800.0;
    private const double HighestFraction = 0.45;
    private const int SearchSteps = 40;
    private const double GoldenRatio = 0.61803398874989485;

    // The coefficients of y[n] = b0 x[n] + b1 x[n - 1] - a1 y[n - 1].
    internal readonly record struct Section(double B0, double B1, double A1);

    // Whether the field names a curve: 01 and 11; the reserved 10 and the none 00 do not.
    public static bool Names(int emphasisBits) => emphasisBits is Microseconds5015 or CcittJ17;

    // The sections of the 9 sampling frequencies of MPEG audio and the 2 curves, each fitted once per process the first time it is used (the fit is a few thousand grid
    // evaluations, which a stream would otherwise pay again); the values are immutable, so one table serves every decoder and thread.
    private static readonly int[] Rates = [48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000];
    private static readonly Lazy<Section>[] Fitted = [.. Enumerable.Range(0, 2 * Rates.Length).Select(i => new Lazy<Section>(() => Fit(i < Rates.Length ? Microseconds5015 : CcittJ17, Rates[i % Rates.Length])))];

    public static Section Create(int emphasisBits, int sampleRate)
    {
        int rate = Array.IndexOf(Rates, sampleRate);
        if (rate < 0)
        {
            return Fit(emphasisBits, sampleRate);
        }

        return Fitted[((emphasisBits == CcittJ17 ? 1 : 0) * Rates.Length) + rate].Value;
    }

    private static Section Fit(int emphasisBits, int sampleRate)
    {
        double gain;
        double zero;
        double pole;
        if (emphasisBits == CcittJ17)
        {
            gain = 1.0;
            zero = 1.0 / (Math.Sqrt(75.0) * 3000.0);
            pole = 1.0 / 3000.0;
        }
        else
        {
            gain = 1.0;
            zero = 15e-6;
            pole = 50e-6;
        }

        // The grid: the analog squared magnitude and the cosine of the angle at each frequency, and at the end the same at AlignmentHertz.
        var target = new double[GridPoints + 1];
        var cosines = new double[GridPoints + 1];
        double lowest = DetMath.Ln(LowestHertz);
        double step = (DetMath.Ln(HighestFraction * sampleRate) - lowest) / (GridPoints - 1);
        for (int i = 0; i <= GridPoints; i++)
        {
            double hertz = i == GridPoints ? AlignmentHertz : DetMath.Exp(lowest + (i * step));
            double w = 2.0 * Math.PI * hertz;
            target[i] = gain * gain * (1.0 + (w * zero * (w * zero))) / (1.0 + (w * pole * (w * pole)));
            cosines[i] = DetMath.Cos(2.0 * Math.PI * hertz / sampleRate);
        }

        double bestPole = Golden(
            p =>
            {
                Golden(q => Worst(q, p, target, cosines), -0.995, 0.995, out double fit);
                return fit;
            },
            -0.995,
            0.95,
            out _);
        double bestZero = Golden(q => Worst(q, bestPole, target, cosines), -0.995, 0.995, out _);
        double g = Math.Sqrt(Level(bestZero, bestPole, target, cosines));
        return new Section(g, -g * bestZero, -bestPole);
    }

    // The squared gain G^2 that makes the digital response at AlignmentHertz (the last grid point) the analog one.
    private static double Level(double zero, double pole, double[] target, double[] cosines)
    {
        int last = target.Length - 1;
        double c = cosines[last];
        return target[last] * (1.0 - (2.0 * pole * c) + (pole * pole)) / (1.0 - (2.0 * zero * c) + (zero * zero));
    }

    // The largest ratio, in either direction, of the digital squared magnitude to the analog one over the grid: 1 for a perfect fit, and it grows with the largest dB departure.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static double Worst(double zero, double pole, double[] target, double[] cosines)
    {
        double g2 = Level(zero, pole, target, cosines);
        double worst = 1.0;
        for (int i = 0; i < target.Length - 1; i++)
        {
            double c = cosines[i];
            double r = g2 * (1.0 - (2.0 * zero * c) + (zero * zero)) / ((1.0 - (2.0 * pole * c) + (pole * pole)) * target[i]);
            if (r < 1.0)
            {
                r = 1.0 / r;
            }

            if (r > worst)
            {
                worst = r;
            }
        }

        return worst;
    }

    // The minimizer of f over [low, high] by golden-section search, SearchSteps steps; the value of f there goes to value.
    private static double Golden(Func<double, double> f, double low, double high, out double value)
    {
        double a = low;
        double b = high;
        double c = b - (GoldenRatio * (b - a));
        double d = a + (GoldenRatio * (b - a));
        double fc = f(c);
        double fd = f(d);
        for (int i = 0; i < SearchSteps; i++)
        {
            if (fc <= fd)
            {
                b = d;
                d = c;
                fd = fc;
                c = b - (GoldenRatio * (b - a));
                fc = f(c);
            }
            else
            {
                a = c;
                c = d;
                fc = fd;
                d = a + (GoldenRatio * (b - a));
                fd = f(d);
            }
        }

        double x = (a + b) / 2.0;
        value = f(x);
        return x;
    }

    // Filters the samples in place; state is the section's delay value, which a unit's start flushes below 1e-30.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Apply(Span<float> samples, in Section section, ref double state)
    {
        double s = Math.Abs(state) < 1e-30 ? 0.0 : state;
        double b0 = section.B0;
        double b1 = section.B1;
        double a1 = section.A1;
        for (int i = 0; i < samples.Length; i++)
        {
            double x = samples[i];
            double y = (b0 * x) + s;
            s = (b1 * x) - (a1 * y);
            samples[i] = (float)y;
        }

        state = s;
    }
}
