using System.Buffers.Binary;
using Encspect.Core;

namespace Encspect.Formats.Matroska;

// What the SimpleTags state about gain and loudness (draft-ietf-cellar-tags-25, section 4.10; docs/design/stated-gain.md): REPLAYGAIN_GAIN and
// REPLAYGAIN_PEAK as UTF-8, the five EBU_R128 names as binary floating-point numbers, and the ReplayGain keys that name the track or the album
// (REPLAYGAIN_TRACK_GAIN and the rest, as ffmpeg writes them from the metadata it is given). What a value applies to comes from the Tag's Targets
// (RFC 9559, section 5.1.8.1.1): the TargetTypeValue, 50 where absent, and the TagTrackUIDs, none or 0 for every track.

// The entries of one Tag element: the tracks it names, none for the whole Segment.
internal sealed record TagLevels(ulong[] Tracks, IReadOnlyList<StatedLevel> Levels, int Omitted);

// A SimpleTag of a Tag about the whole Segment or about tracks: its TargetTypeValue (30 a track, 50 an album), its name in capitals, its text,
// and the UIDs of the tracks it is about, none for the whole Segment.
internal sealed record TagText(ulong Level, string Name, string Text, Node Node, IReadOnlyList<ulong> Tracks);

internal sealed record StatedIndex(StatedLevelList File, Dictionary<ulong, StatedLevelList> Tracks);

internal sealed partial class FileReader
{
    private const string Carrier = "Matroska";

    // Larger than any figure a file states in earnest, so that hundredths fit an int with room to spare.
    private const double MaxLoudness = 1_000_000;

    private const string Claimed = " Written by whoever wrote the tag, not checked here (draft-ietf-cellar-tags, section 4.10).";

    private static readonly Dictionary<string, (StatedQuantity Quantity, string Unit, string Description)> R128Names = new(StringComparer.Ordinal)
    {
        ["EBU_R128_LOUDNESS"] = (StatedQuantity.IntegratedLoudness, "LUFS", "The EBU R 128 loudness, a floating-point number read as LUFS relative to full scale; the draft adds that it is normalized to a target level of -23.0 LUFS." + Claimed),
        ["EBU_R128_MAX_TRUE_PEAK"] = (StatedQuantity.TruePeak, "dBTP", "The EBU R 128 maximum true peak level, a floating-point number in dBTP." + Claimed),
        ["EBU_R128_LOUDNESS_RANGE"] = (StatedQuantity.LoudnessRange, "LU", "The EBU R 128 loudness range, a floating-point number in LU (EBU Tech 3342)." + Claimed),
        ["EBU_R128_MAX_MOMENTARY_LOUDNESS"] = (StatedQuantity.MaximumMomentaryLoudness, "LUFS", "The EBU R 128 maximum momentary loudness, a floating-point number in LUFS over a sliding window of 0.4 s (EBU Tech 3341)." + Claimed),
        ["EBU_R128_MAX_SHORT_LOUDNESS"] = (StatedQuantity.MaximumShortTermLoudness, "LUFS", "The EBU R 128 maximum short-term loudness, a floating-point number in LUFS over a sliding window of 3 s (EBU Tech 3341)." + Claimed),
    };

