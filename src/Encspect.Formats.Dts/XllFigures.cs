using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// The channel segments of a frame's band data by how their residual is coded (8.5.2.2), counted as their codes are read.
internal readonly record struct XllCodings(int Rice, int HybridRice, int Linear);

// The coding figures of a stream's lossless frames (docs/design/dts-xll-decoding.md, "Figures, graphs and findings"): tallies over the walked frames that have a
// bitrate point, and one unit per point in each series. A frame is collected when it is walked and taken when its unit is counted.
internal sealed class XllFigures
{
    private static readonly Category[] Types =
    [
        new("None", Explain.XllTypeNone) { Topic = Topics.LinearPrediction },
        new("Fixed Predictor", Explain.XllTypeFixed) { Topic = Topics.LinearPrediction },
        new("Adaptive Predictor", Explain.XllTypeAdaptive) { Topic = Topics.LinearPrediction },
    ];

    private static readonly Category[] FixedOrders =
    [
        .. Enumerable.Range(1, 3).Select(order => new Category($"Order {order}", Explain.XllFixedOrderCategories[order - 1]) { Topic = Topics.LinearPrediction }),
    ];

    private static readonly Category[] Codings =
    [
        new("Rice", Explain.XllCodingRice) { Topic = Topics.RiceCoding },
        new("Hybrid Rice", Explain.XllCodingHybrid) { Topic = Topics.RiceCoding },
        new("Linear", Explain.XllCodingLinear) { Topic = Topics.LosslessCoding },
    ];

    private static readonly Category[] Adjustment =
    [
        new("With bit width adjustment", Explain.XllCategoryAdjusted) { Topic = Topics.LosslessCoding },
        new("Without bit width adjustment", Explain.XllCategoryNotAdjusted) { Topic = Topics.LosslessCoding },
    ];

    private readonly CategorySeriesBuilder _types = new("Predictor Types", Types, "channel", concept: GraphConcept.Prediction);
    private readonly CategorySeriesBuilder _fixed = new("Fixed Predictor Orders", FixedOrders, "channel", isOrdered: true, concept: GraphConcept.Prediction);
    private readonly CategorySeriesBuilder _codings = new("Residual Coding", Codings, "channel segment");
    private readonly CategorySeriesBuilder _adjusted = new("Bit Width Adjustment", Adjustment, "frame", 1);

    // Per unit: its highest adaptive order (0: none), the share of its channel pairs that have a coefficient in tenths of a percent (-1: no pair) and its segments (0: no frame).
    private readonly ChunkedList<byte> _orders = new();
    private readonly ChunkedList<short> _pairShares = new();
    private readonly ChunkedList<ushort> _segments = new();

    private readonly long[] _typeCounts = new long[3];
    private readonly long[] _fixedCounts = new long[3];
    private readonly long[] _codingCounts = new long[3];
    private readonly SortedDictionary<int, long> _segmentCounts = [];
    private long _frames;
    private long _channels;
    private long _adaptive;
    private long _orderTotal;
    private int _orderMax;
    private long _pairs;
    private long _correlatedPairs;
    private long _partChannels;
    private long _adjustedChannels;
    private long _adjustedFrames;
    private int _lowestWidth = int.MaxValue;
    private int _highestWidth;
    private int _lowestAdjustment = int.MaxValue;
    private int _highestAdjustment;

    // The frame collected for the unit being added; its channel figures in the order of the sets.
    private readonly List<byte> _unitTypes = [];
    private readonly List<byte> _unitFixed = [];
    private XllCodings _unitCodings;
    private int _unitOrder;
    private int _unitPairs;
    private int _unitCorrelated;
    private int _unitSegments;
    private bool _unitAdjusted;

    // Collects a walked frame; the unit's later call of Add counts it.
    public void Collect(XllWalkPlan plan, XllWalk walk)
    {
        Clear();
        _unitSegments = 1 << plan.Common.SegmentsLog;
        _unitCodings = walk.Codings;
        foreach ((XllSetFacts set, XllBandParameters parameters) in Bands(plan))
        {
            for (int channel = 0; channel < set.Channels; channel++)
            {
                int adaptive = parameters.AdaptiveOrders[channel];
                int order = adaptive > 0 ? 0 : parameters.FixedOrders[channel];
                _unitTypes.Add(adaptive > 0 ? (byte)2 : order > 0 ? (byte)1 : (byte)0);
                if (order > 0)
                {
                    _unitFixed.Add((byte)(order - 1));
                }

                _unitOrder = Math.Max(_unitOrder, adaptive);
            }

            _unitPairs += parameters.Pairs.Length;
            foreach (int coefficient in parameters.Pairs)
            {
                _unitCorrelated += coefficient != 0 ? 1 : 0;
            }
        }
    }

