using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// The limits of aac.header-rate-not-core: an ADTS header that states SBR's output rate where it has to state the core's (ISO/IEC 14496-3 1.6.5.3).
public class AacHeaderRateTests
{
    // The frames of the Windows Sink Writer's HE-AAC ADTS file, whose headers state 44100 Hz over a core of 22050 Hz. Frames 17 to 19 and 31 (from 0) can be read at
    // either rate, the others only at the core's.
    private static readonly byte[][] Frames = Split(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "windows-he-adts-sinkwriter-st44.aac")));

    private static byte[][] Split(byte[] data)
    {
        var frames = new List<byte[]>();
        for (int at = 0; at < data.Length;)
        {
            int length = ((data[at + 3] & 3) << 11) | (data[at + 4] << 3) | (data[at + 5] >> 5);
            frames.Add(data[at..(at + length)]);
            at += length;
        }

        return [.. frames];
    }

    private static Report Analyze(IEnumerable<byte[]> frames)
    {
        using var stream = new MemoryStream(frames.SelectMany(f => f).ToArray());
        return Analyzer.CreateDefault().Analyze("rate.aac", stream);
    }

    private static string? Warning(Report report) => report.Findings.FirstOrDefault(f => f.Code == "aac.header-rate-not-core")?.Message;

    private static byte[][] Mix(int bad, int good) => [.. Frames[..bad], .. Enumerable.Range(0, good).Select(i => Frames[17 + (i % 3)])];

    [Fact]
    public void EightReadableBlocksAreNeeded()
    {
        Assert.Null(Warning(Analyze(Frames[..7])));
        Assert.NotNull(Warning(Analyze(Frames[..8])));
    }

    [Fact]
    public void HalfOfTheBlocksHaveToFailAtTheStatedRate()
    {
        Assert.NotNull(Warning(Analyze(Mix(4, 4))));
        Assert.Null(Warning(Analyze(Mix(3, 5))));
    }

    [Fact]
    public void ABlockThatDoesNotEndAtItsLastByteAtHalfTheRateRulesItOut()
    {
        byte[][] frames = Frames[..16].Select(f => f.ToArray()).ToArray();
        byte[] longer = [.. frames[9], 0];
        int length = longer.Length;
        longer[3] = (byte)((longer[3] & 0xFC) | (length >> 11));
        longer[4] = (byte)(length >> 3);
        longer[5] = (byte)((longer[5] & 0x1F) | ((length & 7) << 5));
        frames[9] = longer;
        Assert.Null(Warning(Analyze(frames)));
    }

    // Plain AAC LC whose header states twice its rate: the blocks fail there and read at half, but none holds SBR data.
    [Fact]
    public void PlainAacLcIsNotSaidToStateTheOutputRate()
    {
        byte[][] frames = Split(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "apple-lc-adts-cbr-st44.aac")));
        foreach (byte[] frame in frames)
        {
            // sampling_frequency_index 1, 88200 Hz.
            frame[2] = (byte)((frame[2] & 0xC3) | (1 << 2));
        }

        Assert.Null(Warning(Analyze(frames)));
    }

    // Implicit SBR with the core's rate in the header, the valid way.
    [Theory]
    [InlineData("apple-he-adts-cbr-st44.aac")]
    [InlineData("faac-2.2-he-adts.aac")]
    public void HeAacThatStatesTheCoresRateHasNoWarning(string name)
    {
        string path = Directory.GetFiles(Path.Combine(Fixtures.FixtureDirectory, "aac"), name, SearchOption.AllDirectories).Single();
        Report report = Analyze([File.ReadAllBytes(path)]);
        Assert.Null(Warning(report));
        Assert.Contains(report.Findings, f => f.Code == "aac.implicit-sbr");
    }

    [Theory]
    [InlineData("windows-he-adts-sinkwriter-st44.aac", false)]
    [InlineData("windows-hev2-adts-sinkwriter-st44.aac", true)]
    public void TheWarningNamesParametricStereoOnlyWhereABlockCarriesItAndReplacesTheSbrExplanations(string name, bool parametric)
    {
        Report report = Analyze([File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name))]);
        string warning = Warning(report)!;
        Assert.Equal(parametric, warning.Contains("parametric stereo", StringComparison.Ordinal));
        Assert.Contains("lasts twice as long", warning, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Findings, f => f.Code is "aac.implicit-sbr" or "aac.sbr-inconsistent" or "aac.sbr-data-sparse");
    }
}
