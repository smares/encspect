using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Formats.MpegAudio.PlusV;
using static Encspect.Formats.MpegAudio.CodingCategories;

namespace Encspect.Formats.MpegAudio;

// The categories of the coding series, in a class of their own: static fields of a partial class initialize in an order that
// depends on the file, and these are read by the tally in one file and the series in another.
internal static class CodingCategories
{
    // By StereoCode: the codes of the "Stereo Coding" series. The first four are the Layer III stereo codings in the order of
    // the charts' colors, which the "Joint Stereo Modes" series keeps.
    public const byte CodeLeftRight = 0;
    public const byte CodeMidSide = 1;
    public const byte CodeIntensity = 2;
    public const byte CodeMidSideAndIntensity = 3;
    public const byte CodeDual = 4;
    public const byte CodeMono = 5;

    public static readonly Category[] StereoCodings =
    [
        new("Left/right stereo", Explain.CodingLeftRight) { Topic = Topics.JointStereo },
        new("Mid/side stereo", Explain.CodingMidSide) { Topic = Topics.MidSideStereo },
        new("Intensity stereo", Explain.CodingIntensity) { Topic = Topics.IntensityStereo },
        new("Mid/side and intensity stereo", Explain.CodingMidSideAndIntensity) { Topic = Topics.JointStereo },
        new("Dual channel", Explain.CodingDual) { Topic = Topics.ChannelModes },
        new("Mono", Explain.CodingMono) { Topic = Topics.ChannelModes },
    ];

    // The categories of "Joint Stereo Modes": the joint stereo frames of Layer III, in the order of StereoCodings.
    public static readonly Category[] JointCodings =
    [
        new("Left/right stereo", Explain.JointLeftRight) { Topic = Topics.JointStereo },
        new("Mid/side stereo", Explain.JointMidSide) { Topic = Topics.MidSideStereo },
        new("Intensity stereo", Explain.JointIntensity) { Topic = Topics.IntensityStereo },
        new("Mid/side and intensity stereo", Explain.JointMidSideAndIntensity) { Topic = Topics.JointStereo },
    ];

    // The tally lists the joint stereo frames by mode extension; the series by the order above.
    public static readonly byte[] JointCodeOfExtension = [CodeLeftRight, CodeIntensity, CodeMidSide, CodeMidSideAndIntensity];

    public static readonly Category[] ChannelModeCategories =
    [
        new(MpegHeader.ChannelModes[0], Explain.ChannelStereo) { Topic = Topics.ChannelModes },
        new(MpegHeader.ChannelModes[1], Explain.ChannelJoint) { Topic = Topics.JointStereo },
        new(MpegHeader.ChannelModes[2], Explain.ChannelDual) { Topic = Topics.ChannelModes },
        new(MpegHeader.ChannelModes[3], Explain.ChannelMono) { Topic = Topics.ChannelModes },
    ];

    public static readonly Category[] BoundCategories =
    [
        .. Enumerable.Range(0, 4).Select(e => new Category($"Bands {(e + 1) * 4} to 31", Explain.IntensityBound) { Topic = Topics.IntensityStereo }),
    ];

    // By the header's emphasis field (ISO/IEC 11172-3 2.4.2.3).
    public static readonly Category[] EmphasisCategories =
    [
        new(MpegHeader.Emphases[0], Explain.EmphasisCategoryNone) { Topic = Topics.Emphasis },
        new(MpegHeader.Emphases[1], Explain.EmphasisCategory5015) { Topic = Topics.Emphasis },
        new(MpegHeader.Emphases[2], Explain.EmphasisCategoryReserved) { Topic = Topics.Emphasis },
        new(MpegHeader.Emphases[3], Explain.EmphasisCategoryJ17) { Topic = Topics.Emphasis },
    ];

    // The transmission channels of a multichannel frame in the order of McFigure.Bits.
    public static readonly string[] TransmissionChannelNames = ["T0", "T1", "T2", "T3", "T4", "LFE"];

