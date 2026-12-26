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

    // Levels of 0 dB in every channel: the channels' gains are normalized and scaled to the power of the two downmix channels, so the six channels together carry it.
    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void Equal_levels_keep_the_total_power(int rate)
    {
        const int Sets = 100;
        float[] left = [.. Noise(Sets * Set, 4).Select(v => (float)v)];
        float[] right = [.. Noise(Sets * Set, 5).Select(v => (float)v)];
        double[] power = Powers(rate, left, right, Levels(8), 0x3F);

        double input = left.AsSpan(20 * Set).ToArray().Sum(v => (double)v * v) + right.AsSpan(20 * Set).ToArray().Sum(v => (double)v * v);
        Assert.Equal(1.0, power.Sum() / input, 0.05);
    }

    // A channel whose flag is off fades with the factor 576 / (0.01865 s) a set and is silent from the set where it has fallen below 0.001.
    [Fact]
    public void One_active_channel_leaves_the_others_silent()
    {
        const int Sets = 60;
        float[] left = [.. Noise(Sets * Set, 6).Select(v => (float)v)];
        float[] right = [.. Noise(Sets * Set, 7).Select(v => (float)v)];
        double[] power = Powers(44100, left, right, Levels(8), 0x20, from: 30);

        Assert.True(power[0] > 0);
        Assert.All(power.Skip(1), p => Assert.Equal(0.0, p));
    }

    // Index 12 of a level is (12 - 8) * 3 = 12 dB over front left, and back left, which takes the left downmix as front left does, is front left 10^(12 / 20) times as loud.
    [Fact]
    public void A_level_of_12_is_12_dB_over_front_left()
    {
        const int Sets = 60;
        const int Parameter = 3;
        float[] left = [.. Noise(Sets * Set, 8).Select(v => (float)v)];
        short[] levels = Levels(8);
        levels.AsSpan(Parameter * SurroundSyntax.Bands, SurroundSyntax.Bands).Fill(12);
        double[] power = Powers(44100, left, left, levels, 0x3F, from: 30);

        Assert.Equal(Math.Pow(10, 12.0 / 20), Math.Sqrt(power[4] / power[0]), 0.05);
    }

    private static short[] Levels(short index)
    {
        var levels = new short[SurroundSyntax.LevelParameters * SurroundSyntax.Bands];
        Array.Fill(levels, index);
        return levels;
    }

    // Each channel's power over the sets from the given one on; the back channels' delay moves a little of a stationary signal across the ends.
    private static double[] Powers(int rate, float[] left, float[] right, short[] levels, int active, int from = 20)
    {
        var synthesis = new SurroundSynthesis(rate);
        var output = new float[SurroundSynthesis.Channels * Set];
        var power = new double[SurroundSynthesis.Channels];
        for (int s = 0; s < left.Length / Set; s++)
        {
            synthesis.Synthesize(left.AsSpan(s * Set, Set), right.AsSpan(s * Set, Set), levels, active, 1.0, output, Set);
            for (int c = 0; s >= from && c < SurroundSynthesis.Channels; c++)
            {
                for (int n = 0; n < Set; n++)
                {
                    power[c] += (double)output[(c * Set) + n] * output[(c * Set) + n];
                }
            }
        }

        return power;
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

    // A smoothed level can lie on the half where it is rounded: bounds that are close but not equal are not done.
    [Fact]
    public void Bounds_are_done_only_when_they_are_equal()
    {
        var bounds = new SurroundBounds(new float[SurroundSynthesis.Channels, SurroundSyntax.Bands], new double[SurroundSynthesis.Channels]);
        bounds.Lose();
        bounds.Fade(0);
        // After 420 sets of a steady band the bounds are less than 0.001 dB apart.
        for (int set = 0; set < 420; set++)
        {
            for (int c = 0; c < SurroundSynthesis.Channels; c++)
            {
                bounds.Activity(c, 1, 0.5, out _);
                for (int b = 0; b < SurroundSyntax.Bands; b++)
                {
                    bounds.Level(c, b, 3, 1.0, 576f / 22050, out _);
                }
            }
        }

        Assert.False(bounds.IsDone());
    }
}
