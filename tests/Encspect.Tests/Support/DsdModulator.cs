namespace Encspect.Tests.Support;

// A fifth-order one-bit sigma-delta modulator of the project's own (docs/design/dsd-to-pcm.md, "Checks"): error feedback with a noise transfer function that is a
// fifth-order Chebyshev type II high-pass filter (zeros in the audio band, 100 dB stopband, maximum gain 1.54, which one-bit quantizers take at the amplitudes used here;
// Schreier and Temes, Understanding Delta-Sigma Data Converters, chapter 4), its coefficients computed once with scipy.signal.cheby2(5, 100, 0.015, "high")
// made monic. The signal transfer function is 1 and has no delay: bit i stands for the input at time i. Bits are packed first sample in the most significant bit.
internal static class DsdModulator
{
    // NTF - 1 = (B - A) / A: the numerator and denominator coefficients from the second on.
    private static readonly double[] Numerator = [-0.8629841614704379, 3.0897861983740302, -4.18314416413655, 2.535290198572626, -0.57988967430659];

    private static readonly double[] Denominator = [-4.134240140709568, 6.9018882492795175, -5.808530283516996, 2.4619341036073785, -0.4201103256934096];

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
