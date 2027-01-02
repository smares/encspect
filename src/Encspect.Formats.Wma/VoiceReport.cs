using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Wma;

// The figures of a Windows Media Audio Voice stream: the statistics, from what the walk counted, and the bitrate series.
internal static class VoiceReport
{
    public const string CodecName = "Windows Media Audio Voice";

    public const string BitrateSeries = "The bitrate of each superframe: its bits over the time its samples last.";
    public const string BitrateOverTimeSeries = "The bitrate in each second of audio: the bits of the superframes that start in it over their duration.";

    // "N things", with the noun in the singular for one.
    public static string Count(long count, string singular, string plural) => Counts.Of(count, singular, plural);

    // "N things (P.P%)": the share of the total with one place, rounded to even on ties, 0 for a total of 0.
    public static string Share(long count, long total, string singular, string plural)
    {
        double percent = total == 0 ? 0 : DecimalRounding.Round(count * 100.0 / total, 1);
        return $"{Count(count, singular, plural)} ({percent.ToString("F1", CultureInfo.InvariantCulture)}%)";
    }

    public static Node Statistics(VoiceStream stream, AudioFormat format, CodecConfiguration? configuration, Node container, out double duration, out bool isVariable)
    {
        isVariable = false;
        VoiceParameters p = stream.Parameters;
        VoiceTotals t = stream.Totals;
        int rate = format.SampleRate;
        duration = rate > 0 ? t.Samples / (double)rate : 0;
        var node = new Node("Statistics", container.Offset, container.Length, Count(t.Superframes, "superframe", "superframes") + ", " + duration.ToString("F3", CultureInfo.InvariantCulture) + " s")
        {
            Kind = NodeKind.Statistics,
            Description = VoiceExplain.Statistics,
            Topic = Topics.WmaVoice,
        };

        void Add(string name, NodeValue value, string description, string? topic = null) => node.Add(name, container.Offset, container.Length, value, description, topic);

        Add("Packets", NodeValue.Count(t.Packets), VoiceExplain.StatPackets);
        Add("Superframes", NodeValue.Count(t.Superframes), VoiceExplain.StatSuperframes);
        if (t.Invalid > 0)
        {
            Add("Invalid Superframes", NodeValue.Count(t.Invalid), VoiceExplain.StatInvalidSuperframes);
        }

        long frames = t.Superframes * VoiceParameters.FramesPerSuperframe;
        Add("Frames", NodeValue.Count(frames), VoiceExplain.StatFrames);
        Add("Frame Length", NodeValue.Integer(VoiceParameters.FrameSamples, "samples"), VoiceExplain.StatFrameLength);
        Add("Samples", NodeValue.Integer(t.Samples, "samples"), VoiceExplain.StatSamples);
        if (t.LostSamples > 0)
        {
            node.Add("Lost Samples", container.Offset, container.Length, StreamInfo.LostSamplesValue(t.LostSamples, t.Samples, rate), StreamInfo.LostSamplesDescription, StreamInfo.LostSamplesTopic);
        }

        Add("Duration", NodeValue.Decimal(duration, 3, "s"), VoiceExplain.StatDuration);
        ContainerFigures.AddLength(node, container, configuration);

        Add("Block Alignment", NodeValue.Integer(p.BlockAlign, "bytes"), VoiceExplain.StatBlockAlignment);
        Add("Packet Bytes", NodeValue.Integer(t.PacketBytes, "bytes"), VoiceExplain.StatPacketBytes);
        if (duration > 0)
        {
            Add("Average Bitrate", NodeValue.Decimal(t.PacketBytes * 8.0 / duration / 1000, 1, "kbps"), VoiceExplain.StatAverageBitrate);
            Add("Average Superframe Bitrate", NodeValue.Decimal(t.SuperframeBits / duration / 1000, 1, "kbps"), VoiceExplain.StatAverageSuperframeBitrate);
        }

        double nominal = format.BytesPerSecond * 8.0 / 1000;
        if (nominal > 0)
        {
            Add("Nominal Bitrate", NodeValue.Decimal(nominal, 1, "kbps"), VoiceExplain.StatNominalBitrate);
        }

        if (t.Superframes > 0)
        {
            Add("Smallest Superframe", NodeValue.Decimal(t.SmallestBits / 8.0, 1, "bytes"), VoiceExplain.StatSmallestSuperframe);
            Add("Largest Superframe", NodeValue.Decimal(t.LargestBits / 8.0, 1, "bytes"), VoiceExplain.StatLargestSuperframe);
            Add("Minimum Bitrate", NodeValue.Decimal(t.SmallestBits * (rate / (double)VoiceParameters.SuperframeSamples / 1000), 1, "kbps"), VoiceExplain.StatMinimumBitrate);
            Add("Maximum Bitrate", NodeValue.Decimal(t.LargestBits * (rate / (double)VoiceParameters.SuperframeSamples / 1000), 1, "kbps"), VoiceExplain.StatMaximumBitrate);
            var distribution = new BitrateDistribution();
            for (int i = 0; i < stream.SuperframeRecords.Count; i++)
            {
                VoiceSuperframe sf = stream.SuperframeRecords[i];
                if (sf.Outcome == VoiceOutcome.Read)
                {
                    distribution.Add(sf.Needed * (rate / (double)VoiceParameters.SuperframeSamples / 1000));
                }
            }

            isVariable = distribution.IsVariable(configuration?.IsVbr);
            distribution.AddTo(node, (name, value, description) => new Node(name, container.Offset, container.Length, value) { Description = description }, "Superframe", "Superframes", configuration?.IsVbr);
        }

        Add("Superframes Spanning Packets", NodeValue.Count(t.SpanningPackets), VoiceExplain.StatSpanning);
        Add("Most Superframes in a Packet", NodeValue.Count(t.MostInPacket), VoiceExplain.StatMostInPacket);
        Add("Spillover Field", NodeValue.Integer(p.SpilloverBits, "bits"), VoiceExplain.StatSpilloverField);
        Add("Superframes with a Sample Count", NodeValue.Count(t.WithSampleCount), VoiceExplain.StatSampleCount);
        Add("LSPs per Frame", NodeValue.Integer(p.LspCount), VoiceExplain.StatLspsPerFrame);
        Add("Superframes with Residual LSPs", Share(t.WithResidualLsps, t.Superframes, "superframe", "superframes"), VoiceExplain.StatResidualLsps);
        Add("Superframes with Additional Data", NodeValue.Count(t.WithAdditionalData), VoiceExplain.StatAdditionalData);
        Add("UsesPostfilter", NodeValue.Boolean(p.HasPostfilter), VoiceExplain.StatPostfilter, Topics.WmaVoiceSynthesis);
        Add("Pitch Range", $"{Counts.Number(p.MinPitch)} to {Counts.Number(p.MaxPitch - 1)} samples", VoiceExplain.StatPitchRange);

        if (t.HighestGain > int.MinValue)
        {
            Node gain = node.Add("Excitation Gain", container.Offset, container.Length, description: VoiceExplain.StatExcitationGain, topic: Topics.WmaVoiceSynthesis);
            gain.Add("Lowest", container.Offset, container.Length, NodeValue.Decimal(t.LowestGain / 100.0, 2, "dB"), VoiceExplain.StatLowestGain);
            gain.Add("Highest", container.Offset, container.Length, NodeValue.Decimal(t.HighestGain / 100.0, 2, "dB"), VoiceExplain.StatHighestGain);
        }

        if (t.LongestPitch > 0)
        {
            Add("Shortest Pitch", NodeValue.Integer(t.ShortestPitch, "samples"), VoiceExplain.StatShortestPitch, Topics.WmaVoiceSynthesis);
            Add("Longest Pitch", NodeValue.Integer(t.LongestPitch, "samples"), VoiceExplain.StatLongestPitch, Topics.WmaVoiceSynthesis);
        }

        if (t.IgnoredBits > 0)
        {
            Add("Ignored Bits", NodeValue.Integer(t.IgnoredBits, "bits"), VoiceExplain.StatIgnoredBits);
        }

        if (t.BitsAfterLast > 0)
        {
            Add("Bits After the Last Superframe", NodeValue.Integer(t.BitsAfterLast, "bits"), VoiceExplain.StatBitsAfterLast);
        }

        if (t.SkippedSpilloverBits > 0)
        {
            Add("Skipped Spillover Bits", NodeValue.Integer(t.SkippedSpilloverBits, "bits"), VoiceExplain.StatSkippedSpillover);
        }

        if (frames > 0)
        {
            Group("Frame Types", VoiceExplain.StatFrameTypes, "types", "type", t.FrameTypes, i => $"Type {i} ({VoiceNames.Frame(i)})", VoiceExplain.StatFrameTypeShare);
            Group("Fixed Codebooks", VoiceExplain.StatFixedCodebooks, "kinds", "kind", t.FixedCodebooks, i => VoiceNames.Capitalize(VoiceNames.FixedCodebooks[i]), VoiceExplain.StatFixedShare);
            Group("Adaptive Codebooks", VoiceExplain.StatAdaptiveCodebooks, "kinds", "kind", t.AdaptiveCodebooks, i => VoiceNames.Capitalize(VoiceNames.AdaptiveCodebooks[i]), VoiceExplain.StatAdaptiveShare);
            Group("Blocks per Frame", VoiceExplain.StatBlocksPerFrame, "sizes", "size", t.BlockCounts, i => Counts.Of(1 << i, "block", "blocks"), VoiceExplain.StatBlocksShare);
        }

        return node;

        void Group(string name, string description, string unit, string singular, long[] counts, Func<int, string> label, string shareDescription)
        {
            int kinds = counts.Count(c => c > 0);
            Node group = node.Add(name, container.Offset, container.Length, NodeValue.Integer(kinds, unit, singular), description, Topics.WmaVoiceFrames);
            for (int i = 0; i < counts.Length; i++)
            {
                if (counts[i] > 0)
                {
                    group.Add(label(i), container.Offset, container.Length, Share(counts[i], frames, "frame", "frames"), shareDescription, Topics.WmaVoiceFrames);
                }
            }
        }
    }

