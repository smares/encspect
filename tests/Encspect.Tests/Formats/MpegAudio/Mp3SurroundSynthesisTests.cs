using System.Security.Cryptography;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Tests.Formats.MpegAudio;

// MP3 Surround's transforms and synthesis (docs/design/mp3-surround.md, "Synthesis"). The expected values follow from the definitions there.
public class Mp3SurroundSynthesisTests
{
    private const int Set = SurroundSynthesis.SetSamples;

    private static double[] Noise(int count, int seed)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => random.NextDouble() - 0.5)];
    }

    [Fact]
    public void The_forward_transform_is_the_discrete_Fourier_transform_and_the_inverse_restores_the_input()
    {
        double[] input = Noise(SurroundKernels.Length, 1);
        var real = new double[SurroundKernels.Bins];
        var imaginary = new double[SurroundKernels.Bins];
        var work = new double[SurroundKernels.Length];
        SurroundKernels.Forward(input, real, imaginary, work);
        for (int k = 0; k < SurroundKernels.Bins; k += 7)
        {
            double re = 0;
            double im = 0;
            for (int n = 0; n < input.Length; n++)
            {
                double angle = -2 * Math.PI * k * n / SurroundKernels.Length;
                re += input[n] * Math.Cos(angle);
                im += input[n] * Math.Sin(angle);
            }

            Assert.Equal(re, real[k], 1e-9);
            Assert.Equal(im, imaginary[k], 1e-9);
        }

        var output = new double[SurroundKernels.Length];
        SurroundKernels.Inverse(real, imaginary, output, work);
        for (int n = 0; n < input.Length; n++)
        {
            Assert.Equal(input[n], output[n], 1e-12);
        }
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void The_weights_of_the_bands_add_up_to_one_at_every_bin(int rate)
    {
        SurroundWeights weights = SurroundWeights.For(rate);
        var total = new double[SurroundKernels.Bins];
        for (int b = 0; b < SurroundSyntax.Bands; b++)
        {
            ReadOnlySpan<float> of = weights.Of(b);
            for (int k = 0; k < of.Length; k++)
            {
                total[weights.First(b) + k] += of[k];
            }
        }

        Assert.All(total, t => Assert.Equal(1.0, t, 1e-6));
    }

    // The weights are computed with DetMath, so they are the same on every platform: the hash pins them.
    [Fact]
    public void The_weights_are_pinned()
    {
        var bytes = new List<byte>();
        foreach (int rate in new[] { 44100, 48000 })
        {
            SurroundWeights weights = SurroundWeights.For(rate);
            for (int b = 0; b < SurroundSyntax.Bands; b++)
            {
                bytes.AddRange(BitConverter.GetBytes(weights.First(b)));
                foreach (float value in weights.Of(b))
                {
                    bytes.AddRange(BitConverter.GetBytes(BitConverter.SingleToInt32Bits(value)));
                }
            }
        }

        Assert.Equal("91124e8068504c4a98b7fcf5e37675d2a4ef44d0318b933feab1197dd535186b", Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant());
    }

    // A set without a usable element: left and right are the downmix, one set later, and the other channels are silent.
    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void Without_an_element_the_downmix_comes_out_one_set_later(int rate)
    {
        var synthesis = new SurroundSynthesis(rate);
        float[] left = [.. Noise(8 * Set, 2).Select(v => (float)v)];
        float[] right = [.. Noise(8 * Set, 3).Select(v => (float)v)];
        var output = new float[SurroundSynthesis.Channels * Set];
        for (int s = 0; s < 8; s++)
        {
            synthesis.Synthesize(left.AsSpan(s * Set, Set), right.AsSpan(s * Set, Set), default, 0, 0, output, Set);
            if (s >= 2)
            {
                for (int n = 0; n < Set; n++)
                {
                    Assert.Equal(left[((s - 1) * Set) + n], output[n], 1e-5);
                    Assert.Equal(right[((s - 1) * Set) + n], output[Set + n], 1e-5);
                }
            }

            Assert.All(output.AsSpan(2 * Set).ToArray(), v => Assert.Equal(0f, v));
        }
    }

    // The back channels lag 27 ms behind the front ones: an impulse in the downmix, with every channel at the same level, comes out of the back channels that much later.
    [Theory]
    [InlineData(44100, 1190)]
    [InlineData(48000, 1296)]
    public void The_back_channels_lag_behind_the_front_ones(int rate, int delay)
    {
        var synthesis = new SurroundSynthesis(rate);
        Assert.Equal(delay, synthesis.BackDelay);
        var levels = new short[SurroundSyntax.LevelParameters * SurroundSyntax.Bands];
        Array.Fill(levels, (short)8);
        const int Sets = 8;
        var input = new float[Sets * Set];
        input[(2 * Set) + 100] = 0.5f;
        var front = new float[Sets * Set];
        var back = new float[Sets * Set];
        var output = new float[SurroundSynthesis.Channels * Set];
        for (int s = 0; s < Sets; s++)
        {
            synthesis.Synthesize(input.AsSpan(s * Set, Set), input.AsSpan(s * Set, Set), levels, 0x3F, 1.0, output, Set);
            output.AsSpan(0, Set).CopyTo(front.AsSpan(s * Set));
            output.AsSpan(4 * Set, Set).CopyTo(back.AsSpan(s * Set));
        }

        int Peak(float[] x) => Array.IndexOf(x, x.MaxBy(Math.Abs));
        Assert.Equal((3 * Set) + 100, Peak(front), 2.0);
        Assert.Equal(Peak(front) + delay, Peak(back), 2.0);
    }
}
