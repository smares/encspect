using Encspect.Core;

namespace Encspect.Formats.Aac;

// The figures of a stream's frames or access units as they are read: bytes, samples, the smallest
// and largest, and per unit its offset and bitrate for the graphs. Every unit lasts samples /
// sampleRate seconds, AAC's fixed frame length; time is counted in samples, so no rounding adds up.
internal sealed class StreamFigures(int sampleRate)
{
    private readonly ChunkedList<Point> _points = new();
    private readonly List<(long Bits, long Samples)> _seconds = [];

    // The first unit that starts in each of the intervals of _seconds (the point index, nondecreasing).
    private readonly List<int> _firstUnits = [];

    // The graph of bitrate over time keeps at most this many entries, whatever the sample rate and the
    // length: when a stream outgrows it, neighboring entries merge and each covers twice the time. A
    // stated rate of 1 Hz would otherwise add a thousand entries for every access unit.
    public const int MaxSeconds = 1 << 17;

    private long _spanSeconds = 1;

    public int SampleRate => sampleRate;

    // The units counted without a record of their own (AddRun).
    public long Unrecorded { get; private set; }

    public long Count => _points.Count + Unrecorded;

    public long Bytes { get; private set; }

    public long Samples { get; private set; }

    // Of Samples, those of the units that were cut or that the reading could not take to their end.
    public long Lost { get; private set; }

    public void AddLost(long samples) => Lost += samples;

    // The samples a decoder drops from the end, as the container states them; no more than the samples counted.
    public long Trimmed { get; private set; }

    public void TrimEnd(long samples)
    {
        Trimmed = Math.Clamp(samples, 0, Samples);
        Samples -= Trimmed;
    }

    // The frames whose ADTS CRC was checked against the one computed, and those that differ (not verified or unchecked frames are in neither).
    public long VerifiedChecksums { get; private set; }

    public long FailedChecksums { get; private set; }

    public void AddChecksum(bool isVerified)
    {
        if (isVerified)
        {
            VerifiedChecksums++;
        }
        else
        {
            FailedChecksums++;
        }
    }

    // A unit that counts its declared samples only: a packet the container cut is in no unit count, size or bitrate.
    public void AddSamples(long samples) => Samples += samples;

    // A unit that counts its declared samples but whose bytes are not a unit's to count (an ADIF block that breaks, whose extent is unknown).
    public void AddUnreadable(long samples)
    {
        Samples += samples;
        Lost += samples;
    }

    // adts_buffer_fullness of each unit that was added, by unit: the value, NoFullness for a unit without one, or Variable for 0x7FF (variable bitrate
    // signaling, which is no fill). Empty for a stream without ADTS headers.
    private readonly ChunkedList<int> _fullness = new();
    public const int NoFullness = -1;
    public const int Variable = -2;
    private long _fullnessSum;
    private long _fullnessCount;
    private int _fullnessMaximum;
    private int _fullnessMinimum = int.MaxValue;
    private Node? _fullnessNode;

    public long VariableSignaling { get; private set; }

    // The buffer fullness of the unit Add counted last (Add first).
    public void SetFullness(int value)
    {
        int unit = _points.Count - 1;
        while (_fullness.Count < unit)
        {
            _fullness.Add(NoFullness);
        }

        _fullness.Add(value);
        if (value == Variable)
        {
            VariableSignaling++;
        }
        else if (value >= 0)
        {
            _fullnessSum += value;
            _fullnessCount++;
            _fullnessMaximum = Math.Max(_fullnessMaximum, value);
            _fullnessMinimum = Math.Min(_fullnessMinimum, value);
        }
    }

    public int Smallest { get; private set; } = int.MaxValue;

    public int Largest { get; private set; }

    private readonly BitrateDistribution _distribution = new();

    // The bitrate mode the stream states (true for variable), or null when it states none.
    public bool? StatedVariable { get; set; }

