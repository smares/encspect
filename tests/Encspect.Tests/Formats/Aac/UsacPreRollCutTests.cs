using Encspect.Core;

namespace Encspect.Tests.Formats.Aac;

// A pre-roll access unit whose auLen ends before the unit does (libxaac's encoder writes such lengths). Where its channel elements are whole, the decoder starts from it; where they are not, the
// state the first unit starts from is unknown, and its samples are not written (after a gap).
public class UsacPreRollCutTests
{
    private const int Lines = 1024;

    [Theory]
    [InlineData("xaac-fd-preroll-cut-fill.m4a", 0)]
    [InlineData("xaac-fd-preroll-cut-audio.m4a", Lines)]
    public void TheFirstUnitIsWrittenOnlyWhereThePreRollUnitsAudioIsWhole(string file, int first)
    {
        Assert.Equal(first, First(Read(file)));
    }

    // The same after damage: the last pre-roll unit's auLen, 511 bytes, damaged to 0, at the unit where decoding starts.
    [Fact]
    public void ADamagedPreRollUnitLeavesTheFirstUnitOut()
    {
        byte[] data = Read("xaac-fd-preroll-cut-fill.m4a");
        for (int bit = 4358; bit < 4367; bit++)
        {
            data[MediaData(data) + (bit / 8)] ^= (byte)(0x80 >> (bit % 8));
        }

        Assert.Equal(Lines, First(data));
    }

    // One flipped bit in a pre-roll unit's audio shifts the arithmetic decoding: every element still reads to its end and the unit breaks only in what is then taken for a later element.
    // The unit's state is not taken, since what follows the audio is no fill element cut in its own bytes (without that rule the first unit was measured, up to 24,000 LSB of 16 bits off).
    [Theory]
    [InlineData("xaac-fd-mono.m4a", 502, 2)]
    [InlineData("xaac-fd-1024.m4a", 322, 8)]
    [InlineData("xaac-drc-stereo.m4a", 483, 32)]
    [InlineData("xaac-esbr-copy-up.m4a", 676, 32)]
    public void APreRollUnitBrokenBehindItsAudioIsNotTaken(string file, int at, int mask)
    {
        byte[] data = Read(file);
        data[MediaData(data) + at] ^= (byte)mask;
        (Report report, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(data, "test.m4a");
        Assert.Contains(report.Findings, f => f.Code == "aac.usac-preroll-unit-invalid");
        Assert.True(sink.Blocks.Min(b => b.Position) > 0);
    }

    private static byte[] Read(string file) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", file));

    // Where the first access unit begins: the positions above count from there.
    private static int MediaData(byte[] data) => data.AsSpan().IndexOf("mdat"u8) + 4;

    private static long First(byte[] data)
    {
        (Report report, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(data, "test.m4a");
        Assert.Contains(report.Findings, f => f.Code == "aac.usac-preroll-unit-invalid");
        return sink.Blocks.Min(b => b.Position);
    }
}
