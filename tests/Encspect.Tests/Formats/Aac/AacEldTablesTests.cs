using System.Security.Cryptography;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The format tables of ER AAC ELD (EldTableData.cs) come from the tables ISO/IEC 14496-3:2009 prints (scripts/fixtures/make_eld_tables.py, which reads a private copy of the text, so its --check
// is run by hand). These tests hold the committed file to the shape and the values the tables have.
public class AacEldTablesTests
{
    private static string Hash(float[] values)
    {
        byte[] bytes = new byte[values.Length * 4];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    [Theory]
    [InlineData(512, 2048)]
    [InlineData(480, 1920)]
    public void TheLowDelayWindowHasFourFramesAndStartsWithAFourthOfAFrameOfZeros(int lines, int length)
    {
        float[] window = lines == 512 ? EldTableData.Window512 : EldTableData.Window480;

        Assert.Equal(length, window.Length);
        Assert.All(window.Take(lines / 4), v => Assert.Equal(0f, v));
        Assert.NotEqual(0f, window[lines / 4]);
        Assert.True(window.Max() > 1f && window.Max() < 1.1f);
    }

    [Fact]
    public void TheComplexLowDelayFilterBankWindowHas640Coefficients()
    {
        Assert.Equal(640, EldTableData.Cldfb.Length);
        Assert.Equal(1.129580193872797e-002f, EldTableData.Cldfb[0]);
        Assert.Equal(2.353059744904218e-002f, EldTableData.Cldfb[1]);
    }

    [Fact]
    public void TheTablesAreThoseTheGeneratorWrote()
    {
        Assert.Equal("e59ad1d2d32b629728ab0d065c186236b9374d0955698d2ba46f36a2c6c06206", Hash(EldTableData.Window512));
        Assert.Equal("d09685b81272c3fec5477caaf3c9cb50fd6953befc4d574d4dc71d93b9a83621", Hash(EldTableData.Window480));
        Assert.Equal("028a928fd651f6d53aec821eaead870a74aaf63441db39982489115312b2808c", Hash(EldTableData.Cldfb));
    }
}
