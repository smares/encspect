using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding;

// Rebuilds the bands of the upper band layer in one channel's dequantized lines, as Microsoft's decoder does (docs/design/wma-pro-decoding.md, "The layer of low-bitrate files"):
// a band copies the channel's lines below the layer or takes noise, is shaped by an exponent and scaled to its level. The arithmetic is in double precision and every sum runs in
// the order of the lines; the parser's reader has bounded every value, which the decoder checks again.
internal static class ProUpperBand
{
    // The most lines of a noise or a quiet band the noise table reaches; the rest of a wider band is 0.
    private const int NoiseLines = 769;

    private const double LevelStep = 0.703125;
    private const double LnTenOverTwenty = 2.302585092994046 / 20;

    // The RMS of a band of a level of level2 / 2 in the scale of a 16-bit stream's dequantized lines.
    private static double Amplitude(int level2) => DetMath.Exp((level2 + 1) * (LevelStep / 2) * LnTenOverTwenty);

    // Writes the band's lines, To - From of them, into target, in the scale of 16 bits; source: the channel's lines below the start of the layer, in that scale.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Rebuild(in LayerBand band, ReadOnlySpan<double> source, Span<double> target)
    {
        int width = target.Length;
        target.Clear();
        if (width == 0)
        {
            return;
        }

        ReadOnlySpan<float> noise = ProLayerNoise.Values;
        int limit = width;
        if (band.Kind is LayerBandKind.Noise or LayerBandKind.Quiet)
        {
            limit = Math.Min(width, NoiseLines);
            for (int i = 0; i < limit; i++)
            {
                target[i] = noise[band.SourceAt + i];
            }
        }
        else
        {
            for (int i = 0; i < width && band.SourceAt + i < source.Length; i++)
            {
                target[i] = source[band.SourceAt + i];
            }
        }

        if (band.Exponent == 0)
        {
            for (int i = 0; i < width; i++)
            {
                double x = target[i];
                target[i] = x < 0 ? -Math.Sqrt(-x) : Math.Sqrt(x);
            }
        }
        else if (band.Exponent == 2)
        {
            for (int i = 0; i < width; i++)
            {
                target[i] *= Math.Abs(target[i]);
            }
        }

        double level = Amplitude(band.Level2);
        if (band.Kind == LayerBandKind.CopyWithNoise)
        {
            AddNoise(band, target, level, noise);
            return;
        }

        double sum = 0;
        for (int i = 0; i < limit; i++)
        {
            sum += target[i] * target[i];
        }

        if (sum > 0)
        {
            double gain = (band.IsInverted ? -level : level) / Math.Sqrt(sum / limit);
            for (int i = 0; i < width; i++)
            {
                target[i] *= gain;
            }
        }
    }

    // A copy with noise: the lines that are 0 take the noise table at their own places, scaled to the noise level, and the others share what is left of the band's level.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AddNoise(in LayerBand band, Span<double> target, double level, ReadOnlySpan<float> noise)
    {
        int width = target.Length;
        int reach = Math.Max(0, noise.Length - band.NoiseAt);
        int empty = 0;
        double noiseSum = 0;
        double keptSum = 0;
        for (int i = 0; i < width; i++)
        {
            if (target[i] == 0)
            {
                empty++;
                double n = i < reach ? noise[band.NoiseAt + i] : 0;
                noiseSum += n * n;
            }
            else
            {
                keptSum += target[i] * target[i];
            }
        }

        double share = (double)empty / width;
        double noiseLevel = Amplitude(band.NoiseLevel2);
        double noiseGain = noiseSum > 0 ? noiseLevel / Math.Sqrt(noiseSum / empty) : 0;
        double gain = keptSum > 0 ? (level - (share * noiseLevel)) / ((1 - share) * Math.Sqrt(keptSum / (width - empty))) : 0;
        if (band.IsInverted)
        {
            gain = -gain;
        }

        for (int i = 0; i < width; i++)
        {
            target[i] = target[i] == 0 ? (i < reach ? noise[band.NoiseAt + i] * noiseGain : 0) : target[i] * gain;
        }
    }
}