    // What "Bitrate Mode" rests on, where it is not the statement or the units' own bitrates; null for those.
    public string? ModeBasis { get; set; }

    // The decision "Bitrate Mode" shows, which the stream's IsVbr follows.
    public bool IsVariable => _distribution.IsVariable(Mode);

    // The mode that is stated: by the container, else by ADTS buffer fullness. Frames that all signal a variable bitrate win over a container that states a constant one.
    private bool? Mode => StatedVariable == false && VariableSignaling > 0 && _fullnessCount == 0 ? true : StatedVariable ?? (VariableSignaling > 0 ? true : _fullnessCount > 0 ? false : null);

    public double MinimumBitrate { get; private set; } = double.MaxValue;

    public double MaximumBitrate { get; private set; }

    public double Duration => sampleRate > 0 ? Samples / (double)sampleRate : 0;

    // In kbps; null without a duration.
    public double? AverageBitrate => Samples > 0 && sampleRate > 0 ? Bytes * 8.0 * sampleRate / Samples / 1000 : null;

    public void Add(long offset, int length, int samples)
    {
        double bitrate = samples > 0 && sampleRate > 0 ? length * 8.0 * sampleRate / samples / 1000 : 0;
        _points.Add(new Point(offset, bitrate));
        if (sampleRate > 0)
        {
            long second = Samples / (sampleRate * _spanSeconds);
            while (second >= MaxSeconds)
            {
                Merge();
                second = Samples / (sampleRate * _spanSeconds);
            }

            while (_seconds.Count <= second)
            {
                _seconds.Add(default);
                _firstUnits.Add(_points.Count - 1);
            }

            (long bits, long counted) = _seconds[(int)second];
            _seconds[(int)second] = (bits + (length * 8L), counted + samples);
        }

        Bytes += length;
        Samples += samples;
        Smallest = Math.Min(Smallest, length);
        Largest = Math.Max(Largest, length);
        MinimumBitrate = Math.Min(MinimumBitrate, bitrate);
        MaximumBitrate = Math.Max(MaximumBitrate, bitrate);
        _distribution.Add(bitrate);
    }

    private void Merge()
    {
        for (int i = 0; i * 2 < _seconds.Count; i++)
        {
            (long bits, long samples) = _seconds[i * 2];
            if (i * 2 + 1 < _seconds.Count)
            {
                bits += _seconds[i * 2 + 1].Bits;
                samples += _seconds[i * 2 + 1].Samples;
            }

            _seconds[i] = (bits, samples);
            _firstUnits[i] = _firstUnits[i * 2];
        }

        _seconds.RemoveRange((_seconds.Count + 1) / 2, _seconds.Count - ((_seconds.Count + 1) / 2));
        _firstUnits.RemoveRange((_firstUnits.Count + 1) / 2, _firstUnits.Count - ((_firstUnits.Count + 1) / 2));
        _spanSeconds *= 2;
    }

    private double[] Starts() => Enumerable.Range(0, _seconds.Count).Select(s => (double)s * _spanSeconds).ToArray();

    // The intervals "Bitrate Over Time" is counted over, with the first unit that starts in each, for the category series; null
    // without them (a stream stated at a sample rate of 0).
    public TimeIndex? Time => _seconds.Count == 0 ? null : new TimeIndex(Starts(), _firstUnits.ToArray());

    // Units of a stream's end that are only counted: past the limit on records, the bytes, samples and bitrate extremes of a run of count
    // units join the figures, but the graphs do not cover them. Call it after the last Add.
    public void AddRun(long count, long bytes, long samples, int smallest, int largest, double minimumBitrate, double maximumBitrate)
    {
        Unrecorded += count;
        Bytes += bytes;
        Samples += samples;
        Smallest = Math.Min(Smallest, smallest);
        Largest = Math.Max(Largest, largest);
        MinimumBitrate = Math.Min(MinimumBitrate, minimumBitrate);
        MaximumBitrate = Math.Max(MaximumBitrate, maximumBitrate);
    }

