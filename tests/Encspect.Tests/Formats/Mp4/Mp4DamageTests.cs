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

    private static Finding Raised(byte[] data, string code)
    {
        Report report = Analyze(data);
        Finding? finding = report.Findings.FirstOrDefault(f => f.Code == code);
        Assert.NotNull(finding);
        Assert.NotNull(finding.Path);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        return finding;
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
        Raised(File(stsd: FullBox("stsd", U32(2), Mp4Builder.AacEntry())), "mp4.sample-description-count");

    [Fact]
    public void ATrackWithoutASampleDescriptionIsReported() =>
        Raised(File(stsd: FullBox("stsd", U32(0))), "mp4.no-sample-description");

    // The ES descriptor claims 100 bytes in a box that holds 22.
    [Fact]
    public void ADescriptorThatOutgrowsItsBoxIsReported() =>
        Raised(File(stsd: FullBox("stsd", U32(1), AudioEntry(FullBox("esds", [0x03, 100, 0, 1, 0, 0x04, 17, 0x40, 0x15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0])))), "mp4.descriptor-overruns");

    // The ES descriptor holds one byte, and its ES ID is two.
    [Fact]
    public void ADescriptorCutInsideAFieldIsReported() =>
        Raised(File(stsd: FullBox("stsd", U32(1), AudioEntry(FullBox("esds", [0x03, 1, 0])))), "mp4.descriptor-truncated");

    [Fact]
    public void ACompactSizeBoxWithAnUndefinedFieldSizeIsReported() =>
        Raised(File(stz2: FullBox("stz2", [0, 0, 0, 5], U32(0))), "mp4.stz2-field-size");

    [Fact]
    public void ChannelDescriptionsBeyondTheBoxAreReported() =>
        Raised(File(stsd: FullBox("stsd", U32(1), AudioEntry(FullBox("chan", U32(0), U32(0), U32(3))))), "mp4.chan-descriptions-exceed-box");

    [Fact]
    public void AChannelLayoutBoxOfVersionOneIsNotRead() =>
        Raised(File(stsd: FullBox("stsd", U32(1), AudioEntry(Box("chnl", [1, 0, 0, 0, 1, 2])))), "mp4.chnl-version-not-read");

    [Fact]
    public void ASampleToChunkTableThatDoesNotStartAtChunkOneIsReported() =>
        Raised(File(stsc: FullBox("stsc", U32(1), U32(2), U32(1), U32(1))), "mp4.stsc-order");

    // Two stretches of the media, the first played at twice the rate.
    [Fact]
    public void AnEditListOfSeveralEditsAtAnotherRateIsReported()
    {
        byte[] file = File(trakChildren: [Box("edts", FullBox("elst", U32(2), U32(500), U32(0), U32(0x20000), U32(500), U32(512), U32(0x10000)))]);

        Raised(file, "mp4.edit-list-several-edits");
        Raised(file, "mp4.edit-list-rate");
    }

    [Fact]
    public void AFtypBoxAfterAnotherBoxIsReported() =>
        Raised(Mp4Builder.Join(Box("free", new byte[4]), File()), "mp4.ftyp-not-first");

    [Fact]
    public void AKeyThatDoesNotFitItsBoxIsReported() =>
        Raised(File(moovChildren: [Box("meta", new byte[4], FullBox("keys", U32(1), U32(4), new byte[4]))]), "mp4.key-size-invalid");

    // iTunSMPB holding text that is not three hexadecimal words.
    [Fact]
    public void AnItunsmpbAtomThatIsNotHexadecimalWordsIsReported()
    {
        byte[] item = Box("----", FullBox("mean", "com.apple.iTunes"u8.ToArray()), FullBox("name", "iTunSMPB"u8.ToArray()), Box("data", U32(1), U32(0), "not hexadecimal"u8.ToArray()));
        Raised(File(moovChildren: [Box("udta", Box("meta", new byte[4], Box("ilst", item)))]), "mp4.itunsmpb-invalid");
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

        Raised(data, "mp4.fragment-sample-outside-file");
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

        Raised(Mp4Builder.Join(seek, head, second, Unit), "mp4.data-after-tag");
    }
}