    // The use of dynamic crosstalk and of prediction by a frame, by the share of its subband groups.
    public static readonly Category[] UseCategories =
    [
        new("In no subband group", Explain.UseNone) { Topic = Topics.Multichannel },
        new("In up to half of the subband groups", Explain.UseSome) { Topic = Topics.Multichannel },
        new("In more than half of the subband groups", Explain.UseMost) { Topic = Topics.Multichannel },
    ];

    public static byte UseOf(int groups, int total) => groups == 0 ? (byte)0 : groups * 2 <= total ? (byte)1 : (byte)2;

    // By block kind: long, start, short, mixed, stop, reserved, as the tally lists them.
    public static readonly string[] BlockKindNames = ["Long", "Start", "Short", "Mixed", "Stop", "Reserved"];

    public static readonly Category[] ScalingCategories =
    [
        new("With scalefactor scaling", Explain.ScalingWith) { Topic = Topics.ScalefacScaleAndPreflag },
        new("Without scalefactor scaling", Explain.ScalingWithout) { Topic = Topics.ScalefacScaleAndPreflag },
    ];

    public static readonly Category[] BlockCategories =
    [
        new(BlockKindNames[0], Explain.BlockNormal) { Topic = Topics.BlockSwitching },
        new(BlockKindNames[1], Explain.BlockStart) { Topic = Topics.BlockSwitching },
        new(BlockKindNames[2], Explain.BlockShort) { Topic = Topics.BlockSwitching },
        new(BlockKindNames[3], Explain.IsMixedBlock) { Topic = Topics.BlockSwitching },
        new(BlockKindNames[4], Explain.BlockStop) { Topic = Topics.BlockSwitching },
        new(BlockKindNames[5], Explain.BlockReserved) { Topic = Topics.BlockSwitching, IsReserved = true },
    ];

    // By block kind: EncSpot counts start and stop blocks as long ones.
    public static readonly string[] SizeNames = ["Long, start and stop", "Short", "Mixed", "Reserved"];

    public static readonly byte[] SizeOfKind = [0, 0, 1, 2, 0, 3];

    public static readonly Category[] SizeCategories =
    [
        new(SizeNames[0], Explain.SizeLong) { Topic = Topics.BlockSwitching },
        new(SizeNames[1], Explain.SizeShort) { Topic = Topics.BlockSwitching },
        new(SizeNames[2], Explain.SizeMixed) { Topic = Topics.BlockSwitching },
        new(SizeNames[3], Explain.SizeReserved) { Topic = Topics.BlockSwitching, IsReserved = true },
    ];
}

// The coding choices of a stream's frames as category series and numeric series (docs/design/coding-graphs.md): the channel
// mode, the stereo coding of all frames, the Layer III joint stereo modes and block usage, the Layer I and II intensity
// stereo bounds and coded bandwidth, and how the frames divide their bits between the two channels. They are derived at the
// end from the frame records and the kept side information and audio data (the Series pass), so a stream that a tag or a
// change of header splits is built from its own frames and nothing is kept per frame beyond the codes.
public sealed partial class MpegAudioParser
{
    // How a frame codes its channels: its channel mode, and for joint stereo the tools its mode extension selects. In
    // Layers I and II a joint stereo frame is intensity stereo above its bound, whatever the bound.
    private static byte StereoCode(MpegHeader header) => header.ChannelModeBits switch
    {
        0 => CodeLeftRight,
        2 => CodeDual,
        3 => CodeMono,
        _ when header.Layer != 3 => CodeIntensity,
        _ => JointCodeOfExtension[header.ModeExtension],
    };

    // The tally nodes the series of a stream are anchored to, per region.
    private sealed class TallyNodes
    {
        public Node? ChannelModes { get; set; }

        public Node? Emphasis { get; set; }

        public Node? StereoCoding { get; set; }

        public Node? JointStereoModes { get; set; }

        public Node? IntensityStereoBounds { get; set; }

        public Node? IntensityStereoBoundHz { get; set; }

        public Node? BlockUsage { get; set; }

        public Node? ScalefactorScaling { get; set; }

        public Node? GlobalGain { get; set; }

        public Node? BlockSizes { get; set; }

        public Node? CodedBandwidth { get; set; }

        public Node? ChannelBitShare { get; set; }

