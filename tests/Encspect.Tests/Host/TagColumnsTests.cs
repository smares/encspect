using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Host;

// The merged tag columns (docs/design/file-list-columns.md, "Merged tag columns"; docs/gui.md, "Tag columns").
public class TagColumnsTests
{
    private static readonly Analyzer Analyzer = Analyzer.CreateDefault();

    [Theory]
    [InlineData("tags/lyrics3v2-basic.mp3", "Lyrics3 v2", "Title", "Extended Track Title That Runs Past Thirty Characters")]
    [InlineData("tags/ape-v2-full.mp3", "APEv2", "Artist", "First Artist; Second Artist")]
    [InlineData("aac/external-neroaactag-unicode.m4a", "MP4", "Artist", "Тест")]
    [InlineData("asf/metadata.asf", "ASF", "Track", "7")]
    [InlineData("matroska/external-mkvmerge-metadata.mka", "Matroska", "Artist", "An artist")]
    [InlineData("wav/built-info-list.wav", "RIFF INFO", "Year", "2026-10-24")]
    [InlineData("wav/built-info-list.wav", "RIFF INFO", "Track", "3")]
    public void Each_carriers_fields_are_read(string fixture, string carrier, string field, string value)
    {
        MergedTag tag = Assert.Single(Of(Find(fixture)).MergedTags, t => TagMerge.Name(t.Kind) == field);

        Assert.Equal(value, Assert.Single(tag.Values, v => v.Carrier == carrier).Text);
    }

    [Fact]
    public void Three_tags_give_each_ones_value_and_the_first_by_rank()
    {
        ReportSummary summary = Of(Find("tags/stack-id3v2-ape-id3v1-lyrics3.mp3"));

        MergedTag title = summary.MergedTags[0];
        Assert.Equal(TagFieldKind.Title, title.Kind);
        Assert.Equal(["ID3v2", "APEv2", "ID3v1"], title.Values.Select(v => v.Carrier));
        Assert.Equal("ID3 Title", title.Text);
        Assert.True(title.Differs);
        Assert.Equal("Title, Artist", Value(summary, "tag-differences"));
        Assert.Equal("ID3 Title", Value(summary, "title"));
    }

