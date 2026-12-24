using Encspect.Core;

namespace Encspect.Host;

// The stated gain and loudness of the first audio stream, in hundredths of their units, as the CSV writes them (docs/design/stated-gain.md): per column the first entry in the
// record's order that has the quantity and is not the album's, else the album's, with DRC set 0, downmix 0 and EQ set 0 where it has them; empty where that entry varies. The album
// gain stands beside a track gain only where it is of the same carrier and kind (ReplayGain, R128, RVA2) and states the same reference level, so that the one reference column is true
// of both. Count is how many entries the stream has, those a limit left out included.
public sealed record StatedSummary
{
    public required int Count { get; init; }

    public int? TrackGain { get; init; }

    public int? AlbumGain { get; init; }

    public string? GainReference { get; init; }

    public int? Peak { get; init; }

    public int? TruePeak { get; init; }

    public int? IntegratedLoudness { get; init; }

    public int? LoudnessRange { get; init; }

    public int? DialogueLevel { get; init; }

    internal static StatedSummary From(StreamInfo stream)
    {
        List<StatedLevel> levels = [.. stream.StatedLevels.Where(l => l.Context is null or { DrcSetId: 0, DownmixId: 0, EqSetId: null or 0 })];
        StatedLevel? track = levels.FirstOrDefault(l => l is { Quantity: StatedQuantity.Gain, Scope: StatedScope.Track, IsApplied: false });
        StatedLevel? album = levels.FirstOrDefault(l => l is { Quantity: StatedQuantity.Gain, Scope: StatedScope.Album, IsApplied: false } && (track is null || IsBeside(l, track)));
        LevelReference? reference = (track ?? album)?.Reference;
        return new StatedSummary
        {
            Count = stream.StatedLevels.Count + stream.StatedLevelsOmitted,
            TrackGain = Constant(track),
            AlbumGain = Constant(album),
            GainReference = reference is null ? null : StatedText.Reference(reference),
            Peak = First(StatedQuantity.Peak),
            TruePeak = First(StatedQuantity.TruePeak),
            IntegratedLoudness = First(StatedQuantity.IntegratedLoudness),
            LoudnessRange = First(StatedQuantity.LoudnessRange),
            // The column is in dBFS; Dolby TrueHD states its levels in LUFS and has its own values per presentation, so they are not in it.
            DialogueLevel = Constant(levels.FirstOrDefault(l => l is { Quantity: StatedQuantity.DialogueLevel, Unit: "dBFS" })),
        };

        // The stream's (program's) value before the album's, which a loudnessInfoSet states first.
        int? First(StatedQuantity quantity) => Constant(levels.Where(l => l.Quantity == quantity).OrderBy(l => l.Scope == StatedScope.Album).FirstOrDefault());

        static bool IsBeside(StatedLevel album, StatedLevel track) => album.Carrier == track.Carrier && Kind(album) == Kind(track) && Equals(album.Reference, track.Reference);

        // The kinds of gain one carrier can hold side by side; every other carrier holds one.
        static string Kind(StatedLevel level) => level.Field.Split(['_', ' '])[0] is "REPLAYGAIN" or "R128" or "RVA2" ? level.Field.Split(['_', ' '])[0] : string.Empty;

        static int? Constant(StatedLevel? level) => level is not null && level.Lowest == level.Highest ? level.Lowest : null;
    }
}
