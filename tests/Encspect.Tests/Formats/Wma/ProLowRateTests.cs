using Encspect.Formats.Wma;

namespace Encspect.Tests.Formats.Wma;

// The forms of the 32 kbit/s mode's extended header that are refused (docs/design/wma-pro-decoding.md, "What Encspect refuses"), on hand-written bits: a frame of 8 tiles of 256 lines
// in one subframe.
public class ProLowRateTests
{
    // The superframe bit and the 74 constant bits, a start line of 96 with no offset, and the 8 bits that end the header.
    private const string Constant = "101000000001100001000101110111000000000000001110010001000000011000000101011";
    private const string Header = Constant + "0" + "0" + "10100000";

    [Fact]
    public void AHeaderWithNoFurtherPartsIsRead()
    {
        (LowRateRefusal refusal, ProLowRateReader reader) = Read(Header + "0");
        Assert.Equal(LowRateRefusal.None, refusal);
        Assert.Equal(LowRateStatus.Read, reader.Status);
        Assert.Equal(96, reader.StartLine);
    }

    [Fact]
    public void BeforeTheFirstSuperframeHeaderNothingIsRead()
    {
        (LowRateRefusal refusal, ProLowRateReader reader) = Read("0" + "1111");
        Assert.Equal(LowRateRefusal.None, refusal);
        Assert.Equal(LowRateStatus.AfterLoss, reader.Status);
    }

    [Theory]
    // A constant bit of the superframe header inverted.
    [InlineData("111000000001100001000101110111000000000000001110010001000000011000000101011" + "00" + "10100000" + "0", LowRateRefusal.SuperframeHeader)]
    // A start line of 240 or more.
    [InlineData(Constant + "1" + "111111111111111111" + "0" + "10100000" + "0", LowRateRefusal.SuperframeHeader)]
    // Stereo: the first bit 1 and no tile with parameters.
    [InlineData(Header + "1" + "00000000", LowRateRefusal.Stereo)]
    // Parameters in another tile than the middle one.
    [InlineData(Header + "1" + "11" + "0000000000000000000000000000000000000000", LowRateRefusal.Stereo)]
    // The middle tile's set predicted from a frame that is not there.
    [InlineData(Header + "1" + "0000" + "11" + "000" + "000000000000000000000000000000", LowRateRefusal.Stereo)]
    // Upper band: no tile covered.
    [InlineData(Header + "0" + "111" + "00000000" + "1", LowRateRefusal.UpperBand)]
    // A parameter update.
    [InlineData(Header + "0" + "10" + "1" + "1", LowRateRefusal.UpperBand)]
    // A first-level bit of 0.
    [InlineData(Header + "0" + "10" + "0" + "0" + "0" + "1", LowRateRefusal.UpperBand)]
    public void AFormNotSeenIsRefused(string bits, LowRateRefusal expected)
    {
        (LowRateRefusal refusal, ProLowRateReader reader) = Read(bits);
        Assert.Equal(expected, refusal);
        Assert.Equal(LowRateStatus.AfterLoss, reader.Status);
    }

    [Theory]
    // A parameter update.
    [InlineData("1" + "1", 0)]
    // Pairs of bands: 4 bands (v = 0) joined into 2.
    [InlineData("1" + "0" + "000" + "00000" + "1", 0)]
    // A first-level bit of 0.
    [InlineData("1" + "0" + "000" + "00001" + "0", 0)]
    // A start at the end of the extension's range.
    [InlineData("1" + "0" + "000" + "00001" + "1" + "0000000000000000000000000000000000", 1984)]
    public void ACodingExtensionInAFormNotSeenIsRefused(string bits, int ends)
    {
        // No stereo parameters, and the flag of the extension, which the subframe has since it sends coefficients.
        (LowRateRefusal refusal, _) = Read(Header + "0" + bits, sends: true, ends: ends);
        Assert.Equal(LowRateRefusal.Coding, refusal);
    }

    [Fact]
    public void ASecondChannelThatSendsIsRefused()
    {
        (LowRateRefusal refusal, _) = Read(Header + "0", secondChannel: true);
        Assert.Equal(LowRateRefusal.SecondChannel, refusal);
    }

    [Fact]
    public void AHeaderThatEndsInsideAPartIsRefused()
    {
        (LowRateRefusal refusal, _) = Read(Header + "1" + "0000" + "11" + "11");
        Assert.NotEqual(LowRateRefusal.None, refusal);
    }

    [Fact]
    public void BitsLeftAfterAPartThatIsNotTheUpperBandAreRefused()
    {
        (LowRateRefusal refusal, _) = Read(Header + "1" + "0000000" + "1", final: false);
        Assert.NotEqual(LowRateRefusal.None, refusal);
    }

    private static (LowRateRefusal, ProLowRateReader) Read(string text, bool final = true, bool sends = false, int ends = 0, bool secondChannel = false)
    {
        var data = new byte[((text.Length + 7) / 8) + 8];
        for (int i = 0; i < text.Length; i++)
        {
            data[i / 8] |= (byte)((text[i] - '0') << (7 - (i % 8)));
        }

        var tiles = new (int At, int Size, bool Coded)[8];
        for (int i = 0; i < tiles.Length; i++)
        {
            tiles[i] = (i * 256, 256, false);
        }

        var reader = new ProLowRateReader();
        reader.StartFrame();
        reader.Read(new Bits(data), text.Length, 2048, first: true, final, sends, ends, secondChannel, codingSeen: false, tiles, new LowRateCoding(), out _);
        return (reader.Refusal, reader);
    }
}