    [Theory]
    // An ID3v1 field cut at its length.
    [InlineData(TagFieldKind.Title, "The quick brown fox jumps over the lazy dog", "The quick brown fox jumps over", true, false)]
    [InlineData(TagFieldKind.Title, "The quick brown fox jumps over the lazy dog", "The quick brown fox", false, true)]
    // "?" for a character Latin-1 has not.
    [InlineData(TagFieldKind.Title, "Song ✓ and 𝄞", "Song ? and ?", false, false)]
    [InlineData(TagFieldKind.Title, "Café", "Caf?", false, false)]
    [InlineData(TagFieldKind.Title, "Cafe", "Caf?", false, true)]
    [InlineData(TagFieldKind.Title, "𝄞 and ✓", "?? and ?", false, false)]
    // A byte of the writer's own code page beside the letter it is there: Windows-1251 and Windows-1250 read as Windows-1252.
    [InlineData(TagFieldKind.Title, "Тест", "Òåñò", false, false)]
    [InlineData(TagFieldKind.Title, "Dvořák", "Dvoøák", false, false)]
    [InlineData(TagFieldKind.Title, "Тест", "Test", false, true)]
    // Typographic punctuation beside what a keyboard types for it, and characters nobody sees.
    [InlineData(TagFieldKind.Title, "Don’t “Stop” – Café…", "Don't \"Stop\" - Café...", false, false)]
    [InlineData(TagFieldKind.Title, "Wait…", "Wait...", false, false)]
    [InlineData(TagFieldKind.Title, "So\u200Bng", "Song", false, false)]
    // Spaces.
    [InlineData(TagFieldKind.Title, "  Two   words\u00A0here ", "Two words here", false, false)]
    [InlineData(TagFieldKind.Title, "Cafe\u0301", "Café", false, true)]
    [InlineData(TagFieldKind.Title, "Song", "song", false, true)]
    // A year beside a full date.
    [InlineData(TagFieldKind.Year, "2004-05-17", "2004", false, false)]
    [InlineData(TagFieldKind.Year, "17.05.2004", "2004", false, false)]
    [InlineData(TagFieldKind.Year, "2004-05-17T08:00:00Z", "2004-05-17", false, false)]
    [InlineData(TagFieldKind.Year, "2004-05-17", "2004-06-01", false, true)]
    [InlineData(TagFieldKind.Year, "2004", "2005", false, true)]
    // A year is four digits, no more.
    [InlineData(TagFieldKind.Year, "20045", "2004", false, true)]
    // A list is not the first entry of a longer one.
    [InlineData(TagFieldKind.Artist, "Alpha; Beta; Gamma", "Alpha; Beta", false, true)]
    [InlineData(TagFieldKind.Year, "20040517", "2004", false, false)]
    [InlineData(TagFieldKind.Year, "20040517", "2004-05-17", false, false)]
    [InlineData(TagFieldKind.Year, "20040517", "2005", false, true)]
    [InlineData(TagFieldKind.Year, "20040517T08", "2004-05-17", false, false)]
    // "3" beside "3/12" and "03".
    [InlineData(TagFieldKind.Track, "3/12", "3", false, false)]
    [InlineData(TagFieldKind.Track, "03", "3", false, false)]
    [InlineData(TagFieldKind.Disc, "1/2", "01/02", false, false)]
    [InlineData(TagFieldKind.Track, "3/12", "3/10", false, true)]
    [InlineData(TagFieldKind.Track, "3/0", "3/12", false, false)]
    [InlineData(TagFieldKind.Track, "3/", "3", false, false)]
    [InlineData(TagFieldKind.Disc, "1/00", "1/2", false, false)]
    [InlineData(TagFieldKind.Track, "3", "4", false, true)]
    [InlineData(TagFieldKind.Track, "A1", "A2", false, true)]
    // One value of a list, and the separators writers join it with.
    [InlineData(TagFieldKind.Artist, "Alpha; Beta", "Alpha", false, false)]
    [InlineData(TagFieldKind.Artist, "Alpha; Beta", "Alpha/Beta", false, false)]
    [InlineData(TagFieldKind.Artist, "AC/DC", "AC", false, true)]
    [InlineData(TagFieldKind.Artist, "AC/DC; Guest", "AC/DC", false, false)]
    [InlineData(TagFieldKind.AlbumArtist, "Alpha; Beta", "Alpha", false, false)]
    [InlineData(TagFieldKind.Composer, "Alpha; Beta", "Alpha", false, false)]
    [InlineData(TagFieldKind.Title, "Either/Or", "Either; Or", false, true)]
    [InlineData(TagFieldKind.Album, "Either / Or", "Either/Or", false, false)]
    [InlineData(TagFieldKind.Artist, "Alpha; Beta", "Beta", false, true)]
    [InlineData(TagFieldKind.Title, "Intro; Outro", "Intro", false, true)]
    // Genre is not compared.
    // A letter of Windows-1252 stands only for one it does not have; a Latin Extended-A letter without its accent is what LAME writes.
    [InlineData(TagFieldKind.Title, "Папа", "Мама", false, true)]
    [InlineData(TagFieldKind.Title, "夏の海", "春の歌", false, true)]
    [InlineData(TagFieldKind.Title, "Mére", "Mère", false, true)]
    [InlineData(TagFieldKind.Title, "Örger", "Ärger", false, true)]
    [InlineData(TagFieldKind.Title, "Chuťléta", "Chu\uFFFDléta", false, false)]
    [InlineData(TagFieldKind.Title, "Dvořák", "Dvorák", false, false)]
    [InlineData(TagFieldKind.Title, "Łódź", "Lódz", false, false)]
    [InlineData(TagFieldKind.Title, "Şarkı", "Sarki", false, false)]
    [InlineData(TagFieldKind.Title, "Dvořák", "Dvoták", false, true)]
    [InlineData(TagFieldKind.Title, "Cœur", "Coeur", false, true)]
    [InlineData(TagFieldKind.Title, "€5", "EUR5", false, true)]
    [InlineData(TagFieldKind.Artist, "Кино; Гость", "????", false, false)]
    [InlineData(TagFieldKind.Artist, "Guns N’ Roses; X", "Guns N' Roses", false, false)]
    [InlineData(TagFieldKind.Genre, "Synthpop", "Pop", false, false)]
    public void Values_count_as_different_only_where_they_are(TagFieldKind kind, string id3v2, string id3v1, bool isFull, bool differs)
    {
        TagField[] fields = [Field(kind, id3v2, "ID3v2"), Field(kind, id3v1, "ID3v1", isFull)];

        Assert.Equal(differs, Assert.Single(TagMerge.Merge(fields, "MPEG Audio")).Differs);
    }

