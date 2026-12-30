using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Musepack;

// The figures of a stream's frames (SV7) or audio packets (SV8) as they are read: bits, coded
// samples, the smallest and largest, and per unit its offset and bitrate for the graphs. Time is
// counted in samples, so no rounding adds up.
internal sealed class StreamFigures(int sampleRate)
{
    private const int BinWidth = 32;

    private readonly ChunkedList<Point> _points = new();
    // Only the seconds a unit starts in, in order: a unit may declare far more samples than its bytes
    // hold (an SV8 audio packet of 4^7 frames in 3 bytes), so the seconds it spans are not kept.
    private readonly ChunkedList<(long Second, long Bits, long Samples)> _seconds = new();
    private readonly SortedDictionary<int, int> _bins = [];

    // The coded bandwidth of the units that have one: where each starts, its subbands, and per second of audio the highest of the units that start in it.
    private readonly ChunkedList<(double Offset, byte Bands)> _bandwidth = new();
    private readonly ChunkedList<(long Second, byte Bands)> _bandwidthSeconds = new();
    private readonly SortedDictionary<byte, int> _bandwidthCounts = [];

    // The subband channels coded with noise substitution in each of those units (the sum over the frames of an SV8 packet), in the same order.
    private readonly ChunkedList<ushort> _noise = new();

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

    // inSeries false leaves the unit out of the per-unit series: a frame without data (a damaged
    // length of 0) would cost a point per 20 bits of input.
    // bands: the subbands from the lowest that the unit codes (the highest of its frames), or -1 where it has none (a unit that is cut or damaged).
    public void Add(long offset, long bits, long samples, bool inSeries = true, int bands = -1, int noise = 0)
    {
        if (bands >= 0)
        {
            AddBandwidth(offset, (byte)bands, sampleRate > 0 ? CodedSamples / sampleRate : 0);
            _noise.Add((ushort)Math.Min(noise, ushort.MaxValue));
        }

        double bitrate = samples > 0 && sampleRate > 0 ? bits * (double)sampleRate / samples / 1000 : 0;
        if (inSeries)
        {
            _points.Add(new Point(offset, bitrate));
        }

        Units++;
        if (sampleRate > 0)
        {
            long second = CodedSamples / sampleRate;
            if (_seconds.Count > 0 && _seconds[_seconds.Count - 1].Second == second)
            {
                (long _, long b, long counted) = _seconds[_seconds.Count - 1];
                _seconds.SetLast((second, b + bits, counted + samples));
            }
            else
            {
                _seconds.Add((second, bits, samples));
            }
        }

        int bin = (int)Math.Min(int.MaxValue / 2, Math.Floor(bitrate / BinWidth));
        _bins[bin] = _bins.GetValueOrDefault(bin) + 1;
        Bits += bits;
        CodedSamples += samples;
        SmallestBits = Math.Min(SmallestBits, bits);
        LargestBits = Math.Max(LargestBits, bits);
        MinimumBitrate = Math.Min(MinimumBitrate, bitrate);
        MaximumBitrate = Math.Max(MaximumBitrate, bitrate);
    }

    private void AddBandwidth(long offset, byte bands, long second)
    {
        _bandwidth.Add((offset, bands));
        _bandwidthCounts[bands] = _bandwidthCounts.GetValueOrDefault(bands) + 1;
        if (sampleRate > 0)
        {
            if (_bandwidthSeconds.Count > 0 && _bandwidthSeconds[_bandwidthSeconds.Count - 1].Second == second)
            {
                (long _, byte highest) = _bandwidthSeconds[_bandwidthSeconds.Count - 1];
                _bandwidthSeconds.SetLast((second, Math.Max(highest, bands)));
            }
            else
            {
                _bandwidthSeconds.Add((second, bands));
            }
        }
    }

    // The upper edge of the highest subband the unit codes in whole hertz: the subbands are 1/64 of the sample rate wide, rounded half up.
    public long Bandwidth(int bands) => ((bands * (long)sampleRate) + 32) / 64;

    // The node of the coded bandwidth figures, once AddTo has made it.
    public Node? BandwidthNode { get; private set; }

    // The statistics node of the noise-substituted subband channels, which the series of the units is anchored to; set by the parser.
    public Node? NoiseNode { get; set; }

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
            for (int i = 0; i < _seconds.Count; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                (long second, long bits, long samples) = _seconds[i];
                starts[i] = second;
                values[i] = samples > 0 ? Math.Round(bits * (double)sampleRate / samples / 1000, MidpointRounding.ToEven) : 0;
            }