    // Per unit, its bitrate at its offset; per second of audio, the bits of the units that start in
    // it over their duration, rounded half to even. Only these arrays grow with the number of units.
    public List<Series> Series(Node? anchor, CancellationToken cancellation)
    {
        int recorded = _points.Count;
        if (recorded == 0)
        {
            return [];
        }

        var offsets = new double[recorded];
        var bitrates = new double[recorded];
        for (int i = 0; i < recorded; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            offsets[i] = _points[i].Offset;
            bitrates[i] = _points[i].Bitrate;
        }

        var series = new List<Series> { new("Bitrate", "kbps", SeriesAxis.FrameOffset, offsets, bitrates) { Description = Explain.BitrateSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" } };
        if (_seconds.Count > 0)
        {
            double[] starts = Starts();
            double[] values = _seconds.Select(s => s.Samples > 0 ? Math.Round(s.Bits * (double)sampleRate / s.Samples / 1000, MidpointRounding.ToEven) : 0).ToArray();
            series.Add(new("Bitrate Over Time", "kbps", SeriesAxis.Seconds, starts, values, anchor)
            {
                Description = Explain.BitrateOverTimeSeries,
                Concept = GraphConcept.BitDistribution,
                Quantity = "Bitrate",
            });
        }

        if (_fullnessCount > 0 && _fullnessNode is not null)
        {
            var x = new double[_fullnessCount];
            var y = new double[_fullnessCount];
            for (int i = 0, n = 0; i < _fullness.Count; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                if (_fullness[i] >= 0)
                {
                    x[n] = offsets[i];
                    y[n++] = _fullness[i];
                }
            }

            series.Add(new("Buffer Fullness", "words per channel", SeriesAxis.FrameOffset, x, y)
            {
                Description = Explain.BufferFullnessSeries,
                Concept = GraphConcept.BitDistribution,
                Quantity = "Buffer Fullness",
            });
            if (_seconds.Count > 0)
            {
                int intervals = _seconds.Count;
                var starts = new double[intervals];
                var means = new double[intervals];
                int valued = 0;
                for (int interval = 0; interval < intervals; interval++)
                {
                    int from = _firstUnits[interval];
                    int to = interval + 1 < intervals ? _firstUnits[interval + 1] : _fullness.Count;
                    long sum = 0;
                    int count = 0;
                    for (int unit = from; unit < to && unit < _fullness.Count; unit++)
                    {
                        if (_fullness[unit] >= 0)
                        {
                            sum += _fullness[unit];
                            count++;
                        }
                    }

                    if (count > 0)
                    {
                        starts[valued] = interval * (double)_spanSeconds;
                        means[valued++] = Math.Round((double)sum / count, MidpointRounding.ToEven);
                    }
                }

                if (valued > 0)
                {
                    Array.Resize(ref starts, valued);
                    Array.Resize(ref means, valued);
                    series.Add(new("Buffer Fullness Over Time", "words per channel", SeriesAxis.Seconds, starts, means, _fullnessNode)
                    {
                        Description = Explain.BufferFullnessOverTimeSeries,
                        Concept = GraphConcept.BitDistribution,
                        Quantity = "Buffer Fullness",
                    });
                }
            }
        }

        return series;
    }

    // The statistics node: counts, duration and bitrates, with the extra figures a caller adds.
    // cover makes a node over the stream's bytes, with its description.
    public Node Statistics(Func<string, NodeValue?, NodeKind, string, Node> cover, string unitName, string unitPlural, out Node bitrate)
    {
        Node statistics = cover("Statistics", null, NodeKind.Statistics, Explain.Statistics);
        statistics.Add(cover(unitPlural, NodeValue.Integer(Count, unitPlural.ToLowerInvariant(), unitName.ToLowerInvariant()), NodeKind.Detail, Explain.StatUnits));
        statistics.Add(cover("Samples", NodeValue.Integer(Samples, "samples", "sample"), NodeKind.Detail, Explain.StatSamples));
        if (Lost > 0)
        {
            Node node = cover("Lost Samples", NodeValue.Integer(Lost, "samples", "sample"), NodeKind.Detail, StreamInfo.LostSamplesDescription);
            statistics.Add(new Node(node.Name, node.Offset, node.Length, node.Value) { Kind = node.Kind, Ranges = node.Ranges, Description = node.Description, Topic = Topics.SamplesAndLostSamples });
        }
        if (Trimmed > 0)
        {
            statistics.Add(cover("End Trimming", NodeValue.Integer(Trimmed, "samples", "sample"), NodeKind.Detail, Explain.StatEndTrimming));
        }

        statistics.Add(cover("Duration", NodeValue.Decimal(Duration, 3, "s"), NodeKind.Detail, Explain.StatDuration));
        bitrate = statistics.Add(cover("Average Bitrate", AverageBitrate is { } average ? NodeValue.Decimal(average, 1, "kbps") : "none", NodeKind.Detail, Explain.AverageBitrate));
        if (Count > 0)
        {
            statistics.Add(cover($"Smallest {unitName}", NodeValue.Integer(Smallest, "bytes"), NodeKind.Detail, Explain.Smallest));
            statistics.Add(cover($"Largest {unitName}", NodeValue.Integer(Largest, "bytes"), NodeKind.Detail, Explain.Largest));
            statistics.Add(cover("Minimum Bitrate", NodeValue.Decimal(MinimumBitrate, 1, "kbps"), NodeKind.Detail, Explain.MinimumBitrate));
            statistics.Add(cover("Maximum Bitrate", NodeValue.Decimal(MaximumBitrate, 1, "kbps"), NodeKind.Detail, Explain.MaximumBitrate));
            StatedVariable = Mode;
            _distribution.AddTo(statistics, (name, value, description) => cover(name, value, NodeKind.Detail, description), unitName, unitPlural, StatedVariable, ModeBasis);
        }

        if (_fullnessCount > 0)
        {
            statistics.Add(cover("Minimum Buffer Fullness", NodeValue.Integer(_fullnessMinimum, "words per channel", "word per channel"), NodeKind.Detail, Explain.StatMinimumFullness));
            _fullnessNode = statistics.Add(cover("Maximum Buffer Fullness", NodeValue.Integer(_fullnessMaximum, "words per channel", "word per channel"), NodeKind.Detail, Explain.StatMaximumFullness));
            statistics.Add(cover("Average Buffer Fullness", NodeValue.Decimal(Math.Round((double)_fullnessSum / _fullnessCount, 1, MidpointRounding.ToEven), 1, "words per channel"), NodeKind.Detail, Explain.StatAverageFullness));
        }

        if (VariableSignaling > 0)
        {
            statistics.Add(cover("Frames Signaling Variable Bitrate", NodeValue.Integer(VariableSignaling, "frames", "frame"), NodeKind.Detail, Explain.StatVariableSignaling));
        }

        if (VerifiedChecksums + FailedChecksums > 0)
        {
            statistics.Add(cover($"Verified {unitName} Checksums", NodeValue.Integer(VerifiedChecksums, unitPlural.ToLowerInvariant(), unitName.ToLowerInvariant()), NodeKind.Detail, Explain.StatChecksums));
            if (FailedChecksums > 0)
            {
                statistics.Add(cover($"Failed {unitName} Checksums", NodeValue.Integer(FailedChecksums, unitPlural.ToLowerInvariant(), unitName.ToLowerInvariant()), NodeKind.Detail, Explain.StatChecksumsFailed));
            }
        }

        return statistics;
    }

    private readonly record struct Point(long Offset, double Bitrate);
}
