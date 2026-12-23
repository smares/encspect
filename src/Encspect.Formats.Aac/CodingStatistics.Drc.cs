using Encspect.Core;

namespace Encspect.Formats.Aac;

internal static partial class CodingStatistics
{
    // The statistics of the MPEG-D DRC data of a USAC stream (docs/design/drc-loudness.md): the DRC sets and the loudness the configuration states, and the access units whose DRC payload
    // states a gain. Everything is what the stream states; nothing is applied or checked against the audio. Returns the node the "DRC Gain" series is anchored to.
    private static Node? AddDrc(Node statistics, UsacSetup usac, CodingTally tally, Func<string, NodeValue?, string, string?, Node> cover, StatedLevelList stated)
    {
        MpegDrcConfig? drc = usac.Elements.Select(e => e.Drc).FirstOrDefault(d => d is not null);
        LoudnessInfoSet? loudness = usac.ConfigExtensions.Select(e => e.Loudness).FirstOrDefault(l => l is not null);
        AddDrcSets(statistics, drc, loudness, cover, stated);
        if (drc is null && tally.DrcGainUnits == 0)
        {
            return null;
        }

        Node gain = statistics.Add(cover("Units With DRC Gain", NodeValue.Integer(tally.DrcGainUnits, "access units", "access unit"), Explain.StatDrcGainUnits, Topics.MpegDrc));
        return tally.DrcGainUnits > 0 ? gain : null;
    }

    // The statistics of the DRC data of an AAC stream that is not USAC: dynamic_range_info (its raw data blocks, bands and program reference levels) and the last configuration and loudness
    // information of its EXT_UNI_DRC payloads with the blocks whose payload states a gain. Returns the node the "DRC Gain" series is anchored to.
    private static Node? AddAacDrc(Node statistics, CodingTally tally, Func<string, NodeValue?, string, string?, Node> cover, StatedLevelList stated)
    {
        Node? anchor = null;
        if (tally.DynamicRangeBlocks > 0)
        {
            anchor = statistics.Add(cover("Frames With Dynamic Range Gain", NodeValue.Integer(tally.DynamicRangeBlocks, "blocks", "block"), Explain.StatDynamicRangeFrames, Topics.DynamicRange));
            anchor.Add(cover("DRC Bands", NodeValue.Integer(tally.DynamicRangeBands, "bands", "band"), Explain.StatDynamicRangeBands, null));
        }

        Node? reference = AddDistinct(statistics, tally.ProgramReferenceLevels, "Program Reference Level", Explain.StatProgramReferenceLevel, Explain.StatProgramReferenceLevelValue, Topics.DynamicRange, "payload", cover,
            i => $"{(-i * 0.25).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} dBFS");
        if (reference is not null && Enumerable.Range(0, tally.ProgramReferenceLevels.Length).Any(tally.IsProgramReferenceLevelStated))
        {
            // prog_ref_level: 0.25 dB steps below full scale (4.5.2.7.2), one entry for the values the payloads state.
            List<int> levels = [.. Enumerable.Range(0, tally.ProgramReferenceLevels.Length).Where(tally.IsProgramReferenceLevelStated).Select(i => -25 * i)];
            stated.Add(new StatedLevel
            {
                Quantity = StatedQuantity.ProgramReferenceLevel,
                Lowest = levels.Min(),
                Highest = levels.Max(),
                Unit = "dBFS",
                Field = "prog_ref_level",
                Carrier = "AAC",
                Source = reference,
                Description = Explain.StatedProgramReferenceLevel,
            });
        }

        AddDrcSets(statistics, tally.UniDrcConfig, tally.UniDrcLoudness, cover, tally.IsUniDrcLoudnessFailed ? new StatedLevelList() : stated);
        if (tally.DrcGainUnits > 0)
        {
            Node gain = statistics.Add(cover("Units With DRC Gain", NodeValue.Integer(tally.DrcGainUnits, "raw data blocks", "raw data block"), Explain.StatDrcGainUnits, Topics.MpegDrc));
            anchor ??= gain;
        }

        return anchor;
    }

    // The figures MPEG4_ancillary_data states, under the data stream elements; returns the node the "Compression Gain" series is anchored to.
    private static Node? AddAncillary(Node dse, CodingTally tally, Func<string, NodeValue?, string, string?, Node> cover)
    {
        Node ancillary = dse.Add(cover("MPEG4 Ancillary Data", NodeValue.Integer(tally.AncillaryDataElements, "elements", "element"), Explain.StatAncillary, Topics.Mpeg4AncillaryData));
        Node? compression = null;
        if (tally.CompressionBlocks > 0)
        {
            compression = ancillary.Add(cover("Compression Gain", NodeValue.Integer(tally.CompressionBlocks, "blocks", "block"), Explain.StatCompressionGain, Topics.Mpeg4AncillaryData));
            AddDistinct(compression, tally.CompressionValues, null, null, Explain.StatCompressionValue, null, "element", cover,
                i => $"{(AncillaryData.CompressionTenThousandths(i) / 10000.0).ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)} dB");
        }

        AddDistinct(ancillary, tally.DrcPresentationModes, "DRC Presentation Mode", Explain.StatDrcPresentationMode, Explain.StatDrcPresentationValue, Topics.DynamicRange, "element", cover,
            i => i switch { 0 => "Not indicated", 1 => "Mode 1", 2 => "Mode 2", _ => "Reserved" });
        AddDistinct(ancillary, tally.CenterMixLevels, "Center Mix Level", Explain.StatCenterMixLevel, Explain.StatMixLevelValue, null, "element", cover, MixLabel);
        AddDistinct(ancillary, tally.SurroundMixLevels, "Surround Mix Level", Explain.StatSurroundMixLevel, Explain.StatMixLevelValue, null, "element", cover, MixLabel);
        return compression;
    }

