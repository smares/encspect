using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Wma;

// The figures over a Professional stream (docs/design/wma-pro-format.md, "Statistics"): the Statistics node and the series.
internal static class ProReport
{
    public static readonly Category[] StereoCodings =
    [
        new("Left/right stereo", ProExplain.StereoLeftRight) { Topic = Topics.WmaChannelTransforms },
        new("Mid/side stereo", ProExplain.StereoMidSide) { Topic = Topics.WmaChannelTransforms },
    ];

    // One category for each subframe length the frame length and the most subframes a frame may have allow, from the whole frame down.
    public static Category[] SizeCategories(int frameLength, int minSubframe)
    {
        var categories = new Category[System.Numerics.BitOperations.Log2((uint)(frameLength / minSubframe)) + 1];
        for (int k = 0; k < categories.Length; k++)
        {
            categories[k] = new Category($"{Counts.Number(frameLength >> k)} samples", ProExplain.StatSubframeSize) { Topic = Topics.WmaSubframes };
        }

        return categories;
    }

    // The subframes of a frame, each as the category of its length.
    public static void AddSizes(int frameLength, int minSubframe, CategorySeriesBuilder builder, List<byte> sizes)
    {
        int count = System.Numerics.BitOperations.Log2((uint)(frameLength / minSubframe)) + 1;
        Span<byte> codes = sizes.Count <= 512 ? stackalloc byte[sizes.Count] : new byte[sizes.Count];
        for (int i = 0; i < codes.Length; i++)
        {
            codes[i] = sizes[i] < count ? sizes[i] : CategorySeries.None;
        }

        builder.Add(codes);
    }

    public static readonly Category[] ReuseCategories =
    [
        new("With reused scale factors", ProExplain.CategoryWithReusedScaleFactors) { Topic = Topics.WmaScaleFactors },
        new("Without reused scale factors", ProExplain.CategoryWithoutReusedScaleFactors) { Topic = Topics.WmaScaleFactors },
    ];

    public static readonly Category[] LayerCategories =
    [
        new("With an upper band layer", ProExplain.CategoryWithLayer) { Topic = Topics.WmaUpperBand },
        new("Without an upper band layer", ProExplain.CategoryWithoutLayer) { Topic = Topics.WmaUpperBand },
    ];

    public static readonly Category[] ParametricStereoCategories =
    [
        new("With parametric stereo", ProExplain.CategoryWithStereoParameters) { Topic = Topics.ParametricStereo },
        new("Without parametric stereo", ProExplain.CategoryWithoutStereoParameters) { Topic = Topics.ParametricStereo },
    ];

    public static readonly Category[] LosslessCategories =
    [
        new("Lossless", ProExplain.CategoryLossless) { Topic = Topics.WmaSubframes },
        new("Transform coded", ProExplain.CategoryTransformed) { Topic = Topics.WmaSubframes },
    ];

