using Encspect.Core;

namespace Encspect.Formats.Wma;

// The series over the valid frames of a Professional stream that come from the values the walk reads: the quantization step and the share of escape-coded coefficients. They are
// recorded while the frames are read, a value for each frame at its offset, and made into series at the end, anchored to the statistics nodes of the same figures.
internal sealed class ProFigures
{
    private readonly ProParameters _p;
    private ChunkedList<(int Frame, int Value)> _steps = new();
    private ChunkedList<(long Second, int Value)> _seconds = new();
    private ChunkedList<(int Frame, int Tenths)> _escapes = new();
    private ChunkedList<(int Frame, int Hertz)> _reach = new();
    private ChunkedList<(long Second, int Hertz)> _reachSeconds = new();
    private readonly SortedDictionary<int, int> _counts = [];

    public ProFigures(ProParameters parameters) => _p = parameters;

    // One valid frame: its largest quantization step (long.MinValue where no subframe coded a channel) and its coefficient counts.
    public void Add(int frame, long step, long nonZero, long escapes, IReadOnlyList<int> hertz)
    {
        int highest = 0;
        foreach (int value in hertz)
        {
            if (value > 0)
            {
                _reach.Add((frame, value));
                _counts[value] = _counts.GetValueOrDefault(value) + 1;
                highest = Math.Max(highest, value);
            }
        }

        if (highest > 0)
        {
            long at = frame * (long)_p.FrameLength / _p.SampleRate;
            if (_reachSeconds.Count > 0 && _reachSeconds[_reachSeconds.Count - 1].Second == at)
            {
                _reachSeconds.SetLast((at, Math.Max(_reachSeconds[_reachSeconds.Count - 1].Hertz, highest)));
            }
            else
            {
                _reachSeconds.Add((at, highest));
            }
        }

        if (step != long.MinValue)
        {
            int value = (int)Math.Clamp(step, int.MinValue, int.MaxValue);
            _steps.Add((frame, value));
            long second = frame * (long)_p.FrameLength / _p.SampleRate;
            if (_seconds.Count > 0 && _seconds[_seconds.Count - 1].Second == second)
            {
                _seconds.SetLast((second, Math.Max(_seconds[_seconds.Count - 1].Value, value)));
            }
            else
            {
                _seconds.Add((second, value));
            }
        }

        if (nonZero > 0)
        {
            long quotient = Math.DivRem(1000 * escapes, nonZero, out long rest);
            _escapes.Add((frame, (int)(rest * 2 > nonZero || (rest * 2 == nonZero && quotient % 2 != 0) ? quotient + 1 : quotient)));
        }
    }

    // The node of the coded bandwidth, with its lowest, most common and highest value over the subframes of valid frames; null where none has one.
    public Node? AddBandwidthTo(Node statistics, Node parent)
    {
        if (_counts.Count == 0)
        {
            return null;
        }

        Node Cover(string name, NodeValue? value, string description) => new(name, parent.Offset, parent.Length, value) { Description = description, Topic = Topics.CodedBandwidth };
        Node node = statistics.Add(Cover("Coded Bandwidth", null, ProExplain.StatCodedBandwidth));
        node.Add(Cover("Lowest", NodeValue.Integer(_counts.Keys.First(), "Hz"), ProExplain.BandwidthLowest));
        node.Add(Cover("Most Common", NodeValue.Integer(_counts.MaxBy(c => c.Value).Key, "Hz"), ProExplain.BandwidthMostCommon));
        node.Add(Cover("Highest", NodeValue.Integer(_counts.Keys.Last(), "Hz"), ProExplain.BandwidthHighest));
        return node;
    }

    public void AddTo(List<Series> series, IReadOnlyList<double> frameOffsets, Node statistics, CancellationToken cancellation)
    {
        if (statistics.Children.FirstOrDefault(c => c.Name == "Coded Bandwidth") is { } bandwidth && _reach.Count > 0)
        {
            var x = new double[_reach.Count];
            var hertz = new double[_reach.Count];
            for (int i = 0; i < x.Length; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                x[i] = frameOffsets[_reach[i].Frame];
                hertz[i] = _reach[i].Hertz;
            }

            series.Add(new Series("Coded Bandwidth", "Hz", SeriesAxis.FrameOffset, x, hertz) { Description = ProExplain.CodedBandwidthSeries, Concept = GraphConcept.CodedBandwidth, Quantity = "Coded Bandwidth" });
            var secondX = new double[_reachSeconds.Count];
            var secondHertz = new double[_reachSeconds.Count];
            for (int i = 0; i < secondX.Length; i++)
            {
                secondX[i] = _reachSeconds[i].Second;
                secondHertz[i] = _reachSeconds[i].Hertz;
            }

            series.Add(new Series("Coded Bandwidth Over Time", "Hz", SeriesAxis.Seconds, secondX, secondHertz, bandwidth) { Description = ProExplain.CodedBandwidthOverTimeSeries, Concept = GraphConcept.CodedBandwidth, Quantity = "Coded Bandwidth" });
        }

        Node? step = statistics.Children.FirstOrDefault(c => c.Name == "Largest Quantization Step");
        if (_steps.Count > 0)
        {
            series.Add(Own("Total Gain", "dB", _steps, 1, ProExplain.TotalGainSeries, step, frameOffsets, cancellation));
            var x = new double[_seconds.Count];
            var values = new double[_seconds.Count];
            for (int i = 0; i < x.Length; i++)
            {
                x[i] = _seconds[i].Second;
                values[i] = _seconds[i].Value;
            }

            series.Add(new Series("Total Gain Over Time", "dB", SeriesAxis.Seconds, x, values, step) { Description = ProExplain.TotalGainOverTimeSeries, Quantity = "Total Gain" });
        }

        if (_escapes.Count > 0 && statistics.Children.FirstOrDefault(c => c.Name == "Escape-Coded Coefficients") is { } escapeNode)
        {
            series.Add(Own("Escape-Coded Coefficients", "%", _escapes, 10, ProExplain.EscapesSeries, escapeNode, frameOffsets, cancellation));
        }

        _steps = new();
        _seconds = new();
        _escapes = new();
        _reach = new();
        _reachSeconds = new();
    }

    private static Series Own(string name, string unit, ChunkedList<(int Frame, int Value)> list, int divisor, string description, Node? anchor, IReadOnlyList<double> frameOffsets, CancellationToken cancellation)
    {
        var x = new double[list.Count];
        var values = new double[list.Count];
        for (int i = 0; i < x.Length; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            x[i] = frameOffsets[list[i].Frame];
            values[i] = (double)list[i].Value / divisor;
        }

        return new Series(name, unit, SeriesAxis.FrameOffset, x, values, anchor) { Description = description, Quantity = name };
    }
}
