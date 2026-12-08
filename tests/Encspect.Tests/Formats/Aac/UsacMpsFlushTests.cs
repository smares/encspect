using System.Reflection;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// Recursive states below 1e-30 are zero at the start of each unit (CLAUDE.md, the lossy decoders' determinism rules).
public class UsacMpsFlushTests
{
    [Fact]
    public void StatesBelowTheThresholdAreZeroAndLargerOnesStay()
    {
        UsacMpsConfig config = new(2, false, false, null, 0, 0, 0, 0, 0, false);
        var decoder = new UsacMpsDecoder(config, false, 32);
        float[] small = Field(decoder, "_smoothOut");
        float[] lattice = Field(decoder, "_stateRe");
        float[] energy = Field(decoder, "_periodEnergy");
        small[3] = 1e-35f;
        lattice[5] = -1e-31f;
        energy[1] = 1e-29f;
        decoder.FlushStates();
        Assert.Equal(0f, small[3]);
        Assert.Equal(0f, lattice[5]);
        Assert.Equal(1e-29f, energy[1]);
    }

    private static float[] Field(UsacMpsDecoder decoder, string name) => (float[])typeof(UsacMpsDecoder).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(decoder)!;
}
