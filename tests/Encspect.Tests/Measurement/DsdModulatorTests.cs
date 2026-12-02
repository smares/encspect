using Encspect.Core;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Measurement;

// The converter on the bits of a known modulator (docs/design/dsd-to-pcm.md, "Checks"): the converted output, against the input sine, matches in level and in phase at zero lag, and the
// error in the audio band is far under the signal.
public class DsdModulatorTests
{
    private const int Cycles = 46;
    private const int Window = 8192;

    private static (double[] Output, int First) Convert(long bitRate, Func<long, double> input, int outputs)
    {
        DsdPlan plan = DsdPlan.TryCreate(bitRate, out _)!;
        int bytesPerOutput = plan.BytesPerOutput;
        byte[] bytes = DsdModulator.Modulate(input, (outputs + (2 * (plan.SupportBytes / bytesPerOutput + 8))) * bytesPerOutput);
        var values = new Dictionary<long, float>();
        var converter = new DsdConverter(plan, 1, CancellationToken.None, (_, _, _) => { }, block =>
        {
            for (int i = 0; i < block.Length; i++)
            {
                values[block.Position + i] = block.Floats[i];
            }

            return true;
        }, _ => true);
        int[] planar = bytes.Select(b => (int)b).ToArray();
        converter.Write(0, planar.Length, planar.Length, planar);
        long first = values.Keys.Min() + 4;
        return (Enumerable.Range(0, outputs).Select(i => (double)values[first + i]).ToArray(), (int)first);
    }

    [Theory]
    [InlineData(2_822_400)]
    [InlineData(5_644_800)]
    public void TheConvertedSineMatchesTheInputInLevelAndPhaseAndTheAudioBandErrorIsFarUnderIt(long bitRate)
    {
        DsdPlan plan = DsdPlan.TryCreate(bitRate, out _)!;
        int bitsPerOutput = plan.Decimation;
        double w = 2 * Math.PI * Cycles / (Window * (double)bitsPerOutput);
        (double[] y, int first) = Convert(bitRate, i => 0.5 * Math.Sin(w * i), Window);

        double re = 0;
        double im = 0;
        for (int n = 0; n < Window; n++)
        {
            double angle = 2 * Math.PI * Cycles * n / Window;
            re += y[n] * Math.Cos(angle);
            im += y[n] * Math.Sin(angle);
        }

        double amplitude = 2 * Math.Sqrt((re * re) + (im * im)) / Window;
        Assert.InRange(20 * Math.Log10(amplitude / 0.5), -0.01, 0.01);

        // Output n stands for the middle of byte n * BytesPerOutput: the bit time 8 * n * BytesPerOutput + 3.5.
        double phase = Math.Atan2(re, im);
        double expected = w * ((8.0 * first * plan.BytesPerOutput) + 3.5);
        double difference = Math.IEEERemainder(phase - expected, 2 * Math.PI);
        Assert.InRange(difference, -0.002, 0.002);

        // The error in 20 Hz to 20 kHz against the signal, from the spectrum of the difference to the ideal sine.
        double[] error = new double[Window];
        for (int n = 0; n < Window; n++)
        {
            error[n] = y[n] - (0.5 * Math.Sin(w * ((8.0 * (first + n) * plan.BytesPerOutput) + 3.5)));
        }

        double inBand = 0;
        int last = (int)(20000.0 * Window / plan.OutputRate);
        for (int bin = 1; bin <= last; bin++)
        {
            double bre = 0;
            double bim = 0;
            for (int n = 0; n < Window; n++)
            {
                double angle = 2 * Math.PI * bin * n / Window;
                bre += error[n] * Math.Cos(angle);
                bim += error[n] * Math.Sin(angle);
            }

            inBand += ((bre * bre) + (bim * bim)) * 2.0 / ((double)Window * Window);
        }

        double signal = 0.5 * 0.5 / 2;
        Assert.True(10 * Math.Log10(signal / inBand) >= 90, $"the error in the audio band is {10 * Math.Log10(signal / inBand):F1} dB under the signal");
    }
}
