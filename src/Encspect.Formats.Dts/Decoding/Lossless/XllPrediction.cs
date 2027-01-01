using System.Runtime.CompilerServices;

namespace Encspect.Formats.Dts.Decoding.Lossless;

// The predictors of the lossless extension (8.5.3, 8.5.4), in integers, over a whole frame of one coded channel. Additions wrap at 32 bits, which no valid stream
// reaches.
internal static class XllPrediction
{
    private const int ClipMaximum = (1 << 23) - 1;

    // The reflection coefficients by quantization index, in Q16 (8.5.4).
    private static ReadOnlySpan<int> ReflectionTable =>
    [
        0, 3070, 5110, 7140, 9156, 11154, 13132, 15085, 17010, 18904, 20764, 22588, 24373, 26117, 27818, 29474,
        31085, 32648, 34164, 35631, 37049, 38418, 39738, 41008, 42230, 43404, 44530, 45609, 46642, 47630, 48575, 49477,
        50337, 51157, 51937, 52681, 53387, 54059, 54697, 55302, 55876, 56421, 56937, 57426, 57888, 58326, 58741, 59132,
        59502, 59852, 60182, 60494, 60789, 61066, 61328, 61576, 61809, 62029, 62236, 62431, 62615, 62788, 62951, 63105,
        63250, 63386, 63514, 63635, 63749, 63855, 63956, 64051, 64140, 64224, 64302, 64376, 64446, 64512, 64573, 64631,
        64686, 64737, 64785, 64830, 64873, 64913, 64950, 64986, 65019, 65050, 65079, 65107, 65133, 65157, 65180, 65202,
        65222, 65241, 65259, 65275, 65291, 65306, 65320, 65333, 65345, 65357, 65368, 65378, 65387, 65396, 65405, 65413,
        65420, 65427, 65434, 65440, 65446, 65451, 65456, 65461, 65466, 65470, 65474, 65478, 65481, 65485, 65488, 65491,
    ];

    // The fixed predictor of order 1 to 3: as many running sums, each from 0.
    public static void Fixed(Span<int> samples, int order)
    {
        for (int pass = 0; pass < order; pass++)
        {
            int sum = 0;
            for (int i = 0; i < samples.Length; i++)
            {
                sum += samples[i];
                samples[i] = sum;
            }
        }
    }

    // The direct form coefficients, that of the last sample first, from the quantization indexes of the reflection coefficients: one for each index, -127 to 127.
    public static void Coefficients(ReadOnlySpan<int> indexes, Span<int> coefficients)
    {
        Span<int> previous = stackalloc int[XllBandParameters.MaxOrder];
        for (int order = 0; order < indexes.Length; order++)
        {
            int index = indexes[order];
            long reflection = index >= 0 ? ReflectionTable[index] : -ReflectionTable[-index];
            coefficients[..order].CopyTo(previous);
            for (int i = 0; i < order; i++)
            {
                coefficients[i] = previous[i] + (int)((reflection * previous[order - 1 - i] + (1 << 15)) >> 16);
            }

            coefficients[order] = (int)reflection;
        }
    }

    // The adaptive predictor: the first samples, one for each coefficient, are as coded; from then on the prediction, clipped to 24 bits, is subtracted from the residual.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Adaptive(Span<int> samples, ReadOnlySpan<int> coefficients)
    {
        int order = coefficients.Length;
        for (int i = order; i < samples.Length; i++)
        {
            long sum = 1 << 15;
            for (int k = 0; k < order; k++)
            {
                sum += (long)coefficients[k] * samples[i - 1 - k];
            }

            // 8.5.4 takes the shifted sum into 32 bits before it limits it, which matters for coefficients far beyond any encoder's.
            samples[i] -= Math.Clamp((int)(sum >> 16), -(ClipMaximum + 1), ClipMaximum);
        }
    }
}
