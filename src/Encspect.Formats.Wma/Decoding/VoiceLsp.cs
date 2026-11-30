using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding;

// The LSPs of a superframe's frames and the synthesis filters of their blocks (docs/design/wma-voice-decoding.md, "LSPs"): dequantization of the stage indexes, the interpolation of
// the residual LSPs, the stabilization, and the conversion to filter coefficients. Double precision, with DetMath for the cosines; the coefficients are rounded to single.
internal sealed class VoiceLsp(int count, int quantizerMode, int defaultMode)
{
    private const double Pi = Math.PI;

    // The dequantization constants of the description's table: the multipliers and the bases (as multiples of pi) of each stage.
    private static readonly double[] Independent10Multipliers = [5.2187144800e-3, 1.4626986422e-3, 9.6179549166e-4, 1.1325736225e-3];
    private static readonly double[] Independent10Bases = [-0.215522, -0.061646, -0.033486, -0.057408];
    private static readonly double[] Residual10Multipliers = [2.5807601174e-3, 1.2354460219e-3, 1.1763821673e-3];
    private static readonly double[] Residual10Bases = [-0.107448, -0.052706, -0.051634];
    private static readonly double[] Independent16Multipliers = [3.3439586280e-3, 6.9908173703e-4, 3.3216608306e-3, 1.0334960326e-3, 3.1899104283e-3];
    private static readonly double[] Independent16Bases = [-0.127576, -0.024292, -0.128094, -0.032128, -0.129816];
    private static readonly double[] Residual16Multipliers = [1.2232979501e-3, 1.4062241527e-3, 1.6114744851e-3];
    private static readonly double[] Residual16Bases = [-0.055830, -0.052908, -0.054776];

    private readonly int _count = count;
    private readonly double[] _mean = MeanOf(count, defaultMode);
    private readonly float[] _interpolation = count == 16 ? (quantizerMode == 0 ? VoiceDecodingTables.Interpolation16A : VoiceDecodingTables.Interpolation16B)
        : (quantizerMode == 0 ? VoiceDecodingTables.Interpolation10A : VoiceDecodingTables.Interpolation10B);

    public int Count => _count;

    // The mean LSPs by the default mode.
    public ReadOnlySpan<double> Mean => _mean;

    private static double[] MeanOf(int count, int mode)
    {
        double[] table = count == 16 ? VoiceDecodingTables.MeanLsp16 : VoiceDecodingTables.MeanLsp10;
        return table.AsSpan(mode * count, count).ToArray();
    }

    // The independent LSPs from their stage indexes (4 for 10 LSPs, 5 for 16), without the mean.
    public void Independent(ReadOnlySpan<int> stages, Span<double> lsp)
    {
        if (_count == 10)
        {
            for (int k = 0; k < 10; k++)
            {
                double sum = 0;
                int row = 0;
                for (int j = 0; j < 4; j++)
                {
                    int rows = j switch { 0 => 256, 1 => 64, _ => 32 };
                    sum += (Independent10Bases[j] * Pi) + (Independent10Multipliers[j] * VoiceDecodingTables.LspIndependent10[((row + stages[j]) * 10) + k]);
                    row += rows;
                }

                lsp[k] = sum;
            }

            return;
        }

        for (int k = 0; k < 16; k++)
        {
            double sum;
            if (k < 5)
            {
                sum = Stage(Independent16Bases[0], Independent16Multipliers[0], VoiceDecodingTables.LspIndependent16First[(stages[0] * 5) + k])
                    + Stage(Independent16Bases[1], Independent16Multipliers[1], VoiceDecodingTables.LspIndependent16First[((256 + stages[1]) * 5) + k]);
            }
            else if (k < 10)
            {
                sum = Stage(Independent16Bases[2], Independent16Multipliers[2], VoiceDecodingTables.LspIndependent16Second[(stages[2] * 5) + (k - 5)])
                    + Stage(Independent16Bases[3], Independent16Multipliers[3], VoiceDecodingTables.LspIndependent16Second[((128 + stages[3]) * 5) + (k - 5)]);
            }
            else
            {
                sum = Stage(Independent16Bases[4], Independent16Multipliers[4], VoiceDecodingTables.LspIndependent16Third[(stages[4] * 6) + (k - 10)]);
            }

            lsp[k] = sum;
        }
    }

    private static double Stage(double baseOverPi, double multiplier, byte value) => (baseOverPi * Pi) + (multiplier * value);

