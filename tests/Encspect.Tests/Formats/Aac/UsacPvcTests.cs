using System.Security.Cryptography;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The prediction of eSBR's predictive vector coding (SbrPvc), on a fixed synthetic low band.
public class UsacPvcTests
{
    private static float[] Low()
    {
        float[] low = new float[SbrPvc.Slots * 32];
        var random = new Random(11);
        for (int i = 0; i < low.Length; i++)
        {
            low[i] = (float)(random.NextDouble() * 4000.0 * (1 + (i % 32)));
        }

        return low;
    }

    private static float[] Run(int mode, int[] ids, int firstBand)
    {
        var pvc = new SbrPvc();
        float[] output = new float[SbrPvc.Slots * 64];
        pvc.Process(mode, shortSmoothing: false, ids, firstBand, 0, Low(), output);
        return output;
    }

    // A frame that reuses the id of the frame before (-1) predicts as the frame that names it.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AReusedIdPredictsAsThePreviousIdDoes(int mode)
    {
        int[] named = Enumerable.Repeat(40, SbrPvc.Slots).ToArray();
        int[] reused = Enumerable.Repeat(-1, SbrPvc.Slots).ToArray();
        var pvc = new SbrPvc { PreviousId = 40 };
        float[] a = new float[SbrPvc.Slots * 64];
        pvc.Process(mode, false, reused, 20, 0, Low(), a);

        Assert.Equal(Run(mode, named, 20), a);
        Assert.Equal(40, pvc.PreviousId);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ThePredictionIsFiniteAndRepeatable(int mode)
    {
        int[] ids = Enumerable.Range(0, SbrPvc.Slots).Select(t => (t * 7) % 128).ToArray();

        float[] first = Run(mode, ids, 18);

        Assert.All(first, v => Assert.True(float.IsFinite(v)));
        Assert.Equal(first, Run(mode, ids, 18));
        Assert.Contains(first, v => v != 0);
    }

    // A low band whose energies overflow single precision (a crafted stream) still predicts finite energies.
    [Theory]
    [InlineData(1, float.MaxValue)]
    [InlineData(2, float.MaxValue)]
    [InlineData(1, float.PositiveInfinity)]
    [InlineData(2, float.PositiveInfinity)]
    public void AHugeLowBandPredictsFiniteEnergies(int mode, float energy)
    {
        float[] low = Enumerable.Repeat(energy, SbrPvc.Slots * 32).ToArray();
        int[] ids = Enumerable.Range(0, SbrPvc.Slots).Select(t => (t * 7) % 128).ToArray();
        var pvc = new SbrPvc();
        float[] output = new float[SbrPvc.Slots * 64];

        pvc.Process(mode, false, ids, 24, 0, low, output);

        Assert.All(output, v => Assert.True(float.IsFinite(v) && v >= 0));
    }

    // The kernel's raw output is pinned: a change of its arithmetic changes the decoded PCM of every PVC stream.
    [Fact]
    public void ThePredictionMatchesItsPinnedHash()
    {
        int[] ids = Enumerable.Range(0, SbrPvc.Slots).Select(t => (t * 7) % 128).ToArray();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (int mode in new[] { 1, 2 })
        {
            float[] output = Run(mode, ids, 18);
            byte[] bytes = new byte[output.Length * 4];
            Buffer.BlockCopy(output, 0, bytes, 0, bytes.Length);
            hash.AppendData(bytes);
        }

        Assert.Equal("734930a2a4bb5636c4e9bf8707ac109ba512a6b9ff2d9280a1224013aa64a0b2", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }
}
