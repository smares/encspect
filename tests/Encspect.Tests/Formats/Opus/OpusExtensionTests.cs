using System.Globalization;
using System.Text;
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

    // A code 3 packet of CELT frames of 20 bytes, with the given padding (its length coded as section 3.2.5 of RFC 6716 does).
    private static byte[] Coded(byte toc, int frames, byte[] padding)
    {
        List<byte> length = [];
        for (int left = padding.Length; ; left -= 254)
        {
            if (left < 255)
            {
                length.Add((byte)left);
                break;
            }

            length.Add(255);
        }

        return [toc, (byte)(0x40 | frames), .. length, .. new byte[20 * frames], .. padding];
    }

    // Examples 4, 11 and 12 of draft-ietf-mlcodec-opus-extension-07, appendix A: a packet of three 20 ms frames. The draft orders each frame's extensions as its table does.
    // Its table puts the extension that example 12 adds in frame 1; the example's bytes and text put it in the last frame, as libopus 1.6.1 reads them.
    [Theory]
    [InlineData("39 61 05 62 63 3B 64", "28:a 29:d|28:b|28:c")]
    [InlineData("39 61 05 62 63 3B 64 02 3A F1 04 45 30 65 78 3C 3F 65 04 45 30 65 78 32 66", "28:a 29:d|28:b 29: 120:E0ex 30: 31:e|28:c 29: 120:E0ex2 30: 31:f")]
    [InlineData("39 61 05 62 63 3B 64 02 3A F1 04 45 30 65 78 3C 3F 65 05 05 45 30 65 78 32 66 02 F0 45 30 65 78 61 6D 70 6C 65",
        "28:a 29:d|28:b 29: 120:E0ex 30: 31:e|28:c 29: 120:E0ex2 30: 31:f 120:E0example")]
    [InlineData("39 61 05 62 63 3B 64 02 3A F1 04 45 30 65 78 3C 3F 65 05 05 45 30 65 78 32 66 04 F0 45 30 65 78 61 6D 70 6C 65",
        "28:a 29:d|28:b 29: 120:E0ex 30: 31:e|28:c 29: 120:E0ex2 30: 31:f 120:E0example")]
    public void TheExamplesOfTheDraftAreRead(string hex, string expected)
    {
        byte[] data = [.. hex.Split(' ').Select(b => Convert.ToByte(b, 16))];
        byte[] packet = Coded(0xFB, 3, data);
        byte[] head = [.. "OpusHead"u8, 1, 1, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        byte[] file = new OggBuilder().Page(6, 0, 2, head).Page(6, 0, 0, [.. "OpusTags"u8, .. OggBuilder.VorbisComment("Encspect")]).Page(6, 2880, 4, packet).Bytes;

        Report report = Analyzer.CreateDefault().Analyze("examples.opus", new MemoryStream(file));

        var frames = new List<string>[] { [], [], [] };
        foreach (Node extension in Named(report.Root, "Extension"))
        {
            long frame = long.Parse(Named(extension, "Frame").Single().Value!.ToString()!, CultureInfo.InvariantCulture);
            Node? payload = Named(extension, "Data").SingleOrDefault();
            string text = payload is null ? "" : Encoding.ASCII.GetString(file, (int)payload.Offset, (int)payload.Length);
            frames[frame].Add(Named(extension, "ID").Single().Value + ":" + text);
        }

        Assert.Equal(expected, string.Join('|', frames.Select(f => string.Join(' ', f))));
        Assert.DoesNotContain(report.Findings, f => f.Severity >= Severity.Warning);
    }

    // A length of 255 or more (two length bytes), in a packet that spans two Ogg pages, whose padding lies across the page boundary.
    [Fact]
    public void ALongExtensionAcrossPagesIsRead()
    {
        byte[] padding = [40 << 1 | 1, 255, 45, .. Enumerable.Range(0, 300).Select(i => (byte)i), 3 << 1];
        byte[] packet = Coded(0xFB, 1, padding);
        byte[] head = [.. "OpusHead"u8, 1, 1, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        byte[] file = new OggBuilder().Page(6, 0, 2, head).Page(6, 0, 0, [.. "OpusTags"u8, .. OggBuilder.VorbisComment("Encspect")])
            .Segments(6, -1, 0, [255], packet[..255])
            .Segments(6, 960, 5, [(byte)(packet.Length - 255)], packet[255..]).Bytes;

        Report report = Analyzer.CreateDefault().Analyze("pages.opus", new MemoryStream(file));

        Node[] extensions = [.. Named(report.Root, "Extension")];
        Assert.Equal(["unassigned ID 40, frame 0, 303 bytes", "unassigned ID 3, frame 0, 1 byte"], extensions.Select(e => e.Value?.ToString()));
        Assert.Equal("300 bytes", Named(extensions[0], "Extension Length").Single().Value?.ToString());
        Assert.NotNull(extensions[0].Ranges);
        Assert.DoesNotContain(report.Findings, f => f.Severity >= Severity.Warning);
    }

    // Long data is not kept; what follows it is still read at its place, and DRED keeps its marker.
    [Fact]
    public void WhatFollowsLongDataIsReadAtItsPlace()
    {
        byte[] data = [(byte)'D', 1, .. Enumerable.Repeat((byte)7, 40)];
        byte[] padding = [126 << 1 | 1, (byte)data.Length, .. data, 40 << 1 | 1, 20, .. Enumerable.Repeat((byte)9, 20), 3 << 1 | 1, 5];

        Report report = Ogg(Coded(0xFB, 1, padding));

        Node[] extensions = [.. Named(report.Root, "Extension")];
        Assert.Equal(["DRED (experimental ID 126), frame 0, 44 bytes", "unassigned ID 40, frame 0, 22 bytes", "unassigned ID 3, frame 0, 2 bytes"], extensions.Select(e => e.Value?.ToString()));
        Assert.Equal("D, version 1", Named(extensions[0], "DRED Marker").Single().Value?.ToString());
        Assert.Equal(extensions[0].Offset + 44 + 22 + 1, Named(extensions[2], "Data").Single().Offset);
    }

    // A packet the file ends in is not counted in the figures.
    [Fact]
    public void ACutPacketsExtensionsAreNotCounted()
    {
        byte[] packet = Coded(0xFB, 1, Padding);
        byte[] head = [.. "OpusHead"u8, 1, 1, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        byte[] file = new OggBuilder().Page(6, 0, 2, head).Page(6, 0, 0, [.. "OpusTags"u8, .. OggBuilder.VorbisComment("Encspect")]).Page(6, 960, 0, packet).Page(6, 1920, 4, packet).Bytes;

        Report report = Analyzer.CreateDefault().Analyze("cut.opus", new MemoryStream(file[..^3]));

        Assert.Equal([(double)(Padding.Length)], Assert.Single(Assert.Single(report.Streams).Series, s => s.Name == "Extension Data Size").Values.ToArray()[..1]);
        Assert.Equal($"{Padding.Length} bytes", Named(report.Root, "Extensions").Single().Value?.ToString());
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
    }

    // Opus HD is a layer of CELT: in a SILK-only packet (configuration 1) ID 124 is an experimental ID like any other. DRED's marker counts with version 0 too.
    [Fact]
    public void TheNamesFollowWhatThePacketCanCarry()
    {
        Report silk = Ogg(Coded(1 << 3 | 3, 1, [124 << 1, 1, 2, 3]));

        Assert.Equal("experimental ID 124, frame 0, 4 bytes", Named(silk.Root, "Extension").Single().Value?.ToString());
        Assert.Equal(["ID 124"], Named(silk.Root, "Extensions").Single().Children.Select(c => c.Name));
        Assert.DoesNotContain(silk.Findings, f => f.Code == "opus.hd-not-decoded");

        Report dred = Ogg(Coded(0xFB, 1, [126 << 1, (byte)'D', 0, 1, 2]));

        Assert.Equal("DRED (experimental ID 126), frame 0, 5 bytes", Named(dred.Root, "Extension").Single().Value?.ToString());
        Assert.Equal(["DRED"], Named(dred.Root, "Extensions").Single().Children.Select(c => c.Name));
    }

    // Random padding of 1 to 200 bytes in packets of 1 to 5 frames: the bytes and instances found are those of the reader written apart from the analyzer
    // (vorbis_opus_model.py's extensions, over the same generator).
    [Fact]
    public void RandomPaddingIsReadAsTheModelReadsIt()
    {
        int state = 8251;
        int Next()
        {
            state = (int)((state * 1103515245L + 12345) & 0x7FFFFFFF);
            return state >> 16;
        }

        byte[] head = [.. "OpusHead"u8, 1, 1, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        var builder = new OggBuilder().Page(6, 0, 2, head).Page(6, 0, 0, [.. "OpusTags"u8, .. OggBuilder.VorbisComment("Encspect")]);
        long granule = 0;
        for (int k = 0; k < 2000; k++)
        {
            int frames = 1 + (Next() % 5);
            byte[] padding = new byte[1 + (Next() % 200)];
            for (int i = 0; i < padding.Length; i++)
            {
                padding[i] = (byte)Next();
            }

            granule += frames * 960;
            builder.Page(6, granule, k == 1999 ? (byte)4 : (byte)0, Coded(0xFB, frames, padding));
        }

        Report report = Analyzer.CreateDefault().Analyze("random.opus", new MemoryStream(builder.Bytes));

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal("145031 bytes", Fixtures.Plain(Named(report.Root, "Extensions").Single().Value?.ToString()));
        Assert.Equal(2354, Named(report.Root, "Extension").Count() + Named(report.Root, "Further Extensions")
            .Sum(n => int.Parse(n.Value!.ToString()!.Split(' ')[0], CultureInfo.InvariantCulture)));
    }
}
