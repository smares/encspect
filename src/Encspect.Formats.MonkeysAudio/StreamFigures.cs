using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.MonkeysAudio;

// The figures of a stream's block sets as they are read: bits, coded samples, the smallest and
// largest, and per set its offset and bitrate for the graphs. Time is counted in samples, so no
// rounding adds up.
internal sealed class StreamFigures(long sampleRate)
{
    // Each second's bitrate in kbps before it is rounded, in the order of "Bitrate Over Time"; set by Series.
    public double[]? SecondKbps { get; private set; }

    private const int BinWidth = 32;
    private const int LastBin = 1000;

    // The graph of bitrate over time keeps at most this many entries, whatever the sample rate and the length: when a stream outgrows it, neighboring
    // entries merge and each covers twice the time. A stated rate of 1 Hz would otherwise add an entry for every frame.
    internal const int MaxSeconds = 1 << 17;

    private readonly ChunkedList<Point> _points = new();
    // Only the seconds a unit starts in, in order: a block may declare far more samples than its bytes
    // hold, so the seconds it spans are not kept.
    private readonly List<(long Second, long Bits, long Samples)> _seconds = [];
    private long _span = 1;
    private readonly SortedDictionary<int, int> _bins = [];

    public int Count => _points.Count;

    public long Units { get; private set; }

    public long Bits { get; private set; }

    public long CodedSamples { get; private set; }

    public long SmallestBits { get; private set; } = long.MaxValue;

    public long LargestBits { get; private set; }

    public double MinimumBitrate { get; private set; } = double.MaxValue;

    public double MaximumBitrate { get; private set; }

    // In kbps, over the coded samples; null without them.
    public double? AverageBitrate => CodedSamples > 0 && sampleRate > 0 ? Bits * (double)sampleRate / CodedSamples / 1000 : null;

    // inSeries false leaves the unit out of the per-unit series: a set of thousands of blocks would
    // cost a point for each.
    public void Add(long offset, long bits, long samples, bool inSeries = true)
    {
        double bitrate = samples > 0 && sampleRate > 0 ? bits * (double)sampleRate / samples / 1000 : 0;
        if (inSeries)
        {
            _points.Add(new Point(offset, bitrate));
        }

        Units++;
        if (sampleRate > 0)
        {
            long second = CodedSamples / sampleRate / _span * _span;
            if (_seconds.Count > 0 && _seconds[^1].Second == second)
            {
                (long _, long b, long counted) = _seconds[^1];
                _seconds[^1] = (second, b + bits, counted + samples);
            }
            else
            {
                _seconds.Add((second, bits, samples));
                if (_seconds.Count > MaxSeconds)
                {
                    Merge();
                }
            }
        }

        int bin = (int)Math.Min(LastBin, Math.Floor(bitrate / BinWidth));
        _bins[bin] = _bins.GetValueOrDefault(bin) + 1;
        Bits += bits;
        CodedSamples += samples;
        SmallestBits = Math.Min(SmallestBits, bits);
        LargestBits = Math.Max(LargestBits, bits);
        MinimumBitrate = Math.Min(MinimumBitrate, bitrate);
        MaximumBitrate = Math.Max(MaximumBitrate, bitrate);
    }

    private void Merge()
    {
        while (_seconds.Count > MaxSeconds)
        {
            _span *= 2;
            int kept = 0;
            for (int i = 0; i < _seconds.Count; i++)
            {
                (long second, long bits, long samples) = _seconds[i];
                second = second / _span * _span;
                if (kept > 0 && _seconds[kept - 1].Second == second)
                {
                    (long _, long b, long counted) = _seconds[kept - 1];
                    _seconds[kept - 1] = (second, b + bits, counted + samples);
                }
                else
                {
                    _seconds[kept++] = (second, bits, samples);
                }
            }

            _seconds.RemoveRange(kept, _seconds.Count - kept);
        }
    }

