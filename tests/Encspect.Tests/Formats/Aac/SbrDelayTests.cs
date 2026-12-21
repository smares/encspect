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

        double Error(double shift) => Enumerable.Range(3000, result.Length - 3000).Average(n => Math.Pow(result[n] - Signal((n - shift) / ratio), 2));
        double stated = Error(delay);
        Assert.True(stated < 1e-6, $"error {stated:E3}");
        Assert.True(Error(delay - 0.5) > 100 * stated);
        Assert.True(Error(delay + 0.5) > 100 * stated);
    }
}