    // The names of the SimpleTags a summary shows.
    private static readonly HashSet<string> TextNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "TITLE", "ARTIST", "ALBUM", "ALBUM_ARTIST", "ALBUMARTIST", "COMPOSER", "GENRE", "PART_NUMBER", "TRACKNUMBER", "TRACK", "DISCNUMBER", "DISC",
        "DATE_RELEASED", "DATE_RECORDED", "DATE", "YEAR",
    };

    // Opus's gain comments, which ffmpeg copies into SimpleTags when it remuxes Ogg Opus: defined for Opus only (RFC 7845), so listed for Opus tracks only.
    private static readonly Dictionary<string, (StatedScope Scope, string Description)> R128GainKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["R128_TRACK_GAIN"] = (StatedScope.Track, "Opus's R128 track gain, a Q7.8 number in dB to add to the output gain for -23 LUFS (RFC 7845 section 5.2.1), copied into a tag." + " Written by whoever wrote the tag, not checked here."),
        ["R128_ALBUM_GAIN"] = (StatedScope.Album, "Opus's R128 album gain, a Q7.8 number in dB to add to the output gain for -23 LUFS (RFC 7845 section 5.2.1), copied into a tag." + " Written by whoever wrote the tag, not checked here."),
    };

    private StatedTag? _statedTag;
    private SimpleTagValues? _simpleTag;
    private int _simpleDepth;

    // What a Tag about the whole Segment and the Info's Title give a summary (draft-ietf-cellar-tags): a Tag at the track's level (30) states
    // the track's fields, and at the album's (50, which a Tag without a TargetTypeValue has) the album's, so a title there names the album. Writers
    // that state no level, such as ffmpeg's, put the track's fields there too: with no Tag at the track's level, an artist and a part number at
    // the album's level are the track's.
    private void AddTagFields(SegmentState segment)
    {
        // The tags of the only audio track are the file's; those of one track among several are not.
        ulong? only = segment.Tracks.Where(t => t.IsAudio).ToList() is [{ Uid: { } uid }] ? uid : null;
        List<TagText> texts = [.. segment.TagTexts.Where(t => t.Tracks.Count == 0 || t.Tracks is [var about] && about == only)];
        List<TagText> track = [.. texts.Where(t => t.Level <= 30)];
        List<TagText> album = [.. texts.Where(t => t.Level is > 30 and <= 50)];
        bool hasTrackArtist = track.Any(t => t.Name == "ARTIST");
        if (!track.Any(t => t.Name == "TITLE") && segment is { Title: { } title, TitleNode: { } titleNode })
        {
            _context.AddTagField(TagFieldKind.Title, title, Carrier, titleNode);
        }

        Add(TagFieldKind.Title, track, "TITLE");
        // FFmpeg's muxer writes a stream's title as the track's Name, which is the file's title where no other is given and the track is all it holds.
        if (!track.Any(t => t.Name == "TITLE") && segment.Title is null && !segment.Tracks.Any(t => t.HasVideo)
            && segment.Tracks.Where(t => t.IsAudio).ToList() is [{ Name: { Length: > 0 } name, NameNode: { } nameNode }])
        {
            _context.AddTagField(TagFieldKind.Title, name, Carrier, nameNode);
        }

        // A title at the album's level that repeats the Segment's is the track's, from a writer that states no levels.
        Add(TagFieldKind.Album, [.. album.Where(t => t.Name != "TITLE" || t.Text != segment.Title)], "TITLE", "ALBUM");
        Add(TagFieldKind.Album, track, "ALBUM");
        Add(TagFieldKind.Artist, hasTrackArtist ? track : album, "ARTIST");
        Add(TagFieldKind.AlbumArtist, hasTrackArtist ? album : [], "ARTIST");
        Add(TagFieldKind.AlbumArtist, texts, "ALBUM_ARTIST", "ALBUMARTIST");
        Add(TagFieldKind.Composer, texts, "COMPOSER");
        Add(TagFieldKind.Genre, texts, "GENRE");
        Add(TagFieldKind.Track, track.Count > 0 ? track : album, "PART_NUMBER", "TRACKNUMBER", "TRACK");
        Add(TagFieldKind.Disc, texts, "DISCNUMBER", "DISC");

        // A date of release before one of recording.
        if (new[] { "DATE_RELEASED", "DATE_RECORDED", "DATE", "YEAR" }.FirstOrDefault(name => texts.Any(t => t.Name == name)) is { } date)
        {
            Add(TagFieldKind.Year, texts, date);
        }

        void Add(TagFieldKind kind, List<TagText> tags, params string[] names)
        {
            foreach (TagText tag in tags.Where(t => names.Contains(t.Name)))
            {
                _context.AddTagField(kind, tag.Text, Carrier, tag.Node);
            }
        }
    }

    private void BeginStated(ElementDefinition definition)
    {
        if (definition.Id == 0x7373)
        {
            _statedTag = new StatedTag();
            _simpleDepth = 0;
        }
        else if (_statedTag is not null && ++_simpleDepth == 1)
        {
            _simpleTag = new SimpleTagValues();
        }
    }

    // A SimpleTag inside another is an attribute of it (draft-ietf-cellar-tags, section 3), so only the Tag's own SimpleTags are read.
    private void EndStated(SegmentState segment, ElementDefinition definition)
    {
        if (_statedTag is not { } tag)
        {
            return;
        }

        if (definition.Id == 0x7373)
        {
            FinishStatedTag(segment, tag);
            _statedTag = null;
        }
        else if (_simpleDepth-- == 1 && _simpleTag is { Name: { } name } simple)
        {
            // Only names that can give an entry are held, so a Tag of any size holds no others.
            if (R128Names.ContainsKey(name) || R128GainKeys.ContainsKey(name) || name.StartsWith("REPLAYGAIN_", StringComparison.OrdinalIgnoreCase)
                || TextNames.Contains(name) && tag.Simple.Count < TagFieldList.MaxPerContext)
            {
                tag.Simple.Add(simple);
            }

            _simpleTag = null;
        }
    }

    private void CollectStated(ElementDefinition definition, ElementHeader header, Node node, Leaf leaf)
    {
        if (_statedTag is not { } tag)
        {
            return;
        }

        // A value that the end of the file or of the parent cuts short is not read, and a target cut short names nothing.
        bool isWhole = header.Size == (ulong)leaf.Length;
        if (!isWhole && IsTarget(definition.Id))
        {
            tag.IsAboutPart = true;
            return;
        }

        switch (definition.Id)
        {
            case 0x68CA:
                tag.TargetType = leaf.U;
                tag.HasTargetType = true;
                break;
            case 0x63C5 when leaf.U == 0:
                // "If the value is set to 0 at this level, the Tags apply to all tracks" (RFC 9559, section 5.1.8.1.1.3), whatever else the Tag names.
                tag.IsForAllTracks = true;
                break;
            case 0x63C5 when tag.Tracks.Count < StatedLevel.MaxPerStream:
                tag.Tracks.Add(leaf.U);
                break;
            case 0x63C4 or 0x63C6 or 0x63C7 or 0x63C9 when leaf.U != 0:
                tag.IsAboutPart = true;
                break;
            case 0x45A3 when _simpleDepth == 1 && _simpleTag is { } simple:
                simple.Name = leaf.Text;
                break;
            case 0x4487 when _simpleDepth == 1 && _simpleTag is { } simple && isWhole:
                simple.Text = leaf.Text;
                simple.TextNode = node;
                break;
            case 0x4485 when _simpleDepth == 1 && _simpleTag is { } simple && isWhole:
                simple.BinaryNode = node;
                simple.BinaryLength = leaf.Length;
                simple.Number = leaf.Length switch
                {
                    4 => BinaryPrimitives.ReadSingleBigEndian(ReadAt(header.DataOffset, 4)),
                    8 => BinaryPrimitives.ReadDoubleBigEndian(ReadAt(header.DataOffset, 8)),
                    _ => double.NaN,
                };
                break;
        }
    }

    // TargetTypeValue, TagTrackUID and the UIDs that make a Tag about a part: one that cannot be read leaves what the Tag is about unknown.
    private static bool IsTarget(ulong id) => id is 0x68CA or 0x63C5 or 0x63C4 or 0x63C6 or 0x63C7 or 0x63C9;

    private void UnreadableTarget(ElementDefinition definition)
    {
        if (_statedTag is { } tag && IsTarget(definition.Id))
        {
            tag.IsAboutPart = true;
        }
    }

    // A Tag about chapters, editions, attachments or block additions states nothing about a track as a whole.
    private void FinishStatedTag(SegmentState segment, StatedTag tag)
    {
        if (tag.IsAboutPart)
        {
            return;
        }

        // Which track is the only audio one is known once the whole Segment is read, so a Tag about tracks is held with their UIDs. One that states
        // no level is about its track: ffmpeg's muxer writes a stream's artist so.
        ulong[] about = tag.IsForAllTracks ? [] : [.. tag.Tracks];
        ulong level = about.Length > 0 && !tag.HasTargetType ? 30 : tag.TargetType;
        foreach (SimpleTagValues simple in tag.Simple)
        {
            if (TextNames.Contains(simple.Name!) && simple is { Text.Length: > 0, TextNode: { } node } && segment.TagTexts.Count < TagFieldList.MaxPerContext)
            {
                segment.TagTexts.Add(new TagText(level, simple.Name!.ToUpperInvariant(), simple.Text, node, about));
            }
        }

        StatedScope? scope = tag.TargetType switch
        {
            30 => StatedScope.Track,
            50 => StatedScope.Album,
            _ => null,
        };
        var list = new StatedLevelList(StatedLevel.MaxPerTag);
        var replayGain = new StatedLevelText.ReplayGain(Carrier);
        foreach (SimpleTagValues simple in tag.Simple)
        {
            string name = simple.Name!;
            if (R128Names.TryGetValue(name, out (StatedQuantity Quantity, string Unit, string Description) r128))
            {
                // An empty TagString or TagBinary says that a higher level's value does not apply and the real one is not known (RFC 9559, section 24.2).
                bool isEmpty = simple.BinaryNode is not null ? simple.BinaryLength == 0 : string.IsNullOrEmpty(simple.Text);
                if (scope is null || isEmpty || (simple.BinaryNode ?? simple.TextNode) is not { } node)
                {
                    continue;
                }

                if (simple.BinaryNode is null || !(Math.Abs(simple.Number) < MaxLoudness))
                {
                    _findings.Add(Severity.Info, "matroska.loudness-invalid", node, count =>
                        $"{(count == 1 ? $"{name} holds no" : $"{Counts.Number(count)} EBU_R128 tags hold no")} finite number of 4 or 8 bytes in a TagBinary, the form the name's definition asks for (draft-ietf-cellar-tags, section 4.10), below 1,000,000 in magnitude (the limit of what is listed here){(count == 1 ? string.Empty : $"; the first is {name}")}, so nothing is listed for {(count == 1 ? "it" : "them")}.");
                    continue;
                }

                list.Add(StatedLevel.Single(r128.Quantity, StatedLevel.Hundredths(simple.Number), r128.Unit, null, scope, name, Carrier, simple.BinaryNode, r128.Description));
                continue;
            }

            if (R128GainKeys.TryGetValue(name, out (StatedScope Scope, string Description) gain))
            {
                if (simple.TextNode is { } gainNode && !string.IsNullOrEmpty(simple.Text))
                {
                    R128Gain(list, name, simple.Text, gain.Scope, gain.Description, gainNode);
                }

                continue;
            }

            // An empty value is a Tag's way to keep a value of a higher level from applying (RFC 9559, section 24.2).
            if (simple.TextNode is not { } textNode || string.IsNullOrEmpty(simple.Text))
            {
                continue;
            }

            if (StatedLevelText.IsReplayGainKey(name))
            {
                replayGain.Add(name, simple.Text, () => textNode);
            }
            else if (scope is not null && (name.Equals("REPLAYGAIN_GAIN", StringComparison.OrdinalIgnoreCase) || name.Equals("REPLAYGAIN_PEAK", StringComparison.OrdinalIgnoreCase)))
            {
                replayGain.Add(name, simple.Text, () => textNode, scope);
            }
        }

        replayGain.AddTo(list);
        if (replayGain.InvalidCount > 0)
        {
            string message = replayGain.InvalidMessage;
            _findings.Add(Severity.Info, "matroska.replaygain-invalid", replayGain.InvalidNode!(), count =>
                count == 1 ? message : $"{message} {Counts.Number(count - 1)} more {(count == 2 ? "Tag holds" : "Tags hold")} such values.");
        }

        if (list.Items.Count > 0 || list.Omitted > 0)
        {
            segment.TagLevels.Add(new TagLevels(tag.IsForAllTracks ? [] : [.. tag.Tracks.Distinct()], list.Items, list.Omitted));
        }
    }

    // RFC 7845 section 5.2.1's Q7.8 integer and its reference; the scope is the key's, as it is in an Ogg stream's comments.
    private void R128Gain(StatedLevelList list, string name, string text, StatedScope scope, string description, Node node)
    {
        if (!StatedLevelText.TryR128(text.TrimEnd('\0'), out int q78))
        {
            string shown = StatedLevelText.Quoted(text, 20);
            _findings.Add(Severity.Info, "matroska.r128-gain-invalid", node, count =>
                $"{(count == 1 ? $"{name} holds" : $"{Counts.Number(count)} R128 gain tags hold")} no integer from -32,768 to 32,767 in at most 6 characters (RFC 7845, section 5.2.1){(count == 1 ? ": " : $"; the first is {name}: ")}\"{shown}\".");
            return;
        }

        list.Add(StatedLevel.Single(StatedQuantity.Gain, StatedLevel.Hundredths(q78 / 256.0), "dB", StatedLevelText.R128Reference, scope, name.ToUpperInvariant(), Carrier, node, description));
    }

    // The stream with the entries of the Tags that name its track, then those for every track of the Segment.
    private static StreamInfo WithStated(SegmentState segment, TrackInfo track, StreamInfo stream)
    {
        if (segment.TagLevels.Count == 0)
        {
            return stream;
        }

        StatedIndex index = segment.Stated ??= IndexStated(segment.TagLevels);
        var list = new StatedLevelList();
        int omitted = stream.StatedLevelsOmitted + index.File.Omitted;
        foreach (StatedLevel level in stream.StatedLevels)
        {
            list.Add(level);
        }

        if (track.Uid is { } uid && index.Tracks.TryGetValue(uid, out StatedLevelList? own))
        {
            omitted += own.Omitted;
            foreach (StatedLevel level in own.Items)
            {
                if (AppliesTo(level, track))
                {
                    list.Add(level);
                }
            }
        }

        foreach (StatedLevel level in index.File.Items)
        {
            if (AppliesTo(level, track))
            {
                list.Add(level);
            }
        }

        return stream with { StatedLevels = [.. list.Items], StatedLevelsOmitted = omitted + list.Omitted };
    }

    // The R128 gains are relative to Opus's output (RFC 7845), so they are listed for Opus tracks only.
    private static bool AppliesTo(StatedLevel level, TrackInfo track) => track.CodecId is "A_OPUS" or "A_OPUS/EXPERIMENTAL" || !level.Field.StartsWith("R128_", StringComparison.Ordinal);

    private static StatedIndex IndexStated(List<TagLevels> tags)
    {
        var index = new StatedIndex(new StatedLevelList(), []);
        foreach (TagLevels tag in tags)
        {
            if (tag.Tracks.Length == 0)
            {
                index.File.Omit(tag.Omitted);
                foreach (StatedLevel level in tag.Levels)
                {
                    index.File.Add(level with { IsFileLevel = true });
                }

                continue;
            }

            foreach (ulong uid in tag.Tracks)
            {
                if (!index.Tracks.TryGetValue(uid, out StatedLevelList? list))
                {
                    index.Tracks.Add(uid, list = new StatedLevelList());
                }

                list.Omit(tag.Omitted);
                foreach (StatedLevel level in tag.Levels)
                {
                    list.Add(level);
                }
            }
        }

        return index;
    }

    private sealed class StatedTag
    {
        public ulong TargetType { get; set; } = 50;

        public bool HasTargetType { get; set; }

        public List<ulong> Tracks { get; } = [];

        public bool IsAboutPart { get; set; }

        public bool IsForAllTracks { get; set; }

        public List<SimpleTagValues> Simple { get; } = [];
    }

    private sealed class SimpleTagValues
    {
        public string? Name { get; set; }

        public string? Text { get; set; }

        public Node? TextNode { get; set; }

        public Node? BinaryNode { get; set; }

        public double Number { get; set; }

        public long BinaryLength { get; set; }
    }
}