    public static IReadOnlyList<CategorySeries> Categories(WmaPacketReader reader, IReadOnlyList<Series> series, Node stream, CategorySeriesBuilder sizes, CategorySeriesBuilder reuse, CategorySeriesBuilder? layers, CategorySeriesBuilder lossless, CategorySeriesBuilder? stereoParameters)
    {
        var categories = new List<CategorySeries>();
        if (series.Count == 0 || series[0].Name != "Bitrate")
        {
            return categories;
        }

        Node? statistics = stream.Children.FirstOrDefault(c => c.Kind == NodeKind.Statistics);
        if (reader.Stereo is { } stereo && statistics?.Children.FirstOrDefault(c => c.Name == "Stereo Coding") is { } node
            && stereo.Build(series[0], node, ProExplain.StereoCodingSeries, Topics.WmaChannelTransforms, null) is { } built)
        {
            categories.Add(built);
        }

        if (statistics?.Children.FirstOrDefault(c => c.Name == "Subframe Sizes") is { } sizeNode && sizes.Count == series[0].X.Length)
        {
            categories.Add(sizes.Build(series[0].X, series[0], sizeNode, ProExplain.SubframeSizesSeries, Topics.WmaSubframes));
        }

        if (statistics?.Children.FirstOrDefault(c => c.Name == "Channel Subframes Reusing Scale Factors") is { } reuseNode && reuse.Count == series[0].X.Length)
        {
            categories.Add(reuse.Build(series[0].X, series[0], reuseNode, ProExplain.ScaleFactorReuseSeries, Topics.WmaScaleFactors));
        }

        if (layers is not null && statistics?.Children.FirstOrDefault(c => c.Name == "Subframes with an Upper Band Layer") is { } layerNode && layers.Count == series[0].X.Length)
        {
            categories.Add(layers.Build(series[0].X, series[0], layerNode, ProExplain.LayerSeries, Topics.WmaUpperBand));
        }

        if (stereoParameters is not null && statistics?.Children.FirstOrDefault(c => c.Name == "Parametric Stereo") is { } psNode && stereoParameters.Count == series[0].X.Length)
        {
            categories.Add(stereoParameters.Build(series[0].X, series[0], psNode, ProExplain.ParametricStereoSeries, Topics.ParametricStereo));
        }

        if (statistics?.Children.FirstOrDefault(c => c.Name == "Lossless Subframes") is { } losslessNode && lossless.Count == series[0].X.Length)
        {
            categories.Add(lossless.Build(series[0].X, series[0], losslessNode, ProExplain.LosslessSeries, Topics.WmaSubframes));
        }

        return categories;
    }

