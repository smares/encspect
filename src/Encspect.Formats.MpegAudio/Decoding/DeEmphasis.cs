using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Decoding;

// The de-emphasis the header's emphasis field names (ISO/IEC 11172-3 2.4.2.3, ISO/IEC 13818-3 for the lower sampling frequencies): 01 is 50/15 microseconds, 11 is CCITT J.17,
// 00 is none and 10 is reserved, which names no curve and applies none. Each curve is a first-order analog filter that the bilinear transform discretizes at the stream's
// sample rate, with the frequency warping set so that the digital response equals the analog one at 1 kHz.
//
//   50/15 microseconds: H(s) = (1 + s * 15 us) / (1 + s * 50 us), unity at 0 Hz and 15 / 50 (about -10.5 dB) at high frequencies. The time constants are those of the Compact
//   Disc's emphasis (IEC 60908); the ISO text names the curve only by its number.
//   CCITT J.17: the pre-emphasis insertion loss is 10 log10((75 + (w / 3000)^2) / (1 + (w / 3000)^2)) dB, 18.75 dB at 0 Hz and 0 dB at high frequencies (ITU-T Recommendation
//   J.17, Table 1 gives the values), and "the de-emphasis network should have a complementary curve": the gain is the inverse, sqrt((75 + (w / 3000)^2) / (1 + (w / 3000)^2)),
//   realized by the minimum-phase H(s) = sqrt(75) * (1 + s / (sqrt(75) * 3000)) / (1 + s / 3000), so that the two networks in series have unit gain at every frequency.
//
// The arithmetic is in double precision, the state is the transposed direct form II's one value for each channel, and the coefficients come from DetMath, so the output is the
// same on every platform.
internal static class DeEmphasis
{
    // The header's emphasis field values that name a curve.
    public const int Microseconds5015 = 1;
    public const int CcittJ17 = 3;

    // The work units per sample of each channel: the three coefficients of the first-order section, one unit per tap (DecodeWork.PerTap).
    public const long UnitsPerSample = 3 * DecodeWork.PerTap;

    private const double PrewarpHz = 1000.0;
    private const double TwoPi = 2.0 * Math.PI;

    // The coefficients of y[n] = b0 x[n] + b1 x[n - 1] - a1 y[n - 1].
    internal readonly record struct Section(double B0, double B1, double A1);

    // Whether the field names a curve: 01 and 11; the reserved 10 and the none 00 do not.
    public static bool Names(int emphasisBits) => emphasisBits is Microseconds5015 or CcittJ17;

    public static Section Create(int emphasisBits, int sampleRate)
    {
        double gain;
        double zero;
        double pole;
        if (emphasisBits == CcittJ17)
        {
            gain = Math.Sqrt(75.0);
            zero = 1.0 / (gain * 3000.0);
            pole = 1.0 / 3000.0;
        }
        else
        {
            gain = 1.0;
            zero = 15e-6;
            pole = 50e-6;
        }

        double w0 = TwoPi * PrewarpHz;
        double k = w0 / DetMath.Tan(w0 / (2.0 * sampleRate));
        double kz = k * zero;
        double kp = k * pole;
        double d = 1.0 + kp;
        return new Section(gain * (1.0 + kz) / d, gain * (1.0 - kz) / d, (1.0 - kp) / d);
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
