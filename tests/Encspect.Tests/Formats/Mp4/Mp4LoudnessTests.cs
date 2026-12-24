using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Mp4;

// The reserved values of the ludt box (ISO/IEC 23003-4 Tables A.50 to A.52) in boxes built here: which raise mp4.loudness-reserved and how the value reads.
public class Mp4LoudnessTests
{
    // One AAC track with a tlou box of version 1 and one entry: no peaks, the given measurement system of the true peak and one measurement.
    private static byte[] Movie(int truePeakSystem, int method, int value, int system)
    {
        byte[] entry = [0, 0, 0, 0, 0, 0, (byte)(truePeakSystem << 4), 1, (byte)method, (byte)value, (byte)(system << 4)];
        byte[] trak = Mp4Builder.Trak(1, Mp4Builder.AacEntry(), Mp4Builder.EmptyTables());
        byte[] udta = Mp4Builder.Box("udta", Mp4Builder.Box("ludt", Mp4Builder.Box("tlou", [1, 0, 0, 0, 1], entry)));
        return Mp4Builder.Join(Mp4Builder.Ftyp(), Mp4Builder.Box("moov", Mp4Builder.Mvhd(), Mp4Builder.Box("trak", trak[8..], udta)));
    }

    private static IEnumerable<Node> Nodes(Node node) => node.Children.SelectMany(Nodes).Prepend(node);

    [Theory]
    [InlineData(0, 7, 31, 0, "111 dB SPL", false)]
    [InlineData(0, 7, 32, 0, "32 (reserved)", true)]
    [InlineData(0, 7, 200, 0, "200 (reserved)", true)]
    [InlineData(0, 8, 2, 0, "2 (small room, flat monitor)", false)]
    [InlineData(0, 8, 3, 0, "3 (reserved)", true)]
    [InlineData(0, 8, 200, 0, "200 (reserved)", true)]
    [InlineData(6, 1, 139, 6, "-23.00 LUFS", false)]
    [InlineData(0, 1, 139, 7, "-23.00 LUFS", true)]
    [InlineData(0, 1, 139, 12, "-23.00 LUFS", true)]
    [InlineData(0, 1, 139, 15, "-23.00 LUFS", true)]
    [InlineData(12, 1, 139, 0, "-23.00 LUFS", true)]
    [InlineData(15, 1, 139, 0, "-23.00 LUFS", true)]
    public void ReservedValuesAreReported(int truePeakSystem, int method, int value, int system, string shown, bool isReserved)
    {
        Report report = Analyzer.CreateDefault().Analyze("loudness.m4a", new MemoryStream(Movie(truePeakSystem, method, value, system)));

        Node stored = Assert.Single(Nodes(report.Root), n => n.Name == "Method Value");
        Assert.Equal(shown, stored.Value?.ToString());
        Assert.Equal(isReserved, report.Findings.Any(f => f.Code == "mp4.loudness-reserved"));
    }
}