    // Latin Extended-A without accents is ID3v1's; AIFF's text chunks may hold MacRoman, whose letters read as other ones of Windows-1252.
    [Theory]
    [InlineData("RIFF INFO", "Dvořák", "Dvorák", true)]
    [InlineData("AIFF text", "Café", "CafŽ", false)]
    [InlineData("RIFF INFO", "Café", "CafŽ", true)]
    public void A_letter_stands_for_another_by_the_tags_kind(string carrier, string value, string stored, bool differs)
    {
        MergedTag merged = Assert.Single(TagMerge.Merge([Field(TagFieldKind.Title, value, "ID3v2"), Field(TagFieldKind.Title, stored, carrier)], "WAV"));

        Assert.Equal(differs, merged.Differs);
    }

    [Fact]
    public void The_formats_own_metadata_comes_first_and_tags_of_one_kind_count_as_one()
    {
        TagField[] fields =
        [
            Field(TagFieldKind.Title, "one", "ID3v1"), Field(TagFieldKind.Title, "two", "Lyrics3 v2"), Field(TagFieldKind.Title, "three", "APEv2"),
            Field(TagFieldKind.Title, "four", "ID3v2"), Field(TagFieldKind.Title, "five", "ID3v2"), Field(TagFieldKind.Title, "five", "ID3v2"),
        ];

        Assert.Equal(["ID3v2", "APEv2", "Lyrics3 v2", "ID3v1"], Assert.Single(TagMerge.Merge(fields, "MPEG Audio")).Values.Select(v => v.Carrier));
        Assert.Equal(["APEv2", "ID3v2", "Lyrics3 v2", "ID3v1"], Assert.Single(TagMerge.Merge(fields, "WavPack")).Values.Select(v => v.Carrier));
        Assert.Equal("four; five", Assert.Single(TagMerge.Merge(fields, "MPEG Audio")).Text);
    }

    [Theory]
    // "?" and a byte of another code page are a difference between tags that can hold any character.
    [InlineData("Vorbis comment", "ID3v2", "Caf?", true)]
    [InlineData("RIFF INFO", "ID3v2", "Caf?", false)]
    [InlineData("AIFF text", "ID3v2", "Caf?", false)]
    [InlineData("Lyrics3 v2", "ID3v2", "Caf?", false)]
    public void Only_tags_of_one_byte_a_character_stand_for_another(string carrier, string other, string text, bool differs)
    {
        TagField[] fields = [Field(TagFieldKind.Title, "Café", other), Field(TagFieldKind.Title, text, carrier)];

        Assert.Equal(differs, Assert.Single(TagMerge.Merge(fields, "WAV")).Differs);
    }

    [Theory]
    // RIFF INFO and AIFF's text rank after the APE tags and before Lyrics3 v2; APEv2 before APEv1; the format's own metadata first.
    [InlineData("MPEG Audio", "ID3v2", "APEv2")]
    [InlineData("MPEG Audio", "APEv2", "APEv1")]
    [InlineData("MPEG Audio", "APEv1", "RIFF INFO")]
    [InlineData("WAV", "RIFF INFO", "Lyrics3 v2")]
    [InlineData("AIFF", "AIFF text", "Lyrics3 v2")]
    [InlineData("FLAC", "Vorbis comment", "ID3v2")]
    [InlineData("MP4", "MP4", "ID3v2")]
    [InlineData("ASF", "ASF", "ID3v2")]
    [InlineData("Matroska", "Matroska", "ID3v2")]
    public void The_order_of_the_kinds_of_tags(string format, string first, string second)
    {
        TagField[] fields = [Field(TagFieldKind.Title, "b", second), Field(TagFieldKind.Title, "a", first)];

        Assert.Equal([first, second], Assert.Single(TagMerge.Merge(fields, format)).Values.Select(v => v.Carrier));
    }