    // Per unit, its bitrate at its offset; per second of audio that a unit starts in, the bits of the
    // units that start in it over their duration, rounded half to even.
    public List<Series> Series(Node? anchor, CancellationToken cancellation)
    {
        if (Units == 0)
        {
            return [];
        }

        var series = new List<Series>();
        var offsets = new double[Count];
        var bitrates = new double[Count];
        for (int i = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            offsets[i] = _points[i].Offset;
            bitrates[i] = _points[i].Bitrate;
        }

        if (Count > 0)
        {
            series.Add(new("Bitrate", "kbps", SeriesAxis.FrameOffset, offsets, bitrates) { Description = Explain.BitrateSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" });
        }

        if (_seconds.Count > 0)
        {
            var starts = new double[_seconds.Count];
            var values = new double[_seconds.Count];
            var exact = new double[_seconds.Count];
            for (int i = 0; i < _seconds.Count; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                (long second, long bits, long samples) = _seconds[i];
                starts[i] = second;
                values[i] = samples > 0 ? Math.Round(bits * (double)sampleRate / samples / 1000, MidpointRounding.ToEven) : 0;
                exact[i] = samples > 0 ? bits * (double)sampleRate / samples / 1000 : 0;
            }

            SecondKbps = exact;
            series.Add(new("Bitrate Over Time", "kbps", SeriesAxis.Seconds, starts, values, anchor) { Description = Explain.BitrateOverTimeSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" });
        }

        return series;
    }

    // The bitrate figures, the size range and the distribution; cover makes a node over the stream's
    // bytes, with its description.
    public void AddTo(Node statistics, Func<string, NodeValue?, string, Node> cover, string unitName, string unitPlural, bool inBytes, out Node bitrate)
    {
        bitrate = statistics.Add(cover("Average Bitrate", AverageBitrate is { } average ? NodeValue.Decimal(average, 1, "kbps") : "none", Explain.AverageBitrate));
        if (Units == 0)
        {
            return;
        }

        statistics.Add(cover("Bitrate Mode", Units == 1 ? "unknown" : MaximumBitrate > MinimumBitrate ? "variable" : "constant", Explain.BitrateMode));
        statistics.Add(cover($"Smallest {unitName}", inBytes ? NodeValue.Integer(SmallestBits / 8, "bytes") : NodeValue.Integer(SmallestBits, "bits"), Explain.Smallest));
        statistics.Add(cover($"Largest {unitName}", inBytes ? NodeValue.Integer(LargestBits / 8, "bytes") : NodeValue.Integer(LargestBits, "bits"), Explain.Largest));
        statistics.Add(cover("Minimum Bitrate", NodeValue.Decimal(MinimumBitrate, 1, "kbps"), Explain.MinimumBitrate));
        statistics.Add(cover("Maximum Bitrate", NodeValue.Decimal(MaximumBitrate, 1, "kbps"), Explain.MaximumBitrate));
        Node distribution = statistics.Add(cover("Bitrate Distribution", null, Explain.Distribution));
        foreach ((int bin, int count) in _bins)
        {
            string range = bin == LastBin ? $"{Counts.Number(bin * BinWidth)} kbps and more" : $"{Counts.Number(bin * BinWidth)} to {Counts.Number((bin * BinWidth) + BinWidth - 1)} kbps";
            distribution.Add(cover(range, $"{Counted(count, unitName, unitPlural)} ({Share(count, Units)})", Explain.DistributionBin));
        }
    }

    public static string Counted(long count, string unitName, string unitPlural) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? unitName.ToLowerInvariant() : unitPlural);

    // A share in percent with one decimal, rounded half to even.
    public static string Share(long count, long total) =>
        total > 0 ? (Math.Round(count * 1000.0 / total, MidpointRounding.ToEven) / 10).ToString("F1", CultureInfo.InvariantCulture) + "%" : "0.0%";

    private readonly record struct Point(long Offset, double Bitrate);
}
