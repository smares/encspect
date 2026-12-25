using Encspect.Formats.MpegAudio;
using Encspect.Formats.MpegAudio.Decoding;

namespace Encspect.Tests.Formats.MpegAudio;

// Layer III's inverse transforms and overlap-add against ISO/IEC 11172-3 2.4.3.4.10 computed directly: every block is windowed by its own window and added to the
// second half of the block before it, whatever the two types are.
public sealed class MpegBlockOverlapTests
{
    // A block as the standard names it, and whether its two lowest subbands are long ones (the mixed block flag).
    private static readonly (int Type, bool IsMixed)[] Blocks =
    [
        (0, false), (Layer3Syntax.StartBlockType, false), (Layer3Syntax.StopBlockType, false), (Layer3Syntax.ShortBlockType, false),
        (Layer3Syntax.StartBlockType, true), (Layer3Syntax.StopBlockType, true), (Layer3Syntax.ShortBlockType, true),
    ];

    [Fact]
    public void EveryBlockOverlapsWithItsOwnWindow()
    {
        var random = new Random(1);
        for (int first = 0; first < Blocks.Length; first++)
        {
            for (int second = 0; second < Blocks.Length; second++)
            {
                for (int third = 0; third < Blocks.Length; third++)
                {
                    Compare(random, [Blocks[first], Blocks[second], Blocks[third], (0, false)], $"{first} {second} {third}");
                }
            }
        }
    }

    private static void Compare(Random random, (int Type, bool IsMixed)[] blocks, string sequence)
    {
        var overlap = new float[9 * 32];
        var saved = new double[32, 18];
        int previousType = 0;
        int previousLongBands = 0;
        for (int b = 0; b < blocks.Length; b++)
        {
            (int type, bool isMixed) = blocks[b];
            var lines = new float[576];
            for (int i = 0; i < lines.Length; i++)
            {
                lines[i] = (float)((random.NextDouble() * 2) - 1) / 8;
            }

            var expected = new double[576];
            for (int band = 0; band < 32; band++)
            {
                double[] block = Direct(lines.AsSpan(18 * band, 18), isMixed && band < 2 ? 0 : type);
                for (int i = 0; i < 18; i++)
                {
                    expected[(18 * band) + i] = block[i] + saved[band, i];
                    saved[band, i] = block[18 + i];
                }
            }

            int longBands = isMixed ? 2 : 0;
            Layer3Kernels.ImdctGranule(lines, overlap, type, longBands, previousType, previousLongBands);
            previousType = type;
            previousLongBands = longBands;
            for (int i = 0; i < lines.Length; i++)
            {
                Assert.True(Math.Abs(lines[i] - expected[i]) < 2e-5, $"Blocks {sequence}, block {b}, subband {i / 18}, sample {i % 18}: {lines[i]} instead of {expected[i]}");
            }
        }
    }

    // The 36 windowed outputs of one subband's block: 18-line long transforms, or three 6-line ones (the lines of window w at w, w + 3, ...).
    private static double[] Direct(ReadOnlySpan<float> x, int type)
    {
        var output = new double[36];
        if (type == Layer3Syntax.ShortBlockType)
        {
            for (int w = 0; w < 3; w++)
            {
                for (int i = 0; i < 12; i++)
                {
                    double sum = 0;
                    for (int k = 0; k < 6; k++)
                    {
                        sum += x[(3 * k) + w] * Math.Cos(Math.PI / 24 * ((2 * i) + 7) * ((2 * k) + 1));
                    }

                    output[6 + (6 * w) + i] += sum * Math.Sin(Math.PI / 12 * (i + 0.5));
                }
            }

            return output;
        }

        for (int i = 0; i < 36; i++)
        {
            double sum = 0;
            for (int k = 0; k < 18; k++)
            {
                sum += x[k] * Math.Cos(Math.PI / 72 * ((2 * i) + 19) * ((2 * k) + 1));
            }

            output[i] = sum * Window(i, type);
        }

        return output;
    }

    private static double Window(int i, int type)
    {
        double sine = Math.Sin(Math.PI / 36 * (i + 0.5));
        if (type == Layer3Syntax.StartBlockType)
        {
            return i < 18 ? sine : i < 24 ? 1 : i < 30 ? Math.Sin(Math.PI / 12 * (i - 18 + 0.5)) : 0;
        }

        if (type == Layer3Syntax.StopBlockType)
        {
            return i < 6 ? 0 : i < 12 ? Math.Sin(Math.PI / 12 * (i - 6 + 0.5)) : i < 18 ? 1 : sine;
        }

        return sine;
    }
}
