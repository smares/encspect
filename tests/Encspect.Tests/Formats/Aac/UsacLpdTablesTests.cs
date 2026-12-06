using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Encspect.Formats.Aac;

namespace Encspect.Tests.Formats.Aac;

// The tables of the linear prediction domain core (UsacLpdTableData.cs) come from libxaac through scripts/fixtures/make_usac_lpd_tables.py, whose --check CI runs; this pins what the file holds.
public class UsacLpdTablesTests
{
    [Fact]
    public void TheLpdTablesAreThoseTheGeneratorWrote()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (FieldInfo field in typeof(UsacLpdTableData).GetFields(BindingFlags.Public | BindingFlags.Static).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            hash.AppendData(System.Text.Encoding.ASCII.GetBytes(field.Name));
            hash.AppendData(MemoryMarshal.AsBytes(((Array)field.GetValue(null)!) switch
            {
                int[] values => values.AsSpan(),
                uint[] values => MemoryMarshal.Cast<uint, int>(values.AsSpan()),
                float[] values => MemoryMarshal.Cast<float, int>(values.AsSpan()),
                byte[] values => MemoryMarshal.Cast<byte, int>(values.AsSpan(0, values.Length & ~3)),
                _ => throw new InvalidOperationException(field.Name),
            }));
            if (field.GetValue(null) is byte[] bytes)
            {
                hash.AppendData(bytes.AsSpan(bytes.Length & ~3));
            }
        }

        string value = Convert.ToHexStringLower(hash.GetHashAndReset());
        Assert.True(value == "902fddb6c25187e68e62cd610d72335293b7ad0c2fd984c762f0b0344d4d1a9d", value);
    }

    [Fact]
    public void TheCodebooksHold256VectorsOfSixteenValues()
    {
        Assert.Equal(256 * 16, UsacLpdTableData.LsfCodebook.Length);
        Assert.Equal(256 * 16, UsacLpdTableData.LsfWeights.Length);
    }
}
