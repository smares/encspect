using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Host;

// Which stream a tag's entries reach (docs/design/stated-gain.md, "The routes"), how many are listed, and the entries each manifest states.
public class StatedRouteTests
{
    private static byte[] Comment(params string[] comments) => OggBuilder.VorbisComment("test", comments);

    private static OggBuilder Start(OggBuilder ogg, uint serial, params string[] comments) =>
        ogg.Page(serial, 0, 2, OggBuilder.SpeexHeader(8000, 0)).Page(serial, 0, 0, Comment(comments));

    private static OggBuilder End(OggBuilder ogg, uint serial) => ogg.Page(serial, 160, 4, new byte[38]);

    private static byte[] Id3v2WithTrackGain(string gain)
    {
        byte[] content = [0, .. Encoding.ASCII.GetBytes("REPLAYGAIN_TRACK_GAIN\0" + gain)];
        byte[] frame = [.. "TXXX"u8.ToArray(), 0, 0, 0, (byte)content.Length, 0, 0, .. content];
        return [.. "ID3"u8.ToArray(), 4, 0, 0, 0, 0, 0, (byte)frame.Length, .. frame];
    }

    private static Report Analyze(byte[] data) => Analyzer.CreateDefault().Analyze("test.ogg", new MemoryStream(data));

    private static (string, int, bool)[][] Gains(Report report) =>
        [.. report.Streams.Select(s => s.StatedLevels.Select(l => (l.Carrier, l.Lowest, l.IsFileLevel)).ToArray())];

    // Two multiplexed streams and a third chained after them: each comment's entries stay with its stream.
    [Fact]
    public void TheEntriesOfAStreamsCommentStayWithThatStream()
    {
        var ogg = new OggBuilder();
        Start(ogg, 1, "REPLAYGAIN_TRACK_GAIN=-1.00 dB");
        Start(ogg, 2, "REPLAYGAIN_TRACK_GAIN=-2.00 dB");
        End(ogg, 1);
        End(ogg, 2);
        End(Start(ogg, 3), 3);
        End(Start(ogg, 4, "REPLAYGAIN_TRACK_GAIN=-4.00 dB"), 4);

        (string, int, bool)[][] gains = Gains(Analyze(ogg.Bytes));

        Assert.Equal(4, gains.Length);
        Assert.Equal([("Vorbis comment", -100, false)], gains[0]);
        Assert.Equal([("Vorbis comment", -200, false)], gains[1]);
        Assert.Empty(gains[2]);
        Assert.Equal([("Vorbis comment", -400, false)], gains[3]);
    }

    // A tag around the file is about the file: every audio stream lists it, marked as stated for the file, after its own entries.
    [Fact]
    public void AFilesGainIsListedOnEveryAudioStreamAfterItsOwn()
    {
        var ogg = new OggBuilder();
        Start(ogg, 1, "REPLAYGAIN_TRACK_GAIN=-1.00 dB");
        Start(ogg, 2);
        End(ogg, 1);
        End(ogg, 2);

        (string, int, bool)[][] gains = Gains(Analyze([.. Id3v2WithTrackGain("-7.50 dB"), .. ogg.Bytes]));

        Assert.Equal(2, gains.Length);
        Assert.Equal([("Vorbis comment", -100, false), ("ID3v2", -750, true)], gains[0]);
        Assert.Equal([("ID3v2", -750, true)], gains[1]);
    }

    [Fact]
    public void ATagListsItsFirstEntriesAndCountsTheRest()
    {
        string[] comments = [.. Enumerable.Repeat("REPLAYGAIN_TRACK_GAIN=-1.00 dB", StatedLevel.MaxPerTag + 6), "REPLAYGAIN_TRACK_GAIN=loud"];
        var ogg = new OggBuilder();
        End(Start(ogg, 1, comments), 1);

        Report report = Analyze(ogg.Bytes);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal((64, 6), (stream.StatedLevels.Count, stream.StatedLevelsOmitted));
        Assert.Equal(1, Assert.Single(report.Findings, f => f.Code == "vorbis-comment.replaygain-invalid").Count);
    }

