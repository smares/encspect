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

    public ProFigures(ProParameters parameters) => _p = parameters;

    // One valid frame: its largest quantization step (long.MinValue where no subframe coded a channel) and its coefficient counts.
    public void Add(int frame, long step, long nonZero, long escapes)
    {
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

    public void AddTo(List<Series> series, IReadOnlyList<double> frameOffsets, Node statistics, CancellationToken cancellation)
    {
        Node? step = statistics.Children.FirstOrDefault(c => c.Name == "Largest Quantization Step");
        if (_steps.Count > 0)
        {
            series.Add(Own("Quantization Step", "dB", _steps, 1, ProExplain.QuantizationStepSeries, step, frameOffsets, cancellation));
            var x = new double[_seconds.Count];
            var values = new double[_seconds.Count];
            for (int i = 0; i < x.Length; i++)
            {
                x[i] = _seconds[i].Second;
                values[i] = _seconds[i].Value;
            }

            series.Add(new Series("Quantization Step Over Time", "dB", SeriesAxis.Seconds, x, values, step) { Description = ProExplain.QuantizationStepOverTimeSeries, Quantity = "Quantization Step" });
        }

        if (_escapes.Count > 0 && statistics.Children.FirstOrDefault(c => c.Name == "Escape-Coded Coefficients") is { } escapeNode)
        {
            series.Add(Own("Escape-Coded Coefficients", "%", _escapes, 10, ProExplain.EscapesSeries, escapeNode, frameOffsets, cancellation));
        }

        _steps = new();
        _seconds = new();
        _escapes = new();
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