    // The 2K residual values from the three stage indexes.
    private void Residual(ReadOnlySpan<int> stages, Span<double> values)
    {
        if (_count == 10)
        {
            for (int m = 0; m < 20; m++)
            {
                double sum = 0;
                int row = 0;
                for (int j = 0; j < 3; j++)
                {
                    sum += (Residual10Bases[j] * Pi) + (Residual10Multipliers[j] * VoiceDecodingTables.LspResidual10[((row + stages[j]) * 20) + m]);
                    row += j == 0 ? 128 : 64;
                }

                values[m] = sum;
            }

            return;
        }

        for (int m = 0; m < 10; m++)
        {
            values[m] = Stage(Residual16Bases[0], Residual16Multipliers[0], VoiceDecodingTables.LspResidual16First[(stages[0] * 10) + m]);
            values[10 + m] = Stage(Residual16Bases[1], Residual16Multipliers[1], VoiceDecodingTables.LspResidual16Second[(stages[1] * 10) + m]);
        }

        for (int m = 0; m < 12; m++)
        {
            values[20 + m] = Stage(Residual16Bases[2], Residual16Multipliers[2], VoiceDecodingTables.LspResidual16Third[(stages[2] * 12) + m]);
        }
    }

    // The three frames' end LSPs from a superframe's residual LSPs: the independent stage indexes, the interpolation index and the residual stage indexes; previous is the last
    // superframe's third frame.
    public void FromResidual(ReadOnlySpan<int> independent, int index, ReadOnlySpan<int> residual, ReadOnlySpan<double> previous, Span<double> first, Span<double> second, Span<double> third)
    {
        int n = _count;
        Span<double> lsp = stackalloc double[16];
        Span<double> r = stackalloc double[32];
        Independent(independent, lsp);
        Residual(residual, r);
        for (int k = 0; k < n; k++)
        {
            double delta = (previous[k] - _mean[k]) - lsp[k];
            double c0 = _interpolation[(((index * 2) + 0) * n) + k];
            double c1 = _interpolation[(((index * 2) + 1) * n) + k];
            first[k] = _mean[k] + ((c0 * delta) + lsp[k]) - r[2 * k];
            second[k] = _mean[k] + ((c1 * delta) + lsp[k]) - r[(2 * k) + 1];
            third[k] = lsp[k] + _mean[k];
        }

        Stabilize(first);
        Stabilize(second);
        Stabilize(third);
    }

    // A frame's independent LSPs: the dequantized set plus the mean, stabilized.
    public void FromIndependent(ReadOnlySpan<int> stages, Span<double> lsp)
    {
        Independent(stages, lsp);
        for (int k = 0; k < _count; k++)
        {
            lsp[k] += _mean[k];
        }

        Stabilize(lsp);
    }

    // The order of the description's "Stabilization": the lowest and the minimum spacing and the highest limited, then sorted where the set is not ascending.
    public void Stabilize(Span<double> lsp)
    {
        int n = _count;
        lsp[0] = Math.Max(lsp[0], 0.0015 * Pi);
        for (int k = 1; k < n; k++)
        {
            lsp[k] = Math.Max(lsp[k], lsp[k - 1] + (0.0125 * Pi));
        }

        lsp[n - 1] = Math.Min(lsp[n - 1], 0.9985 * Pi);
        for (int k = 1; k < n; k++)
        {
            if (lsp[k] < lsp[k - 1])
            {
                lsp[..n].Sort();
                break;
            }
        }
    }

    // The synthesis filter coefficients A(z) = 1 + sum a[j] z^-(j+1) of the LSPs omega (angles), as single precision.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Coefficients(ReadOnlySpan<double> omega, Span<float> a)
    {
        int n = _count;
        int half = n / 2;
        Span<double> f1 = stackalloc double[9];
        Span<double> f2 = stackalloc double[9];
        f1.Clear();
        f2.Clear();
        f1[0] = 1;
        f2[0] = 1;
        for (int i = 0; i < half; i++)
        {
            Multiply(f1, half, Cosine(omega[2 * i]));
            Multiply(f2, half, Cosine(omega[(2 * i) + 1]));
        }

        for (int j = 0; j < half; j++)
        {
            double sum = f1[j + 1] + f1[j];
            double difference = f2[j + 1] - f2[j];
            a[j] = (float)(0.5 * (sum + difference));
            a[n - 1 - j] = (float)(0.5 * (sum - difference));
        }
    }

    // Multiplies the polynomial by 1 - 2 x z^-1 + z^-2, keeping the first half + 1 coefficients (the polynomial is symmetric: the rest follow).
    private static void Multiply(Span<double> f, int half, double x)
    {
        for (int j = half; j >= 1; j--)
        {
            double value = f[j] - (2 * x * f[j - 1]);
            if (j >= 2)
            {
                value += f[j - 2];
            }

            f[j] = value;
        }
    }

    private static double Cosine(double x) => DetMath.Cos(x);
}