        public Node? TransmissionChannelCoding { get; set; }

        public Node? DynamicCrosstalk { get; set; }

        public Node? Prediction { get; set; }

        public Node? TransmissionChannelBits { get; set; }

        public Node? Sbr { get; set; }

        public Node? SbrRange { get; set; }

        public Node? SbrDataSize { get; set; }

        public Node? Surround { get; set; }

        public Node? SurroundDataSize { get; set; }

        public Node? SurroundDecisions { get; set; }

        public Node? SurroundIndependence { get; set; }

        public Node? SurroundDelta { get; set; }

        public Node? SurroundRefinement { get; set; }

        public Node? SurroundActivity { get; set; }

        public Node? PlusV { get; set; }

        public Node? PlusVRange { get; set; }

        public Node? PlusVDataSize { get; set; }

        public Node? PlusVDurations { get; set; }

        public Node? PlusVFat { get; set; }

        public Node? PlusVSines { get; set; }

        public Node? PlusVTransitions { get; set; }

        public Node? PlusVDecisions { get; set; }

        public Node? SbrFrameClasses { get; set; }

        public Node? SbrEnvelopes { get; set; }

        public Node? SbrInverseFiltering { get; set; }

        public Node? SbrBlocks { get; set; }

        public Node? SbrCoupling { get; set; }

        public Node? SbrDelta { get; set; }

        public Node? SbrPseudoStereo { get; set; }

        public Node? SbrDecisions { get; set; }
    }

    // The figure of an audio frame (FrameFigures) from the bytes its record keeps; empty where it keeps none or the layer has
    // no such figure.
    private static FrameFigures.Figure FigureOf(BuildContext build, in Entry frame, MpegHeader header)
    {
        switch (frame.DataKind)
        {
            case FrameData.SideInfo:
                return FrameFigures.Layer3(build.Store.Span(frame.Data, frame.DataLength), header, frame.CodedLines, frame.IntensityLine);
            case FrameData.Layer1 or FrameData.Layer1EmptyAllocation15:
                return FrameFigures.Layer1(build.Store.Span(frame.Data, frame.DataLength), header, frame.DataKind == FrameData.Layer1EmptyAllocation15);
            case FrameData.Layer2:
                FrameFigures.Figure figure = FrameFigures.Layer2(build.Store.Span(frame.Data, frame.DataLength), header);
                if (build.HasMultichannel && frame.IsMultichannelCandidate)
                {
                    figure = figure with { Multichannel = FrameFigures.Multichannel(ReadMultichannel(build, frame, header).Mc, figure) };
                }

                return figure;
            default:
                return FrameFigures.Figure.Empty;
        }
    }

    // The share of the first channel in tenths of a percent, rounded half to even.
    private static int ShareTenths(long first, long both) => (int)RoundHalfEven(first * 1000, both);

    // The series of a stream's coding, filled frame by frame in the Series pass and built at its end.
    private sealed class StreamCoding
    {
        private readonly BuildContext _build;
        private readonly double[] _offsets;
        private readonly IReadOnlyList<RegionState> _regions;
        private readonly bool _hasTwoChannels;
        private readonly int _layer;
        private readonly CategorySeriesBuilder _modes = new("Channel Modes", ChannelModeCategories, "frame", 1);
        private readonly CategorySeriesBuilder _emphasis = new("Emphasis", EmphasisCategories, "frame", 1);
        private readonly CategorySeriesBuilder _stereo = new("Stereo Coding", StereoCodings, "frame", 1, concept: GraphConcept.StereoCoding);
        private readonly CategorySeriesBuilder? _joint;
        private readonly CategorySeriesBuilder? _bounds;
        private readonly CategorySeriesBuilder? _blocks;
        private readonly CategorySeriesBuilder? _scaling;
        private readonly byte[] _scalingCodes = [];
        private readonly byte[] _blockCodes = [];
        private readonly int _channels;
        private readonly Numeric? _bandwidth;
        private readonly Numeric? _gain;
        private readonly Numeric? _share;
        private readonly Numeric? _intensityBound;
        private readonly CategorySeriesBuilder? _crosstalk;
        private readonly CategorySeriesBuilder? _prediction;
        private readonly Numeric[] _channelBits = [];
        private int _unit;
        private readonly SbrSeriesSet? _sbr;
        private readonly PlusVSeriesSet? _plusV;

