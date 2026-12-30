using System.Reflection;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The forward transform that long-term prediction needs (InverseMdct.Forward) against the sum ISO/IEC 14496-3 4.6.11.3.1 defines the inverse by, written out directly: the
// forward transform is its transpose.
public class AacTransformTests
{
    private static float[] Pattern(int length, int seed)
    {
        var values = new float[length];
        uint state = (uint)seed;
        for (int i = 0; i < length; i++)
        {
            state = (state * 1664525u) + 1013904223u;
            values[i] = ((state >> 8) / (float)(1 << 24)) - 0.5f;
        }

        return values;
    }

    [Theory]
    [InlineData(256)]
    [InlineData(2048)]
    [InlineData(1024)]
    [InlineData(960)]
    [InlineData(1920)]
    [InlineData(240)]
    public void TheForwardTransformIsTheTransposeOfTheInverse(int n)
    {
        int m = n / 2;
        float[] z = Pattern(n, 7);
        var transform = new InverseMdct(n, 1f);
        var actual = new float[m];
        transform.Forward(z, actual, 1f);

        for (int k = 0; k < m; k++)
        {
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                sum += z[i] * Math.Cos(Math.PI / m * (i + 0.5 + (m / 2.0)) * (k + 0.5));
            }

            Assert.Equal(sum, actual[k], 1e-3);
        }
    }

    // The windows of 1,024 and 960 samples of ER AAC LD (512 and 480 lines) and of 1,920 and 240 samples of frames of 960 samples (960 and 120 lines): the FFTs of 240, 480 and 60 points are 15
    // radix-2 FFTs of 16, 32 and 4 combined by direct sums.
    [Theory]
    [InlineData(256)]
    [InlineData(1024)]
    [InlineData(960)]
    [InlineData(1920)]
    [InlineData(240)]
    public void TheInverseTransformIsTheSumTheStandardDefines(int n)
    {
        int m = n / 2;
        float[] x = Pattern(m, 11);
        var transform = new InverseMdct(n, 1f);
        var actual = new float[n];
        transform.Transform(x, actual);

        for (int i = 0; i < n; i++)
        {
            double sum = 0;
            for (int k = 0; k < m; k++)
            {
                sum += x[k] * Math.Cos(Math.PI / m * (i + 0.5 + (m / 2.0)) * (k + 0.5));
            }

            Assert.Equal(sum, actual[i], 1e-3);
        }
    }

    // The determinism rules compile every float kernel optimized from the start (CLAUDE.md), so that no tier's code differs from another's.
    [Theory]
    [InlineData(typeof(FrameDecoder), "Synthesize")]
    [InlineData(typeof(FrameDecoder), "SynthesizeEld")]
    [InlineData(typeof(InverseMdct), "Dct4")]
    [InlineData(typeof(SbrTransposer), "ReplicateSpectrum")]
    [InlineData(typeof(PsDecoder), "BuildMix")]
    [InlineData(typeof(PsDecoder), "BuildMixB")]
    internal void AKernelIsOptimizedFromTheStart(Type type, string name)
    {
        MethodInfo method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic)!;

        Assert.True(method.MethodImplementationFlags.HasFlag(MethodImplAttributes.AggressiveOptimization));
    }
}