    // The bitrate of each superframe at its first byte, and of each second of audio.
    public static IReadOnlyList<Series> SeriesOf(VoiceStream stream, VoiceNodes nodes, int rate, Node statistics)
    {
        int count = stream.Superframes;
        if (count == 0 || rate <= 0)
        {
            return [];
        }

        double[] offsets = new double[count];
        double[] bitrates = new double[count];
        var seconds = new List<(long Bits, long Samples)>();
        long before = 0;
        for (int i = 0; i < count; i++)
        {
            VoiceSuperframe sf = stream.SuperframeRecords[i];
            offsets[i] = nodes.SuperframeOffset(i);
            if (sf.Outcome != VoiceOutcome.Read)
            {
                continue;
            }

            if (sf.Samples > 0)
            {
                bitrates[i] = sf.Needed * (double)rate / sf.Samples / 1000;
            }

            long second = before / rate;
            while (seconds.Count <= second)
            {
                seconds.Add((0, 0));
            }

            (long bits, long samples) = seconds[(int)second];
            seconds[(int)second] = (bits + sf.Needed, samples + sf.Samples);
            before += sf.Samples;
        }

        var x = new List<double>();
        var y = new List<double>();
        for (int s = 0; s < seconds.Count; s++)
        {
            (long bits, long samples) = seconds[s];
            if (samples == 0)
            {
                continue;
            }

            x.Add(s);
            y.Add(DecimalRounding.Round(bits * (double)rate / samples / 1000, 1));
        }

        var perSuperframe = new Series("Bitrate", "kbps", SeriesAxis.FrameOffset, offsets, bitrates)
        {
            Description = BitrateSeries,
            Concept = GraphConcept.BitDistribution,
            Quantity = "Bitrate",
        };
        var perSecond = new Series("Bitrate Over Time", "kbps", SeriesAxis.Seconds, x.ToArray(), y.ToArray(), statistics)
        {
            Description = BitrateOverTimeSeries,
            Concept = GraphConcept.BitDistribution,
            Quantity = "Bitrate",
        };
        Series? pitch = PitchOf(stream, offsets, statistics);
        var result = new List<Series> { perSuperframe, perSecond };
        if (pitch is not null)
        {
            result.Add(pitch);
        }

        if (GainOf(stream, offsets, statistics) is { } gain)
        {
            result.Add(gain);
        }

        return result;
    }