        public StreamCoding(BuildContext build, double[] offsets, int count, IReadOnlyList<RegionState> regions, MpegHeader header, bool hasTwoChannels, bool hasJointStereo, Mp3ProScan? pro, PlusVScan? plusV)
        {
            _sbr = pro is null ? null : new SbrSeriesSet(pro, offsets, count);
            _plusV = plusV is null ? null : new PlusVSeriesSet(plusV, build.Store, offsets, count);
            (_build, _offsets, _regions, _hasTwoChannels, _layer) = (build, offsets, regions, hasTwoChannels, header.Layer);
            _channels = hasTwoChannels ? 2 : 1;
            if (_layer == 3)
            {
                _joint = hasJointStereo && Has(r => r.Nodes.JointStereoModes) ? new("Joint Stereo Modes", JointCodings, "frame", 1, concept: GraphConcept.StereoCoding) : null;
                if (Has(r => r.Nodes.BlockUsage))
                {
                    int granules = FrameFigures.Granules(header);
                    string[] names = [.. Enumerable.Range(1, granules).SelectMany(gr => Enumerable.Range(1, _channels).Select(ch => $"granule {Counts.Number(gr)}, channel {ch}"))];
                    _blocks = new("Block Usage", BlockCategories, "granule and channel", granules * _channels, names, concept: GraphConcept.BlockSwitching);
                    _blockCodes = new byte[granules * _channels];
                    if (Has(r => r.Nodes.ScalefactorScaling))
                    {
                        _scaling = new("Scalefactor Scaling", ScalingCategories, "granule and channel", granules * _channels, names);
                        _scalingCodes = new byte[granules * _channels];
                    }
                }

                _bandwidth = new Numeric(count, offsets);
                _gain = Has(r => r.Nodes.GlobalGain) ? new Numeric(count, offsets) : null;
            }
            else
            {
                _bounds = hasJointStereo && Has(r => r.Nodes.IntensityStereoBounds) ? new("Intensity Stereo Bounds", BoundCategories, "frame", 1, isOrdered: true, concept: GraphConcept.StereoCoding) : null;
                _bandwidth = new Numeric(count, offsets);
            }

            if (_layer == 2 && Has(r => r.Nodes.TransmissionChannelCoding))
            {
                _crosstalk = new("Dynamic Crosstalk Use", UseCategories, "frame", 1, isOrdered: true, concept: GraphConcept.StereoCoding);
                _prediction = new("Prediction Use", UseCategories, "frame", 1, isOrdered: true, concept: GraphConcept.StereoCoding);
                _channelBits = [.. Enumerable.Range(0, FrameFigures.McFigure.Channels).Select(_ => new Numeric(count, offsets, keepSeconds: false))];
            }

            _share = hasTwoChannels ? new Numeric(count, offsets) : null;
            _intensityBound = hasJointStereo && Has(r => r.Nodes.IntensityStereoBoundHz) ? new Numeric(count, offsets, keepSeconds: false) : null;
        }

        private bool Has(Func<RegionState, Node?> node) => _regions.Any(r => node(r) is not null);

