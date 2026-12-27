using System.Buffers.Binary;
using Encspect.Tests.Formats.Asf;

namespace Encspect.Tests.Formats.Matroska;

// A Matroska file cut short between two blocks of a Cluster: only the Segment's stated size shows that audio is missing.
public class MatroskaCutEndTests
{
    private const double Lsb = 1.0 / 32768;

    // The four media objects of 1,536 bytes of an ASF file of WMA Professional's 32 kbit/s mode, whose last frames of output need the next one, in an A_MS/ACM track.
    [Fact]
    public void WhatIsMeasuredAtTheEndOfACutFileIsTheWholeFilesDecode()
    {
        (byte[] file, int lastBlocks) = Build(4, []);

        (Dictionary<(long, int), double> whole, _, _) = AsfCutEndTests.Decode(file);
        (Dictionary<(long, int), double> written, List<(long First, long Length)> held, _) = AsfCutEndTests.Decode(file[..^lastBlocks]);

        (long, int)[] measured = [.. written.Keys.Where(k => !held.Any(h => k.Item1 >= h.First && k.Item1 < h.First + h.Length))];
        Assert.NotEmpty(measured);
        Assert.All(measured, k => Assert.InRange(written[k], whole[k] - Lsb, whole[k] + Lsb));
    }

    // A cut in the Cues or Tags, which follow the last Cluster, has lost no audio: the Segment's stated size alone is no sign of that.
    [Fact]
    public void AFileCutAfterItsLastClusterHasTheWholeFilesTail()
    {
        (byte[] file, _) = Build(2, MatroskaBuilder.Element(0x1C53BB6B, new byte[64]));

        (Dictionary<(long, int), double> whole, _, _) = AsfCutEndTests.Decode(file);
        (Dictionary<(long, int), double> cut, _, _) = AsfCutEndTests.Decode(file[..^32]);

        Assert.Equal(whole.Count, cut.Count);
    }

    // A file of the first count media objects with what follows the Cluster, and the bytes that its blocks from the third on and what follows take.
    private static (byte[] File, int LastBlocks) Build(int count, byte[] after)
    {
        byte[] asf = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", "external-windows-wma10pro-cbr-32k-vdrums.wma"));
        int stream = asf.AsSpan().IndexOf(new byte[] { 0x91, 0x07, 0xDC, 0xB7, 0xB7, 0xA9, 0xCF, 0x11 });
        byte[] waveFormat = asf[(stream + 78)..(stream + 78 + BinaryPrimitives.ReadInt32LittleEndian(asf.AsSpan(stream + 64)))];
        int data = asf.AsSpan().IndexOf(new byte[] { 0x36, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11 });

        // Each packet of 1,565 bytes holds one payload: 28 bytes of headers, the media object and a byte of padding.
        byte[][] blocks = [.. Enumerable.Range(0, count).Select(i => MatroskaBuilder.SimpleBlock(1, i * 512, asf[(data + 50 + (i * 1565) + 28)..(data + 50 + (i * 1565) + 28 + 1536)]))];
        byte[] audio = MatroskaBuilder.Element(0xE1, MatroskaBuilder.Unsigned(0x9F, 2));
        byte[] entry = MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_MS/ACM"), MatroskaBuilder.Element(0x63A2, waveFormat), audio);
        byte[] body = MatroskaBuilder.Concat(MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, entry), MatroskaBuilder.Cluster(0, blocks), after);

        // The Segment states its size, as a finished file does (the builder's own states none).
        byte[] size = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(size, (1L << 56) | (uint)body.Length);
        return (MatroskaBuilder.Concat(MatroskaBuilder.Header(), [0x18, 0x53, 0x80, 0x67], size, body), blocks.Skip(2).Sum(b => b.Length) + after.Length);
    }
}
