using Encspect.Core;

namespace Encspect.Formats.Dts;

// The figures of a stream's frames as they are read: bytes, samples, the smallest and largest, and
// per frame its offset and bitrate for the graphs. Time is counted in samples, so no rounding adds
// up. A frame's point is its offset, its length and its samples, 16 bytes; its bitrate follows from them.
internal sealed class StreamFigures(int sampleRate)
{
    private readonly ChunkedList<Point> _points = new();
    private readonly List<(long Bits, long Samples)> _seconds = [];
    private readonly List<int> _firstUnits = [];
    private CategorySeriesBuilder? _stereo;
    private CategorySeriesBuilder? _switching;

    // The coded bandwidth of the units whose subframes were read: where each starts, its subbands, and per second of audio the highest of the units that start in it.
    private readonly ChunkedList<(double Offset, byte Bands)> _bandwidth = new();
    private readonly ChunkedList<(long Second, byte Bands)> _bandwidthSeconds = new();
    private readonly SortedDictionary<byte, int> _bandwidthCounts = [];

    // The lowest dynamic range gain of each unit that states one (of the core and of the assets): where it starts and the gain in quarter dB.
    private readonly ChunkedList<(double Offset, short Quarters)> _range = new();

    // X96's noise per frame that was read: where it starts and the share of its subbands that carry something which are noise, in percent.
    private readonly ChunkedList<(double Offset, double Share)> _noise = new();

    // The bytes of the components of each unit that has a core, and which of the extensions some unit holds.
    private readonly ChunkedList<(double Offset, ComponentSizes Sizes)> _sizes = new();
    private bool _hasExtensions;

    public void AddSizes(long offset, ComponentSizes sizes)
    {
        _sizes.Add((offset, sizes));
        _hasExtensions |= sizes.Xch + sizes.X96 + sizes.Xbr + sizes.Xxch > 0;
    }

    // The subbands of X96 that carry something, and those of them that are noise, over all frames read.
    public long ActiveSubbands { get; private set; }

    public long NoiseSubbands { get; private set; }

    // The node of the noise figure, once Statistics has made it.
    public Node? NoiseNode { get; set; }

    // The node of the dynamic range coefficient tally, which the "DRC Gain" series follows.
    public Node? RangeNode { get; set; }

    // The units of each stereo coding (StereoCodings), and the units that have none.
    public int[] StereoCounts { get; } = new int[StereoCodings.Length];

    public int StereoUnits => StereoCounts.Sum();

    public static readonly Category[] StereoCodings =
    [
        new("Left/right stereo", Explain.StereoLeftRight) { Topic = Topics.MidSideStereo },
        new("Mid/side stereo", Explain.StereoMidSide) { Topic = Topics.MidSideStereo },
        new("Intensity stereo", Explain.StereoIntensity) { Topic = Topics.IntensityStereo },
        new("Mid/side and intensity stereo", Explain.StereoMidSideIntensity) { Topic = Topics.IntensityStereo },
    ];

    // The stereo coding of the unit Add is about to count (a code of StereoCodings, or null for none); call it only for a unit that gets a point.
    public void AddStereo(int? code)
    {
        _stereo ??= new CategorySeriesBuilder("Stereo Coding", StereoCodings, "frame", 1, concept: GraphConcept.StereoCoding);
        while (_stereo.Count < _points.Count)
        {
            _stereo.Add(CategorySeries.None);
        }

        if (code is { } value)
        {
            StereoCounts[value]++;
            _stereo.Add((byte)value);
        }
        else
        {
            _stereo.Add(CategorySeries.None);
        }
    }

    public static readonly Category[] BlockSwitchingCategories =
    [
        new("With block switching", Explain.CategoryBlockSwitched) { Topic = Topics.TransientMode },
        new("Without block switching", Explain.CategoryBlockLong) { Topic = Topics.TransientMode },
    ];

    // Subframes read to their end, and those of them with a transient.
    public long SubframesRead { get; private set; }

    public long SubframesSwitched { get; private set; }

    private static readonly string[] ComponentNames = ["Core Data Size", "XCh Data Size", "X96 Data Size", "XBR Data Size", "XXCH Data Size"];

    // The node of the coded bandwidth figures and of the block switching tally, once Statistics has made them.
    public Node? BandwidthNode { get; private set; }

    public Node? SwitchingNode { get; set; }