    [Fact]
    public void Two_id3v1_values_are_cut_only_if_both_are_full()
    {
        TagField[] fields = [Field(TagFieldKind.Title, "one two three", "ID3v2"), Field(TagFieldKind.Title, "one", "ID3v1", isFull: true), Field(TagFieldKind.Title, "two", "ID3v1")];

        Assert.True(Assert.Single(TagMerge.Merge(fields, "MPEG Audio")).Differs);
    }

    [Theory]
    [InlineData(28, true)]
    [InlineData(29, false)]
    [InlineData(30, false)]
    public void An_id3v1_field_is_full_from_its_last_byte_but_one(int length, bool differs)
    {
        string title = new('a', 40);
        byte[] text = [0, .. Encoding.ASCII.GetBytes(title)];
        byte[] id3v1 = new byte[128];
        "TAG"u8.CopyTo(id3v1);
        Encoding.ASCII.GetBytes(title[..length]).CopyTo(id3v1, 3);
        id3v1[127] = 255;
        byte[] file = [.. Id3v23([.. "TIT2"u8, .. BigEndian(text.Length), 0, 0, .. text]), 0xFF, 0xFB, .. new byte[100], .. id3v1];

        Assert.Equal(differs, Of(file).MergedTags[0].Differs);
    }

    [Fact]
    public void A_cut_id3v2_frame_and_a_cut_asf_attribute_give_nothing()
    {
        byte[] whole = [.. "TPE1"u8, 0, 0, 0, 2, 0, 0, 0, (byte)'A'];
        byte[] cut = [.. "TIT2"u8, 0, 0, 0, 40, 0, 0, 0, (byte)'T'];
        ReportSummary summary = Of(Id3v23([.. whole, .. cut]));

        Assert.Equal("A", Value(summary, "artist"));
        Assert.Null(Value(summary, "title"));

        byte[] body = [2, 0, .. Descriptor("WM/Composer", "C"), .. Descriptor("WM/AlbumTitle", "Cut", stated: 40)];
        summary = Of(AsfBuilder.InHeader("derived-ffmpeg-wmav2-tool-name-lavc", AsfBuilder.Object("D2D0A440-E307-11D2-97F0-00A0C95EA850", body)));

        Assert.Equal("C", Value(summary, "composer"));
        Assert.Null(Value(summary, "album"));
    }

    private static byte[] Descriptor(string name, string value, int stated = -1)
    {
        byte[] n = Encoding.Unicode.GetBytes(name + "\0");
        byte[] v = Encoding.Unicode.GetBytes(value + "\0");
        return [.. BitConverter.GetBytes((ushort)n.Length), .. n, 0, 0, .. BitConverter.GetBytes((ushort)(stated < 0 ? v.Length : stated)), .. v];
    }

    [Fact]
    public void A_number_of_any_length_sorts_as_a_number()
    {
        var summary = new ReportSummary("x", "MPEG Audio", 1, null, null, null, null, null, null, null, null, null, null, null, [], 0, 0, 0)
        {
            MergedTags = [new MergedTag(TagFieldKind.Year, [new TagValue("ID3v2", "20240101123456")], false)],
        };

        Assert.Equal(20240101123456d, SummaryColumns.Find("year")!.ValueOf(summary).Number);
    }

    [Fact]
    public void The_date_attribute_of_a_wma_file_gives_the_year()
    {
        byte[] body = [1, 0, .. Descriptor("date", "2004-05-17")];
        ReportSummary summary = Of(AsfBuilder.InHeader("derived-ffmpeg-wmav2-tool-name-lavc", AsfBuilder.Object("D2D0A440-E307-11D2-97F0-00A0C95EA850", body)));

        Assert.Equal("2004-05-17", summary.MergedTags.Single(t => t.Kind == TagFieldKind.Year).Text);
    }