    // The pitch of each frame that sends one (types 2 to 16: the pitch of the frame, or of its last block), at its superframe's offset; the three frames of a superframe share the x.
    private static Series? PitchOf(VoiceStream stream, double[] offsets, Node statistics)
    {
        if (statistics.Children.FirstOrDefault(c => c.Name == "Longest Pitch") is not { } anchor)
        {
            return null;
        }

        var x = new List<double>();
        var y = new List<double>();
        for (int i = 0; i < stream.Superframes; i++)
        {
            VoiceSuperframe sf = stream.SuperframeRecords[i];
            if (sf.Outcome != VoiceOutcome.Read)
            {
                continue;
            }

            for (int f = 0; f < sf.Frames; f++)
            {
                if (sf[f].Pitch > 0)
                {
                    x.Add(offsets[i]);
                    y.Add(sf[f].Pitch);
                }
            }
        }

        return x.Count == 0 ? null : new Series("Pitch", "samples", SeriesAxis.FrameOffset, x.ToArray(), y.ToArray(), anchor) { Description = VoiceExplain.PitchSeries, Quantity = "Pitch" };
    }

    // The highest excitation gain of each frame of the superframes read, at its superframe's offset.
    private static Series? GainOf(VoiceStream stream, double[] offsets, Node statistics)
    {
        if (statistics.Children.FirstOrDefault(c => c.Name == "Excitation Gain") is not { } anchor)
        {
            return null;
        }

        var x = new List<double>();
        var y = new List<double>();
        for (int i = 0; i < stream.Superframes; i++)
        {
            VoiceSuperframe sf = stream.SuperframeRecords[i];
            if (sf.Outcome != VoiceOutcome.Read)
            {
                continue;
            }

            for (int f = 0; f < sf.Frames; f++)
            {
                if (sf[f].Gain != VoiceFrame.NoGain)
                {
                    x.Add(offsets[i]);
                    y.Add(sf[f].Gain / 100.0);
                }
            }
        }

        return x.Count == 0 ? null : new Series("Excitation Gain", "dB", SeriesAxis.FrameOffset, x.ToArray(), y.ToArray(), anchor) { Description = VoiceExplain.GainSeries, Quantity = "Excitation Gain" };
    }