    // The lowest dynamic range gain the unit at offset states, in quarter dB; SubframeWalk.NoRange adds nothing.
    public void AddGain(long offset, int quarters)
    {
        if (quarters != SubframeWalk.NoRange)
        {
            _range.Add((offset, (short)quarters));
        }
    }

    // What the walk over the subframes of the unit Add is about to count found (null for a unit without a walk, or one that did not read to its end); call it only for a unit
    // that gets a point, before Add.
    public void AddCoding(long offset, SubframeWalk? walk)
    {
        while (_switching is not null && _switching.Count < _points.Count)
        {
            _switching.Add(ReadOnlySpan<byte>.Empty);
        }

        bool isRead = walk is { IsComplete: true, Subframes: > 0 };
        if (isRead)
        {
            if (walk!.Subbands > 0 && sampleRate > 0)
            {
                byte bands = (byte)walk.Subbands;
                _bandwidth.Add((offset, bands));
                _bandwidthCounts[bands] = _bandwidthCounts.GetValueOrDefault(bands) + 1;
                long second = _samples / sampleRate;
                if (_bandwidthSeconds.Count > 0 && _bandwidthSeconds[^1].Second == second)
                {
                    if (_bandwidthSeconds[^1].Bands < bands)
                    {
                        _bandwidthSeconds.RemoveLast();
                        _bandwidthSeconds.Add((second, bands));
                    }
                }
                else
                {
                    _bandwidthSeconds.Add((second, bands));
                }
            }

            _switching ??= new CategorySeriesBuilder("Subframes with Block Switching", BlockSwitchingCategories, "subframe", 0, concept: GraphConcept.BlockSwitching);
            while (_switching.Count < _points.Count)
            {
                _switching.Add(ReadOnlySpan<byte>.Empty);
            }

            if (walk.ActiveSubbands > 0)
            {
                ActiveSubbands += walk.ActiveSubbands;
                NoiseSubbands += walk.NoiseSubbands;
                _noise.Add((offset, DecimalRounding.Round(walk.NoiseSubbands * 100.0 / walk.ActiveSubbands, 1)));
            }

            Span<byte> codes = stackalloc byte[walk.Subframes];
            for (int i = 0; i < codes.Length; i++)
            {
                bool isSwitched = (walk.TransientMask & (1 << i)) != 0;
                codes[i] = isSwitched ? (byte)0 : (byte)1;
                SubframesSwitched += isSwitched ? 1 : 0;
            }

            SubframesRead += codes.Length;
            _switching.Add(codes);
        }
        else if (_switching is not null)
        {
            _switching.Add(ReadOnlySpan<byte>.Empty);
        }
    }

    // The upper edge of the highest subband the unit codes in whole hertz: the subbands are 1/64 of the sample rate wide, rounded half up.
    public long Bandwidth(int bands) => ((bands * (long)sampleRate) + 32) / 64;

    // The coded bandwidth figures as the statistics' children: the lowest, the most common and the highest.
    public Node? AddBandwidthTo(Node statistics, Func<string, NodeValue?, NodeKind, string, string?, Node> cover)
    {
        if (_bandwidthCounts.Count == 0)
        {
            return null;
        }

        Node bandwidth = statistics.Add(cover("Coded Bandwidth", null, NodeKind.Detail, Explain.StatCodedBandwidth, Topics.CodedBandwidth));
        bandwidth.Add(cover("Lowest", NodeValue.Integer(Bandwidth(_bandwidthCounts.Keys.First()), "Hz"), NodeKind.Detail, Explain.BandwidthLowest, null));
        bandwidth.Add(cover("Most Common", NodeValue.Integer(Bandwidth(_bandwidthCounts.MaxBy(b => b.Value).Key), "Hz"), NodeKind.Detail, Explain.BandwidthMostCommon, null));
        bandwidth.Add(cover("Highest", NodeValue.Integer(Bandwidth(_bandwidthCounts.Keys.Last()), "Hz"), NodeKind.Detail, Explain.BandwidthHighest, null));
        BandwidthNode = bandwidth;
        return bandwidth;
    }

    // The units that have a point of their own, which every series counts.
    public int Points => _points.Count;

    // The seconds of audio and the first unit that starts in each, null without a duration.
    public TimeIndex? Time => _seconds.Count == 0 ? null : new TimeIndex(Enumerable.Range(0, _seconds.Count).Select(s => (double)s).ToArray(), _firstUnits.ToArray());

