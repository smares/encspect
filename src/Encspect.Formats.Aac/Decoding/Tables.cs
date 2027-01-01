using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The tables of the reconstruction, computed once in double with DetMath and rounded to float: they are defined by formulas of ISO/IEC 14496-3 (4.6.2, 4.6.9.3, 4.6.11.3),
// which libxaac (Apache 2.0) tabulates in fixed point.
internal static class Tables
{
    // The largest magnitude a quantized value can take: 8191 from an escape sequence (4.6.1.3), and the 15 of a pulse on top (4.6.3.3).
    public const int MaxQuantized = 8191 + 15;

    // |q|^(4/3) (4.6.2.1).
    public static readonly float[] Pow43 = BuildPow43();

    // 2^((sf - 100) / 4) for the scalefactors 0 to 255 (4.6.2.3).
    public static readonly float[] Gain = BuildGain();

    // The amplitude of noise substitution for the noise energies -100 to 155: 2^(energy / 4) (4.6.13).
    public static readonly float[] NoiseGain = BuildNoiseGain();

    // The intensity stereo factor 2^(-position / 4) for the positions -255 to 255 (4.6.8.2).
    public static readonly float[] IntensityGain = BuildIntensityGain();

    // Rising halves of the long (1,024 samples) and short (128) window of the sine and Kaiser-Bessel derived shapes (4.6.11.3.2): index 0 sine, 1 KBD.
    public static readonly float[][] LongRise = [SineRise(1024), KbdRise(1024, 4)];

    public static readonly float[][] ShortRise = [SineRise(128), KbdRise(128, 6)];

    // The same for frames of 960 samples: windows of 1,920 and 240 samples (4.6.11.3.2, N = 1920 and 240), whose Kaiser-Bessel derived shapes take alpha 4 and 6 as those of 2,048 and 256.
    public static readonly float[][] LongRise960 = [SineRise(960), KbdRise(960, 4)];

    public static readonly float[][] ShortRise120 = [SineRise(120), KbdRise(120, 6)];

    // The same for the core frame of 768 lines of Extended HE-AAC: windows of 1,536 and 192 samples.
    public static readonly float[][] LongRise768 = [SineRise(768), KbdRise(768, 4)];

    public static readonly float[][] ShortRise96 = [SineRise(96), KbdRise(96, 6)];

    // The largest scalefactor band count of a TNS filter's range in Extended HE-AAC, per sampling frequency index: long and short windows (libxaac's tns_max_bands_tbl_usac).
    public static readonly int[][] TnsMaxBandsUsac =
    [
        [31, 9], [31, 9], [34, 10], [40, 14], [42, 14], [51, 14], [47, 15], [47, 15], [43, 15], [43, 15], [43, 15], [40, 15], [40, 15],
    ];

    // The LTP coefficients of ltp_coef 0 to 7 (Table 4.170).
    public static readonly float[] LtpCoefficients = [0.570829f, 0.696616f, 0.813004f, 0.911304f, 0.984900f, 1.067894f, 1.194601f, 1.369533f];

    // The TNS parcor coefficients sin(index / iqfac) for 3 and 4 bit resolutions, indexed by the signed value plus 4 or 8 (4.6.9.3).
    public static readonly float[][] Tns = [BuildTns(3), BuildTns(4)];

    // The largest scalefactor band count of a TNS filter's range, per sampling frequency index: long and short windows (4.6.9.4, Table 4.175, as libxaac's tns_max_bands_tbl holds it).
    public static readonly int[][] TnsMaxBands =
    [
        [31, 9], [31, 9], [34, 10], [40, 14], [42, 14], [51, 14], [46, 14], [46, 14], [42, 14], [42, 14], [42, 14], [39, 14],
    ];

    private static float[] BuildPow43()
    {
        var table = new float[MaxQuantized + 1];
        for (int i = 1; i < table.Length; i++)
        {
            table[i] = (float)DetMath.Pow(i, 4.0 / 3.0);
        }

        return table;
    }

