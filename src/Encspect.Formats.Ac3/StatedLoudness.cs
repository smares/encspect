using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Ac3;

// The levels the EMDF loudness payloads of one program's frames state (docs/design/stated-gain.md), each value once: a statistic per quantity that lists them, and one entry
// per quantity whose ends are the lowest and highest. The values of the moment (short-term, momentary and the true peak since the last one) are series (Program).
internal sealed class StatedLoudness
{
    // At most this many values are listed by name; the values are at most 2 048 codes, so the set is bounded.
    private const int Listed = 8;

    private readonly Quantity[] _quantities =
    [
        new("Integrated Loudness", StatedQuantity.IntegratedLoudness, "LUFS", "loudrelgat", "extloudrelgat", Explain.StatIntegratedLoudness, Explain.StatedIntegratedLoudness),
        new("Speech-Gated Loudness", StatedQuantity.SpeechGatedLoudness, "LUFS", "loudspchgat", "extloudspchgat", Explain.StatSpeechGatedLoudness, Explain.StatedSpeechGatedLoudness),
        new("Maximum Short-Term Loudness", StatedQuantity.MaximumShortTermLoudness, "LUFS", "maxloudstrm3s", "maxloudstrm3s", Explain.StatMaximumShortTerm, Explain.StatedMaximumShortTerm),
        new("Maximum Momentary Loudness", StatedQuantity.MaximumMomentaryLoudness, "LUFS", "maxloudmntry", "maxloudmntry", Explain.StatMaximumMomentary, Explain.StatedMaximumMomentary),
        new("Maximum True Peak Level", StatedQuantity.TruePeak, "dBTP", "maxtruepk", "maxtruepk", Explain.StatMaximumTruePeak, Explain.StatedMaximumTruePeak),
        new("Loudness Range", StatedQuantity.LoudnessRange, "LU", "lra", "lra", Explain.StatLoudnessRange, Explain.StatedLoudnessRange),
    ];

    public void Add(EmdfLoudness l)
    {
        _quantities[0].Add(l.RelativeGated, l.IsRelativeGatedExtended);
        _quantities[1].Add(l.SpeechGated, l.IsSpeechGatedExtended);
        _quantities[2].Add(l.MaxShortTerm, false);
        _quantities[3].Add(l.MaxMomentary, false);
        _quantities[4].Add(l.MaxTruePeak, false);
        _quantities[5].Add(l.Range, false);
    }

    public void AddStatistics(Func<string, NodeValue, string, Node> add)
    {
        foreach (Quantity q in _quantities)
        {
            if (q.Values.Count > 0)
            {
                q.Node = add(q.Name, q.Value(), q.StatisticDescription);
            }
        }
    }

    public void AddStatedLevels(StatedLevelList levels, string carrier)
    {
        foreach (Quantity q in _quantities)
        {
            if (q.Node is { } node)
            {
                levels.Add(new StatedLevel
                {
                    Quantity = q.Kind,
                    Lowest = q.Values.Min * 10,
                    Highest = q.Values.Max * 10,
                    Unit = q.Unit,
                    Field = q.HasBase ? q.Field : q.ExtendedField,
                    Carrier = carrier,
                    Source = node,
                    Description = q.StatedDescription,
                });
            }
        }
    }

    private sealed class Quantity(string name, StatedQuantity kind, string unit, string baseField, string extendedField, string statisticDescription, string statedDescription)
    {
        public string Name => name;

        public StatedQuantity Kind => kind;

        public string Unit => unit;

        public string Field => baseField;

        public string ExtendedField => extendedField;

        public string StatisticDescription => statisticDescription;

        public string StatedDescription => statedDescription;

        public SortedSet<int> Values { get; } = [];

        // Whether a value came from the base field; where none did, the entry names the extended one.
        public bool HasBase { get; private set; }

        public Node? Node { get; set; }

        public void Add(int? tenths, bool isExtended)
        {
            if (tenths is { } value)
            {
                Values.Add(value);
                HasBase |= !isExtended;
            }
        }

        public NodeValue Value()
        {
            static string Text(int tenths) => (tenths / 10.0).ToString("F1", CultureInfo.InvariantCulture);
            if (Values.Count == 1)
            {
                return NodeValue.Decimal(Values.Min / 10.0, 1, unit);
            }

            return Values.Count <= Listed
                ? $"{string.Join(", ", Values.Select(Text))} {unit}"
                : $"{Counts.Number(Values.Count)} values from {Text(Values.Min)} to {Text(Values.Max)} {unit}";
        }
    }
}
