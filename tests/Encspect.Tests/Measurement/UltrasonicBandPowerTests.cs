using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Measurement;

// Ultrasonic Band Power is a power on the scale where a full-scale sine reads 0 dB, so a signal reads alike at every sample rate (docs/design/spectral-analysis.md,
// "As built: Ultrasonic Band Power"): a bin-centered sine of amplitude 0.9 at a quarter of the sample rate, which reads 20 log 0.9 = -0.9 dB as a full-scale sine reads 0 dB, at 96 and at 192 kHz.
public class UltrasonicBandPowerTests
{
    private static UltrasonicBand Band(int rate, int fromHertz)
    {
        int length = rate * 3 / 2;
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            samples[i] = (float)(0.9 * (new[] { 0.0, 1.0, 0.0, -1.0 }[i % 4]));
        }

        var measurer = new StreamMeasurer(new PcmFormat(rate, 1, 32, SampleFormat.Float32), new MeasureOptions { Include = MeasurementKinds.Spectrum }, CancellationToken.None, _ => true);
        for (int at = 0; at < length; at += 4096)
        {
            int count = Math.Min(4096, length - at);
            measurer.Write(new PcmBlock(at, count, 1, count, samples.AsSpan(at, count)));
        }

        Assert.Null(measurer.Failure);
        StreamMeasurements m = measurer.Result(MeasurementStatus.Complete, null);
        return m.Spectrum!.UltrasonicBandPower!.Bands.Single(b => b.LowHertz == fromHertz);
    }

    [Fact]
    public void TheSameSineReadsTheSameAt96And192KilohertzAndAtItsPower()
    {
        int low = Band(96_000, 20_000).CombinedTenths;
        int high = Band(192_000, 40_000).CombinedTenths;

        Assert.InRange(Math.Abs(low - high), 0, 1);
        Assert.InRange(low, -12, -6);
    }
}
