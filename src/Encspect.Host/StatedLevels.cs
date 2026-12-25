using Encspect.Core;

namespace Encspect.Host;

// The host's last step for what files state about gain and loudness (docs/design/stated-gain.md): a source that is a tag's node becomes the copy the report shows; the entries are
// ordered, the stream's own before the file's, each group by the offset of the source; the first StatedLevel.MaxPerStream stay, the rest are counted; and the paths are resolved.
internal static class StatedLevels
{
    // The stream with the entries a tag brought, where it is audio.
    public static StreamInfo With(StreamInfo stream, IReadOnlyList<StatedLevel> levels, int omitted) =>
        stream.Kind != StreamKind.Audio || (levels.Count == 0 && omitted == 0)
            ? stream
            : stream with { StatedLevels = [.. stream.StatedLevels, .. levels], StatedLevelsOmitted = stream.StatedLevelsOmitted + omitted };

    public static StreamInfo Attach(StreamInfo stream, TreePaths paths, IReadOnlyDictionary<Node, Node>? shown)
    {
        if (stream.StatedLevels.Count == 0 && stream.StatedLevelsOmitted == 0)
        {
            return stream;
        }

        List<StatedLevel> ordered = [.. stream.StatedLevels.OrderBy(l => l.IsFileLevel).ThenBy(l => l.Source.Offset)];
        int omitted = stream.StatedLevelsOmitted + Math.Max(0, ordered.Count - StatedLevel.MaxPerStream);
        return stream with
        {
            StatedLevels =
            [
                .. ordered.Take(StatedLevel.MaxPerStream).Select(level =>
                {
                    StatedLevel placed = shown is not null && shown.TryGetValue(level.Source, out Node? copy) ? level with { Source = copy } : level;
                    return placed with { Path = paths.FindOnce(placed.Source) };
                }),
            ],
            StatedLevelsOmitted = omitted,
        };
    }
}
