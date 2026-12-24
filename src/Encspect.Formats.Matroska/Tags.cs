using System.Buffers.Binary;
using Encspect.Core;

namespace Encspect.Formats.Matroska;

// What the SimpleTags state about gain and loudness (draft-ietf-cellar-tags-25, section 4.10; docs/design/stated-gain.md): REPLAYGAIN_GAIN and
// REPLAYGAIN_PEAK as UTF-8, the five EBU_R128 names as binary floating-point numbers, and the ReplayGain keys that name the track or the album
// (REPLAYGAIN_TRACK_GAIN and the rest, as ffmpeg writes them from the metadata it is given). What a value applies to comes from the Tag's Targets
// (RFC 9559, section 5.1.8.1.1): the TargetTypeValue, 50 where absent, and the TagTrackUIDs, none or 0 for every track.

// The entries of one Tag element: the tracks it names, none for the whole Segment.
internal sealed record TagLevels(ulong[] Tracks, IReadOnlyList<StatedLevel> Levels, int Omitted);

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

    private StatedTag? _statedTag;
    private SimpleTagValues? _simpleTag;
    private int _simpleDepth;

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
            if (R128Names.ContainsKey(name) || name.StartsWith("REPLAYGAIN_", StringComparison.OrdinalIgnoreCase))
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

        // A value that the end of the file cuts short is not read.
        bool isWhole = header.End is { } end && end <= _reader.End;
        switch (definition.Id)
        {
            case 0x68CA:
                tag.TargetType = leaf.U;
                break;
            case 0x63C5 when leaf.U != 0 && tag.Tracks.Count < StatedLevel.MaxPerStream:
                tag.Tracks.Add(leaf.U);
                break;
            case 0x63C4 or 0x63C6 or 0x63C9 when leaf.U != 0:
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
                simple.Number = leaf.Length switch
                {
                    4 => BinaryPrimitives.ReadSingleBigEndian(ReadAt(header.DataOffset, 4)),
                    8 => BinaryPrimitives.ReadDoubleBigEndian(ReadAt(header.DataOffset, 8)),
                    _ => double.NaN,
                };
                break;
        }
    }

    // A Tag about chapters, editions or attachments states nothing about a track as a whole.
    private void FinishStatedTag(SegmentState segment, StatedTag tag)
    {
        if (tag.IsAboutPart)
        {
            return;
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
                if (scope is null || (simple.BinaryNode ?? simple.TextNode) is not { } node)
                {
                    continue;
                }

                if (simple.BinaryNode is null || !(Math.Abs(simple.Number) < MaxLoudness))
                {
                    _findings.Add(Severity.Info, "matroska.loudness-invalid", node, count =>
                        $"{(count == 1 ? $"{name} holds no" : $"{count} EBU_R128 tags hold no")} finite number of 4 or 8 bytes in a TagBinary, which the name's definition asks for (draft-ietf-cellar-tags, section 4.10){(count == 1 ? string.Empty : $"; the first is {name}")}, so nothing is listed for {(count == 1 ? "it" : "them")}.");
                    continue;
                }

                list.Add(StatedLevel.Single(r128.Quantity, StatedLevel.Hundredths(simple.Number), r128.Unit, null, scope, name, Carrier, simple.BinaryNode, r128.Description));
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
                count == 1 ? message : $"{message} {count - 1} more {(count == 2 ? "Tag holds" : "Tags hold")} such values.");
        }

        if (list.Items.Count > 0 || list.Omitted > 0)
        {
            segment.TagLevels.Add(new TagLevels([.. tag.Tracks.Distinct()], list.Items, list.Omitted));
        }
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
                list.Add(level);
            }
        }

        foreach (StatedLevel level in index.File.Items)
        {
            list.Add(level);
        }

        return stream with { StatedLevels = [.. list.Items], StatedLevelsOmitted = omitted + list.Omitted };
    }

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

        public List<ulong> Tracks { get; } = [];

        public bool IsAboutPart { get; set; }

        public List<SimpleTagValues> Simple { get; } = [];
    }

    private sealed class SimpleTagValues
    {
        public string? Name { get; set; }

        public string? Text { get; set; }

        public Node? TextNode { get; set; }

        public Node? BinaryNode { get; set; }

        public double Number { get; set; }
    }
}
