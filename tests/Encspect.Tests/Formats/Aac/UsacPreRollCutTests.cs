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
            data[647 + (bit / 8)] ^= (byte)(0x80 >> (bit % 8));
        }

        Assert.Equal(Lines, First(data));
    }

    private static byte[] Read(string file) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", file));

    private static long First(byte[] data)
    {
        (Report report, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(data, "test.m4a");
        Assert.Contains(report.Findings, f => f.Code == "aac.usac-preroll-unit-invalid");
        return sink.Blocks.Min(b => b.Position);
    }
}