    // A file-level value stands in every stream's list; its path is searched for once and shared, so the work stays linear in the tracks.
    [Fact]
    public void AFileLevelValueIsResolvedOnceForAllStreams()
    {
        string file = Path.Combine(Fixtures.FixtureDirectory, "matroska", "tags-stated-gain.mka");

        Report report = Analyzer.CreateDefault().Analyze("tags-stated-gain.mka", new MemoryStream(File.ReadAllBytes(file)));

        IReadOnlyList<int>[] paths = [.. report.Streams.Select(s => s.StatedLevels.First(l => l.IsFileLevel).Path!)];
        Assert.Equal(2, paths.Length);
        Assert.Same(paths[0], paths[1]);
    }

    // The first freeform item of the file ends three bytes before its data atom does, which leaves "+1.25" of "+1.25 dB".
    [Fact]
    public void AnMp4ValueItsItemCutsShortStatesNoGain()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "two-tracks-replaygain.m4a"));
        int type = file.AsSpan().IndexOf("----"u8);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(type - 4), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(type - 4)) - 3);

        Report report = Analyzer.CreateDefault().Analyze("cut.m4a", new MemoryStream(file));

        Assert.Contains(report.Findings, f => f.Code == "mp4.box-overruns-parent");
        Assert.DoesNotContain(report.Streams.SelectMany(s => s.StatedLevels), l => l.Lowest == 125);
    }

    // The R128 comment states more bytes than the comment header has left, so what follows it would be read as part of the value or the value cut.
    [Fact]
    public void AnOpusGainCommentTheDataCutsShortStatesNoGain()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ogg", "external-opusenc-replaygain.opus"));
        int text = file.AsSpan().IndexOf("R128_TRACK_GAIN"u8);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(text - 4), BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(text - 4)) + 100_000);

        Report report = Analyzer.CreateDefault().Analyze("cut.opus", new MemoryStream(file));

        Assert.Contains(report.Findings, f => f.Code == "vorbis-comment.length-overrun");
        Assert.DoesNotContain(report.Findings, f => f.Code == "opus.r128-gain-invalid");
        Assert.DoesNotContain(report.Streams.SelectMany(s => s.StatedLevels), l => l.Field == "R128_TRACK_GAIN");
    }

    // As above with a data atom whose size is a 64-bit one (1 in the 32-bit field): 8 bytes are inserted and the boxes around it grow by them.
    [Theory]
    [InlineData(0, true)]
    [InlineData(3, false)]
    public void AnMp4ValueWithA64BitSizeStatesAGainOnlyWhenWhole(int overrun, bool isListed)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "two-tracks-replaygain.m4a"));
        int item = file.AsSpan().IndexOf("----"u8) - 4;
        int data = item + file.AsSpan(item).IndexOf("data"u8) - 4;
        uint size = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(data));
        foreach (string box in (string[])["moov", "udta", "meta", "ilst", "----"])
        {
            int at = file.AsSpan(0, item + 8).LastIndexOf(System.Text.Encoding.ASCII.GetBytes(box)) - 4;
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at)) + 8);
        }

        byte[] large = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(large, (ulong)(size + 8 + overrun));
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(data), 1);
        byte[] changed = [.. file.AsSpan(0, data + 8), .. large, .. file.AsSpan(data + 8)];

        Report report = Analyzer.CreateDefault().Analyze("large.m4a", new MemoryStream(changed));

        Assert.Equal(isListed, report.Streams.SelectMany(s => s.StatedLevels).Any(l => l.Lowest == 125));
    }

    // An R128 comment that crosses an Ogg page and lacks its last two bytes: the page header between its two parts is not part of its value.
    [Fact]
    public void AnOpusGainCommentCutAcrossAnOggPageStatesNoGain()
    {
        const int PageBody = 255 * 255;
        byte[] gain = [.. "R128_TRACK_GAIN=-512"u8];
        byte[] Tags(int padding)
        {
            byte[] filler = [.. "TITLE="u8, .. Enumerable.Repeat((byte)'a', padding)];
            var packet = new List<byte>([.. "OpusTags"u8]);
            foreach (byte[] part in (byte[][])[[.. "x"u8], [], filler, gain])
            {
                byte[] length = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(length, part.Length == 0 ? 2u : (uint)part.Length);
                packet.AddRange(length);
                packet.AddRange(part);
            }

            return [.. packet];
        }

        // The page ends 10 bytes into the comment.
        byte[] tags = Tags(PageBody - 10 - (Tags(0).Length - gain.Length));
        byte[] head = [.. "OpusHead"u8, 1, 1, 0x38, 1, 0x80, 0xBB, 0, 0, 0, 0, 0];
        var ogg = new OggBuilder().Page(1, 0, 2, head).SpanningPacket(1, tags[..^2], 0).Page(1, 960, 4, [0xF8, 1, 2, 3]);

        Report report = Analyzer.CreateDefault().Analyze("cut.opus", new MemoryStream(ogg.Bytes));

        Assert.Contains(report.Findings, f => f.Code == "vorbis-comment.length-overrun");
        Assert.DoesNotContain(report.Streams.SelectMany(s => s.StatedLevels), l => l.Field == "R128_TRACK_GAIN");
    }

    // Every fixture whose manifest lists its stated entries. A manifest that lost its list fails the theory below, and a new one is added here.
    private static readonly string[] Listed =
    [
        "ac3/emdf-loudness-1plus1.expected.json",
        "ac3/emdf-loudness-ac3.expected.json",
        "ac3/emdf-loudness-all.expected.json",
        "ac3/emdf-loudness-boundary.expected.json",
        "ac3/emdf-loudness-changing.expected.json",
        "ac3/emdf-loudness-crc.expected.json",
        "ac3/emdf-loudness-dependent.expected.json",
        "ac3/emdf-loudness-dialnorm-half.expected.json",
        "ac3/emdf-loudness-dialnorm-quiet.expected.json",
        "ac3/emdf-loudness-dialnorm-zero.expected.json",
        "ac3/emdf-loudness-dialnorm.expected.json",
        "ac3/emdf-loudness-extended.expected.json",
        "ac3/emdf-loudness-fill.expected.json",
        "ac3/emdf-loudness-moments.expected.json",
        "ac3/emdf-loudness-not-compared.expected.json",
        "ac3/emdf-loudness-repeated.expected.json",
        "ac3/emdf-loudness-short.expected.json",
        "ac3/emdf-loudness-version-extended.expected.json",
        "ac3/emdf-loudness-version.expected.json",
        "ac3/emdf-payloads.expected.json",
        "asf/stated-gain-cut.expected.json",
        "asf/stated-gain-invalid.expected.json",
        "asf/stated-gain.expected.json",
        "flac/built-comment-replaygain-invalid.expected.json",
        "flac/built-comment-replaygain.expected.json",
        "flac/external-metaflac-replaygain.expected.json",
        "matroska/tags-stated-gain-invalid.expected.json",
        "matroska/tags-stated-gain-targets.expected.json",
        "matroska/tags-stated-gain.expected.json",
        "mp4/loudness-box-faults.expected.json",
        "mp4/loudness-box-repeated.expected.json",
        "mp4/loudness-boxes-version-2.expected.json",
        "mp4/loudness-boxes.expected.json",
        "mp4/two-tracks-replaygain.expected.json",
        "ogg/external-opusenc-replaygain.expected.json",
        "ogg/opus-r128-gains.expected.json",
        "ogg/opus-r128-invalid.expected.json",
        "tags/external-mp3gain-apev2.expected.json",
        "tags/external-mutagen-id3v23.expected.json",
        "tags/external-mutagen-id3v24-rva2.expected.json",
        "tags/external-rsgain-id3v2.expected.json",
        "tags/id3v22-rva.expected.json",
        "tags/id3v23-rvad-no-bits.expected.json",
        "tags/id3v23-rvad.expected.json",
        "tags/id3v23-xhd3.expected.json",
        "tags/id3v24-rva2.expected.json",
        "tags/id3v24-xhd3.expected.json",
        "tags/id3v24-xhd3-truncated.expected.json",
        "tags/replaygain-invalid.expected.json",
        "tags/replaygain-two-tags.expected.json",
        "truehd/built-dialogue-normalization.expected.json",
        "truehd/built-sixteen-channel-all-kinds.expected.json",
        "truehd/built-sixteen-channel-count.expected.json",
        "truehd/built-sixteen-channel-cut.expected.json",
        "truehd/built-sixteen-channel-feeds-objects.expected.json",
        "truehd/built-sixteen-channel-feeds-spatial.expected.json",
        "truehd/built-sixteen-channel-feeds.expected.json",
        "truehd/built-sixteen-channel-illegal.expected.json",
        "truehd/built-sixteen-channel-lfe-objects.expected.json",
        "truehd/built-sixteen-channel-objects.expected.json",
        "truehd/built-sixteen-channel-reserved.expected.json",
        "truehd/built-sixteen-channel-spatial-objects.expected.json",
        "truehd/built-sixteen-channel-spatial.expected.json",
        "wavpack/external-wvgain-replaygain.expected.json",
    ];

    public static TheoryData<string> ManifestsWithStatedLevels() => new(Listed);

    [Fact]
    public void NoOtherManifestListsStatedEntries() =>
        Assert.Equal(Listed.Order(StringComparer.Ordinal), Directory.EnumerateFiles(Fixtures.FixtureDirectory, "*.expected.json", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("\"statedLevels\"", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(Fixtures.FixtureDirectory, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal));

    // The manifest lists each entry as "scope quantity value [to highest] unit [@ reference]; carrier field", from the values its generator or writing tool was given.
    [Theory]
    [MemberData(nameof(ManifestsWithStatedLevels))]
    public void TheFixtureStatesTheEntriesItsManifestLists(string manifest)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, manifest);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        string[] expected = [.. document.RootElement.GetProperty("statedLevels").EnumerateArray().Select(e => e.GetString()!)];
        string stem = path[..^".expected.json".Length];
        string file = Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(stem) + ".*"),
            f => !f.EndsWith(".json", StringComparison.Ordinal) && Path.GetFileNameWithoutExtension(f) == Path.GetFileName(stem));

        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(file), new MemoryStream(File.ReadAllBytes(file)));

        Assert.Equal(expected, report.Streams.SelectMany(s => s.StatedLevels).Select(Describe));
    }

    private static string Describe(StatedLevel level)
    {
        static string Number(int hundredths) => (hundredths / 100.0).ToString("F2", CultureInfo.InvariantCulture);
        string scope = level.Scope switch
        {
            StatedScope.Track => "track",
            StatedScope.Album => "album",
            StatedScope.TwoChannelPresentation => "2ch",
            StatedScope.SixChannelPresentation => "6ch",
            StatedScope.EightChannelPresentation => "8ch",
            StatedScope.SixteenChannelPresentation => "16ch",
            _ => "-",
        };
        string quantity = level.Quantity switch { StatedQuantity.Gain => "gain", StatedQuantity.Peak => "peak", _ => level.Quantity.ToString() };
        string reference = level.Reference is { } at ? $" @ {Number(at.Level)} {at.Unit}" : string.Empty;
        return $"{scope} {quantity} {Number(level.Lowest)}{(level.Highest == level.Lowest ? string.Empty : $" to {Number(level.Highest)}")} {level.Unit}{reference}{(level.IsApplied ? " applied" : string.Empty)}; {level.Carrier} {level.Field}";
    }
}