    private static string MixLabel(int index) => AncillaryData.MixLevelTenths(index) is var tenths && tenths == int.MinValue
        ? "minus infinity dB"
        : $"{(tenths / 10.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} dB";

    // A figure stated per value: the value count, then one child per distinct value with the number of times it is stated. With name null the children go straight under parent.
    private static Node? AddDistinct(Node parent, long[] counts, string? name, string? description, string valueDescription, string? topic, string unit, Func<string, NodeValue?, string, string?, Node> cover, Func<int, string> label)
    {
        int distinct = counts.Count(c => c > 0);
        if (distinct == 0)
        {
            return null;
        }

        Node holder = name is null ? parent : parent.Add(cover(name, NodeValue.Integer(distinct, "values", "value"), description!, topic));
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] > 0)
            {
                holder.Add(cover(label(i), NodeValue.Integer(counts[i], unit + "s", unit), valueDescription, null));
            }
        }

        return holder;
    }

    internal static void AddDrcSets(Node statistics, MpegDrcConfig? drc, LoudnessInfoSet? loudness, Func<string, NodeValue?, string, string?, Node> cover, StatedLevelList levels)
    {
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
                    if (MeasurementQuantity(measurement.Method) is { } quantity)
                    {
                        levels.Add(Stated(info, quantity, StatedLevel.Hundredths(measurement.Value), measurement.Method == 6 ? "LU" : "LUFS", MethodLabel(measurement.Method), one,
                            MpegDrcTables.MeasurementSystemName(measurement.System), MpegDrcTables.ReliabilityName(measurement.Reliability)));
                    }

                    one.Add(cover("Measurement System", MpegDrcTables.MeasurementSystemName(measurement.System), Explain.StatLoudnessSystem, null));
                    one.Add(cover("Reliability", MpegDrcTables.ReliabilityName(measurement.Reliability), Explain.StatLoudnessReliability, null));
                }

                if (info.SamplePeak is { } samplePeak)
                {
                    Node peak = entry.Add(cover("Sample Peak", NodeValue.Decimal(StatedLevel.Shown(samplePeak), 2, "dBFS"), Explain.StatLoudnessSamplePeak, null));
                    levels.Add(Stated(info, StatedQuantity.SamplePeak, StatedLevel.Hundredths(samplePeak), "dBFS", "Sample Peak", peak, null, null));
                }

                if (info.TruePeak is { } truePeak)
                {
                    Node peak = entry.Add(cover("True Peak", NodeValue.Decimal(StatedLevel.Shown(truePeak), 2, "dBTP"), Explain.StatLoudnessTruePeak, null));
                    levels.Add(Stated(info, StatedQuantity.TruePeak, StatedLevel.Hundredths(truePeak), "dBTP", "True Peak", peak,
                        MpegDrcTables.MeasurementSystemName(info.TruePeakSystem), MpegDrcTables.ReliabilityName(info.TruePeakReliability)));
                }
            }
        }

    }

    // The methods of Table A.50 that are entries of the record. Method 3's value is a level (the upper end of the loudness range, coded as the loudness values are), not a width.
    // The mixing level and room type describe the studio, and the short-term loudness is that of one moment.
    private static StatedQuantity? MeasurementQuantity(int method) => method switch
    {
        1 => StatedQuantity.IntegratedLoudness,
        2 => StatedQuantity.AnchorLoudness,
        3 => StatedQuantity.MaximumLoudnessRange,
        4 => StatedQuantity.MaximumMomentaryLoudness,
        5 => StatedQuantity.MaximumShortTermLoudness,
        6 => StatedQuantity.LoudnessRange,
        _ => null,
    };

    private static StatedLevel Stated(LoudnessInfo info, StatedQuantity quantity, int value, string unit, string field, Node source, string? system, string? reliability) =>
        StatedLevel.Single(quantity, value, unit, null, info.IsAlbum ? StatedScope.Album : StatedScope.Track, field, "loudnessInfoSet", source, Explain.StatedLoudness) with
        {
            Context = new LoudnessContext(info.DrcSetId, info.DownmixId, info.EqSetId, system, reliability),
        };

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
