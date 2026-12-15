using Encspect.Core;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Encspect.Tests.Core;

// The format data of SBR that AAC's and mp3PRO's band replication share, held to the values the generator wrote from libxaac
// (scripts/fixtures/make_sbr_tables.py, whose --check compares them with libxaac's own) and the Huffman tables of
// scripts/fixtures/aac_tables.py (check_aac_tables.py), without a checkout. Changed only by regenerating them.
public class SbrFormatDataTests
{
    private static string Hash<T>(params ReadOnlySpan<T> values)
        where T : unmanaged => Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(values)));

    [Fact]
    public void TheQmfPrototypeIs640IntegersOf31Bits()
    {
        ReadOnlySpan<int> q31 = SbrFormatData.QmfQ31;

        Assert.Equal(640, q31.Length);
        Assert.Equal("984ab244c371982900418025a44f88a9fe60dcf57aaa71d3303890b1386cb8f5", Hash(q31));
    }

    [Fact]
    public void TheNoiseTableIs512ComplexValuesInTheUnitSquare()
    {
        ReadOnlySpan<double> noise = SbrFormatData.Noise;

        Assert.Equal(1024, noise.Length);
        foreach (double value in noise)
        {
            Assert.InRange(value, -1.0, 1.0);
        }

        Assert.Equal("1716bb21a3a8da0eb948f2f884510f9295929b2842ff434c3a441ebdc83b39dc", Hash(noise));
    }

    [Fact]
    public void TheTenHuffmanCodebooksAreThoseOfTheSpecification()
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, 121, SbrFormatData.THuffmanEnv15Codes, SbrFormatData.THuffmanEnv15Bits);
        Append(hash, 121, SbrFormatData.FHuffmanEnv15Codes, SbrFormatData.FHuffmanEnv15Bits);
        Append(hash, 49, SbrFormatData.THuffmanEnvBal15Codes, SbrFormatData.THuffmanEnvBal15Bits);
        Append(hash, 49, SbrFormatData.FHuffmanEnvBal15Codes, SbrFormatData.FHuffmanEnvBal15Bits);
        Append(hash, 63, SbrFormatData.THuffmanEnv30Codes, SbrFormatData.THuffmanEnv30Bits);
        Append(hash, 63, SbrFormatData.FHuffmanEnv30Codes, SbrFormatData.FHuffmanEnv30Bits);
        Append(hash, 25, SbrFormatData.THuffmanEnvBal30Codes, SbrFormatData.THuffmanEnvBal30Bits);
        Append(hash, 25, SbrFormatData.FHuffmanEnvBal30Codes, SbrFormatData.FHuffmanEnvBal30Bits);
        Append(hash, 63, SbrFormatData.THuffmanNoise30Codes, SbrFormatData.THuffmanNoise30Bits);
        Append(hash, 25, SbrFormatData.THuffmanNoiseBal30Codes, SbrFormatData.THuffmanNoiseBal30Bits);

        Assert.Equal("38dd3b0496db08f67ab9f7ea0554031b938afbf10758a281a99169c556e71996", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static void Append(IncrementalHash hash, int length, ReadOnlySpan<uint> codes, ReadOnlySpan<byte> bits)
    {
        Assert.Equal(length, codes.Length);
        Assert.Equal(length, bits.Length);
        hash.AppendData(MemoryMarshal.AsBytes(codes));
        hash.AppendData(bits);
    }
}