    // A writer that states no levels puts the track's title at the album's level, where it repeats the Segment's.
    [Fact]
    public void A_matroska_album_title_that_repeats_the_segments_is_the_tracks()
    {
        byte[] info = MatroskaBuilder.Element(0x1549A966, MatroskaBuilder.Unsigned(0x2AD7B1, 1_000_000), MatroskaBuilder.Text(0x7BA9, "Song"));
        byte[] tag = MatroskaBuilder.Element(0x7373, MatroskaBuilder.Element(0x67C8, MatroskaBuilder.Text(0x45A3, "TITLE"), MatroskaBuilder.Text(0x4487, "Song")));
        ReportSummary summary = Of(MatroskaBuilder.File(info, MatroskaBuilder.Element(0x1254C367, tag)));

        Assert.Equal("Song", Value(summary, "title"));
        Assert.Null(Value(summary, "album"));
    }

    [Fact]
    public void A_year_and_a_full_date_of_it_in_one_tag_show_once()
    {
        TagField[] fields = [Field(TagFieldKind.Year, "2004-05-17", "ID3v2"), Field(TagFieldKind.Year, "2004", "ID3v2"), Field(TagFieldKind.Year, "2005", "ID3v2")];

        Assert.Equal("2004-05-17; 2005", Assert.Single(TagMerge.Merge(fields, "MPEG Audio")).Text);
        Assert.Equal("2004-05-17", Assert.Single(TagMerge.Merge([fields[1], fields[0]], "MPEG Audio")).Text);
    }

    [Fact]
    public void A_value_is_one_line_without_controls_or_direction_overrides_and_is_cut()
    {
        Assert.Equal("a b c d שלום", TagFieldList.Clean("\uFEFF a\r\nb\t\u0007c\u2028d \u202Eשלום\u2069\0"));

        string cut = TagFieldList.Clean(new string('x', 10_000));
        Assert.Equal(TagFieldList.MaxLength, cut.Length);
        Assert.EndsWith("…", cut, StringComparison.Ordinal);

        // No half of a character is left before the mark.
        Assert.DoesNotContain(TagFieldList.Clean(new string('x', TagFieldList.MaxLength - 2) + "𝄞𝄞").EnumerateRunes(), r => r.Value == 0xFFFD);

        var fields = new TagFieldList();
        for (int i = 0; i < 100; i++)
        {
            fields.Add(TagFieldKind.Artist, "A" + i, "ID3v2", Node());
        }

        fields.Add(TagFieldKind.Title, " \u0000 ", "ID3v2", Node());
        Assert.Equal(TagFieldList.MaxPerTag, fields.Items.Count);
    }

    [Theory]
    [InlineData("(17)", "Rock")]
    [InlineData("17", "Rock")]
    [InlineData("(17)Hard Rock", "Hard Rock")]
    [InlineData("(4)(17)", "Disco; Rock")]
    [InlineData("((17) is my genre", "(17) is my genre")]
    [InlineData("RX", "Remix")]
    [InlineData("200", "200")]
    public void Id3v2_genre_numbers_are_named(string stored, string shown)
    {
        byte[] frame = [.. "TCON"u8, 0, 0, 0, (byte)(stored.Length + 1), 0, 0, 0, .. Encoding.ASCII.GetBytes(stored)];

        Assert.Equal(shown, Value(Of(Id3v23(frame)), "genre"));
    }