    private static readonly Category[] FrameTypeCategories = [.. Enumerable.Range(0, VoiceParameters.FrameTypes)
        .Select(i => new Category($"Type {i} ({VoiceNames.Frame(i)})", VoiceExplain.StatFrameTypeShare) { Topic = Topics.WmaVoiceFrames })];

    private static readonly string[] FrameNames = ["first frame", "second frame", "third frame"];

    // The type of each frame of each superframe, at the superframes of the bitrate series; a superframe that was not read has none.
    public static IReadOnlyList<CategorySeries> CategoriesOf(VoiceStream stream, IReadOnlyList<Series> series, Node statistics, CancellationToken cancellation)
    {
        if (series.Count == 0 || series[0].Name != "Bitrate" || series[0].X.Length != stream.Superframes
            || statistics.Children.FirstOrDefault(c => c.Name == "Frame Types") is not { } anchor)
        {
            return [];
        }

        var builder = new CategorySeriesBuilder("Frame Types", FrameTypeCategories, "frame", VoiceParameters.FramesPerSuperframe, FrameNames);
        Span<byte> codes = stackalloc byte[VoiceParameters.FramesPerSuperframe];
        for (int i = 0; i < stream.Superframes; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            VoiceSuperframe sf = stream.SuperframeRecords[i];
            for (int f = 0; f < codes.Length; f++)
            {
                codes[f] = sf.Outcome == VoiceOutcome.Read ? sf[f].Type : CategorySeries.None;
            }

            builder.Add(codes);
        }

        return [builder.Build(series[0].X, series[0], anchor, VoiceExplain.FrameTypesSeries, Topics.WmaVoiceFrames)];
    }
}