    public static Node Statistics(ProParameters p, WmaPacketReader reader, ProTally tally, Node parent, double duration, CodecConfiguration? configuration, ProFigures? figures = null)
    {
        long frames = reader.Data.Frames.Count;
        string value = string.Create(CultureInfo.InvariantCulture, $"{Counts.Of(frames, "frame", "frames")}, {duration:0.000} s");
        var statistics = new Node("Statistics", parent.Offset, parent.Length, NodeValue.Text(value))
        {
            Kind = NodeKind.Statistics,
            Description = ProExplain.Statistics,
            Topic = Topics.WmaPro,
        };

        Node Add(string name, NodeValue figure, string description, string? topic = null) =>
            statistics.Add(name, parent.Offset, parent.Length, figure, description, topic);

        Add("Packets", NodeValue.Integer(reader.Packets), ProExplain.StatPackets, Topics.WmaPackets);
        Add("Frames", NodeValue.Count(frames), ProExplain.StatFrames);
        if (reader.InvalidFrames > reader.NotReadFrames)
        {
            Add("Invalid Frames", NodeValue.Integer(reader.InvalidFrames - reader.NotReadFrames), ProExplain.StatInvalidFrames);
        }

        Add("Frame Length", NodeValue.Integer(p.FrameLength, "samples"), ProExplain.StatFrameLength);
        Add("Samples", NodeValue.Integer(reader.Samples, "samples", "sample"), reader.IsDecoderRule ? ProExplain.StatSamplesDecoder : ProExplain.StatSamples);
        if (reader.LostSamples > 0)
        {
            Add("Lost Samples", StreamInfo.LostSamplesValue(reader.LostSamples, reader.CodedSamples, p.SampleRate), StreamInfo.LostSamplesDescription, StreamInfo.LostSamplesTopic);
        }

        if (reader.CodedSamples != reader.Samples)
        {
            Add("Coded Samples", NodeValue.Integer(reader.CodedSamples, "samples", "sample"), ProExplain.StatCodedSamples);
        }

        if (reader.TrimmedSamples > 0)
        {
            Add("Trimmed Samples", NodeValue.Integer(reader.TrimmedSamples, "samples", "sample"), ProExplain.StatTrimmedSamples);
        }

        Add("Duration", NodeValue.Decimal(duration, 3, "s"), ProExplain.StatDuration);
        ContainerFigures.AddLength(statistics, parent, configuration);
        Add("Block Alignment", NodeValue.Integer(p.BlockAlignment, "bytes"), ProExplain.StatBlockAlignment);
        if (duration > 0)
        {
            Add("Average Bitrate", NodeValue.Decimal(p.BlockAlignment * 8.0 * reader.FullPackets / duration / 1000, 1, "kbps"), ProExplain.StatAverageBitrate, Topics.WmaPackets);
        }

        if (reader.ValidFrames > 0)
        {
            Add("Smallest Frame", NodeValue.Decimal(reader.SmallestBits / 8.0, 1, "bytes"), ProExplain.StatSmallestFrame);
            Add("Largest Frame", NodeValue.Decimal(reader.LargestBits / 8.0, 1, "bytes"), ProExplain.StatLargestFrame);
            Add("Minimum Bitrate", NodeValue.Decimal(WmaPacketReader.RateOf(reader.SmallestBits, p), 1, "kbps"), ProExplain.StatMinimumFrameBitrate);
            Add("Maximum Bitrate", NodeValue.Decimal(WmaPacketReader.RateOf(reader.LargestBits, p), 1, "kbps"), ProExplain.StatMaximumFrameBitrate);
            reader.Distribution.AddTo(statistics, (name, value, description) => new Node(name, parent.Offset, parent.Length, value) { Description = description }, "Frame", "Frames", configuration?.IsVbr);
        }

        Add("Frames Spanning Packets", NodeValue.Integer(reader.SpanningFrames), ProExplain.StatFramesSpanningPackets, Topics.WmaPackets);
        Add("Most Frames in a Packet", NodeValue.Integer(reader.MostFramesInPacket), ProExplain.StatMostFramesInPacket, Topics.WmaPackets);
        Add("HasLengthPrefix", NodeValue.Boolean(p.HasLengthPrefix), ProExplain.StatHasLengthPrefix, Topics.WmaPackets);
        Add("Most Subframes in a Frame", NodeValue.Integer(p.MaxSubframes), ProExplain.StatMostSubframes, Topics.WmaSubframes);
        Add("Subframes", NodeValue.Integer(tally.Subframes), ProExplain.StatSubframes, Topics.WmaSubframes);
        int sizes = tally.Sizes.Count(n => n > 0);
        Node sizeNode = Add("Subframe Sizes", NodeValue.Integer(sizes, "sizes", "size"), ProExplain.StatSubframeSizes, Topics.WmaSubframes);
        for (int k = 0; k < tally.Sizes.Length; k++)
        {
            if (tally.Sizes[k] > 0)
            {
                sizeNode.Add($"{Counts.Number(p.FrameLength >> k)} samples", parent.Offset, parent.Length,
                    NodeValue.Text(WmaText.Share(tally.Sizes[k], tally.Subframes, "subframe", "subframes")), ProExplain.StatSubframeSize);
            }
        }

        Add("Channels per Subframe", NodeValue.Decimal(tally.Subframes == 0 ? 0 : tally.ChannelSubframes / (double)tally.Subframes, 2), ProExplain.StatChannelsPerSubframe, Topics.WmaSubframes);
        if (p.Channels > 1)
        {
            reader.Stereo?.AddTo(statistics, (name, value, description, topic) => new Node(name, parent.Offset, parent.Length, value) { Description = description, Topic = topic }, ProExplain.StatStereoCoding, Topics.WmaChannelTransforms, "Frame", "Frames");
            Add("Channel Groups", NodeValue.Text(WmaText.Share(tally.GroupsWithTransform, tally.Groups, "group with a transform", "groups with a transform")), ProExplain.StatChannelGroups, Topics.WmaChannelTransforms);
        }

        if (tally.GroupsWithTransform > 0)
        {
            Add("Bands Transformed", NodeValue.Text(WmaText.Share(tally.BandsTransformed, tally.BandsOfTransformedGroups, "band", "bands")), ProExplain.StatBandsTransformed, Topics.WmaChannelTransforms);
        }

        if (p.Channels > 1)
        {
            Add("Frames with a Postprocessing Transform", NodeValue.Integer(reader.PostprocessingFrames), ProExplain.StatPostprocessingFrames);
        }

        if (p.HasDynamicRange)
        {
            Add("Frames with Dynamic Range Gain", NodeValue.Integer(reader.DynamicRangeFrames), ProExplain.StatDynamicRangeFrames);
        }

        Add("Trimmed Frames", NodeValue.Integer(reader.TrimmedFrames), ProExplain.StatTrimmedFrames);
        Add("Subframes with an Extended Header", NodeValue.Integer(tally.ExtendedHeaders), ProExplain.StatExtendedHeaders, Topics.WmaSubframes);
        if (tally.LosslessSubframes > 0)
        {
            Add("Lossless Subframes", NodeValue.Text(WmaText.Share(tally.LosslessSubframes, tally.Subframes, "subframe", "subframes")), ProExplain.StatLosslessSubframes, Topics.WmaSubframes);
        }

        if (p.IsLowRate)
        {
            Add("Superframe Headers", NodeValue.Integer(tally.SuperframeHeaders), ProExplain.StatSuperframeHeaders, Topics.WmaUpperBand);
            Add("Parametric Stereo", NodeValue.Text(WmaText.Share(tally.ParametricStereoFrames, frames, "frame", "frames")), ProExplain.StatParametricStereo, Topics.ParametricStereo);
            if (tally.RefusedFrames > 0)
            {
                Add("Frames with Headers Not Read", NodeValue.Integer(tally.RefusedFrames), ProExplain.StatRefusedFrames, Topics.WmaUpperBand);
            }

            if (tally.BitsAfterUpper > 0)
            {
                Add("Frames with Bits after the Upper Band", NodeValue.Integer(tally.BitsAfterUpper), ProExplain.StatBitsAfterUpper, Topics.WmaUpperBand);
            }
        }

        if (p.HasUpperBandLayer || p.IsLowRate)
        {
            Add("Subframes with an Upper Band Layer", NodeValue.Text(WmaText.Share(tally.LayerSubframes, tally.Subframes, "subframe", "subframes")), ProExplain.StatLayerSubframes, Topics.WmaUpperBand);
        }

        if (tally.LayerSubframes > 0)
        {
            Node bands = Add("Upper Band Layer Bands", NodeValue.Integer(tally.LayerCopies + tally.LayerNoise + tally.LayerCopiesWithNoise + tally.LayerQuiet, "bands", "band"), ProExplain.StatLayerBands, Topics.WmaUpperBand);
            void Kind(string name, long count, string description) => bands.Add(name, parent.Offset, parent.Length, NodeValue.Integer(count, "bands", "band"), description, Topics.WmaUpperBand);
            Kind("Copies", tally.LayerCopies, ProExplain.StatLayerCopies);
            Kind("Noise", tally.LayerNoise, ProExplain.StatLayerNoise);
            Kind("Copies with Noise", tally.LayerCopiesWithNoise, ProExplain.StatLayerCopiesWithNoise);
            Kind("Quiet", tally.LayerQuiet, ProExplain.StatLayerQuiet);
            Node end = Add("Upper Band Layer End", NodeValue.Integer(tally.LayerHighestEnd, "Hz"), ProExplain.StatLayerEnd, Topics.WmaUpperBand);
            end.Add("Lowest", parent.Offset, parent.Length, NodeValue.Integer(tally.LayerLowestEnd, "Hz"), ProExplain.StatLayerLowestEnd, Topics.WmaUpperBand);
            end.Add("Highest", parent.Offset, parent.Length, NodeValue.Integer(tally.LayerHighestEnd, "Hz"), ProExplain.StatLayerHighestEnd, Topics.WmaUpperBand);
        }

        Add("Subframes with Vector Counts", NodeValue.Integer(tally.VectorCounted), ProExplain.StatVectorCounts, Topics.WmaCoefficients);
        Add("Coded Channel Subframes", NodeValue.Text(WmaText.Share(tally.CodedChannels, tally.ChannelSubframes, "channel subframe", "channel subframes")), ProExplain.StatCodedChannels, Topics.WmaCoefficients);
        Add("Scale Factors Sent", NodeValue.Text(WmaText.Share(tally.ScaleFactorsSent, tally.CodedChannels, "channel subframe", "channel subframes")), ProExplain.StatScaleFactorsSent, Topics.WmaScaleFactors);
        Add("Scale Factors as Differences", NodeValue.Text(WmaText.Share(tally.ScaleFactorDifferences, tally.ScaleFactorsSent, "channel subframe", "channel subframes")), ProExplain.StatScaleFactorDifferences, Topics.WmaScaleFactors);
        Add("Second Coefficient Codebook", NodeValue.Text(WmaText.Share(tally.SecondCodebook, tally.CodedChannels, "channel subframe", "channel subframes")), ProExplain.StatSecondCodebook, Topics.WmaCoefficients);
        if (tally.MinStep <= tally.MaxStep)
        {
            Add("Smallest Quantization Step", NodeValue.Integer(tally.MinStep), ProExplain.StatSmallestStep, Topics.WmaScaleFactors);
            Add("Largest Quantization Step", NodeValue.Integer(tally.MaxStep), ProExplain.StatLargestStep, Topics.WmaScaleFactors);
        }

        Add("Non-Zero Coefficients", NodeValue.Count(tally.NonZero), ProExplain.StatNonZero, Topics.WmaCoefficients);
        Add("Escape-Coded Coefficients", NodeValue.Count(tally.Escapes), ProExplain.StatEscapes, Topics.WmaCoefficients);
        if (tally.Damaged > 0)
        {
            Add("Damaged Coefficient Codes", NodeValue.Integer(tally.Damaged), ProExplain.StatDamaged, Topics.WmaCoefficients);
        }

        if (p.LowFrequencyChannel >= 0)
        {
            Add("Low-Frequency Channel", NodeValue.Integer(p.LowFrequencyChannel + 1), ProExplain.StatLowFrequencyChannel, Topics.ChannelLayouts);
        }

        Add("Channel Subframes Reusing Scale Factors", NodeValue.Text(WmaText.Share(tally.CodedChannels - tally.ScaleFactorsSent, tally.CodedChannels, "channel subframe", "channel subframes")), ProExplain.StatReusedScaleFactors, Topics.WmaScaleFactors);
        figures?.AddBandwidthTo(statistics, parent);
        return statistics;
    }

    public static List<Series> Series(ProParameters p, WmaPacketReader reader, Node anchor)
    {
        var series = new List<Series>
        {
            new("Bitrate", "kbps", SeriesAxis.FrameOffset, reader.BitrateX.ToArray(), reader.BitrateY.ToArray()) { Description = ProExplain.BitrateSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" },
        };

        if (reader.LastValidSecond >= 0)
        {
            int seconds = reader.LastValidSecond + 1;
            var starts = new double[seconds];
            var rates = new double[seconds];
            for (int s = 0; s < seconds; s++)
            {
                starts[s] = s;
                int count = reader.SecondFrames[s];
                if (count > 0)
                {
                    double rate = reader.SecondBits[s] * (double)p.SampleRate / ((double)count * p.FrameLength) / 1000;
                    rates[s] = DecimalRounding.Round(rate, 1);
                }
            }

            series.Add(new Series("Bitrate Over Time", "kbps", SeriesAxis.Seconds, starts, rates, anchor) { Description = ProExplain.BitrateOverTimeSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" });
        }

        return series;
    }
}
