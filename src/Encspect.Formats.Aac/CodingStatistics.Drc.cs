using Encspect.Core;

namespace Encspect.Formats.Aac;

internal static partial class CodingStatistics
{
    // The statistics of the MPEG-D DRC data of a USAC stream (docs/design/drc-loudness.md): the DRC sets and the loudness the configuration states, and the access units whose DRC payload
    // states a gain. Everything is what the stream states; nothing is applied or checked against the audio. Returns the node the "DRC Gain" series is anchored to.
    private static Node? AddDrc(Node statistics, UsacSetup usac, CodingTally tally, Func<string, NodeValue?, string, string?, Node> cover)
    {
        MpegDrcConfig? drc = usac.Elements.Select(e => e.Drc).FirstOrDefault(d => d is not null);
        LoudnessInfoSet? loudness = usac.ConfigExtensions.Select(e => e.Loudness).FirstOrDefault(l => l is not null);
        if (drc is { Instructions.Count: > 0 })
        {
            Node sets = statistics.Add(cover("DRC Sets", NodeValue.Integer(drc.Instructions.Count, "DRC sets", "DRC set"), Explain.StatDrcSets, Topics.MpegDrc));
            foreach (DrcInstructions set in drc.Instructions)
            {
                string downmix = set.DownmixId switch { 0 => "base layout", 127 => "any downmix", _ => $"downmix {set.DownmixId}" };
                sets.Add(cover($"DRC Set {set.SetId}", $"{MpegDrcTables.EffectNames(set.Effect)}, {downmix}", Explain.StatDrcSet, null));
            }
        }

        if (loudness is { Infos.Count: > 0 })
        {
            Node stated = statistics.Add(cover("Loudness (Stated)", NodeValue.Integer(loudness.Infos.Count, "entries", "entry"), Explain.StatLoudnessStated, Topics.MpegDrc));
            foreach (LoudnessInfo info in loudness.Infos)
            {
                string set = info.DrcSetId == 63 ? "any DRC set" : $"DRC set {info.DrcSetId}";
                Node entry = stated.Add(cover($"{(info.IsAlbum ? "Album, " : string.Empty)}{set}, downmix {info.DownmixId}", null, Explain.StatLoudnessEntry, null));
                foreach (LoudnessMeasurement measurement in info.Measurements)
                {
                    NodeValue value = measurement.Method switch
                    {
                        6 => NodeValue.Decimal(measurement.Value, 2, "LU"),
                        7 => NodeValue.Decimal(measurement.Value, 0, "dB SPL"),
                        8 => NodeValue.Integer((long)measurement.Value),
                        _ => NodeValue.Decimal(measurement.Value, 2, "LUFS"),
                    };
                    Node one = entry.Add(cover(MethodLabel(measurement.Method), value, Explain.StatLoudnessMeasurement, null));
                    one.Add(cover("Measurement System", MpegDrcTables.MeasurementSystemName(measurement.System), Explain.StatLoudnessSystem, null));
                    one.Add(cover("Reliability", MpegDrcTables.ReliabilityName(measurement.Reliability), Explain.StatLoudnessReliability, null));
                }

                if (info.SamplePeak is { } samplePeak)
                {
                    entry.Add(cover("Sample Peak", NodeValue.Decimal(samplePeak, 2, "dBFS"), Explain.StatLoudnessSamplePeak, null));
                }

                if (info.TruePeak is { } truePeak)
                {
                    entry.Add(cover("True Peak", NodeValue.Decimal(truePeak, 2, "dBTP"), Explain.StatLoudnessTruePeak, null));
                }
            }
        }

        if (drc is null && tally.DrcGainUnits == 0)
        {
            return null;
        }

        Node gain = statistics.Add(cover("Units With DRC Gain", NodeValue.Integer(tally.DrcGainUnits, "access units", "access unit"), Explain.StatDrcGainUnits, Topics.MpegDrc));
        return tally.DrcGainUnits > 0 ? gain : null;
    }

    private static string MethodLabel(int method) => method switch
    {
        1 => "Program Loudness",
        2 => "Anchor Loudness",
        3 => "Maximum of Loudness Range",
        4 => "Maximum Momentary Loudness",
        5 => "Maximum Short-Term Loudness",
        6 => "Loudness Range",
        7 => "Mixing Level",
        8 => "Room Type",
        9 => "Short-Term Loudness",
        _ => "Other Loudness",
    };
}
