using System.Diagnostics;
using Encspect.Formats.Aac.Decoding;
using Encspect.Tests.Host;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.Aac;

// The weight of the prediction of predictive vector coding (UsacFrameDecoder.PvcUnits an output sample of a PVC frame) against the costliest call of SbrPvc.Process, at the FLAC reference's time per
// unit. Alone (the ComplexityTests collection) and in the nightly run only, like the other timing tests.
[Collection(nameof(ComplexityTests))]
[Trait("Category", "Nightly")]
public class UsacPvcWorkTests(ITestOutputHelper output)
{
    [Fact]
    public void ThePredictionStaysWithinTheWeight()
    {
        float[] low = new float[SbrPvc.Slots * 32];
        var random = new Random(3);
        for (int i = 0; i < low.Length; i++)
        {
            low[i] = (float)random.NextDouble() * 1e6f;
        }

        int[] ids = Enumerable.Range(0, SbrPvc.Slots).Select(t => (t * 37) % 128).ToArray();
        float[] result = new float[SbrPvc.Slots * 64];
        double worst = 0;
        foreach (int mode in new[] { 1, 2 })
        {
            foreach (bool shortSmoothing in new[] { false, true })
            {
                var pvc = new SbrPvc();
                double best = double.MaxValue;
                for (int round = 0; round < 5; round++)
                {
                    var clock = Stopwatch.StartNew();
                    for (int frame = 0; frame < 200; frame++)
                    {
                        pvc.Process(mode, shortSmoothing, ids, 20, 0, low, result);
                    }

                    best = Math.Min(best, clock.Elapsed.TotalSeconds * 1e9 / 200 / 2048);
                }

                worst = Math.Max(worst, best);
            }
        }

        double reference = Encspect.Tests.Decoding.DecoderWorkTests.ReferenceRoundNanosecondsPerUnit();
        double units = worst / reference;
        output.WriteLine($"The prediction takes {worst:F2} ns a sample, {units:F1} units at {reference:F3} ns a unit; the weight is {UsacFrameDecoder.PvcUnits}.");
        Assert.True(units <= UsacFrameDecoder.PvcUnits * 2.0, $"The prediction costs {units:F1} units a sample against the weight of {UsacFrameDecoder.PvcUnits}.");
    }
}
