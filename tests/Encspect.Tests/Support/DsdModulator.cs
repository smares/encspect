namespace Encspect.Tests.Support;

// A fifth-order one-bit sigma-delta modulator of the project's own (docs/design/dsd-to-pcm.md, "Checks"): error feedback with a noise transfer function that is a
// fifth-order Chebyshev type II high-pass filter (zeros in the audio band, 80 dB stopband, maximum gain 1.31, which one-bit quantizers take at the amplitudes used here;
// Schreier and Temes, Understanding Delta-Sigma Data Converters, chapter 4), its coefficients computed once with scipy.signal.cheby2(5, 80, 0.015, "high")
// made monic. The signal transfer function is 1 and has no delay: bit i stands for the input at time i. Bits are packed first sample in the most significant bit.
internal static class DsdModulator
{
    // NTF - 1 = (B - A) / A: the numerator and denominator coefficients from the second on.
    private static readonly double[] Numerator = [-0.5404550678540163, 2.01776513633434, -2.8346114936303035, 1.7753880097962642, -0.4181973933741493];

    private static readonly double[] Denominator = [-4.456769234325989, 7.973909311319208, -7.157062954023242, 3.2218362923837405, -0.5818026066258504];

    // The bytes of the bits for the input x(i), i from 0 to 8 * bytes.
    public static byte[] Modulate(Func<long, double> input, int bytes)
    {
        var error = new double[5];
        var state = new double[5];
        var result = new byte[bytes];
        for (long i = 0; i < 8L * bytes; i++)
        {
            double s = 0;
            for (int k = 0; k < 5; k++)
            {
                s += Numerator[k] * error[k];
            }

            for (int k = 0; k < 5; k++)
            {
                s -= Denominator[k] * state[k];
            }

            double u = input(i) + s;
            double v = u >= 0 ? 1.0 : -1.0;
            for (int k = 4; k > 0; k--)
            {
                error[k] = error[k - 1];
                state[k] = state[k - 1];
            }

            error[0] = v - u;
            state[0] = s;
            if (v > 0)
            {
                result[i / 8] |= (byte)(0x80 >> (int)(i % 8));
            }
        }

        return result;
    }
}
