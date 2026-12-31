using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Wma;

// The statistics and the series over everything the stream's reader counted.
internal static class StdReport
{
    // The samples before the trims, which a share of the lost ones is of: Coded Samples under Microsoft's rule; off it the samples and the
    // first frames, which the decoder drops.
    public static long CodedSamples(StdParameters p, StdStream stream, long samples) =>
        stream.IsRuleApplicable ? stream.CodedSamples : samples > 0 ? samples + (StdDecodeFeed.DroppedFrames(p) * p.FrameLength) : 0;

    public static void AddStatistics(Node statistics, Node parent, StdParameters p, StdStream stream, long samples, double duration, double? averageBitrate, CodecConfiguration? configuration)
    {
        StdTotals totals = stream.Totals;

        Node Add(string name, NodeValue value, string description, Node? to = null, string? topic = null) =>
            (to ?? statistics).Add(new Node(name, parent.Offset, parent.Length, value) { Description = description, Topic = topic ?? Topics.WmaStandard });

        Add("Superframes", NodeValue.Count(stream.Superframes.Count), StdText.StatSuperframes);
        Add("Frames", NodeValue.Count(stream.FramesRead), StdText.StatFrames);
        if (stream.InvalidFrames > 0)
        {
            Add("Invalid Frames", NodeValue.Count(stream.InvalidFrames), StdText.StatInvalidFrames);
        }

        Add("Frame Length", NodeValue.Integer(p.FrameLength, "samples"), StdText.StatFrameLength);
        Add("Samples", NodeValue.Integer(samples, "samples"), stream.IsRuleApplicable ? StdText.StatSamplesDecoder : p.UsesBitReservoir && !stream.HasAnnouncedLast ? StdText.StatSamplesWithoutAnnouncedLast : StdText.StatSamples);
        if (stream.LostSamples > 0)
        {
            Add("Lost Samples", StreamInfo.LostSamplesValue(stream.LostSamples, CodedSamples(p, stream, samples), p.SampleRate), StreamInfo.LostSamplesDescription, topic: StreamInfo.LostSamplesTopic);
        }

        if (stream.IsRuleApplicable)
        {
            Add("Coded Samples", NodeValue.Integer(stream.CodedSamples, "samples"), StdText.StatCodedSamples);
        }

        Add("Duration", NodeValue.Decimal(duration, 3, "s"), StdText.StatDuration);
        ContainerFigures.AddLength(statistics, parent, configuration);
        Add("Block Alignment", NodeValue.Integer(p.BlockAlign, "bytes"), StdText.StatBlockAlignment);
        if (averageBitrate is { } average)
        {
            Add("Average Bitrate", NodeValue.Decimal(average, 1, "kbps"), StdText.StatAverageBitrate);
        }

        if (stream.ValidFrames > 0)
        {
            Add("Smallest Frame", NodeValue.Decimal(stream.SmallestFrameBits / 8.0, 3, "bytes"), StdText.StatSmallestFrame);
            Add("Largest Frame", NodeValue.Decimal(stream.LargestFrameBits / 8.0, 3, "bytes"), StdText.StatLargestFrame);
            Add("Minimum Bitrate", NodeValue.Decimal(FrameBitrate(stream.SmallestFrameBits, p), 1, "kbps"), StdText.StatMinimumFrameBitrate);
            Add("Maximum Bitrate", NodeValue.Decimal(FrameBitrate(stream.LargestFrameBits, p), 1, "kbps"), StdText.StatMaximumFrameBitrate);
            stream.Distribution.AddTo(statistics, (name, value, description) => new Node(name, parent.Offset, parent.Length, value) { Description = description, Topic = Topics.WmaStandard }, "Frame", "Frames", configuration?.IsVbr);
        }

        Add("UsesBitReservoir", NodeValue.Boolean(p.UsesBitReservoir), StdText.StatUsesBitReservoir);
        if (p.UsesBitReservoir)
        {
            Add("Frames per Superframe", NodeValue.Count(stream.MaxFramesPerSuperframe), StdText.StatFramesPerSuperframe);
            Add("Frames Spanning Superframes", NodeValue.Count(stream.SpanningFrames), StdText.StatFramesSpanning);
            // The fill as each superframe starts: what the one before left for it, as the series shows it.
            long largest = 0;
            long sum = 0;
            for (int i = 1; i < stream.Superframes.Count; i++)
            {
                int fill = stream.Superframes[i - 1].Kept;
                largest = Math.Max(largest, fill);
                sum += fill;
            }

            Add("Maximum Reservoir Fill", NodeValue.Integer(largest, "bytes"), StdText.StatLargestReservoir);
            Add("Average Reservoir Fill", NodeValue.Decimal((double)sum / stream.Superframes.Count, 1, "bytes"), StdText.StatAverageReservoir);
            if (stream.FillerFrames > 0)
            {
                Add("Frames Followed by Filler", NodeValue.Count(stream.FillerFrames), StdText.StatFramesFollowedByFiller);
                Add("Filler Bits", NodeValue.Integer(stream.FillerBits, "bits"), StdText.StatFillerBits);
            }

            if (stream.InsideFrame > 0)
            {
                Add("Superframes Inside a Frame", NodeValue.Count(stream.InsideFrame), StdText.StatSuperframesInsideFrame);
            }
        }

        Add("Exponent Coding", p.UsesScaleFactorExponents ? "scale factor codes" : "line spectral pairs", StdText.StatExponentCoding);
        Add("UsesVariableBlockLength", NodeValue.Boolean(p.UsesVariableBlocks), StdText.StatUsesVariableBlockLength);
        Add("UsesNoiseSubstitution", NodeValue.Boolean(p.UsesNoiseSubstitution), StdText.StatUsesNoiseSubstitution);
        Add("Blocks", NodeValue.Count(totals.Blocks), StdText.StatBlocks);

        int seen = totals.BySize.Count(c => c > 0);
        Node sizes = Add("Block Sizes", NodeValue.Integer(seen, "sizes"), StdText.StatBlockSizes);
        for (int k = 0; k < p.SizeCount; k++)
        {
            if (totals.BySize[k] > 0)
            {
                Add($"{Counts.Number(p.BlockLength(k))} samples", Share(totals.BySize[k], totals.Blocks), StdText.StatBlockSizes, sizes);
            }
        }

        if (p.Channels == 2 && totals.KnownSize > 0)
        {
            Add("Mid/Side Blocks", Share(totals.MidSide, totals.KnownSize), StdText.StatMidSideBlocks);
        }

        stream.Stereo.AddTo(statistics, (name, value, description, topic) => new Node(name, parent.Offset, parent.Length, value) { Description = description, Topic = topic ?? Topics.WmaStandard }, StdText.StatStereoCoding, Topics.MidSideStereo, "Frame", "Frames");

        if (p.UsesNoiseSubstitution)
        {
            Add("Noise-Substituted Blocks", Share(totals.NoiseSubstituted, totals.Blocks), StdText.StatNoiseSubstitutedBlocks);
        }

        Add("Blocks without Coded Channels", NodeValue.Count(totals.WithoutCodedChannels), StdText.StatBlocksWithoutCoded);
        Add("Blocks Reusing Exponents", NodeValue.Count(totals.ReusingExponents), StdText.StatBlocksReusingExponents);
        if (totals.HasGain)
        {
            Add("Smallest Total Gain", NodeValue.Integer(totals.SmallestGain), StdText.StatSmallestGain);
            Add("Largest Total Gain", NodeValue.Integer(totals.LargestGain), StdText.StatLargestGain);
        }

        Add("Non-Zero Coefficients", NodeValue.Count(totals.NonZero), StdText.StatNonZero);
        Add("Escape-Coded Coefficients", NodeValue.Count(totals.Escapes), StdText.StatEscapes);
        stream.Blocks.AddBandwidthTo(statistics, (name, value, description, topic) => new Node(name, parent.Offset, parent.Length, value) { Description = description, Topic = topic ?? Topics.WmaStandard });
        stream.Blocks.AddNoiseLevelTo(statistics, (name, value, description, topic) => new Node(name, parent.Offset, parent.Length, value) { Description = description, Topic = topic ?? Topics.WmaStandard });
    }

