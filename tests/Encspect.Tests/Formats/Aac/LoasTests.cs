using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

public class LoasTests
{
    // The LOAS fixtures hold access units of the MP4 fixtures named here (aac_latm_fixtures.py), so they decode to the same samples.
    [Theory]
    [InlineData("aac/latm/external-ffmpeg-lc.loas", "aac/fdkaac-lc.m4a")]
    [InlineData("aac/latm/external-ffmpeg-he-v2.loas", "aac/fdkaac-he-v2-hierarchical.m4a")]
    [InlineData("aac/latm/lc.loas", "aac/fdkaac-lc.m4a")]
    [InlineData("aac/latm/he-v2.loas", "aac/fdkaac-he-v2-hierarchical.m4a")]
    [InlineData("aac/latm/usac.loas", "aac/xaac-fd-mono.m4a")]
    [InlineData("aac/latm/eld.loas", "aac/xaac-eld-v2-48-512.m4a")]
    [InlineData("aac/latm/version-1-subframes.loas", "aac/fdkaac-lc.m4a")]
    [InlineData("aac/latm/two-programs.loas", "aac/fdkaac-lc.m4a")]
    public void AccessUnitsDecodeAsInTheirMp4Fixture(string loas, string mp4)
    {
        float[] read = Samples(loas);
        float[] source = Samples(mp4);

        // The MP4 file presents its samples from after the priming its edit list states; the LOAS stream has no such statement.
        int? shift = Enumerable.Range(0, 8192).Cast<int?>().FirstOrDefault(s => Matches(read, source, s!.Value));

        Assert.NotNull(shift);
    }

    [Fact]
    public void ASingleFrameBeforeOtherBytesIsNotClaimed()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac/latm/lc.loas"));
        int length = 3 + (((file[1] & 0x1F) << 8) | file[2]);

        Assert.NotEqual("LOAS", Format([.. file.AsSpan(0, length), .. new byte[64]]));
    }

    [Fact]
    public void SyncWordsWithoutAChainAreNotClaimed()
    {
        var file = new byte[4096];
        for (int i = 0; i + 3 <= file.Length; i += 64)
        {
            (file[i], file[i + 1], file[i + 2]) = (0x56, 0xE0, 0x20);
        }

        Assert.NotEqual("LOAS", Format(file));
    }

    [Fact]
    public void EveryCutOfAFileProducesAReport()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac/latm/version-1-subframes.loas"));
        for (int length = 0; length < file.Length; length += 7)
        {
            Report report = Analyze(file[..length]);

            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        }
    }

    private static Report Analyze(byte[] file) => VorbisStreams.Decode(file, "test.loas").Report;

    private static string? Format(byte[] file) => Analyze(file).Root.Value?.ToString();

    private static float[] Samples(string fixture)
    {
        (_, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture)), fixture);
        return [.. sink.Blocks.SelectMany(b => b.Channels[0])];
    }

    // Whether read's samples from shift on are source's, over all that both hold, and that is more than half of read's.
    private static bool Matches(float[] read, float[] source, int shift)
    {
        int length = Math.Min(read.Length - shift, source.Length);
        return length > read.Length / 2 && read.AsSpan(shift, length).SequenceEqual(source.AsSpan(0, length)) && source.AsSpan(0, length).ContainsAnyExcept(0f);
    }
}