    public IReadOnlyList<CategorySeries> Categories(Series bitrate, Node? stereoAnchor)
    {
        TimeIndex? time = Time;
        var categories = new List<CategorySeries>();
        if (_stereo is not null && StereoUnits > 0 && stereoAnchor is not null)
        {
            while (_stereo.Count < _points.Count)
            {
                _stereo.Add(CategorySeries.None);
            }

            categories.Add(_stereo.Build(bitrate.X, bitrate, stereoAnchor, Explain.StereoCodingSeries, Topics.MidSideStereo, time));
        }

        if (_switching is not null && SwitchingNode is not null && SubframesRead > 0)
        {
            while (_switching.Count < _points.Count)
            {
                _switching.Add(ReadOnlySpan<byte>.Empty);
            }

            categories.Add(_switching.Build(bitrate.X, bitrate, SwitchingNode, Explain.BlockSwitchingSeries, Topics.TransientMode, time));
        }

        return categories;
    }

    public int SampleRate => sampleRate;

    // Units with no samples (an extension substream before any header with the duration) are counted and sized, but have no bitrate.
    private int _unmeasured;

    public int Count => _points.Count + _unmeasured;

    public long Bytes { get; private set; }

    private long _samples;
    private long _lost;

    // The samples of units that are cut: in Samples and the duration, in no unit count, size or bitrate.
    private long _cut;

    // The sampling frequency the stream delivers where it is higher than the one its frames are counted at (the core's), such as with
    // X96; Samples then counts at that frequency, and the duration and bitrates stay the same.
    public int DeliveredRate { get; set; }

    public long Samples => DeliveredRate > sampleRate && sampleRate > 0 ? (long)Math.Round((_samples + _cut) * (double)DeliveredRate / sampleRate) : _samples + _cut;

    // The declared samples of the units that are cut, counted like Samples.
    public long LostSamples => DeliveredRate > sampleRate && sampleRate > 0 ? (long)Math.Round(_lost * (double)DeliveredRate / sampleRate) : _lost;

    public int Smallest { get; private set; } = int.MaxValue;

    public int Largest { get; private set; }

    private readonly BitrateDistribution _distribution = new();

    // The bitrate mode the stream states (true for variable), or null when it states none.
    public bool? StatedVariable { get; set; }

    // The decision "Bitrate Mode" shows, which the stream's IsVbr follows (the stated mode is set by Statistics).
    public bool IsVariable => _distribution.IsVariable(StatedVariable);

    public double MinimumBitrate { get; private set; } = double.MaxValue;

    public double MaximumBitrate { get; private set; }

    public double Duration => sampleRate > 0 ? (_samples + _cut) / (double)sampleRate : 0;

    // In kbps; null without a duration.
    public double? AverageBitrate => _samples > 0 && sampleRate > 0 ? Bytes * 8.0 * sampleRate / _samples / 1000 : null;

    // The same units counted at another sampling frequency, for a stream whose first units did not know theirs (they hold no samples).
    public StreamFigures WithSampleRate(int rate)
    {
        var figures = new StreamFigures(rate)
        {
            _unmeasured = _unmeasured,
            _lost = _lost,
            _cut = _cut,
            Smallest = Smallest,
            Largest = Largest,
        };
        for (int i = 0; i < _points.Count; i++)
        {
            Point point = _points[i];
            figures.Add(point.Offset, point.Length, point.Samples, _core[i]);
        }

        for (int i = 0; i < _range.Count; i++)
        {
            figures._range.Add(_range[i]);
        }

        return figures;
    }

    public void AddLost(int samples) => _lost += samples;

    public void AddCut(int samples) => _cut += samples;

    // The core's bytes of each point, and their sum, where the stream's units are a core and a lossless extension; 2 bytes a point.
    private readonly ChunkedList<ushort> _core = new();

    public long CoreBytes { get; private set; }

    public void Add(long offset, int length, int samples, int coreBytes = 0)
    {
        if (samples == 0)
        {
            _unmeasured++;
            Smallest = Math.Min(Smallest, length);
            Largest = Math.Max(Largest, length);
            return;
        }

        double bitrate = Bitrate(length, samples);
        _points.Add(new Point(offset, length, samples));
        _core.Add((ushort)coreBytes);
        CoreBytes += coreBytes;
        if (sampleRate > 0)
        {
            // A unit is shorter than a second, so every second has one that starts in it.
            int second = (int)(_samples / sampleRate);
            while (_seconds.Count <= second)
            {
                _seconds.Add(default);
                _firstUnits.Add(_points.Count - 1);
            }

            (long bits, long counted) = _seconds[second];
            _seconds[second] = (bits + (length * 8L), counted + samples);
        }

        Bytes += length;
        _samples += samples;
        Smallest = Math.Min(Smallest, length);
        Largest = Math.Max(Largest, length);
        MinimumBitrate = Math.Min(MinimumBitrate, bitrate);
        MaximumBitrate = Math.Max(MaximumBitrate, bitrate);
        _distribution.Add(bitrate);
    }

