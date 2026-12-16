using System.Security.Cryptography;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The format tables of the HE-AAC decoder (SbrFormatData.cs in Core.Abstractions, SbrTableData.cs, PsTableData.cs) come from libxaac through scripts/fixtures/make_sbr_tables.py and make_ps_tables.py, whose --check the
// CI job of the AAC cross-checks runs against the pinned libxaac checkout. These tests hold AAC's single-precision tables (those derived from SbrFormatData and the others the generators write) to hashes without a checkout; SbrFormatDataTests holds the shared full-precision data.
public class AacSbrTablesTests
{
    private static string Hash(float[] values)
    {
        byte[] bytes = new byte[values.Length * 4];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    [Fact]
    public void TheQmfPrototypeHas640CoefficientsWithSymmetricMagnitudes()
    {
        float[] c = SbrTableData.Qmf;

        Assert.Equal(640, c.Length);
        Assert.Equal(0f, c[0]);
        for (int n = 1; n < 640; n++)
        {
            Assert.Equal(MathF.Abs(c[n]), MathF.Abs(c[640 - n]));
        }

        Assert.Equal(-0.0005525285378098488f, c[1]);
    }

    [Fact]
    public void TheNoiseTableHoldsThe512ComplexPhasesInTheUnitSquare()
    {
        float[] v = SbrTableData.Noise;

        Assert.Equal(1024, v.Length);
        Assert.All(v, x => Assert.InRange(x, -1f, 1f));
        Assert.Equal(-0.99948153278296f, v[0]);
        Assert.Equal(-0.59483417516607f, v[1]);
    }

    // Changed only by regenerating the files (make_sbr_tables.py, make_ps_tables.py), whose --check compares them with libxaac's.
    [Fact]
    public void TheTablesAreThoseTheGeneratorsWrote()
    {
        Assert.Equal("49ded33391a73b5b80511b30e376af9fbd3992acc06ae432e3181054a460eef3", Hash(SbrTableData.Qmf));
        Assert.Equal("277ba07c489ee955e3f91d31341aeb3501d1d79b43855b19dcf28c5122331d0e", Hash(SbrTableData.Qmf24));
        Assert.Equal("9ff10a78f3ef0e1d0ba27a423a1e16d30edd016279222ee0ac8308ce1d65aa4f", Hash(SbrTableData.Noise));
        Assert.Equal("8ce32ecdffcdd58a54e5a36aa608985d058536bffb7ed83e694668d0c5cc0aeb", PsHash());
    }

    // The harmonic transposer's tables (SbrTransposerTableData.cs, make_sbr_transposer_tables.py).
    [Fact]
    public void TheTransposerTablesAreThoseTheGeneratorWrote()
    {
        Assert.Equal("6fec4ebd14feca014d02e584ca6d583c7cff3014c14c8891fcf8ecdb58a7285c", Hash(SbrTransposerTableData.Window));
        Assert.Equal("67db35bedb00f7f360daf76edffe26102bff6dbaa32e04cb8283be38bfb39c9d", Hash(SbrTransposerTableData.CosineTransQmf));
        Assert.Equal("c8ad273f0fdd7c3b8d3dfc02d2f318e80e717208aaf16dc012a845518b5dfebc", Hash(SbrTransposerTableData.PhaseCosine));
        Assert.Equal("e9d888ab0ef850d0857c8d2bf5688e1d2d9ffd8568f1fb7fd469cb24d01f0e2a", Hash(SbrTransposerTableData.PhaseSine));
        Assert.Equal("53cdae724dbd4740b239fd7115f9c366e532e245fc98d5e285291f6fcfbe4391", Hash(SbrTransposerTableData.CrossProduct2));
        Assert.Equal("dff114c335940ff269e9d59e8a4075e9be45ced648f5c25ade084068b0caa892", Hash(SbrTransposerTableData.CrossProduct3));
        Assert.Equal("3cddf053686cf9411bd6c66982dabe92112367cea923c33d6ba49538e3d66e3b", Hash(SbrTransposerTableData.CrossProduct4));
        Assert.Equal("40f226c097c7686c2e6ce09f203906116f68bf77ff61987b4f18abb6a437574d", Hash(SbrTransposerTableData.CrossProduct41));
        Assert.Equal("fce0fcbcd3672ac85064fae1feea69b13dbe640ae1a0922210ab8940994427a4", Hash(SbrTransposerTableData.SelectCase));
        Assert.Equal("4fe73cabc4e845cd6e4d509939ff87394399e1d2be0d6fbc9a09079da20eaab7", Hash(SbrTransposerTableData.StartBandToSynthesisStart.Select(i => (float)i).ToArray()));
    }

    // PVC's tables (SbrPvcTableData.cs, make_sbr_pvc_tables.py).
    [Fact]
    public void ThePvcTablesAreThoseTheGeneratorWrote()
    {
        Assert.Equal("fa680858bb725ed4001d643a4061269111d085711b52da96268fc0f3c26f15a2", Hash(SbrPvcTableData.Window4));
        Assert.Equal("5610e82d0e27b73a4766fc148d4f37a77487e7620f14a8ee403899e0610604a0", Hash(SbrPvcTableData.Window16));
        Assert.Equal("850c23adcc12e93dd5d93725dfce3078f8fc7f934f05bb9ee634b69e5e849637", Hash(SbrPvcTableData.Window3));
        Assert.Equal("465a767a24399fa5b6430fcad08c9045129a07af36b5db578bc4b0ab97786169", Hash(SbrPvcTableData.Window12));
        Assert.Equal("add770faa686b5f00bbc82ac5239003e1004e8bf22f8fb254f3519ce8a573a20", Hash(SbrPvcTableData.First1.Select(i => (float)i).ToArray()));
        Assert.Equal("5f3214ef3c3814ca34bfac062c1e95597a7e85d7c8d973696757b65fe55ab3d8", Hash(SbrPvcTableData.Second1.Select(i => (float)i).ToArray()));
        Assert.Equal("8f36261a7fda1f0c0cc6de3b6f06b2f7f9ae7775b13149099659ec10c7fc9bf0", Hash(SbrPvcTableData.First2.Select(i => (float)i).ToArray()));
        Assert.Equal("7e882769532d722b0be951c6941d810e13f5fb17a45b48b999e4d4a1993ccb6b", Hash(SbrPvcTableData.Second2.Select(i => (float)i).ToArray()));
        Assert.Equal(3 * 3 * 8, SbrPvcTableData.First1.Length);
        Assert.Equal(128 * 8, SbrPvcTableData.Second1.Length);
        Assert.Equal(3 * 3 * 6, SbrPvcTableData.First2.Length);
        Assert.Equal(128 * 6, SbrPvcTableData.Second2.Length);
    }

    private static string PsHash()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var field in typeof(PsTableData).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            hash.AppendData(System.Text.Encoding.ASCII.GetBytes(field.Name));
            if (field.GetValue(null) is float[] floats)
            {
                byte[] bytes = new byte[floats.Length * 4];
                Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length);
                hash.AppendData(bytes);
            }
            else if (field.GetValue(null) is int[] ints)
            {
                byte[] bytes = new byte[ints.Length * 4];
                Buffer.BlockCopy(ints, 0, bytes, 0, bytes.Length);
                hash.AppendData(bytes);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