    // The parameters of every frequency band of every set, set by set.
    private static IEnumerable<(XllSetFacts Set, XllBandParameters Parameters)> Bands(XllWalkPlan plan)
    {
        foreach (XllSetFacts set in plan.Sets)
        {
            yield return (set, set.Parameters!);
            if (set.Parameters!.Upper is { } upper)
            {
                yield return (set, upper);
            }
        }
    }

    private void Clear()
    {
        _unitTypes.Clear();
        _unitFixed.Clear();
        _unitCodings = default;
        (_unitOrder, _unitPairs, _unitCorrelated, _unitSegments, _unitAdjusted) = (0, 0, 0, 0, false);
    }

    // Counts the collected frame as the unit that got the point index, of which there are units; earlier units without a frame are empty. A unit without a
    // collected frame is empty too.
    public void Add(XllWalkPlan? plan, int units)
    {
        // A stream with no lossless frame keeps nothing.
        if (plan is null && _frames == 0)
        {
            return;
        }

        while (_types.Count < units - 1)
        {
            AddUnit(null);
        }

        AddUnit(plan);
        Clear();
    }

    private void AddUnit(XllWalkPlan? plan)
    {
        if (plan is null)
        {
            _types.Add([]);
            _fixed.Add([]);
            _codings.Add([]);
            _adjusted.Add(CategorySeries.None);
            _orders.Add(0);
            _pairShares.Add(-1);
            _segments.Add(0);
            return;
        }

        _frames++;
        _segmentCounts[_unitSegments] = _segmentCounts.GetValueOrDefault(_unitSegments) + 1;
        foreach ((XllSetFacts set, XllBandParameters parameters) in Bands(plan))
        {
            for (int channel = 0; channel < set.Channels; channel++)
            {
                _channels++;
                int width = parameters.LsbSize > 0 ? parameters.LsbWidths[channel] : 0;
                if (width > 0)
                {
                    _partChannels++;
                    _lowestWidth = Math.Min(_lowestWidth, width);
                    _highestWidth = Math.Max(_highestWidth, width);
                }

                int bits = parameters.Adjustments[channel];
                if (bits > 0)
                {
                    _adjustedChannels++;
                    _unitAdjusted = true;
                    _lowestAdjustment = Math.Min(_lowestAdjustment, bits);
                    _highestAdjustment = Math.Max(_highestAdjustment, bits);
                }

                int adaptive = parameters.AdaptiveOrders[channel];
                if (adaptive > 0)
                {
                    _adaptive++;
                    _orderTotal += adaptive;
                }
            }
        }

        foreach (byte type in _unitTypes)
        {
            _typeCounts[type]++;
        }

        foreach (byte order in _unitFixed)
        {
            _fixedCounts[order]++;
        }

        _orderMax = Math.Max(_orderMax, _unitOrder);
        _pairs += _unitPairs;
        _correlatedPairs += _unitCorrelated;
        _types.Add(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_unitTypes));
        _fixed.Add(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_unitFixed));
        AddCodings(_unitCodings);
        _adjusted.Add(_unitAdjusted ? (byte)0 : (byte)1);
        _adjustedFrames += _unitAdjusted ? 1 : 0;
        _orders.Add((byte)_unitOrder);
        _pairShares.Add(_unitPairs > 0 ? (short)DecimalRounding.Round(_unitCorrelated * 1000.0 / _unitPairs, 0) : (short)-1);
        _segments.Add((ushort)_unitSegments);
    }

    // A series value stands for up to 255 channel segments of one coding.
    private void AddCodings(XllCodings codings)
    {
        Span<byte> codes = stackalloc byte[CategorySeries.MaxValuesPerUnit];
        Span<byte> weights = stackalloc byte[CategorySeries.MaxValuesPerUnit];
        ReadOnlySpan<int> counts = [codings.Rice, codings.HybridRice, codings.Linear];
        int n = 0;
        for (int code = 0; code < counts.Length; code++)
        {
            _codingCounts[code] += counts[code];
            for (int left = counts[code]; left > 0 && n < codes.Length; left -= byte.MaxValue)
            {
                codes[n] = (byte)code;
                weights[n++] = (byte)Math.Min(left, byte.MaxValue);
            }
        }

        _codings.Add(codes[..n], weights[..n]);
    }

    private static string Share(long count, long total, string one, string many) => $"{Counts.Of(count, one, many)} ({WastedBitsTally.Share(count, total)})";

    // The nodes the series hang under.
    public sealed record Anchors(Node? Types, Node? FixedOrders, Node? HighestOrder, Node? Codings, Node? Pairs, Node? Segments, Node? Adjustment);

    // The tallies, under the stream's statistics.
    public Anchors AddTo(Node statistics, Func<string, NodeValue?, NodeKind, string, string?, Node> cover)
    {
        if (_frames == 0)
        {
            return new Anchors(null, null, null, null, null, null, null);
        }

        Node Add(Node parent, string name, NodeValue value, string description, string? topic) => parent.Add(cover(name, value, NodeKind.Detail, description, topic));

        Node types = Add(statistics, "Predictor Types", NodeValue.Integer(_channels, "channels", "channel"), Explain.StatXllPredictorTypes, Topics.LinearPrediction);
        for (int type = 0; type < Types.Length; type++)
        {
            Add(types, Types[type].Name, Share(_typeCounts[type], _channels, "channel", "channels"), Types[type].Description, Topics.LinearPrediction);
        }

        Node? fixedOrders = null;
        long fixedCount = _typeCounts[1];
        if (fixedCount > 0)
        {
            fixedOrders = Add(statistics, "Fixed Predictor Orders", NodeValue.Integer(fixedCount, "channels", "channel"), Explain.StatXllFixedOrders, Topics.LinearPrediction);
            for (int order = 0; order < FixedOrders.Length; order++)
            {
                if (_fixedCounts[order] > 0)
                {
                    Add(fixedOrders, FixedOrders[order].Name, Share(_fixedCounts[order], fixedCount, "channel", "channels"), FixedOrders[order].Description, Topics.LinearPrediction);
                }
            }
        }

        Node? highest = null;
        if (_adaptive > 0)
        {
            Add(statistics, "Average Predictor Order", NodeValue.Decimal(_orderTotal / (double)_adaptive, 1), Explain.StatXllAverageOrder, Topics.LinearPrediction);
            highest = Add(statistics, "Highest Predictor Order", NodeValue.Integer(_orderMax), Explain.StatXllHighestOrder, Topics.LinearPrediction);
        }

        long segments = _codingCounts.Sum();
        Node? codings = null;
        if (segments > 0)
        {
            codings = Add(statistics, "Residual Coding", NodeValue.Integer(segments, "channel segments", "channel segment"), Explain.StatXllCoding, Topics.RiceCoding);
            for (int code = 0; code < Codings.Length; code++)
            {
                Add(codings, Codings[code].Name, Share(_codingCounts[code], segments, "channel segment", "channel segments"), Codings[code].Description, Codings[code].Topic);
            }
        }

        Node? pairs = null;
        if (_pairs > 0)
        {
            pairs = Add(statistics, "Pairwise Decorrelation", $"{Counts.Number(_correlatedPairs)} of {Counts.Of(_pairs, "pair", "pairs")} ({WastedBitsTally.Share(_correlatedPairs, _pairs)})",
                Explain.StatXllPairs, Topics.LosslessCoding);
        }

        Node segmentsNode = _segmentCounts.Count == 1
            ? Add(statistics, "Segments per Frame", NodeValue.Integer(_segmentCounts.Keys.First(), "segments", "segment"), Explain.StatXllSegments, Topics.LosslessCoding)
            : Add(statistics, "Segments per Frame", NodeValue.Integer(_segmentCounts.Count, "values"), Explain.StatXllSegments, Topics.LosslessCoding);
        if (_segmentCounts.Count > 1)
        {
            foreach ((int count, long frames) in _segmentCounts)
            {
                Add(segmentsNode, Counts.Of(count, "segment", "segments"), Share(frames, _frames, "frame", "frames"), Explain.StatXllSegmentValue, Topics.LosslessCoding);
            }
        }

        if (_partChannels > 0)
        {
            Node parts = Add(statistics, "Least Significant Parts", Share(_partChannels, _channels, "channel", "channels"), Explain.StatXllParts, Topics.LosslessCoding);
            Add(parts, "Lowest Width", NodeValue.Integer(_lowestWidth, "bits", "bit"), Explain.StatXllPartLowest, Topics.LosslessCoding);
            Add(parts, "Highest Width", NodeValue.Integer(_highestWidth, "bits", "bit"), Explain.StatXllPartHighest, Topics.LosslessCoding);
        }

        Node? byFrame = null;
        if (_adjustedChannels > 0)
        {
            Node adjustment = Add(statistics, "Bit Width Adjustment", Share(_adjustedChannels, _channels, "channel", "channels"), Explain.StatXllAdjustment, Topics.LosslessCoding);
            Add(adjustment, "Lowest", NodeValue.Integer(_lowestAdjustment, "bits", "bit"), Explain.StatXllAdjustmentLowest, Topics.LosslessCoding);
            Add(adjustment, "Highest", NodeValue.Integer(_highestAdjustment, "bits", "bit"), Explain.StatXllAdjustmentHighest, Topics.LosslessCoding);
            byFrame = Add(adjustment, "Frames by Adjustment", NodeValue.Integer(_frames, "frames", "frame"), Explain.StatXllAdjustmentFrames, Topics.LosslessCoding);
            Add(byFrame, Adjustment[0].Name, Share(_adjustedFrames, _frames, "frame", "frames"), Adjustment[0].Description, Topics.LosslessCoding);
            Add(byFrame, Adjustment[1].Name, Share(_frames - _adjustedFrames, _frames, "frame", "frames"), Adjustment[1].Description, Topics.LosslessCoding);
        }

        return new Anchors(types, fixedOrders, highest, codings, pairs, segmentsNode, byFrame);
    }

    // The series over the bitrate series' units; firstUnits is the first unit of each second of audio.
    public (List<Series> Series, List<CategorySeries> Categories) Build(Series bitrate, Anchors nodes, TimeIndex? time, CancellationToken cancellation)
    {
        var series = new List<Series>();
        var categories = new List<CategorySeries>();
        if (_types.Count == 0 || _frames == 0)
        {
            return (series, categories);
        }

        while (_types.Count < bitrate.X.Length)
        {
            AddUnit(null);
        }

        void Add(CategorySeriesBuilder builder, Node? anchor, string description, string topic)
        {
            if (anchor is not null)
            {
                categories.Add(builder.Build(bitrate.X, bitrate, anchor, description, topic, time));
            }
        }

        Add(_types, nodes.Types, Explain.XllTypesSeries, Topics.LinearPrediction);
        Add(_fixed, nodes.FixedOrders, Explain.XllFixedOrdersSeries, Topics.LinearPrediction);
        Add(_codings, nodes.Codings, Explain.XllCodingsSeries, Topics.RiceCoding);
        Add(_adjusted, nodes.Adjustment, Explain.XllAdjustedSeries, Topics.LosslessCoding);

        if (nodes.HighestOrder is not null)
        {
            Numeric(series, bitrate, time, i => _orders[i] > 0 ? _orders[i] : null, "Highest Predictor Order", "order", Explain.XllOrderSeries, Explain.XllOrderOverTime, nodes.HighestOrder, GraphConcept.Prediction, cancellation);
        }

        if (nodes.Pairs is not null)
        {
            Numeric(series, bitrate, time, i => _pairShares[i] >= 0 ? _pairShares[i] / 10.0 : null, "Pairwise Decorrelation", "%", Explain.XllPairsSeries, null, nodes.Pairs, GraphConcept.None, cancellation);
        }

        if (nodes.Segments is not null && _segmentCounts.Count > 1)
        {
            Numeric(series, bitrate, time, i => _segments[i] > 0 ? _segments[i] : null, "Segments per Frame", "segments", Explain.XllSegmentsSeries, null, nodes.Segments, GraphConcept.None, cancellation);
        }

        return (series, categories);
    }

    // One value per unit that has one; where overTime is given, also the highest of the units that start in each second that has one.
    private static void Numeric(List<Series> series, Series bitrate, TimeIndex? time, Func<int, double?> value, string name, string unit, string description, string? overTime,
        Node anchor, GraphConcept concept, CancellationToken cancellation)
    {
        var x = new List<double>();
        var y = new List<double>();
        for (int i = 0; i < bitrate.X.Length; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (value(i) is { } v)
            {
                x.Add(bitrate.X.Span[i]);
                y.Add(v);
            }
        }

        if (x.Count == 0)
        {
            return;
        }

        series.Add(new Series(name, unit, SeriesAxis.FrameOffset, x.Count == bitrate.X.Length ? bitrate.X : x.ToArray(), y.ToArray(), overTime is null ? anchor : null)
        {
            Description = description,
            Concept = concept,
            Quantity = name,
        });

        if (overTime is null || time is null)
        {
            return;
        }

        var starts = new List<double>();
        var highest = new List<double>();
        for (int second = 0; second < time.Starts.Length; second++)
        {
            int end = second + 1 < time.Starts.Length ? time.FirstUnits.Span[second + 1] : bitrate.X.Length;
            double? most = null;
            for (int i = time.FirstUnits.Span[second]; i < end; i++)
            {
                if (value(i) is { } v && (most is null || v > most))
                {
                    most = v;
                }
            }

            if (most is { } found)
            {
                starts.Add(time.Starts.Span[second]);
                highest.Add(found);
            }
        }

        series.Add(new Series(name + " Over Time", unit, SeriesAxis.Seconds, starts.ToArray(), highest.ToArray(), anchor) { Description = overTime, Concept = concept, Quantity = name });
    }
}
