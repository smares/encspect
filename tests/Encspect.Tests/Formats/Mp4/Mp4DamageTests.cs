using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Mp4;

// Damage and unusual boxes in MP4 files that no committed fixture has: each test builds one movie of an AAC track and asserts the finding it raises, on a node.
public class Mp4DamageTests
{
    private static byte[] U32(long value) => Mp4Builder.U32(value);

    private static byte[] Box(string type, params byte[][] parts) => Mp4Builder.Box(type, parts);

    private static byte[] FullBox(string type, params byte[][] parts) => Mp4Builder.FullBox(type, parts);

    private static readonly byte[] Unit = Mp4Builder.AacUnit();

    private static Report Analyze(byte[] data) => Analyzer.CreateDefault().Analyze("damage.m4a", new MemoryStream(data));

    // A tag longer than moov in front of a file whose offsets were not moved, and a last chunk offset past the end: samples before the MP4 data and past the end of the file, each with its own words.
    [Fact]
    public void SamplesBeforeTheMp4DataAndPastTheEndAreCountedApart()
    {
        byte[] fixture = System.IO.File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "chunk-offsets-before-id3v2.m4a"));
        const int OldTag = 35;
        const int Padding = 1000;
        byte[] tag = [.. "ID3"u8, 4, 0, 0, 0, 0, Padding >> 7, Padding & 0x7F, .. new byte[Padding]];

        byte[] data = [.. tag, .. fixture.AsSpan(OldTag)];
        // The last chunk offset of the stco box (its count, then the offsets) points past the end of the file.
        int table = data.AsSpan().IndexOf("stco"u8) + 8;
        int chunks = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(table));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(table + (4 * chunks)), 0x7FFFFFFF);

        Report report = Analyze(data);

        string[] found = [.. report.Findings.Where(f => f.Code == "mp4.sample-outside-file").Select(f => f.Message)];
        Assert.Equal(2, found.Length);
        Assert.Contains("before the MP4 data", found[0], StringComparison.Ordinal);
        Assert.DoesNotContain("outside the file", found[0], StringComparison.Ordinal);
        Assert.Contains("outside the file", found[1], StringComparison.Ordinal);
        Assert.DoesNotContain("before the MP4 data", found[1], StringComparison.Ordinal);
    }

    // The finding is raised on the node of the box of the given type, the first such box in the file, or on a node inside it. Where a box is damaged in two places the first is checked.
    private static Finding Raised(byte[] data, string code, string box)
    {
        Report report = Analyze(data);
        Finding[] found = [.. report.Findings.Where(f => f.Code == code)];
        Assert.NotEmpty(found);
        Assert.NotNull(found[0].Path);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        int at = data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(box)) - 4;
        Assert.True(at >= 0, $"No {box} box in the file.");
        long end = at + System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
        foreach (Finding finding in found)
        {
            Node node = Assert.IsType<Node>(finding.Node);
            Assert.True(node.Offset <= at && at < node.Offset + node.Length || at <= node.Offset && node.Offset < end, $"{code} is on 0x{node.Offset:X}, not on the {box} box at 0x{at:X}.");
        }

        return found[0];
    }

    private static byte[] AudioEntry(params byte[][] children) => Box("mp4a", [new byte[6], [0, 1], new byte[8], [0, 2, 0, 16, 0, 0, 0, 0, 0xAC, 0x44, 0, 0], .. children]);

    // One track of one silent access unit; the pieces a test changes are the sample description box, the sample tables and the children of the track box.
    private static byte[] File(byte[]? stsd = null, byte[]? stsc = null, byte[]? stz2 = null, byte[][]? trakChildren = null, byte[][]? moovChildren = null)
    {
        return Mp4Builder.FileWithMoov(payload =>
        {
            byte[] stbl = Box("stbl", stsd ?? FullBox("stsd", U32(1), Mp4Builder.AacEntry()), Mp4Builder.Stts(1, 1024), stsc ?? Mp4Builder.Stsc(1), stz2 ?? Mp4Builder.Sizes([Unit.Length]), Mp4Builder.ChunkOffsets([payload]));
            byte[] mdia = Box("mdia",
                FullBox("mdhd", new byte[8], U32(44100), U32(1024), [0x55, 0xC4, 0, 0]),
                FullBox("hdlr", new byte[4], "soun"u8.ToArray(), new byte[13]),
                Box("minf", FullBox("smhd", new byte[4]), stbl));
            return Mp4Builder.Join(Box("trak", [FullBox("tkhd", new byte[8], U32(1), new byte[4], U32(1000), new byte[60]), .. trakChildren ?? [], mdia]), Mp4Builder.Join(moovChildren ?? []));
        }, Unit);
    }

    [Fact]
    public void FewerSampleDescriptionsThanDeclaredAreReported() =>
        Raised(File(stsd: FullBox("stsd", U32(2), Mp4Builder.AacEntry())), "mp4.sample-description-count", "stsd");

    [Fact]
    public void ATrackWithoutASampleDescriptionIsReported() =>
        Raised(File(stsd: FullBox("stsd", U32(0))), "mp4.no-sample-description", "stsd");

    // The ES descriptor claims 100 bytes in a box that holds 22.
    [Fact]
    public void ADescriptorThatOutgrowsItsBoxIsReported() =>
        Raised(File(stsd: FullBox("stsd", U32(1), AudioEntry(FullBox("esds", [0x03, 100, 0, 1, 0, 0x04, 17, 0x40, 0x15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0])))), "mp4.descriptor-overruns", "esds");

    // The ES descriptor holds one byte, and its ES ID is two.
    [Fact]
    public void ADescriptorCutInsideAFieldIsReported() =>
        Raised(File(stsd: FullBox("stsd", U32(1), AudioEntry(FullBox("esds", [0x03, 1, 0])))), "mp4.descriptor-truncated", "esds");

    [Fact]
    public void ACompactSizeBoxWithAnUndefinedFieldSizeIsReported() =>
        Raised(File(stz2: FullBox("stz2", [0, 0, 0, 5], U32(0))), "mp4.stz2-field-size", "stz2");

    [Fact]
    public void ChannelDescriptionsBeyondTheBoxAreReported() =>
        Raised(File(stsd: FullBox("stsd", U32(1), AudioEntry(FullBox("chan", U32(0), U32(0), U32(3))))), "mp4.chan-descriptions-exceed-box", "chan");

    [Fact]
    public void AChannelLayoutBoxOfVersionOneIsNotRead() =>
        Raised(File(stsd: FullBox("stsd", U32(1), AudioEntry(Box("chnl", [2, 0, 0, 0, 1, 2])))), "mp4.chnl-version-not-read", "chnl");

    // The indices behind the listed ones are passed over where the runs are not kept: the next pattern's are still read from their place.
    [Fact]
    public void ALongPatternOfAnotherGroupingListsTheNextPatternsIndices()
    {
        // Two patterns, fields of 8 bits: 200 indices of 1, then 3 of 2.
        byte[] csgp = Box("csgp", [0, 0, 0, 0x15], "abcd"u8.ToArray(), U32(2), [200, 200, 3, 3], [.. Enumerable.Repeat((byte)1, 200), 2, 2, 2]);

        Report report = Analyze(File(stsd: FullBox("stsd", U32(1), Mp4Builder.AacEntry()), trakChildren: [], stz2: Mp4Builder.Join(Mp4Builder.Sizes([Unit.Length]), csgp)));

        Node box = Assert.Single(WmaStandardStreams.FindAll(report.Root, "csgp"));
        Assert.Equal("2 2 2", box.Children.Last(n => n.Name == "Pattern Indices").Value?.ToString());
    }

    // 8.9.5.3: fields the box may not combine, and a flag only a track fragment may set.
    [Theory]
    [InlineData(0x80, "fragment-local flag")]
    [InlineData(0x04, "pattern lengths of 4 bits")]
    public void ACompactGroupBoxWithFieldsTheStandardDoesNotAllowIsReported(byte flags, string text)
    {
        byte[] csgp = Box("csgp", [0, 0, 0, flags], "abcd"u8.ToArray(), U32(0));

        Finding finding = Raised(File(stz2: Mp4Builder.Join(Mp4Builder.Sizes([Unit.Length]), csgp)), "mp4.csgp-invalid", "csgp");

        Assert.Contains(text, finding.Message, StringComparison.Ordinal);
    }

    // A row of downmix gains is long text, so the file's rows are limited however many boxes state them.
    [Fact]
    public void TheRowsOfDownmixGainsAreLimitedAcrossBoxes()
    {
        // One downmix to 127 channels from the entry's 2000, version 0: 127 rows of 2000 codes of 4 bits.
        byte[] dmix = FullBox("dmix", [0, 127, 1], new byte[127 * 2000 / 2]);
        byte[] entry = AudioEntry([.. Enumerable.Repeat(dmix, 20).SelectMany(b => b)]);
        entry[24] = 2000 >> 8;
        entry[25] = 2000 & 255;

        Report report = Analyze(File(stsd: FullBox("stsd", U32(1), entry)));

        Node[] rows = [.. WmaStandardStreams.FindAll(report.Root, "Coefficients")];
        Assert.Equal(1000, rows.Length);
        Assert.Equal((20 * 127) - 1000, WmaStandardStreams.FindAll(report.Root, "More Entries").Sum(n => n.Value?.AsInteger() ?? 0));
        Assert.True(rows.Sum(n => n.Value?.ToString()?.Length ?? 0) < 4_000_000);
    }

    // Every byte outside mdat, set to 0 and to 255: the sizes, counts, flags and strings of the sample groups, channel layout, downmix, data reference, label and restricted entry boxes.
    [Theory]
    [InlineData("usac-prol-csgp.m4a")]
    [InlineData("chnl-v1-positions.m4a")]
    [InlineData("dmix-version-1.m4a")]
    [InlineData("data-reference-imda.m4a")]
    [InlineData("track-labels.m4a")]
    [InlineData("restricted-audio.m4a")]
    public void ADamagedByteOutsideTheMediaDataIsNoBug(string fixture)
    {
        byte[] file = System.IO.File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", fixture));
        // A file whose samples lie in an imda box has no mdat, and every byte of it is damaged.
        int type = file.AsSpan().IndexOf("mdat"u8);
        int mdat = type < 0 ? file.Length : type - 4;
        int mdatEnd = type < 0 ? file.Length : mdat + (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(mdat));
        var analyzer = Analyzer.CreateDefault();
        for (int at = 0; at < file.Length; at++)
        {
            if (at >= mdat + 8 && at < mdatEnd)
            {
                continue;
            }

            foreach (byte value in (byte[])[0, 255])
            {
                if (file[at] == value)
                {
                    continue;
                }

                byte[] data = [.. file];
                data[at] = value;

                Report report = analyzer.Analyze("damage.m4a", new MemoryStream(data));

                Assert.False(report.Findings.Any(finding => finding.Code is "parse.failed" or "decode.failed"), $"Byte 0x{at:X} set to {value}.");
            }
        }
    }

    [Fact]
    public void ASampleToChunkTableThatDoesNotStartAtChunkOneIsReported() =>
        Raised(File(stsc: FullBox("stsc", U32(1), U32(2), U32(1), U32(1))), "mp4.stsc-order", "stsc");

    // Two stretches of the media, the first played at twice the rate.
    [Fact]
    public void AnEditListOfSeveralEditsAtAnotherRateIsReported()
    {
        byte[] file = File(trakChildren: [Box("edts", FullBox("elst", U32(2), U32(500), U32(0), U32(0x20000), U32(500), U32(512), U32(0x10000)))]);

        Raised(file, "mp4.edit-list-several-edits", "elst");
        Raised(file, "mp4.edit-list-rate", "elst");
    }

    [Fact]
    public void AFtypBoxAfterAnotherBoxIsReported() =>
        Raised(Mp4Builder.Join(Box("free", new byte[4]), File()), "mp4.ftyp-not-first", "ftyp");

    [Fact]
    public void AKeyThatDoesNotFitItsBoxIsReported() =>
        Raised(File(moovChildren: [Box("meta", new byte[4], FullBox("keys", U32(1), U32(4), new byte[4]))]), "mp4.key-size-invalid", "keys");

    // iTunSMPB holding text that is not three hexadecimal words.
    [Fact]
    public void AnItunsmpbAtomThatIsNotHexadecimalWordsIsReported()
    {
        byte[] item = Box("----", FullBox("mean", "com.apple.iTunes"u8.ToArray()), FullBox("name", "iTunSMPB"u8.ToArray()), Box("data", U32(1), U32(0), "not hexadecimal"u8.ToArray()));
        Raised(File(moovChildren: [Box("udta", Box("meta", new byte[4], Box("ilst", item)))]), "mp4.itunsmpb-invalid", "data");
    }

    // A fragment of 30 samples when the file holds the bytes of 3.
    [Fact]
    public void ATrackRunBeyondTheEndOfTheFileIsReported()
    {
        byte[] moov = Box("moov", Mp4Builder.Mvhd(), Mp4Builder.Trak(1, Mp4Builder.AacEntry(), Mp4Builder.EmptyTables()),
            Box("mvex", FullBox("trex", U32(1), U32(1), U32(1024), U32(Unit.Length), U32(0))));
        byte[] Moof(long dataOffset) => Box("moof", FullBox("mfhd", U32(1)),
            Box("traf", Box("tfhd", [0, 2, 0, 0], U32(1)), Box("trun", [0, 0, 0, 1], U32(30), U32(dataOffset))));
        byte[] data = Mp4Builder.Join(Mp4Builder.Ftyp(), moov, Moof(Moof(0).Length + 8), Box("mdat", Mp4Builder.Join(Unit, Unit, Unit)));

        Raised(data, "mp4.fragment-sample-outside-file", "trun");
    }

    private static byte[] Syncsafe(int value) => [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];

    private static byte[] Id3v24(byte[] frame) => [.. "ID3"u8.ToArray(), 4, 0, 0, .. Syncsafe(frame.Length), .. frame];

    private static byte[] Id3Frame(string id, byte[] content) => [.. Encoding.ASCII.GetBytes(id), .. Syncsafe(content.Length), 0, 0, .. content];

    // A tag whose SEEK frame points into media data of no declared end (the last box runs to the end of the file) ends the boxes there; what follows the second tag is data.
    [Fact]
    public void BytesAfterATagInsideTheMediaDataAreReported()
    {
        byte[] ftyp = Mp4Builder.Ftyp();
        byte[] moov = Box("moov", Mp4Builder.Mvhd());
        byte[] mdatStart = [0, 0, 0, 0, .. "mdat"u8.ToArray()];
        byte[] head = Mp4Builder.Join(ftyp, moov, mdatStart, Unit);
        byte[] second = Id3v24(Id3Frame("TIT2", [3, .. "Second tag"u8]));
        byte[] seek = Id3v24(Id3Frame("SEEK", [(byte)(head.Length >> 24), (byte)(head.Length >> 16), (byte)(head.Length >> 8), (byte)head.Length]));

        byte[] file = Mp4Builder.Join(seek, head, second, Unit);
        Report report = Analyze(file);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp4.data-after-tag");
        Assert.Equal(seek.Length + head.Length + second.Length, finding.Node!.Offset);
    }
}
