using Encspect.Formats.Aac;

namespace Encspect.Tests.Formats.Aac;

// The writer's name of an MP4 tool atom: FAAC 3.0's front end writes its settings after the version ("faac-3.0" is the tag git describe
// names), and the name keeps them whole; any other text stays at the 64 characters of a name.
public class FaacToolAtomTests
{
    [Theory]
    [InlineData("FAAC 3.0.0 (faac-3.0), ABR 128kbps, 44100Hz, cutoff 19293Hz, LC")]
    [InlineData("FAAC 3.0.0 (faac-3.0), VBR quality 200, 44100Hz, cutoff 16537Hz, LC, stereo L/R, no TNS, no PNS")]
    [InlineData("FAAC 2.2.0 (6acbe23)")]
    public void TheFaacToolAtomIsShownWhole(string text) => Assert.Equal(text, AacEncoder.WriterName(text));

    [Fact]
    public void ALongTextThatIsNotAFaacToolAtomIsCut() =>
        Assert.Equal(64, AacEncoder.WriterName("FAAC settings, " + new string('x', 120)).Length);

    [Fact]
    public void ATextWithoutTheParenthesizedTagIsCutLikeAnyOther() =>
        Assert.Equal(64, AacEncoder.WriterName("FAAC 3.0.0, VBR quality 200, 44100Hz, cutoff 16537Hz, LC, stereo L/R, no TNS, no PNS").Length);

    [Fact]
    public void ACutNeverSplitsASurrogatePair()
    {
        string name = AacEncoder.WriterName("FAAC 3.0.0 (faac-3.0), " + new string('x', 136) + "\U0001F600");
        Assert.Equal(159, name.Length);
        Assert.False(char.IsHighSurrogate(name[^1]));
    }

    [Fact]
    public void AFaacToolAtomIsCutAtItsOwnLimit() =>
        Assert.Equal(160, AacEncoder.WriterName("FAAC 3.0.0 (faac-3.0), " + new string('x', 300)).Length);
}