        // One audio frame, the unit-th of the stream, starting in the given second of audio.
        public void Add(in Entry frame, MpegHeader header, int second, int index)
        {
            _sbr?.Add(index, second);
            _plusV?.Add(index, second);
            _modes.Add((byte)header.ChannelModeBits);
            _emphasis.Add((byte)header.EmphasisBits);
            _stereo.Add(StereoCode(header));
            bool isJoint = header.ChannelModeBits == 1;
            _joint?.Add(isJoint ? StereoCode(header) : CategorySeries.None);
            _bounds?.Add(isJoint ? (byte)header.ModeExtension : CategorySeries.None);
            if (_blocks is not null)
            {
                AddBlocks(frame, header);
            }

            _gain?.Add(_unit, second, HighestGain(frame, header), 0);

            if (_bandwidth is not null || _share is not null || _intensityBound is not null)
            {
                FrameFigures.Figure figure = FigureOf(_build, frame, header);
                if (_crosstalk is not null)
                {
                    FrameFigures.McFigure? mc = figure.Multichannel;
                    _crosstalk.Add(mc is null ? CategorySeries.None : UseOf(mc.CrosstalkGroups, FrameFigures.McFigure.CrosstalkGroupCount));
                    _prediction!.Add(mc is null ? CategorySeries.None : UseOf(mc.PredictionGroups, FrameFigures.McFigure.PredictionGroupCount));
                    for (int i = 0; i < _channelBits.Length; i++)
                    {
                        _channelBits[i].Add(_unit, second, mc is not null && mc.Bits[i] >= 0 ? ShareTenths(mc.Bits[i], mc.Total) / 10.0 : null, 0);
                    }
                }

                _intensityBound?.Add(_unit, second, figure.HasIntensityBound ? figure.IntensityBound : null, 0);
                if (_bandwidth is not null)
                {
                    _bandwidth.Add(_unit, second, figure.HasBandwidth ? figure.Bandwidth : null, 0);
                }

                if (_share is not null)
                {
                    _share.Add(_unit, second, figure.HasShare ? ShareTenths(figure.FirstBits, figure.FirstBits + figure.SecondBits) / 10.0 : null,
                        figure.HasShare ? figure.FirstBits : 0, figure.HasShare ? figure.FirstBits + figure.SecondBits : 0);
                }
            }

            _unit++;
        }

        // The highest global_gain over the frame's granules and channels; none for a frame without side information.
        private double? HighestGain(in Entry frame, MpegHeader header)
        {
            if (!frame.HasSideInfo)
            {
                return null;
            }

            ReadOnlySpan<byte> sideInfo = _build.Store.Span(frame.Data, frame.DataLength);
            int highest = 0;
            for (int gr = 0; gr < FrameFigures.Granules(header); gr++)
            {
                for (int ch = 0; ch < (header.IsMono ? 1 : 2); ch++)
                {
                    highest = Math.Max(highest, FrameFigures.GlobalGain(sideInfo, header, gr, ch));
                }
            }

            return highest;
        }

        private void AddBlocks(in Entry frame, MpegHeader header)
        {
            Array.Fill(_blockCodes, CategorySeries.None);
            Array.Fill(_scalingCodes, CategorySeries.None);
            if (frame.HasSideInfo)
            {
                ReadOnlySpan<byte> sideInfo = _build.Store.Span(frame.Data, frame.DataLength);
                int channels = header.IsMono ? 1 : 2;
                for (int gr = 0; gr < FrameFigures.Granules(header); gr++)
                {
                    for (int ch = 0; ch < channels; ch++)
                    {
                        _blockCodes[(gr * _channels) + ch] = FrameFigures.BlockKind(sideInfo, header, gr, ch);
                        _scalingCodes[(gr * _channels) + ch] = FrameFigures.ScalefacScale(sideInfo, header, gr, ch) == 1 ? (byte)0 : (byte)1;
                    }
                }
            }

            _blocks!.Add(_blockCodes);
            _scaling?.Add(_scalingCodes);
        }