            series.Add(new("Bitrate Over Time", "kbps", SeriesAxis.Seconds, starts, values, anchor) { Description = Explain.BitrateOverTimeSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" });
        }

        double[]? unitX = null;
        if (_bandwidth.Count > 0 && (BandwidthNode is not null || NoiseNode is not null))
        {
            unitX = new double[_bandwidth.Count];
            for (int i = 0; i < unitX.Length; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                unitX[i] = _bandwidth[i].Offset;
            }
        }

        if (unitX is not null && NoiseNode is not null)
        {
            var noise = new double[_noise.Count];
            for (int i = 0; i < noise.Length; i++)
            {
                noise[i] = _noise[i];
            }

            series.Add(new Series("Noise-Substituted Channels", "channels", SeriesAxis.FrameOffset, unitX, noise, NoiseNode) { Description = Explain.NoiseSeries, Quantity = "Noise-Substituted Channels" });
        }

        if (unitX is not null && BandwidthNode is not null)
        {
            var x = unitX;
            var hertz = new double[_bandwidth.Count];
            for (int i = 0; i < x.Length; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                hertz[i] = Bandwidth(_bandwidth[i].Bands);
            }

            series.Add(new Series("Coded Bandwidth", "Hz", SeriesAxis.FrameOffset, x, hertz)
            {
                Description = Explain.CodedBandwidthSeries,
                Concept = GraphConcept.CodedBandwidth,
                Quantity = "Coded Bandwidth",
            });
            if (_bandwidthSeconds.Count > 0)
            {
                var secondX = new double[_bandwidthSeconds.Count];
                var secondValues = new double[_bandwidthSeconds.Count];
                for (int i = 0; i < secondX.Length; i++)
                {
                    secondX[i] = _bandwidthSeconds[i].Second;
                    secondValues[i] = Bandwidth(_bandwidthSeconds[i].Bands);
                }

                series.Add(new Series("Coded Bandwidth Over Time", "Hz", SeriesAxis.Seconds, secondX, secondValues, BandwidthNode)
                {
                    Description = Explain.CodedBandwidthOverTimeSeries,
                    Concept = GraphConcept.CodedBandwidth,
                    Quantity = "Coded Bandwidth",
                });
            }
        }

        return series;
    }

    // The bitrate figures, the size range and the distribution; cover makes a node over the stream's
    // bytes, with its description. sizes in bits (SV7 frames) or bytes (SV8 packets).
    public void AddTo(Node statistics, Func<string, NodeValue?, string, Node> cover, string unitName, string unitPlural, bool inBytes, out Node bitrate)
    {
        bitrate = statistics.Add(cover("Average Bitrate", AverageBitrate is { } average ? NodeValue.Decimal(average, 1, "kbps") : "none", Explain.AverageBitrate));
        if (Units == 0)
        {
            return;
        }

        statistics.Add(cover("Bitrate Mode", "variable", Explain.BitrateMode));
        statistics.Add(cover($"Smallest {unitName}", inBytes ? NodeValue.Integer(SmallestBits / 8, "bytes") : NodeValue.Integer(SmallestBits, "bits"), Explain.Smallest));
        statistics.Add(cover($"Largest {unitName}", inBytes ? NodeValue.Integer(LargestBits / 8, "bytes") : NodeValue.Integer(LargestBits, "bits"), Explain.Largest));
        statistics.Add(cover("Minimum Bitrate", NodeValue.Decimal(MinimumBitrate, 1, "kbps"), Explain.MinimumBitrate));
        statistics.Add(cover("Maximum Bitrate", NodeValue.Decimal(MaximumBitrate, 1, "kbps"), Explain.MaximumBitrate));
        Node distribution = statistics.Add(cover("Bitrate Distribution", null, Explain.Distribution));
        foreach ((int bin, int count) in _bins)
        {
            distribution.Add(cover($"{Counts.Number(bin * BinWidth)} to {Counts.Number((bin * BinWidth) + BinWidth - 1)} kbps", $"{Counted(count, unitName, unitPlural)} ({Share(count, Units)})", Explain.DistributionBin));
        }

        if (_bandwidthCounts.Count > 0)
        {
            Node bandwidth = statistics.Add(new Node("Coded Bandwidth", statistics.Offset, statistics.Length) { Description = Explain.CodedBandwidth, Topic = Topics.CodedBandwidth });
            bandwidth.Add(cover("Lowest", NodeValue.Integer(Bandwidth(_bandwidthCounts.Keys.First()), "Hz"), Explain.BandwidthLowest));
            bandwidth.Add(cover("Most Common", NodeValue.Integer(Bandwidth(_bandwidthCounts.MaxBy(b => b.Value).Key), "Hz"), Explain.BandwidthMostCommon));
            bandwidth.Add(cover("Highest", NodeValue.Integer(Bandwidth(_bandwidthCounts.Keys.Last()), "Hz"), Explain.BandwidthHighest));
            BandwidthNode = bandwidth;
        }
    }

    public static string Counted(long count, string unitName, string unitPlural) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? unitName.ToLowerInvariant() : unitPlural);

    // A share in percent with one decimal, rounded half to even.
    public static string Share(long count, long total) =>
        total > 0 ? (Math.Round(count * 1000.0 / total, MidpointRounding.ToEven) / 10).ToString("F1", CultureInfo.InvariantCulture) + "%" : "0.0%";

    private readonly record struct Point(long Offset, double Bitrate);
}
