using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The delay the report states as "SBR Delay" (BlockLog.SbrDelay), measured on Encspect's own QMF chain: a band limited signal goes through the analysis and the synthesis alone, and the output is
// compared with the same signal at the output rate, shifted by the delay. The standard SBR's figures are those of ISO/IEC 14496-3 Table 1.34; the low delay SBR's have no clause and are pinned here.
public class SbrDelayTests
{
    [Theory]
    [InlineData(1024, false, false, 962)]
    [InlineData(960, false, false, 962)]
    [InlineData(1024, false, true, 481)]
    [InlineData(512, true, false, 64.5)]
    [InlineData(480, true, false, 64.5)]
    [InlineData(512, true, true, 32)]
    [InlineData(480, true, true, 32)]
    public void TheQmfChainDelaysByTheStatedSamples(int lines, bool lowDelay, bool downsampled, double delay)
    {
        var element = new SbrElement(48000, lines, lowDelay, downsampled);
        int ratio = downsampled ? 1 : 2;
        const int Frames = 12;
        double[] frequencies = [0.0031, 0.0107, 0.0193, 0.0271, 0.0419];
        double Signal(double t) => frequencies.Select((f, i) => Math.Sin((2 * Math.PI * f * t) + (i * 1.3))).Sum() / 8;
        var result = new float[Frames * lines * ratio];
        var block = new float[lines];
        for (int frame = 0; frame < Frames; frame++)
        {
            for (int i = 0; i < lines; i++)
            {
                block[i] = (float)Signal((frame * lines) + i);
            }

            element.Process(block, 0, lines, default);
            element.Synthesize(0, element.Real(0), element.Imaginary(0), result.AsSpan(frame * lines * ratio, lines * ratio));
        }

        AssertDelay(result, ratio, Signal, delay);
    }

    // Low delay SBR in a stream with low delay MPEG Surround runs in that tool's filter bank (ISO/IEC 14496-3 4.6.20.4), whose synthesis the upmix does.
    [Theory]
    [InlineData(512, false, 256.5)]
    [InlineData(480, false, 256.5)]
    [InlineData(512, true, 128)]
    [InlineData(480, true, 128)]
    public void TheQmfChainOfLowDelayMpegSurroundDelaysByTheStatedSamples(int lines, bool downsampled, double delay)
    {
        var element = new SbrElement(48000, lines, lowDelay: true, downsampled, isLdMps: true);
        var synthesis = new SbrQmf(isLdMps: true);
        int ratio = downsampled ? 1 : 2;
        int bands = downsampled ? 32 : 64;
        const int Frames = 12;
        double[] frequencies = [0.0031, 0.0107, 0.0193, 0.0271, 0.0419];
        double Signal(double t) => frequencies.Select((f, i) => Math.Sin((2 * Math.PI * f * t) + (i * 1.3))).Sum() / 8;
        var result = new float[Frames * lines * ratio];
        var block = new float[lines];
        var slot = new float[64];
        for (int frame = 0; frame < Frames; frame++)
        {
            for (int i = 0; i < lines; i++)
            {
                block[i] = (float)Signal((frame * lines) + i);
            }

            element.Process(block, 0, lines, default);
            for (int l = 0; l < lines / 32; l++)
            {
                synthesis.SynthesizeMps(element.Real(0).Slice(l * 64, bands), element.Imaginary(0).Slice(l * 64, bands), slot, bands);
                for (int k = 0; k < bands; k++)
                {
                    result[(frame * lines * ratio) + (l * bands) + k] = slot[k] * SbrElement.OutputScale;
                }
            }
        }

        AssertDelay(result, ratio, Signal, delay);
    }

    private static void AssertDelay(float[] result, int ratio, Func<double, double> signal, double delay)
    {
        double Error(double shift) => Enumerable.Range(3000, result.Length - 3000).Average(n => Math.Pow(result[n] - signal((n - shift) / ratio), 2));
        double stated = Error(delay);
        Assert.True(stated < 1e-6, $"error {stated:E3}");
        Assert.True(Error(delay - 0.5) > 100 * stated);
        Assert.True(Error(delay + 0.5) > 100 * stated);
    }

    // eSBR's banks at the three ratios, with and without harmonic SBR: UsacFrameDecoder.SbrReach is the delay rounded up, which is how far into the next block a left-out one reaches.
    [Theory]
    [InlineData(3, 32, 1024, false, 962)]
    [InlineData(3, 32, 1024, true, 3010)]
    [InlineData(2, 24, 768, false, 962.75)]
    [InlineData(2, 24, 768, true, 3010.75)]
    [InlineData(1, 16, 1024, false, 1348)]
    [InlineData(1, 16, 1024, true, 5444)]
    public void TheEsbrChainDelaysByWithinItsReach(int ratioIndex, int bands, int lines, bool harmonic, double delay)
    {
        var element = new SbrElement(48000, lines, false, false, true, harmonic, bands);
        double ratio = 64.0 / bands;
        int size = lines / bands * 64;
        const int Frames = 12;
        double[] frequencies = [0.0031, 0.0107, 0.0193, 0.0271, 0.0419];
        double Signal(double t) => frequencies.Select((f, i) => Math.Sin((2 * Math.PI * f * t) + (i * 1.3))).Sum() / 8;
        var result = new float[Frames * size];
        var block = new float[lines];
        for (int frame = 0; frame < Frames; frame++)
        {
            for (int i = 0; i < lines; i++)
            {
                block[i] = (float)Signal((frame * lines) + i);
            }

            element.Process(block, 0, lines, default);
            element.Synthesize(0, element.Real(0), element.Imaginary(0), result.AsSpan(frame * size, size));
        }

        double Error(double shift) => Enumerable.Range(3 * size, result.Length - (3 * size)).Average(n => Math.Pow(result[n] - Signal((n - shift) / ratio), 2));
        double stated = Error(delay);
        Assert.True(stated < 1e-5, $"error {stated:E3}");
        Assert.True(Error(delay - 0.5) > 10 * stated);
        Assert.True(Error(delay + 0.5) > 10 * stated);
        Assert.Equal((int)Math.Ceiling(delay), UsacFrameDecoder.SbrReach(ratioIndex, harmonic, false));
    }
}
