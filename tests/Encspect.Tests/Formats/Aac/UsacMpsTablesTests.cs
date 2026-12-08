using System.Reflection;
using System.Security.Cryptography;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The tables of the MPEG Surround decoder (Decoding/MpsTableData.cs) come from libxaac through scripts/fixtures/make_mps_tables.py, whose --check CI runs; this pins what the file holds.
public class UsacMpsTablesTests
{
    [Fact]
    public void TheMpsTablesAreThoseTheGeneratorWrote()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (FieldInfo field in typeof(MpsTableData).GetFields(BindingFlags.Public | BindingFlags.Static).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            hash.AppendData(System.Text.Encoding.ASCII.GetBytes(field.Name));
            AppendValue(hash, field.GetValue(null)!);
        }

        string value = Convert.ToHexStringLower(hash.GetHashAndReset());
        Assert.True(value == "51fd5ebbd6c375e5c3957259075a1da09001dba20b9dc8ee659b94c1df78f585", value);
    }

    [Fact]
    public void ThePredictionTablesHoldOneValueForEachBandOfTheProcessingGrid()
    {
        Assert.Equal(16 * 8 * 31, MpsTableData.PredictionWeight.Length);
        Assert.Equal(16 * 8 * 31, MpsTableData.PredictionBeta.Length);
    }

    private static void AppendValue(IncrementalHash hash, object value)
    {
        switch (value)
        {
            case Array array:
                foreach (object? item in array)
                {
                    AppendValue(hash, item!);
                }

                break;
            case float f:
                hash.AppendData(BitConverter.GetBytes(BitConverter.SingleToInt32Bits(f)));
                break;
            case int i:
                hash.AppendData(BitConverter.GetBytes(i));
                break;
            case short s:
                hash.AppendData(BitConverter.GetBytes(s));
                break;
            case byte b:
                hash.AppendData([b]);
                break;
            default:
                throw new InvalidOperationException(value.GetType().Name);
        }
    }
}