    // The bitrate of each second of audio, before it is rounded to whole kbps for "Bitrate Over Time".
    public double[] SecondKbps => _seconds.Select(s => s.Samples > 0 ? s.Bits * (double)sampleRate / s.Samples / 1000 : 0).ToArray();

    // Per unit, its bitrate at its offset; per second of audio, the bits of the units that start in
    // it over their duration, rounded half to even. Only these arrays grow with the number of units.
    public List<Series> Series(Node? anchor, CancellationToken cancellation, Node? coreAnchor = null)
    {
        if (_points.Count == 0 && _range.Count == 0)
        {
            return [];
        }

        var offsets = new double[_points.Count];
        var bitrates = new double[_points.Count];
        for (int i = 0; i < _points.Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            Point point = _points[i];
            offsets[i] = point.Offset;
            bitrates[i] = Bitrate(point.Length, point.Samples);
        }

        var series = new List<Series>();
        if (_points.Count > 0)
        {
            series.Add(new("Bitrate", "kbps", SeriesAxis.FrameOffset, offsets, bitrates) { Description = Explain.BitrateSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" });
        }

        if (_seconds.Count > 0)
        {
            double[] starts = Enumerable.Range(0, _seconds.Count).Select(s => (double)s).ToArray();
            double[] values = SecondKbps.Select(v => Math.Round(v, MidpointRounding.ToEven)).ToArray();
            series.Add(new("Bitrate Over Time", "kbps", SeriesAxis.Seconds, starts, values, anchor) { Description = Explain.BitrateOverTimeSeries, Concept = GraphConcept.BitDistribution, Quantity = "Bitrate" });
        }

        if (coreAnchor is not null && _points.Count > 0)
        {
            series.AddRange(CoreSeries(series[0], coreAnchor, cancellation));
        }

        // Bytes by component, in a stream some unit of which has an extension: one series for the core and one for each extension the stream holds.
        if (_hasExtensions)
        {
            var x = new double[_sizes.Count];
            var values = new double[5][];
            for (int component = 0; component < values.Length; component++)
            {
                values[component] = new double[x.Length];
            }

            for (int i = 0; i < x.Length; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                (x[i], ComponentSizes sizes) = _sizes[i];
                (values[0][i], values[1][i], values[2][i], values[3][i], values[4][i]) = (sizes.Core, sizes.Xch, sizes.X96, sizes.Xbr, sizes.Xxch);
            }

            for (int component = 0; component < values.Length; component++)
            {
                if (component == 0 || values[component].Any(v => v > 0))
                {
                    series.Add(new Series(ComponentNames[component], "bytes", SeriesAxis.FrameOffset, x, values[component]) { Description = Explain.ComponentSizeSeries, Concept = GraphConcept.BitDistribution, Quantity = ComponentNames[component] });
                }
            }
        }

        if (_range.Count > 0)
        {
            var rangeX = new double[_range.Count];
            var rangeDb = new double[_range.Count];
            for (int i = 0; i < rangeX.Length; i++)
            {
                rangeX[i] = _range[i].Offset;
                rangeDb[i] = _range[i].Quarters * 0.25;
            }

            series.Add(new Series("DRC Gain", "dB", SeriesAxis.FrameOffset, rangeX, rangeDb, RangeNode) { Description = Explain.DrcGainSeries, Quantity = "DRC Gain", DeclaredRange = ValueRange.Between(-31.75, 32) });
        }

        if (_noise.Count > 0 && NoiseNode is not null)
        {
            var x = new double[_noise.Count];
            var share = new double[_noise.Count];
            for (int i = 0; i < x.Length; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                (x[i], share[i]) = _noise[i];
            }

            series.Add(new Series("Noise-Substituted Subbands", "%", SeriesAxis.FrameOffset, x, share, NoiseNode)
            {
                Description = Explain.NoiseSubbandsSeries,
                Concept = GraphConcept.CodedBandwidth,
                Quantity = "Noise-Substituted Subbands",
                DeclaredRange = ValueRange.Between(0, 100),
            });
        }

        if (_bandwidth.Count > 0 && BandwidthNode is not null)
        {
            var x = new double[_bandwidth.Count];
            var hertz = new double[_bandwidth.Count];
            for (int i = 0; i < x.Length; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                x[i] = _bandwidth[i].Offset;
                hertz[i] = Bandwidth(_bandwidth[i].Bands);
            }

            series.Add(new Series("Coded Bandwidth", "Hz", SeriesAxis.FrameOffset, x, hertz)
            {
                Description = Explain.CodedBandwidthSeries,
                Concept = GraphConcept.CodedBandwidth,
                Quantity = "Coded Bandwidth",
            });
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

        return series;
    }

    // The core frames' bitrate per unit (of the units' times, so that it and the lossless part add up to "Bitrate") and per second of audio.
    private List<Series> CoreSeries(Series bitrate, Node anchor, CancellationToken cancellation)
    {
        var core = new double[_points.Count];
        for (int i = 0; i < core.Length; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            core[i] = Bitrate(_core[i], _points[i].Samples);
        }

        var series = new List<Series>
        {
            new("Core Bitrate", "kbps", SeriesAxis.FrameOffset, bitrate.X, core) { Description = Explain.CoreBitrateSeries, Concept = GraphConcept.BitDistribution, Quantity = "Core Bitrate" },
        };
        if (_seconds.Count > 0)
        {
            var values = new double[_seconds.Count];
            for (int second = 0; second < values.Length; second++)
            {
                int end = second + 1 < values.Length ? _firstUnits[second + 1] : _points.Count;
                long bytes = 0;
                for (int i = _firstUnits[second]; i < end; i++)
                {
                    bytes += _core[i];
                }

                long samples = _seconds[second].Samples;
                values[second] = samples > 0 ? Math.Round(bytes * 8.0 * sampleRate / samples / 1000, MidpointRounding.ToEven) : 0;
            }

            series.Add(new("Core Bitrate Over Time", "kbps", SeriesAxis.Seconds, Enumerable.Range(0, values.Length).Select(s => (double)s).ToArray(), values, anchor) { Description = Explain.CoreBitrateOverTimeSeries, Concept = GraphConcept.BitDistribution, Quantity = "Core Bitrate" });
        }

        return series;
    }

    // The statistics node: counts, duration and bitrates, with the extra figures a caller adds.
    // cover makes a node over the stream's bytes, with its description.
    public Node Statistics(Func<string, NodeValue?, NodeKind, string, Node> cover, string unitName, string unitPlural, out Node bitrate, Action<Node>? afterSamples = null)
    {
        Node statistics = cover("Statistics", null, NodeKind.Statistics, Explain.Statistics);
        statistics.Add(cover(unitPlural, NodeValue.Integer(Count, unitPlural.ToLowerInvariant(), unitName.ToLowerInvariant()), NodeKind.Detail, Explain.StatUnits));
        statistics.Add(cover("Samples", NodeValue.Integer(Samples, "samples", "sample"), NodeKind.Detail, Explain.StatSamples));
        afterSamples?.Invoke(statistics);
        statistics.Add(cover("Duration", NodeValue.Decimal(Duration, 3, "s"), NodeKind.Detail, Explain.StatDuration));
        bitrate = statistics.Add(cover("Average Bitrate", AverageBitrate is { } average ? NodeValue.Decimal(average, 1, "kbps") : "none", NodeKind.Detail, Explain.AverageBitrate));
        if (Count > 0)
        {
            statistics.Add(cover($"Smallest {unitName}", NodeValue.Integer(Smallest, "bytes"), NodeKind.Detail, Explain.Smallest));
            statistics.Add(cover($"Largest {unitName}", NodeValue.Integer(Largest, "bytes"), NodeKind.Detail, Explain.Largest));
        }

        if (_points.Count > 0)
        {
            statistics.Add(cover("Minimum Bitrate", NodeValue.Decimal(MinimumBitrate, 1, "kbps"), NodeKind.Detail, Explain.MinimumBitrate));
            statistics.Add(cover("Maximum Bitrate", NodeValue.Decimal(MaximumBitrate, 1, "kbps"), NodeKind.Detail, Explain.MaximumBitrate));
            _distribution.AddTo(statistics, (name, value, description) => cover(name, value, NodeKind.Detail, description), unitName, unitPlural, StatedVariable);
        }

        return statistics;
    }

    private readonly record struct Point(long Offset, int Length, int Samples);

    private double Bitrate(int length, int samples) => samples > 0 && sampleRate > 0 ? length * 8.0 * sampleRate / samples / 1000 : 0;
}
