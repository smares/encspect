namespace Encspect.Core;

// What a file states about its gain or loudness (docs/design/stated-gain.md). A claim of the file, never a result: the values stand beside the measured figures, no difference
// between them is drawn, and no decoder applies them (IsApplied marks Opus's output gain, which the decoder does). Levels that change with the signal (dynrng, compr, RANGE,
// uniDrcGain) are series, never entries.
public sealed record StatedLevel
{
    public required StatedQuantity Quantity { get; init; }

    // Hundredths of Unit; both are the same where the field never changes over the stream.
    public required int Lowest { get; init; }

    public required int Highest { get; init; }

    public required string Unit { get; init; }

    public LevelReference? Reference { get; init; }

    public StatedScope? Scope { get; init; }

    public required string Field { get; init; }

    public required string Carrier { get; init; }

    public required Node Source { get; init; }

    public required string Description { get; init; }

    // The most entries one tag and one stream hold, in file order; the tree still holds every value.
    public const int MaxPerTag = 64;

    public const int MaxPerStream = 256;

    // The decoder applies it: Opus's output gain.
    public bool IsApplied { get; init; }

    // Stated for the file, not for this stream: a tag around the file or a container's file-level metadata.
    public bool IsFileLevel { get; init; }

    // What MPEG-D and MP4's ludt state beside a value; null for every other carrier.
    public LoudnessContext? Context { get; init; }

    // The child indexes of Source in the report's tree, which the host resolves as it does a finding's; null until then.
    public IReadOnlyList<int>? Path { get; init; }

    // One value, which Lowest and Highest both hold.
    public static StatedLevel Single(StatedQuantity quantity, int value, string unit, LevelReference? reference, StatedScope? scope, string field, string carrier, Node source, string description) => new()
    {
        Quantity = quantity,
        Lowest = value,
        Highest = value,
        Unit = unit,
        Reference = reference,
        Scope = scope,
        Field = field,
        Carrier = carrier,
        Source = source,
        Description = description,
    };

    // Hundredths of the unit, rounded to the nearest with halves up.
    public static int Hundredths(double value) => (int)Math.Floor((value * 100) + 0.5);

    // What a tree node of the value holds: itself, but where it is a half between two hundredths, the one the record takes, since formatting it would round it to even.
    public static double Shown(double value) =>
        Hundredths(value) == 0 ? 0.0 : (value * 100) - Math.Floor(value * 100) == 0.5 ? Hundredths(value) / 100.0 : value;

    // An amplitude as a fraction of full scale, in hundredths of a dB relative to full scale; a peak of 0 has no level and gives no entry.
    public static int AmplitudeHundredths(double fraction) => (int)Math.Floor((2000 * DetMath.Log10(fraction)) + 0.5);
}

public enum StatedQuantity
{
    Gain,
    IntegratedLoudness,
    AnchorLoudness,
    SpeechGatedLoudness,
    LoudnessRange,
    MaximumLoudnessRange,
    MaximumMomentaryLoudness,
    MaximumShortTermLoudness,
    DialogueLevel,
    ProgramReferenceLevel,
    SamplePeak,
    TruePeak,

    // The format does not say whether it is a sample peak or a true peak.
    Peak,
}

public enum StatedScope
{
    Track,
    Album,

    // The presentations of a Dolby TrueHD stream.
    TwoChannelPresentation,
    SixChannelPresentation,
    EightChannelPresentation,
    SixteenChannelPresentation,
}

// The level a gain aims at, in hundredths of its unit: -2300 LUFS, 8900 dB SPL.
public sealed record LevelReference(int Level, string Unit);

// What MPEG-D's loudnessInfo() and ludt state beside a value: the DRC set and downmix it describes, the EQ set (loudnessInfoV1() and ludt) and, per measurement, its system and reliability in the words
// of the tree's nodes.
public sealed record LoudnessContext(int DrcSetId, int DownmixId, int? EqSetId = null, string? MeasurementSystem = null, string? Reliability = null);

// The entries a parser gathers for one stream: the first MaxPerStream in the order added, and a count of the rest.
public sealed class StatedLevelList(int max = StatedLevel.MaxPerStream)
{
    private readonly List<StatedLevel> _items = [];

    public IReadOnlyList<StatedLevel> Items => _items;

    public int Omitted { get; private set; }

    public void Add(StatedLevel level)
    {
        ArgumentNullException.ThrowIfNull(level);
        if (_items.Count < max)
        {
            _items.Add(level);
        }
        else
        {
            Omitted++;
        }
    }

    // Counts entries its caller read and did not hold.
    public void Omit(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        Omitted += count;
    }
}
