using System.Globalization;
using Encspect.Core;

namespace Encspect.Host;

// One stated value as the text output and the front ends write it (docs/design/stated-gain.md).
public sealed record StatedLine(string Name, string Text, string Description, string Topic);

// How what a file states about its gain and loudness reads: a block apart from the measured figures, two decimal places always, so a stated value is told from a measured one, and no
// difference between the two.
public static class StatedText
{
    public const string Heading = "what the file says about its gain and loudness, not checked here";

    public const string Description = "Values the file's creator or a tagger wrote into the file's headers or metadata about its gain and loudness. They are claims: none of them is applied (but for Opus's output gain) or checked against the audio, and contradicting ones are all listed.";

    public const string Topic = Topics.StatedGainAndLoudness;

    // The most entries the GUI's summary line names.
    private const int SummaryEntries = 4;

    public static IReadOnlyList<StatedLine> Lines(StreamInfo stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return [.. stream.StatedLevels.Select(level => new StatedLine(Name(level), Value(level) + " (" + Details(level) + ")", level.Description, Topic))];
    }

    // The line that says how many entries the limits left out, or null.
    public static string? Omitted(StreamInfo stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return stream.StatedLevelsOmitted > 0 ? $"{Counts.Of(stream.StatedLevelsOmitted, "more entry", "more entries")} left out, beyond the most a stream holds" : null;
    }

    // The short form of a stream summary: "Stated: Track Gain -6.50 dB · Peak -0.92 dBFS · and 3 more"; null without entries.
    public static string? Summary(StreamInfo stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (stream.StatedLevels.Count == 0)
        {
            return null;
        }

        List<string> parts = [.. stream.StatedLevels.Take(SummaryEntries).Select(level => $"{Name(level)} {Value(level)}")];
        int more = stream.StatedLevels.Count - parts.Count + stream.StatedLevelsOmitted;
        if (more > 0)
        {
            parts.Add($"and {more.ToString(CultureInfo.InvariantCulture)} more");
        }

        return "Stated: " + string.Join(" · ", parts);
    }

    // The GUI's hover text: each entry with its field, carrier and reference.
    public static string Hover(StreamInfo stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return string.Join(Environment.NewLine, Lines(stream).Select(l => $"{l.Name}: {l.Text}").Append(Omitted(stream)).Where(l => l is not null));
    }

    public static string Name(StatedLevel level)
    {
        ArgumentNullException.ThrowIfNull(level);
        return level.Quantity switch
        {
            StatedQuantity.Gain => level.Scope switch { StatedScope.Track => "Track Gain", StatedScope.Album => "Album Gain", _ => "Gain" },
            StatedQuantity.IntegratedLoudness => "Integrated Loudness",
            StatedQuantity.AnchorLoudness => "Anchor Loudness",
            StatedQuantity.SpeechGatedLoudness => "Speech-Gated Loudness",
            StatedQuantity.LoudnessRange => "Loudness Range",
            StatedQuantity.MaximumLoudnessRange => "Maximum of Loudness Range",
            StatedQuantity.MaximumMomentaryLoudness => "Maximum Momentary Loudness",
            StatedQuantity.MaximumShortTermLoudness => "Maximum Short-Term Loudness",
            StatedQuantity.DialogueLevel => "Dialogue Level",
            StatedQuantity.ProgramReferenceLevel => "Program Reference Level",
            StatedQuantity.SamplePeak => "Sample Peak",
            StatedQuantity.TruePeak => "Maximum True Peak Level",
            StatedQuantity.Peak => "Peak",
            _ => throw new ArgumentOutOfRangeException(nameof(level)),
        };
    }

    // "-6.50 dB", and "-31.00 to -24.00 dBFS" where the field changes over the stream.
    public static string Value(StatedLevel level)
    {
        ArgumentNullException.ThrowIfNull(level);
        string low = Number(level.Lowest);
        return level.Highest == level.Lowest ? $"{low} {level.Unit}" : $"{low} to {Number(level.Highest)} {level.Unit}";
    }

    // Hundredths as a number with two decimal places.
    public static string Number(int hundredths)
    {
        long magnitude = Math.Abs((long)hundredths);
        return string.Create(CultureInfo.InvariantCulture, $"{(hundredths < 0 ? "-" : string.Empty)}{magnitude / 100}.{magnitude % 100:00}");
    }

    // A reference level without trailing zeros: "89 dB SPL", "-23 LUFS".
    public static string Reference(LevelReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        string number = Number(reference.Level).TrimEnd('0').TrimEnd('.');
        return $"{number} {reference.Unit}";
    }

    private static string Details(StatedLevel level)
    {
        var parts = new List<string>();
        if (level is { Scope: { } scope, Quantity: not StatedQuantity.Gain })
        {
            parts.Add(scope switch
            {
                StatedScope.Track => "track",
                StatedScope.Album => "album",
                StatedScope.TwoChannelPresentation => "2-channel presentation",
                StatedScope.SixChannelPresentation => "6-channel presentation",
                StatedScope.EightChannelPresentation => "8-channel presentation",
                _ => "16-channel presentation",
            });
        }

        if (level.Reference is { } reference)
        {
            parts.Add("reference " + Reference(reference));
        }

        if (level.Context is { } context)
        {
            if (context.DrcSetId != 0)
            {
                parts.Add(context.DrcSetId == 63 ? "any DRC set" : $"DRC set {context.DrcSetId.ToString(CultureInfo.InvariantCulture)}");
            }

            if (context.EqSetId is { } eqSet && eqSet != 0)
            {
                parts.Add($"EQ set {eqSet.ToString(CultureInfo.InvariantCulture)}");
            }

            if (context.DownmixId != 0)
            {
                parts.Add(context.DownmixId == 127 ? "any downmix" : $"downmix {context.DownmixId.ToString(CultureInfo.InvariantCulture)}");
            }
        }

        if (level.IsApplied)
        {
            parts.Add("applied by the decoder");
        }

        // "REPLAYGAIN_TRACK_PEAK, APEv2; track, reference 89 dB SPL": the field and its carrier, then what qualifies the value.
        string head = $"{level.Field}, {level.Carrier}";
        return parts.Count == 0 ? head : head + "; " + string.Join(", ", parts);
    }
}
