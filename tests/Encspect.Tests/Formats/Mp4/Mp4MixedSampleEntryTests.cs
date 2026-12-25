using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Mp4;

// A track whose stsd box holds sample descriptions of different codings or configurations, used by different chunks or track fragments: the samples of the description
// the track is read by are analyzed, the others are not handed to its codec, and one finding says so.
public class Mp4MixedSampleEntryTests
{
    private static readonly byte[] Unit = Mp4Builder.AacUnit();

    private static byte[] U32(long value) => Mp4Builder.U32(value);

    private static byte[] Box(string type, params byte[][] parts) => Mp4Builder.Box(type, parts);

    private static byte[] FullBox(string type, params byte[][] parts) => Mp4Builder.FullBox(type, parts);

    // AAC LC at 44.1 kHz in stereo, and HE-AAC (audio object type 5 over AAC LC at 22.05 kHz) with the same output rate.
    private static byte[] Lc => Mp4Builder.AacEntry();

    private static byte[] HighEfficiency => Entry("mp4a", [0x2B, 0x92, 0x08, 0x00]);

    private static byte[] Mp3 => Box(".mp3", new byte[6], [0, 1], new byte[8], [0, 2, 0, 16, 0, 0, 0, 0, 0xAC, 0x44, 0, 0]);

    private static byte[] Entry(string format, byte[] configuration) => Box(format, new byte[6], [0, 1], new byte[8], [0, 2, 0, 16, 0, 0, 0, 0, 0xAC, 0x44, 0, 0],
        FullBox("esds", [0x03, (byte)(23 + configuration.Length), 0, 1, 0, 0x04, (byte)(15 + configuration.Length), 0x40, 0x15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x05, (byte)configuration.Length, .. configuration, 0x06, 1, 2]));

    // Two chunks: two units of the first description, then three of the second.
    private static byte[] Movie(byte[] first, byte[] second) => Mp4Builder.FileWithMoov(payload =>
    {
        byte[] stbl = Box("stbl", FullBox("stsd", U32(2), first, second), Mp4Builder.Stts(5, 1024),
            FullBox("stsc", U32(2), U32(1), U32(2), U32(1), U32(2), U32(3), U32(2)),
            Mp4Builder.Sizes(Enumerable.Repeat(Unit.Length, 5)), Mp4Builder.ChunkOffsets([payload, payload + (2 * Unit.Length)]));
        byte[] mdia = Box("mdia",
            FullBox("mdhd", new byte[8], U32(44100), U32(5 * 1024), [0x55, 0xC4, 0, 0]),
            FullBox("hdlr", new byte[4], "soun"u8.ToArray(), new byte[13]),
            Box("minf", FullBox("smhd", new byte[4]), stbl));
        return Box("trak", FullBox("tkhd", new byte[8], U32(1), new byte[4], U32(1000), new byte[60]), mdia);
    }, Mp4Builder.Join(Unit, Unit, Unit, Unit, Unit));

    // The same five units in two track fragments, whose tfhd boxes name the descriptions.
    private static byte[] Fragmented(byte[] first, byte[] second)
    {
        byte[] moov = Box("moov", Mp4Builder.Mvhd(),
            Box("trak", FullBox("tkhd", new byte[8], U32(1), new byte[4], U32(1000), new byte[60]),
                Box("mdia", FullBox("mdhd", new byte[8], U32(44100), U32(0), [0x55, 0xC4, 0, 0]), FullBox("hdlr", new byte[4], "soun"u8.ToArray(), new byte[13]),
                    Box("minf", FullBox("smhd", new byte[4]), Box("stbl", FullBox("stsd", U32(2), first, second), Mp4Builder.EmptyTables())))),
            Box("mvex", FullBox("trex", U32(1), U32(1), U32(1024), U32(Unit.Length), U32(0))));
        byte[] Fragment(int description, int count)
        {
            byte[] Moof(long dataOffset) => Box("moof", FullBox("mfhd", U32(description)),
                Box("traf", Box("tfhd", [0, 2, 0, 2], U32(1), U32(description)), Box("trun", [0, 0, 0, 1], U32(count), U32(dataOffset))));
            return Mp4Builder.Join(Moof(Moof(0).Length + 8), Box("mdat", Mp4Builder.Join([.. Enumerable.Repeat(Unit, count)])));
        }

        return Mp4Builder.Join(Mp4Builder.Ftyp(), moov, Fragment(1, 2), Fragment(2, 3));
    }

    private static Report Analyze(byte[] data) => Analyzer.CreateDefault().Analyze("mixed.m4a", new MemoryStream(data), new AnalysisOptions { Decoding = new DecodeOptions() });

    public static TheoryData<string, bool> Others() => new() { { "he-aac", false }, { "he-aac", true }, { "mp3", false }, { "mp3", true } };

    [Theory]
    [MemberData(nameof(Others))]
    public void SamplesOfAnotherCodingAreNotHandedToTheCodecAndAreReportedOnce(string other, bool isFragmented)
    {
        byte[] second = other == "mp3" ? Mp3 : HighEfficiency;
        Report report = Analyze(isFragmented ? Fragmented(Lc, second) : Movie(Lc, second));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp4.mixed-sample-descriptions");
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains("3 samples use description 2", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(2 * 1024, stream.Samples);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoDescriptionsThatCodeAlikeAreOneStream(bool isFragmented)
    {
        Report report = Analyze(isFragmented ? Fragmented(Lc, Lc) : Movie(Lc, Lc));

        Assert.DoesNotContain(report.Findings, f => f.Code == "mp4.mixed-sample-descriptions");
        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(5 * 1024, stream.Samples);
    }
}
