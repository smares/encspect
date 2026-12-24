using Encspect.Core;

namespace Encspect.Tests.Core;

// The text forms of what a tag states (docs/design/stated-gain.md, "The routes"). The expected values are worked out by hand from the forms.
public class StatedLevelTextTests
{
    [Theory]
    [InlineData("+1.5 dB", 150)]
    [InlineData("-6.50dB", -650)]
    [InlineData(" 2 DB ", 200)]
    [InlineData("-4.10", -410)]
    [InlineData("1.005", 101)]
    [InlineData("-1.005", -100)]
    [InlineData("-1.0051", -101)]
    [InlineData("-0.005", 0)]
    [InlineData("1000000 dB", 100_000_000)]
    public void AGainIsReadInHundredths(string text, int hundredths)
    {
        Assert.True(StatedLevelText.TryGain(text, out int read));
        Assert.Equal(hundredths, read);
    }

    [Theory]
    [InlineData("")]
    [InlineData("dB")]
    [InlineData("loud")]
    [InlineData("1,5 dB")]
    [InlineData("--1")]
    [InlineData("1e3")]
    [InlineData("1000001")]
    public void ATextThatIsNoGainIsNotRead(string text) => Assert.False(StatedLevelText.TryGain(text, out _));

    [Fact]
    public void AReferenceNamesItsUnit()
    {
        Assert.True(StatedLevelText.TryReference("89.0 dB", out LevelReference spl));
        Assert.Equal(new LevelReference(8900, "dB SPL"), spl);
        Assert.True(StatedLevelText.TryReference("-18.00 LUFS", out LevelReference lufs));
        Assert.Equal(new LevelReference(-1800, "LUFS"), lufs);
        Assert.False(StatedLevelText.TryReference("89", out _));
    }

    [Fact]
    public void APeakIsAFractionWithoutASign()
    {
        Assert.True(StatedLevelText.TryPeak("0.5", out double half));
        Assert.Equal(0.5, half);
        Assert.True(StatedLevelText.TryPeak("1.000000", out double full));
        Assert.Equal(1.0, full);
        Assert.True(StatedLevelText.TryPeak("0", out double none));
        Assert.Equal(0.0, none);
        Assert.False(StatedLevelText.TryPeak("-0.5", out _));
    }

    // RFC 7845 section 5.2.1.
    [Theory]
    [InlineData("0", true, 0)]
    [InlineData("+00256", true, 256)]
    [InlineData("-32768", true, -32768)]
    [InlineData("32767", true, 32767)]
    [InlineData("32768", false, 0)]
    [InlineData("-32769", false, 0)]
    [InlineData("", false, 0)]
    [InlineData("+", false, 0)]
    [InlineData("0000001", false, 0)]
    [InlineData(" 12", false, 0)]
    [InlineData("0x1", false, 0)]
    public void AnR128ValueIsAnIntegerOfAtMostSixCharacters(string text, bool isRead, int value)
    {
        Assert.Equal(isRead, StatedLevelText.TryR128(text, out int q78));
        Assert.Equal(value, q78);
    }

    [Theory]
    [InlineData("abcd", 4, "abcd")]
    [InlineData("abcde", 4, "abcd…")]
    [InlineData("abc\U0001F600", 4, "abc…")]
    public void AQuotedTextIsCutWithoutSplittingACharacter(string text, int length, string quoted) => Assert.Equal(quoted, StatedLevelText.Quoted(text, length));

    private static StatedLevelText.ReplayGain Read(StatedLevelList into, params (string Key, string Value)[] fields)
    {
        var replayGain = new StatedLevelText.ReplayGain("tag");
        var node = new Node("Field", 0, 1);
        foreach ((string key, string value) in fields)
        {
            replayGain.Add(key, value, () => node);
        }

        replayGain.AddTo(into);
        return replayGain;
    }

    [Fact]
    public void AReferenceThatFollowsTheGainsIsTheirs()
    {
        var levels = new StatedLevelList();

        Read(levels, ("replaygain_track_gain", "1 dB"), ("REPLAYGAIN_REFERENCE_LOUDNESS", "-18 LUFS"));

        Assert.Equal(new LevelReference(-1800, "LUFS"), Assert.Single(levels.Items).Reference);
    }

    [Theory]
    [InlineData("-6.50 dB\0")]
    [InlineData("-6.50 dB                                                                      ")]
    [InlineData("-6.50000000000000000000000000000000000000000000000000000000000000000000000000 dB")]
    public void ALongValueOrATerminatorDoesNotHideAGain(string value)
    {
        var levels = new StatedLevelList();

        StatedLevelText.ReplayGain read = Read(levels, ("REPLAYGAIN_TRACK_GAIN", value));

        Assert.Equal(-650, Assert.Single(levels.Items).Lowest);
        Assert.Equal(0, read.InvalidCount);
    }

    [Fact]
    public void AValueOfMoreThan1024CharactersIsNotRead()
    {
        var levels = new StatedLevelList();

        StatedLevelText.ReplayGain read = Read(levels, ("REPLAYGAIN_TRACK_GAIN", "1." + new string('0', 1023)));

        Assert.Empty(levels.Items);
        Assert.Equal(1, read.InvalidCount);
    }

    // Fields past what a tag may list count as entries left out, and only the unreadable ones as unreadable.
    [Fact]
    public void EveryFieldPastTheLimitIsCounted()
    {
        var levels = new StatedLevelList(StatedLevel.MaxPerTag);

        StatedLevelText.ReplayGain read = Read(levels,
            [("REPLAYGAIN_TRACK_GAIN", "loud"), .. Enumerable.Repeat(("REPLAYGAIN_TRACK_GAIN", "1 dB"), 2000)]);

        Assert.Equal((64, 1936), (levels.Items.Count, levels.Omitted));
        Assert.Equal(1, read.InvalidCount);
        Assert.StartsWith("REPLAYGAIN_TRACK_GAIN holds \"loud\"", read.InvalidMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void TenHexadecimalWordsAreReadWithTheirPlaces()
    {
        Assert.True(StatedLevelText.TryITunNorm(" 1 2 3 4 5 6 0000510b 0000511F 9 A\0 ", out StatedLevelText.ITunNormWords words));
        Assert.Equal((1, 1, 1L), words[0]);
        Assert.Equal((13, 8, 0x510BL), words[6]);
        Assert.Equal(7, words.PeakWord);
    }

    [Fact]
    public void APeakOfZeroStatesNone()
    {
        Assert.True(StatedLevelText.TryITunNorm("1 2 3 4 5 6 0 0 9 A", out StatedLevelText.ITunNormWords words));
        Assert.Null(words.PeakWord);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1 2 3 4 5 6 7 8 9")]
    [InlineData("1 2 3 4 5 6 7 8 9 A B")]
    [InlineData("1 2 3 4 5 6 7 8 9 G")]
    [InlineData("1 2 3 4 5 6 7 8 9 000000001")]
    [InlineData("1,2 3 4 5 6 7 8 9 A B")]
    public void ATextThatIsNotTenWordsIsNotITunNorm(string text) => Assert.False(StatedLevelText.TryITunNorm(text, out _));
}