    private static float[] BuildGain()
    {
        var table = new float[256];
        for (int sf = 0; sf < table.Length; sf++)
        {
            table[sf] = (float)DetMath.Pow(2.0, (sf - 100) / 4.0);
        }

        return table;
    }

    private static float[] BuildNoiseGain()
    {
        var table = new float[256];
        for (int i = 0; i < table.Length; i++)
        {
            table[i] = (float)DetMath.Pow(2.0, (i - 100) / 4.0);
        }

        return table;
    }

    private static float[] BuildIntensityGain()
    {
        var table = new float[511];
        for (int i = 0; i < table.Length; i++)
        {
            table[i] = (float)DetMath.Pow(2.0, -(i - 255) / 4.0);
        }

        return table;
    }

    internal static float[] SineRise(int length)
    {
        var slope = new float[length];
        for (int n = 0; n < length; n++)
        {
            slope[n] = (float)DetMath.Sin(Math.PI * (n + 0.5) / (2.0 * length));
        }

        return slope;
    }

    // w(n) = sqrt(sum of W'(p) for p up to n / sum of W'(p) for p up to N/2), with W' the Kaiser window of alpha, N = 2 * length (4.6.11.3.2).
    internal static float[] KbdRise(int length, double alpha)
    {
        int n = 2 * length;
        var kernel = new double[length + 1];
        double total = 0;
        for (int p = 0; p <= length; p++)
        {
            double r = (p - (n / 4.0)) / (n / 4.0);
            kernel[p] = BesselI0(Math.PI * alpha * Math.Sqrt(Math.Max(0, 1.0 - (r * r))));
            total += kernel[p];
        }

        var slope = new float[length];
        double sum = 0;
        for (int p = 0; p < length; p++)
        {
            sum += kernel[p];
            slope[p] = (float)Math.Sqrt(sum / total);
        }

        return slope;
    }

    // The modified Bessel function of order 0: the sum of ((x / 2)^k / k!)^2, with a fixed number of terms.
    private static double BesselI0(double x)
    {
        double term = 1;
        double sum = 1;
        double half = x / 2;
        for (int k = 1; k <= 80; k++)
        {
            term *= half / k;
            sum += term * term;
        }

        return sum;
    }

    // TNS_MAX_BANDS of the low delay codec's long window per sampling frequency index (4.6.17.2.5, Tables 4.191 and 4.192, with the rates below 22.05 kHz as libxaac's tns_max_bands_tbl_ld and
    // tns_max_bands_tbl_480 take them).
    public static int[] TnsMaxBandsLowDelay(int lines) => lines == 480
        ? [31, 31, 31, 31, 32, 37, 30, 30, 30, 30, 30, 30]
        : [31, 31, 31, 31, 32, 37, 31, 31, 31, 31, 31, 31];

    // The rising half of the low-overlap window of the low delay codec (4.6.17.2.3, Table 4.190) for blocks of length lines: zero up to 3/16 of the window of twice that length, a quarter
    // sine wave over its next eighth, then one.
    internal static float[] LowOverlapRise(int length)
    {
        int n = 2 * length;
        var slope = new float[length];
        for (int i = 0; i < length; i++)
        {
            if (i < 3 * n / 16)
            {
                slope[i] = 0;
            }
            else if (i < 5 * n / 16)
            {
                slope[i] = (float)DetMath.Sin(Math.PI * (i - (3 * n / 16) + 0.5) / (n / 4.0));
            }
            else
            {
                slope[i] = 1;
            }
        }

        return slope;
    }

    private static float[] BuildTns(int bits)
    {
        int levels = 1 << (bits - 1);
        double iqfac = (levels - 0.5) / (Math.PI / 2);
        double iqfacNegative = (levels + 0.5) / (Math.PI / 2);
        var table = new float[2 * levels];
        for (int i = 0; i < table.Length; i++)
        {
            int index = i - levels;
            table[i] = (float)DetMath.Sin(index / (index >= 0 ? iqfac : iqfacNegative));
        }

        return table;
    }
}