    // The references of a TCON were once taken off by copying the rest of the text for each, which took minutes for one frame of a megabyte.
    [Theory]
    [InlineData(1, 1_000_000)]
    [InlineData(100, 100_000)]
    public void Long_genre_frames_are_read_in_linear_time(int frames, int length)
    {
        byte[] text = [0, .. Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("(1)", length / 3)))];
        byte[] frame = [.. "TCON"u8, .. BigEndian(text.Length), 0, 0, .. text];
        byte[] tag = Id3v23([.. Enumerable.Repeat(frame, frames).SelectMany(f => f)]);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        string? genre = Value(Of(tag), "genre");

        Assert.StartsWith("Classic Rock; Classic Rock", genre, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"Reading took {watch.Elapsed}.");
    }

    private static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    // An ID3v2.3 tag; its size is syncsafe (7 bits a byte).
    private static byte[] Id3v23(byte[] frames) =>
        [.. "ID3"u8, 3, 0, 0, (byte)(frames.Length >> 21 & 0x7F), (byte)(frames.Length >> 14 & 0x7F), (byte)(frames.Length >> 7 & 0x7F), (byte)(frames.Length & 0x7F), .. frames];

    [Fact]
    public void Mp4_numbers_and_genre_numbers_are_read()
    {
        static byte[] Item(string type, uint dataType, byte[] value) => Mp4Builder.Box(type, Mp4Builder.Box("data", Mp4Builder.U32(dataType), new byte[4], value));
        byte[] ilst = Mp4Builder.Box("ilst", Item("trkn", 0, [0, 0, 0, 3, 0, 12, 0, 0]), Item("disk", 0, [0, 0, 0, 1, 0, 0]), Item("gnre", 0, [0, 18]));
        byte[] meta = Mp4Builder.FullBox("meta", Mp4Builder.FullBox("hdlr", new byte[4], "mdir"u8.ToArray(), new byte[13]), ilst);
        ReportSummary summary = Of(Mp4Builder.Join(Mp4Builder.Ftyp(), Mp4Builder.Box("moov", Mp4Builder.Mvhd(), Mp4Builder.Box("udta", meta))));

        Assert.Equal("3/12", Value(summary, "track"));
        Assert.Equal(3, SummaryColumns.Find("track")!.ValueOf(summary).Number);
        Assert.Equal("1", Value(summary, "disc"));
        Assert.Equal("Rock", Value(summary, "genre"));
    }

    // A Tag at the track's level states the track's fields and one at the album's the album's; without the former, the album's artist is the track's.
    [Theory]
    [InlineData(true, "Track Title", "Track Artist", "Album Title", "Album Artist", "3")]
    [InlineData(false, "Segment Title", "Album Artist", "Album Title", null, "7")]
    public void Matroska_levels_say_what_a_tag_is_about(bool hasTrackTag, string title, string artist, string album, string? albumArtist, string track)
    {
        static byte[] Simple(string name, string value) => MatroskaBuilder.Element(0x67C8, MatroskaBuilder.Text(0x45A3, name), MatroskaBuilder.Text(0x4487, value));
        static byte[] Tag(ulong level, params byte[][] simple) => MatroskaBuilder.Element(0x7373, [MatroskaBuilder.Element(0x63C0, MatroskaBuilder.Unsigned(0x68CA, level)), .. simple]);
        byte[] info = MatroskaBuilder.Element(0x1549A966, MatroskaBuilder.Unsigned(0x2AD7B1, 1_000_000), MatroskaBuilder.Text(0x7BA9, "Segment Title"));
        byte[] albumTag = Tag(50, Simple("TITLE", "Album Title"), Simple("ARTIST", "Album Artist"), Simple("PART_NUMBER", "7"));
        byte[] trackTag = Tag(30, Simple("TITLE", "Track Title"), Simple("ARTIST", "Track Artist"), Simple("PART_NUMBER", "3"));
        byte[] tags = MatroskaBuilder.Element(0x1254C367, hasTrackTag ? [albumTag, trackTag] : [albumTag]);
        ReportSummary summary = Of(MatroskaBuilder.File(info, tags));

        Assert.Equal(title, Value(summary, "title"));
        Assert.Equal(artist, Value(summary, "artist"));
        Assert.Equal(album, Value(summary, "album"));
        Assert.Equal(albumArtist, Value(summary, "album-artist"));
        Assert.Equal(track, Value(summary, "track"));
    }

    // LAME's and Windows' ID3v1 beside ID3v2, and the UTF-8 that ffmpeg writes there.
    [Theory]
    [InlineData("Don’t Stop – Café", "446F6E92742053746F70209620436166E9")]
    [InlineData("Don’t Stop – Café", "446F6E27742053746F70202D20436166E9")]
    [InlineData("Café Тест", "436166C3A920D0A2D0B5D181D182")]
    public void Id3v1_text_agrees_with_the_id3v2_text_it_was_written_from(string title, string hex)
    {
        byte[] text = [3, .. Encoding.UTF8.GetBytes(title)];
        byte[] id3v1 = new byte[128];
        "TAG"u8.CopyTo(id3v1);
        Convert.FromHexString(hex).CopyTo(id3v1, 3);
        id3v1[127] = 255;
        MergedTag merged = Of([.. Id3v23([.. "TIT2"u8, .. BigEndian(text.Length), 0, 0, .. text]), 0xFF, 0xFB, .. new byte[100], .. id3v1]).MergedTags[0];

        Assert.Equal(2, merged.Values.Count);
        Assert.False(merged.Differs, merged.Values[1].Text);
    }

    [Fact]
    public void Text_without_a_stated_encoding_is_utf_8_or_windows_1252()
    {
        Assert.Equal("Don’t – €", TagFieldList.Decode([.. "Don"u8, 0x92, .. "t "u8, 0x96, 0x20, 0x80, 0, .. "x"u8], isCut: false));
        Assert.Equal("Café", TagFieldList.Decode("Café"u8, isCut: false));

        // A split UTF-8 character at the end of a full field goes; a lone accented letter there is kept.
        Assert.Equal("é", TagFieldList.Decode([.. "é"u8, 0xC3], isCut: true));
        Assert.Equal("Café", TagFieldList.Decode([.. "Caf"u8, 0xE9], isCut: true));
    }

    // A Tag about the only audio track is the file's, as ffmpeg's muxer writes a stream's tags; with two, neither track's is.
    [Theory]
    [InlineData(1, "Track Title", "Track Album", "3")]
    [InlineData(2, null, null, null)]
    public void Matroska_tags_of_the_only_audio_track_are_the_files(int audioTracks, string? title, string? album, string? track)
    {
        static byte[] Simple(string name, string value) => MatroskaBuilder.Element(0x67C8, MatroskaBuilder.Text(0x45A3, name), MatroskaBuilder.Text(0x4487, value));
        byte[] tracks = MatroskaBuilder.Element(0x1654AE6B, [.. Enumerable.Range(1, audioTracks).Select(i => MatroskaBuilder.OpusTrack((uint)i))]);
        byte[] tag = MatroskaBuilder.Element(0x7373, MatroskaBuilder.Element(0x63C0, MatroskaBuilder.Unsigned(0x63C5, 1)),
            Simple("TITLE", "Track Title"), Simple("ALBUM", "Track Album"), Simple("PART_NUMBER", "3"));
        ReportSummary summary = Of(MatroskaBuilder.File(MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1254C367, tag), tracks));

        Assert.Equal(title, Value(summary, "title"));
        Assert.Equal(album, Value(summary, "album"));
        Assert.Equal(track, Value(summary, "track"));
    }

    [Fact]
    public void Vorbis_totals_stand_behind_their_numbers()
    {
        static byte[] Comment(string text) => [.. BitConverter.GetBytes(text.Length), .. Encoding.UTF8.GetBytes(text)];
        string[] comments = ["TRACKNUMBER=3", "TRACKTOTAL=12", "TOTALDISCS=2", "DISCNUMBER=1"];
        byte[] block = [.. Comment("v"), .. BitConverter.GetBytes(comments.Length), .. comments.SelectMany(Comment)];
        ReportSummary summary = Of(FlacBuilder.Concat(FlacBuilder.Marker, FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 2, 16, 0)), FlacBuilder.Block(4, block, isLast: true)));

        Assert.Equal("3/12", Value(summary, "track"));
        Assert.Equal("1/2", Value(summary, "disc"));
    }

    [Fact]
    public void Ape_items_that_ffmpeg_writes_are_read()
    {
        static byte[] Item(string key, string value) => [.. BitConverter.GetBytes(value.Length), 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(key), 0, .. Encoding.ASCII.GetBytes(value)];
        byte[] items = [.. Item("album_artist", "Them"), .. Item("date", "2004")];
        byte[] footer = [.. "APETAGEX"u8, .. BitConverter.GetBytes(2000), .. BitConverter.GetBytes(items.Length + 32), .. BitConverter.GetBytes(2), .. new byte[12]];
        ReportSummary summary = Of([.. new byte[200], .. items, .. footer]);

        Assert.Equal("Them", Value(summary, "album-artist"));
        Assert.Equal("2004", Value(summary, "year"));
    }

    [Fact]
    public void Riff_info_track_is_read_from_iprt()
    {
        static byte[] Chunk(string id, byte[] body) => [.. Encoding.ASCII.GetBytes(id), .. BitConverter.GetBytes(body.Length), .. body, .. new byte[body.Length % 2]];
        byte[] format = [1, 0, 1, 0, 0x44, 0xAC, 0, 0, 0x88, 0x58, 1, 0, 2, 0, 16, 0];
        byte[] body = [.. "WAVE"u8, .. Chunk("fmt ", format), .. Chunk("data", new byte[8]), .. Chunk("LIST", [.. "INFO"u8, .. Chunk("IPRT", [.. "3/12"u8, 0])])];

        Assert.Equal("3/12", Value(Of(Chunk("RIFF", body)), "track"));
    }

    [Fact]
    public void Mp4_metadata_of_a_track_and_a_value_cut_short_are_not_the_files()
    {
        static byte[] Udta(params byte[][] items) => Mp4Builder.Box("udta",
            Mp4Builder.FullBox("meta", Mp4Builder.FullBox("hdlr", new byte[4], "mdir"u8.ToArray(), new byte[13]), Mp4Builder.Box("ilst", items)));
        // The types of Apple's items start with the byte 0xA9, which the builder's ASCII does not write.
        static byte[] Item(string type, byte[] data)
        {
            byte[] box = Mp4Builder.Box("x" + type, data);
            box[4] = 0xA9;
            return box;
        }

        byte[] whole = Mp4Builder.Box("data", Mp4Builder.U32(1), new byte[4], "Song"u8.ToArray());
        byte[] cut = [.. Mp4Builder.U32(whole.Length + 40), .. whole[4..]];
        byte[] trak = Mp4Builder.Box("trak", Udta(Item("ART", whole)));

        ReportSummary summary = Of(Mp4Builder.Join(Mp4Builder.Ftyp(), Mp4Builder.Box("moov", Mp4Builder.Mvhd(), trak, Udta(Item("alb", whole), Item("nam", cut)))));

        Assert.Equal("Song", Value(summary, "album"));
        Assert.Null(Value(summary, "artist"));
        Assert.Null(Value(summary, "title"));
    }

    private static Node Node() => new("Text", 0, 1);

    private static TagField Field(TagFieldKind kind, string text, string carrier, bool isFull = false) => new(kind, text, carrier, Node()) { IsFull = isFull };

    // A fixture by its folder and name, wherever the folder holds it.
    private static byte[] Find(string fixture)
    {
        string folder = Path.Combine(Fixtures.FixtureDirectory, Path.GetDirectoryName(fixture)!);
        return File.ReadAllBytes(Assert.Single(Directory.GetFiles(folder, Path.GetFileName(fixture), SearchOption.AllDirectories)));
    }

    private static ReportSummary Of(byte[] file) => ReportSummary.From(Analyzer.Analyze("test", new MemoryStream(file)));

    private static string? Value(ReportSummary summary, string column) => SummaryColumns.Find(column)!.ValueOf(summary).Text;
    [Theory]
    [InlineData(1, false, false, "Name of the Track")]
    [InlineData(2, false, false, null)]
    [InlineData(1, true, false, null)]
    [InlineData(1, false, true, "Segment Title")]
    public void A_matroska_tracks_name_is_the_title_where_nothing_else_is(int audioTracks, bool hasVideo, bool hasSegmentTitle, string? title)
    {
        List<byte[]> entries = [.. Enumerable.Range(1, audioTracks).Select(i => MatroskaBuilder.OpusTrack((uint)i, MatroskaBuilder.Text(0x536E, "Name of the Track")))];
        if (hasVideo)
        {
            entries.Add(MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 9), MatroskaBuilder.Unsigned(0x73C5, 9), MatroskaBuilder.Unsigned(0x83, 1), MatroskaBuilder.Text(0x86, "V_VP9"), MatroskaBuilder.Element(0xE0, MatroskaBuilder.Unsigned(0xB0, 2), MatroskaBuilder.Unsigned(0xBA, 2))));
        }

        byte[] info = hasSegmentTitle
            ? MatroskaBuilder.Element(0x1549A966, MatroskaBuilder.Unsigned(0x2AD7B1, 1_000_000), MatroskaBuilder.Text(0x7BA9, "Segment Title"))
            : MatroskaBuilder.Info();
        ReportSummary summary = Of(MatroskaBuilder.File(info, MatroskaBuilder.Element(0x1654AE6B, [.. entries])));

        Assert.Equal(title, summary.MergedTags.SingleOrDefault(t => t.Kind == TagFieldKind.Title)?.Text);
    }

}
