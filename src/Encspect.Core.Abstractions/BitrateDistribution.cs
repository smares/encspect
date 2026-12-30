using System.Globalization;

namespace Encspect.Core;

// The tally of "Bitrate Distribution" and "Bitrate Mode" that the formats with units of varying size share: each unit's bitrate counted into
// ranges of 32 kbps, the last open-ended. A parser adds the bitrate of each unit it counts in its bitrate statistics and calls AddTo
// after "Maximum Bitrate". Memory is bounded by the number of ranges (at most 1,001), whatever the length of the stream.
public sealed class BitrateDistribution
{
    private const int BinWidth = 32;
    private const int LastBin = 1000;

    private readonly SortedDictionary<int, int> _bins = [];

    public long Units { get; private set; }

    public double Minimum { get; private set; } = double.MaxValue;

    public double Maximum { get; private set; }

    public void Add(double kbps, long count = 1)
    {
        Units += count;
        Minimum = Math.Min(Minimum, kbps);
        Maximum = Math.Max(Maximum, kbps);
        int bin = (int)Math.Min(LastBin, Math.Floor(kbps / BinWidth));
        _bins[bin] = _bins.GetValueOrDefault(bin) + (int)count;
    }

    // Whether the stream's bitrate is variable by the decision "Bitrate Mode" shows: the mode the stream or its container states (isVariable),
    // else whether the units differ in bitrate. A stream with a single unit, or none, is not variable.
    public bool IsVariable(bool? stated = null) => stated ?? (Units > 1 && Maximum > Minimum);

    // Adds "Bitrate Mode" and "Bitrate Distribution" to statistics, none without a unit; cover makes a node over the stream's bytes, with its
    // description. unitName and unitPlural are the format's unit nouns ("Frame", "Frames"), which the descriptions use. isVariable is the mode the
    // stream or its container states (a nominal bitrate that changes, a variable bitrate flag), or null when it states none; the mode then follows
    // the units' own bitrates. modeBasis describes "Bitrate Mode" where the parser decided it on other grounds.
    public void AddTo(Node statistics, Func<string, NodeValue?, string, Node> cover, string unitName, string unitPlural, bool? isVariable = null, string? modeBasis = null)
    {
        if (Units == 0)
        {
            return;
        }

        string unit = unitName.ToLowerInvariant();
        string plural = unitPlural.ToLowerInvariant();
        string mode = isVariable is { } stated ? (stated ? "variable" : "constant") : Units == 1 ? "unknown" : Maximum > Minimum ? "variable" : "constant";
        statistics.Add(cover("Bitrate Mode", mode, modeBasis ?? $"Whether the bitrate is constant or variable: the mode the stream or its container states where it states one, else variable where the {plural} differ in bitrate, constant where they do not, and unknown for a single {unit}, since one {unit} shows no variation."));
        Node distribution = statistics.Add(cover("Bitrate Distribution", null, $"How many {plural} fall in each bitrate range of 32 kbps."));
        foreach ((int bin, int count) in _bins)
        {
            string range = bin == LastBin ? $"{Counts.Number(bin * BinWidth)} kbps and more" : $"{Counts.Number(bin * BinWidth)} to {Counts.Number((bin * BinWidth) + BinWidth - 1)} kbps";
            string units = count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? unit : plural);
            string share = (Math.Round(count * 1000.0 / Units, MidpointRounding.ToEven) / 10).ToString("F1", CultureInfo.InvariantCulture) + "%";
            distribution.Add(cover(range, $"{units} ({share})", $"The {plural} whose bitrate falls in this range, and their share."));
        }
    }
}
