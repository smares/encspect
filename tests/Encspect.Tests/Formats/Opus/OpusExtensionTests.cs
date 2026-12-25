using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Opus;

// The extensions in the padding of Opus packets (draft-ietf-mlcodec-opus-extension-07).
public class OpusExtensionTests
{
    // Extension 124 taking the rest of the padding after a short extension of ID 3.
    private static readonly byte[] Padding = [3 << 1, 124 << 1, 1, 2, 3, 4, 5];

    // A code 3 packet of one 20 ms CELT frame of 20 bytes, mono, with the given padding (below 255 bytes).
    private static byte[] Packet(byte[] padding) => [0xFB, 0x41, (byte)padding.Length, .. new byte[20], .. padding];

    private static Report Ogg(byte[] packet)
    {
        byte[] head = [.. "OpusHead"u8, 1, 1, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        byte[] data = new OggBuilder().Page(6, 0, 2, head).Page(6, 0, 0, [.. "OpusTags"u8, .. OggBuilder.VorbisComment("Encspect")]).Page(6, 960, 4, packet).Bytes;
        return Analyzer.CreateDefault().Analyze("extensions.opus", new MemoryStream(data));
    }

    private static Report Matroska(byte[] packet)
    {
        byte[] data = MatroskaBuilder.File(MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, MatroskaBuilder.OpusTrack(1)),
            MatroskaBuilder.Cluster(0, MatroskaBuilder.SimpleBlock(1, 0, packet)));
        return Analyzer.CreateDefault().Analyze("extensions.mka", new MemoryStream(data));
    }

    private static Report Mp4(byte[] packet)
    {
        byte[] entry = Mp4Builder.Box("Opus", new byte[6], [0, 1], new byte[8], [0, 1, 0, 16, 0, 0, 0, 0, 0xBB, 0x80, 0, 0],
            Mp4Builder.Box("dOps", [0, 1, 0x01, 0x38, 0, 0, 0xBB, 0x80, 0, 0, 0]));
        byte[] data = Mp4Builder.FileWithMoov(payload => Mp4Builder.Trak(1, entry, Mp4Builder.Stts(1, 960), Mp4Builder.Stsc(1), Mp4Builder.ConstantSizes(packet.Length, 1),
            Mp4Builder.ChunkOffsets([payload])), packet);
        return Analyzer.CreateDefault().Analyze("extensions.m4a", new MemoryStream(data));
    }

    private static IEnumerable<Node> Named(Node node, string name)
    {
        if (node.Name == name)
        {
            yield return node;
        }

        foreach (Node child in node.Children)
        {
            foreach (Node found in Named(child, name))
            {
                yield return found;
            }
        }
    }

    [Theory]
    [InlineData("ogg")]
    [InlineData("matroska")]
    [InlineData("mp4")]
    public void TheExtensionsAreNamedInEveryContainer(string container)
    {
        byte[] packet = Packet(Padding);
        Report report = container switch { "ogg" => Ogg(packet), "matroska" => Matroska(packet), _ => Mp4(packet) };

        Node[] extensions = [.. Named(report.Root, "Extension")];
        Assert.Equal(["unassigned ID 3, frame 0, 1 byte", "Opus HD (experimental ID 124), frame 0, 6 bytes"], extensions.Select(e => e.Value?.ToString()));
        Node padding = Named(report.Root, "Padding").First(n => n.Children.Count > 0);
        Assert.Equal("0 bytes", padding.Value?.ToString());
        Assert.Equal(Padding.Length, padding.Length);
        Assert.Equal(padding.Offset, extensions[0].Offset);
        Assert.Contains(report.Findings, f => f.Code == "opus.hd-not-decoded" && f.Severity == Severity.Info);
        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal([7.0], Assert.Single(stream.Series, s => s.Name == "Extension Data Size").Values.ToArray());
    }

    // Section 2.3: a long extension repeated over the frames, whose last instance takes the rest of the padding when the repeat indicator has no L flag.
    [Fact]
    public void RepeatedExtensionsAreReadFrameByFrame()
    {
        byte[] padding = [50 << 1 | 1, 2, 0xA1, 0xA2, 2 << 1, 1, 0xB1, 0xC1, 0xC2, 0xC3];
        byte[] packet = [0xFB, 0x43, (byte)padding.Length, .. new byte[60], .. padding];

        Report report = Ogg(packet);

        Assert.Equal(["ID 50, frame 0, 4 bytes", "ID 50, frame 1, 2 bytes", "ID 50, frame 2, 3 bytes"],
            Named(report.Root, "Extension").Select(e => e.Value!.ToString()!.Replace("unassigned ", "")));
    }

    // Each case ends at the first extension that does not fit, and padding that is no extension data is padding (section 2.7).
    [Theory]
    [InlineData(new byte[] { 0, 0, 0 }, 0)]
    [InlineData(new byte[] { 0xFF, 0xFF, 0xFF }, 0)]
    [InlineData(new byte[] { 40 << 1 | 1, 9, 1 }, 0)]
    [InlineData(new byte[] { 40 << 1 | 1, 255 }, 0)]
    [InlineData(new byte[] { 3 << 1 | 1 }, 0)]
    [InlineData(new byte[] { 3 << 1, 40 << 1 | 1, 9, 1 }, 1)]
    [InlineData(new byte[] { 2 << 1 | 1, 3 << 1 }, 1)]
    [InlineData(new byte[] { 2 << 1, 3 << 1 }, 0)]
    public void DamagedOrForeignPaddingStaysPadding(byte[] padding, int extensions)
    {
        Report report = Ogg(Packet(padding));

        Assert.Equal(extensions, Named(report.Root, "Extension").Count());
        Assert.DoesNotContain(report.Findings, f => f.Severity >= Severity.Warning);
    }

    // Past the 64 listed one by one the rest are one node, which covers their span; the figures count their bytes, not the separators among them.
    [Fact]
    public void TheExtensionsPastTheListedOnesAreCountedByTheirBytes()
    {
        byte[] padding = [.. Enumerable.Repeat((byte)(3 << 1), 66), 1 << 1 | 1, 0, 3 << 1];

        Report report = Ogg(Packet(padding));

        Assert.Equal(64, Named(report.Root, "Extension").Count());
        Node rest = Assert.Single(Named(report.Root, "Further Extensions"));
        Assert.Equal("3 instances", rest.Value?.ToString());
        Assert.Equal(5, rest.Length);
        Assert.Equal("2 bytes", Named(report.Root, "Padding").First(n => n.Children.Count > 0).Value?.ToString());
        Assert.Equal([67.0], Assert.Single(Assert.Single(report.Streams).Series, s => s.Name == "Extension Data Size").Values.ToArray());
    }

    [Fact]
    public void RandomPaddingIsReadWithoutFailing()
    {
        var random = new Random(8486);
        for (int k = 0; k < 2000; k++)
        {
            byte[] padding = new byte[random.Next(1, 200)];
            random.NextBytes(padding);
            byte[] packet = [0xFB, (byte)(0x40 | 1), (byte)padding.Length, .. new byte[20], .. padding];
            packet[1] = (byte)(0x40 | random.Next(1, 6));
            packet = [packet[0], packet[1], (byte)padding.Length, .. new byte[20 * (packet[1] & 0x3F)], .. padding];

            Report report = Ogg(packet);

            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
            _ = Named(report.Root, "Extension").Count();
        }
    }
}