        public void Build(Series bitrate, TimeIndex time, double[] secondStarts, List<Series> series, List<CategorySeries> categories)
        {
            ReadOnlyMemory<double> x = bitrate.X;
            categories.Add(_modes.Build(x, bitrate, Anchor(r => r.Nodes.ChannelModes), SeriesText.ChannelModesSeries, Topics.ChannelModes, time));
            categories.Add(_emphasis.Build(x, bitrate, Anchor(r => r.Nodes.Emphasis), SeriesText.EmphasisSeries, Topics.Emphasis, time));
            categories.Add(_stereo.Build(x, bitrate, Anchor(r => r.Nodes.StereoCoding), SeriesText.StereoCodingSeries, Topics.JointStereo, time));
            if (_joint is not null)
            {
                categories.Add(_joint.Build(x, bitrate, Anchor(r => r.Nodes.JointStereoModes), SeriesText.JointStereoModesSeries, Topics.JointStereo, time));
            }

            if (_bounds is not null)
            {
                categories.Add(_bounds.Build(x, bitrate, Anchor(r => r.Nodes.IntensityStereoBounds), SeriesText.IntensityStereoBoundsSeries, Topics.IntensityStereo, time));
            }

            if (_blocks is not null)
            {
                CategorySeries usage = _blocks.Build(x, bitrate, Anchor(r => r.Nodes.BlockUsage), SeriesText.BlockUsageSeries, Topics.BlockSwitching, time);
                categories.Add(usage);
                categories.Add(usage.Group("Block Sizes", SizeCategories, SizeOfKind, Anchor(r => r.Nodes.BlockSizes), SeriesText.BlockSizesSeries, Topics.BlockSwitching));
                if (_scaling is not null)
                {
                    categories.Add(_scaling.Build(x, bitrate, Anchor(r => r.Nodes.ScalefactorScaling), SeriesText.ScalingSeries, Topics.ScalefacScaleAndPreflag, time));
                }
            }

            if (_intensityBound?.Count > 0)
            {
                series.Add(_intensityBound.PerFrame("Intensity Stereo Bound", "Hz", SeriesText.IntensityStereoBound, GraphConcept.StereoCoding, SeriesQuantities.IntensityStereoBound,
                    Anchor(r => r.Nodes.IntensityStereoBoundHz), _intensityBound.X));
            }

            Series? bandwidthSeries = null;
            if (_bandwidth?.Count > 0)
            {
                Node? anchor = Anchor(r => r.Nodes.CodedBandwidth);
                bandwidthSeries = _bandwidth.PerFrame("Coded Bandwidth", "Hz", SeriesText.CodedBandwidth, GraphConcept.CodedBandwidth, "Coded Bandwidth", null, _bandwidth.X);
                series.Add(bandwidthSeries);
                series.Add(_bandwidth.PerSecond("Coded Bandwidth Over Time", "Hz", SeriesText.CodedBandwidthOverTime, GraphConcept.CodedBandwidth, "Coded Bandwidth", secondStarts,
                    anchor, share: false));
            }

            if (_gain?.Count > 0)
            {
                Node? anchor = Anchor(r => r.Nodes.GlobalGain);
                series.Add(_gain.PerFrame("Global Gain", "steps", SeriesText.GlobalGain, GraphConcept.None, "Global Gain", anchor, _gain.X));
                series.Add(_gain.PerSecond("Global Gain Over Time", "steps", SeriesText.GlobalGainOverTime, GraphConcept.None, "Global Gain", secondStarts, anchor, share: false));
            }

            BuildTransmission(x, bitrate, time, series, categories);
            _sbr?.Build(x, bitrate, time, secondStarts, series, categories, Anchor);
            _plusV?.Build(x, bitrate, time, secondStarts, series, categories, Anchor);
            if (_share?.Count > 0)
            {
                Node? anchor = Anchor(r => r.Nodes.ChannelBitShare);
                // Where both series lack the same frames (a Layer I or II frame whose allocation does not fit), they have the same x values and keep one array.
                ReadOnlyMemory<double> shareX = _share.X;
                if (bandwidthSeries is not null && bandwidthSeries.X.Span.SequenceEqual(shareX.Span))
                {
                    shareX = bandwidthSeries.X;
                }

                series.Add(_share.PerFrame("Channel Bit Share", "%", SeriesText.ChannelBitShare, GraphConcept.BitDistribution, "Channel Bit Share", null, shareX, ShareRange));
                series.Add(_share.PerSecond("Channel Bit Share Over Time", "%", SeriesText.ChannelBitShareOverTime, GraphConcept.BitDistribution, "Channel Bit Share", secondStarts,
                    anchor, share: true, ShareRange));
            }
        }

