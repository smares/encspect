using System.Diagnostics;
using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Tags.Id3;

// What an ID3v2 tag states about gain and loudness, in tags built here: the costs a crafted tag must not reach and the limits.
public class Id3v2StatedLevelTests
{
    private static byte[] Syncsafe(int value) => [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];

    private static byte[] Audio() => [.. Enumerable.Repeat<byte[]>([0xFF, 0xFB, 0x10, 0x00, 0x00, 0x00, 0x01, 0x90, .. new byte[96]], 8).SelectMany(b => b)];

    // An ID3v2.4 tag of one frame repeated, in front of a few MPEG frames.
    private static Report Analyze(string id, byte[] content, int count)
    {
        byte[] frame = [.. Encoding.ASCII.GetBytes(id), .. Syncsafe(content.Length), 0, 0, .. content];
        var tag = new MemoryStream();
        tag.Write("ID3"u8);
        tag.Write([4, 0, 0, .. Syncsafe(frame.Length * count)]);
        for (int i = 0; i < count; i++)
        {
            tag.Write(frame);
        }

        tag.Write(Audio());
        tag.Position = 0;
        return Analyzer.CreateDefault().Analyze("test.mp3", tag);
    }

    // Every frame is invalid (no terminating zero byte, or a frame that ends before its bits), and the pass over the frames must not search the findings
    // for each one: at 100,000 frames such a search took most of a minute, the pass without it a few seconds. The bound is wide on purpose.
    [Theory]
    [InlineData("RVA2", "id3v2.rva2-invalid")]
    [InlineData("RVAD", "id3v2.rvad-invalid")]
    public void ManyInvalidVolumeFramesTakeTimeInProportionToTheirNumber(string id, string code)
    {
        const int Count = 100_000;
        var watch = Stopwatch.StartNew();
        Report report = Analyze(id, "a"u8.ToArray(), Count);
        watch.Stop();

        Assert.Equal(Count, report.Findings.Where(f => f.Code == code).Sum(f => f.Count));
        Assert.Empty(Assert.Single(report.Streams).StatedLevels);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"{Count} frames took {watch.Elapsed.TotalSeconds:F0} s");
    }

    // Section 4.12 of ID3v2.3.0 lets the peak fields be left out where nothing follows the volume changes; a part of a peak is still a frame that ends early.
    [Theory]
    [InlineData(new byte[] { 3, 16, 0, 0x80, 0, 0x80 }, false)]
    [InlineData(new byte[] { 3, 16, 0, 0x80, 0, 0x80, 0 }, true)]
    public void AVolumeAdjustmentMayLeaveOutItsPeaks(byte[] content, bool isInvalid)
    {
        Report report = Analyze("RVAD", content, 1);

        Assert.Equal(isInvalid, report.Findings.Any(f => f.Code == "id3v2.rvad-invalid"));
        Assert.Equal(isInvalid, !Names(report.Root).Contains("Relative Volume Change, Left"));
    }

    private static IEnumerable<string> Names(Node node) => node.Children.SelectMany(Names).Prepend(node.Name);

    // The frame declares five bytes more than the tag holds, so its "-6.52 dB" ends after "-6.": no gain of -6 dB.
    [Fact]
    public void AValueTheTagCutsShortStatesNoGain()
    {
        byte[] content = [0, .. "replaygain_track_gain\0-6.52 dB"u8];
        byte[] frame = [.. "TXXX"u8, .. Syncsafe(content.Length), 0, 0, .. content[..^5]];
        byte[] file = [.. "ID3"u8, 4, 0, 0, .. Syncsafe(frame.Length), .. frame, .. Audio()];

        Report report = Analyzer.CreateDefault().Analyze("test.mp3", new MemoryStream(file));

        Assert.Contains(report.Findings, f => f.Code == "id3v2.frame-too-large");
        Assert.Empty(Assert.Single(report.Streams).StatedLevels);
    }

    // A comment in UTF-16 (encoding 1, a byte order mark before the description and the text) gives the same words and peak as one in Latin-1.
    [Fact]
    public void ACommentInUtf16IsReadAsITunNorm()
    {
        static byte[] Utf16(string text) => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)];
        byte[] content = [1, (byte)'e', (byte)'n', (byte)'g', .. Utf16("iTunNORM"), 0, 0, .. Utf16(" 1 2 3 4 5 6 4000 2000 9 A")];

        Report report = Analyze("COMM", content, 1);

        StatedLevel peak = Assert.Single(Assert.Single(report.Streams).StatedLevels);
        Assert.Equal((StatedQuantity.Peak, -602, "iTunNORM"), (peak.Quantity, peak.Lowest, peak.Field));
        Assert.DoesNotContain(report.Findings, f => f.Code == "id3v2.itunnorm-invalid");
    }
}