    private static NodeValue Share(long count, long total)
    {
        double percent = DecimalRounding.Round(count * 100.0 / total, 1);
        return $"{WmaStandardParser.Count(count, "block", "blocks")} ({percent.ToString("F1", CultureInfo.InvariantCulture)}%)";
    }

    private static double FrameBitrate(long bits, StdParameters p) => bits * (p.SampleRate / 1000.0) / p.FrameLength;

    public static IReadOnlyList<CategorySeries> Categories(StdStream stream, IReadOnlyList<Series> series, Node statistics)
    {
        var categories = new List<CategorySeries>();
        if (series.Count == 0 || series[0].Name != "Bitrate")
        {
            return categories;
        }

        if (statistics.Children.FirstOrDefault(c => c.Name == "Stereo Coding") is { } node
            && stream.Stereo.Build(series[0], node, StdText.StereoCodingSeries, Topics.MidSideStereo, null) is { } stereo)
        {
            categories.Add(stereo);
        }

        stream.Blocks.AddCategoriesTo(categories, series[0], statistics);
        return categories;
    }

    public static IReadOnlyList<Series> Series(StdParameters p, StdStream stream, Node statistics, CancellationToken cancellation)
    {
        int frames = stream.Frames.Count;
        var offsets = new double[frames];
        var bitrates = new double[frames];
        var seconds = new List<(long Bits, long Count)>();
        ByteMap? map = null;
        int mapped = -1;
        for (int i = 0; i < frames; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            StdFrameRecord frame = stream.Frames[i];
            if (mapped != frame.StartSuperframe)
            {
                SuperframeRecord record = stream.Superframes[frame.StartSuperframe];
                map = record.RangesRef == uint.MaxValue ? null : new ByteMap(record, stream.Store);
                mapped = frame.StartSuperframe;
            }

            int first = frame.StartBit >> 3;
            offsets[i] = map is null ? stream.Superframes[frame.StartSuperframe].Offset + first : map.OffsetOf(first);
            bitrates[i] = frame.IsValid ? FrameBitrate(frame.Bits, p) : 0;
            if (frame.IsValid)
            {
                int second = (int)((long)i * p.FrameLength / p.SampleRate);
                while (seconds.Count <= second)
                {
                    seconds.Add((0, 0));
                }

                (long bits, long count) = seconds[second];
                seconds[second] = (bits + frame.Bits, count + 1);
            }
        }

        var series = new List<Series> { new("Bitrate", "kbps", SeriesAxis.FrameOffset, offsets, bitrates) { Description = StdText.BitrateSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" } };
        if (seconds.Count > 0)
        {
            var starts = new double[seconds.Count];
            var values = new double[seconds.Count];
            for (int s = 0; s < seconds.Count; s++)
            {
                starts[s] = s;
                (long bits, long count) = seconds[s];
                values[s] = count == 0 ? 0 : DecimalRounding.Round((double)bits * p.SampleRate / ((double)count * p.FrameLength) / 1000, 1);
            }

            series.Add(new Series("Bitrate Over Time", "kbps", SeriesAxis.Seconds, starts, values, statistics) { Description = StdText.BitrateOverTimeSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" });
        }

        stream.Blocks.AddSeriesTo(series, offsets, statistics, cancellation);

        if (p.UsesBitReservoir)
        {
            int count = stream.Superframes.Count;
            var x = new double[count];
            var kept = new double[count];
            var perSecond = new List<(long Sum, int Count)>();
            for (int i = 0; i < count; i++)
            {
                SuperframeRecord record = stream.Superframes[i];
                x[i] = record.Offset;
                kept[i] = i == 0 ? 0 : stream.Superframes[i - 1].Kept;
                int second = (int)((long)record.FirstFrame * p.FrameLength / p.SampleRate);
                while (perSecond.Count <= second)
                {
                    perSecond.Add((0, 0));
                }

                (long sum, int n) = perSecond[second];
                perSecond[second] = (sum + (long)kept[i], n + 1);
            }

            series.Add(new Series("Reservoir Fill", "bytes", SeriesAxis.FrameOffset, x, kept)
            {
                Description = StdText.ReservoirFillSeries,
                Concept = GraphConcept.BitDistribution,
                Quantity = "Reservoir Fill",
            });
            var starts = new double[perSecond.Count];
            var means = new double[perSecond.Count];
            for (int s = 0; s < perSecond.Count; s++)
            {
                starts[s] = s;
                means[s] = perSecond[s].Count > 0 ? Math.Round((double)perSecond[s].Sum / perSecond[s].Count, MidpointRounding.ToEven) : 0;
            }

            Node anchor = statistics.Children.FirstOrDefault(c => c.Name == "Maximum Reservoir Fill") ?? statistics;
            series.Add(new Series("Reservoir Fill Over Time", "bytes", SeriesAxis.Seconds, starts, means, anchor)
            {
                Description = StdText.ReservoirFillOverTimeSeries,
                Concept = GraphConcept.BitDistribution,
                Quantity = "Reservoir Fill",
            });
        }

        return series;
    }
}