        private void BuildTransmission(ReadOnlyMemory<double> x, Series bitrate, TimeIndex time, List<Series> series, List<CategorySeries> categories)
        {
            if (_crosstalk is null)
            {
                return;
            }

            categories.Add(_crosstalk.Build(x, bitrate, Anchor(r => r.Nodes.DynamicCrosstalk), SeriesText.DynamicCrosstalkUse, Topics.Multichannel, time));
            categories.Add(_prediction!.Build(x, bitrate, Anchor(r => r.Nodes.Prediction), SeriesText.PredictionUse, Topics.Multichannel, time));
            for (int i = 0; i < _channelBits.Length; i++)
            {
                if (_channelBits[i].Count > 0)
                {
                    string name = $"Transmission Channel Bit Share {TransmissionChannelNames[i]}";
                    series.Add(_channelBits[i].PerFrame(name, "%", SeriesText.TransmissionChannelBitShare[i], GraphConcept.BitDistribution, name,
                        Anchor(r => r.Nodes.TransmissionChannelBits), _channelBits[i].X, ShareRange));
                }
            }
        }

        private static readonly ValueRange ShareRange = ValueRange.Between(0, 100);

        // The tally node of the first of the stream's regions that has one.
        private Node? Anchor(Func<RegionState, Node?> node) => _regions.Select(node).FirstOrDefault(n => n is not null) is { } found ? _regions[0].Map?.PlacedOf(found) ?? found : null;
    }

    // A per-frame figure and its per-second form, for the frames that have a value: the x values are the stream's frame offsets
    // while every frame has one, and the frames' own once one has none.
    private sealed class Numeric
    {
        private readonly bool _keepSeconds;
        private readonly double[] _offsets;
        private readonly double[] _values;
        private double[]? _own;
        private readonly List<(double Max, long First, long Both)> _seconds = [];

        // keepSeconds is false for a series without a per-second form.
        public Numeric(int count, double[] offsets, bool keepSeconds = true)
        {
            _keepSeconds = keepSeconds;
            _offsets = offsets;
            _values = new double[count];
        }

        public int Count { get; private set; }

        // The unit-th frame has the value, or none; first and both are the bits of a share.
        public void Add(int unit, int second, double? value, long first, long both = 0)
        {
            while (_keepSeconds && _seconds.Count <= second)
            {
                _seconds.Add((double.NaN, 0, 0));
            }

            if (value is not { } v)
            {
                if (_own is null && Count == unit)
                {
                    _own = new double[_values.Length];
                    _offsets.AsSpan(0, Count).CopyTo(_own);
                }

                return;
            }

            if (_own is not null)
            {
                _own[Count] = _offsets[unit];
            }

            _values[Count++] = v;
            if (_keepSeconds)
            {
                (double max, long f, long b) = _seconds[second];
                _seconds[second] = (double.IsNaN(max) || v > max ? v : max, f + first, b + both);
            }
        }

        public ReadOnlyMemory<double> X => _own is null && Count == _values.Length ? _offsets : (_own ?? _offsets).AsSpan(0, Count).ToArray();

        private ReadOnlyMemory<double> Values => Count == _values.Length ? _values : _values.AsSpan(0, Count).ToArray();

        public Series PerFrame(string name, string unit, string description, GraphConcept concept, string quantity, Node? anchor, ReadOnlyMemory<double> x, ValueRange? range = null) =>
            new(name, unit, SeriesAxis.FrameOffset, x, Values, anchor) { Description = description, Concept = concept, Quantity = quantity, DeclaredRange = range };

        // Each second's highest value, or its share over the bits of the frames that start in it; seconds without a value have
        // no point.
        public Series PerSecond(string name, string unit, string description, GraphConcept concept, string quantity, double[] secondStarts, Node? anchor, bool share, ValueRange? range = null)
        {
            var x = new List<double>();
            var values = new List<double>();
            for (int second = 0; second < _seconds.Count; second++)
            {
                (double max, long first, long both) = _seconds[second];
                if (share ? both > 0 : !double.IsNaN(max))
                {
                    x.Add(secondStarts[second]);
                    values.Add(share ? ShareTenths(first, both) / 10.0 : max);
                }
            }

            return new Series(name, unit, SeriesAxis.Seconds, x.ToArray(), values.ToArray(), anchor) { Description = description, Concept = concept, Quantity = quantity, DeclaredRange = range };
        }
    }
}
