using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Speex;

// The coding graphs (docs/design/coding-graphs.md, "Speex"): the parameters the walk reads of each frame, kept as bytes (FrameFigures) until the series are built.
public sealed partial class SpeexParser
{
    private sealed partial class StreamState
    {
        private const int LspEntries = 64;
        private const int PitchGainEntries = 128;
        private const int CorrectionEntries = 8;

        // In billionths of a dB. The balance is exp(0.25 * exponent), an energy ratio of the left channel to the right: 10 log10(e) / 4 = 1.0857362048 dB for each step of its
        // exponent, and also the step of the gain of a layer of submode 1 (the amplitude exp(0.125 (q - 10)): 20 log10(e) / 8). The global gain's amplitude is exp(q / 3.5):
        // 20 log10(e) / 3.5 = 2.4816827537 dB for each step.
        private const long BalanceStep = 1_085_736_205;
        private const long ExcitationGainStep = 2_481_682_754;

        private ChunkedList<FrameFigures>? _figures = new();
        private ChunkedList<StereoRequest>? _requests = new();
        private int[]? _fields;
        private readonly List<double[]> _sharedX = [];

        // Frames of each LSP stage's index, and of the frames that send their pitch coded (0) or as the open-loop pitch (1).
        private readonly long[][] _lsp = [.. LspStages.All.Select(_ => new long[LspEntries])];
        private readonly long[] _pitchCoding = new long[2];
        private readonly long[] _pitchGains = new long[PitchGainEntries];
        private readonly long[] _corrections = new long[CorrectionEntries];
        private Node? _pitchGainNode;
        private Node? _correctionNode;
        private readonly Node?[] _lspNodes = new Node?[LspStages.All.Length];
        private Node? _pitchCodingNode;
        private Node? _stereoNode;

        // Frames by the number of layers they hold, 1 to 3, and the statistics node of the coded bandwidth they give.
        private readonly long[] _layers = new long[3];
        private Node? _bandwidthNode;

        private int[] FieldBuffer(int expected) => _fields ??= new int[(expected + 1) * SpeexLayout.FrameInts];

        // The first frames of a packet were just walked into the field buffer: keeps their figures, and for a packet handed over whole counts them.
        private void NoteFigures(int packet, int frames, bool isCut)
        {
            int first = _records.Packets[packet].FirstFrame;
            for (int f = 0; f < frames; f++)
            {
                FrameRecord frame = _records.Frames[first + f];
                ReadOnlySpan<int> parameters = _fields.AsSpan(f * SpeexLayout.FrameInts, SpeexLayout.FrameInts);
                FrameFigures figures = FigureLayout.Of(parameters, frame);
                _figures!.Add(figures);
                if (isCut)
                {
                    continue;
                }

                if ((parameters[SpeexLayout.Stereo] & 1) != 0)
                {
                    _requests!.Add(new StereoRequest(packet, (ushort)parameters[SpeexLayout.Stereo]));
                }

                if (Mode >= 0 && LayersOf(frame) is > 0 and int held)
                {
                    _layers[held - 1]++;
                }

                ReadOnlySpan<byte> bytes = figures;
                for (int s = 0; s < LspStages.All.Length; s++)
                {
                    if (FigureLayout.HasStage(frame, LspStages.All[s]))
                    {
                        _lsp[s][bytes[LspStages.ByteOf(LspStages.All[s])]]++;
                    }
                }

                for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
                {
                    if (SpeexSyntax.HasPitchGain(frame.Narrowband))
                    {
                        _pitchGains[bytes[FigureLayout.PitchGain + sub]]++;
                    }

                    if (SpeexSyntax.HasGainCorrection(frame.Narrowband))
                    {
                        _corrections[bytes[FigureLayout.GainCorrection + sub]]++;
                    }
                }

                if (SpeexSyntax.HasCodedPitch(frame.Narrowband))
                {
                    _pitchCoding[0]++;
                }
                else if (SpeexSyntax.HasOpenLoopPitch(frame.Narrowband))
                {
                    _pitchCoding[1]++;
                }
            }
        }

        // The highest layer of the stream's mode that the frame holds data for: the narrowband layer, then the wideband and ultra-wideband ones (libspeex 1.2.1, sb_decode); 0 where
        // every layer is of submode 0, which is its few header bits alone.
        private int LayersOf(FrameRecord frame) =>
            Mode >= 2 && frame.UltraWideband is not (FrameRecord.Absent or 0) ? 3
            : Mode >= 1 && frame.Wideband is not (FrameRecord.Absent or 0) ? 2
            : frame.Narrowband != 0 ? 1 : 0;

        // The upper edge of the highest layer: half the sample rate for all of the mode's layers, and half of that for each layer the frame lacks.
        private int LayerEdge(int layers) => Rate >> (Mode - layers + 2);

        private void AddBandwidthStatistics(Node statistics)
        {
            if (Mode < 0 || _header!.Rate <= 0 || _layers.Sum() == 0)
            {
                return;
            }

            int most = 0;
            for (int i = 1; i < _layers.Length; i++)
            {
                most = _layers[i] > _layers[most] ? i : most;
            }

            Node node = statistics.Add("Coded Bandwidth", statistics.Offset, statistics.Length, null, Explain.StatCodedBandwidth, Topics.CodedBandwidth);
            node.Add("Lowest", statistics.Offset, statistics.Length, NodeValue.Integer(LayerEdge(Array.FindIndex(_layers, c => c > 0) + 1), "Hz"), Explain.BandwidthLowest);
            node.Add("Most Common", statistics.Offset, statistics.Length, NodeValue.Integer(LayerEdge(most + 1), "Hz"), Explain.BandwidthMostCommon);
            node.Add("Highest", statistics.Offset, statistics.Length, NodeValue.Integer(LayerEdge(Array.FindLastIndex(_layers, c => c > 0) + 1), "Hz"), Explain.BandwidthHighest);
            _bandwidthNode = node;
        }

        // "Coded Bandwidth" per frame, at its packet's offset, and "Coded Bandwidth Over Time", the highest of the frames of the packets that start in each second.
        private IEnumerable<Series> BandwidthSeries(double[] offsets)
        {
            if (_bandwidthNode is null
                || NumericSeries("Coded Bandwidth", "Hz", SeriesText.CodedBandwidth, "Coded Bandwidth", offsets, null, GraphConcept.CodedBandwidth, (p, frame, _) =>
                {
                    if (LayersOf(frame) is > 0 and int held)
                    {
                        p.Add(LayerEdge(held));
                    }
                }) is not { } perFrame)
            {
                yield break;
            }

            yield return perFrame;
            if (SamplesPerPacket > Rate)
            {
                yield break;
            }

            var starts = new List<double>();
            var highest = new List<double>();
            for (int i = 0; i < _records.Packets.Count; i++)
            {
                if (i % 4096 == 0)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                }

                int frames = _cutPackets.Contains(i) ? 0 : _records.FrameCount(i);
                if (frames == 0)
                {
                    continue;
                }

                int layers = 0;
                int first = _records.Packets[i].FirstFrame;
                for (int f = 0; f < frames; f++)
                {
                    layers = Math.Max(layers, LayersOf(_records.Frames[first + f]));
                }

                if (layers == 0)
                {
                    continue;
                }

                double second = i * (long)SamplesPerPacket / Rate;
                if (starts.Count == 0 || starts[^1] < second)
                {
                    starts.Add(second);
                    highest.Add(0);
                }

                highest[^1] = Math.Max(highest[^1], LayerEdge(layers));
            }

            yield return new Series("Coded Bandwidth Over Time", "Hz", SeriesAxis.Seconds, starts.ToArray(), highest.ToArray(), _bandwidthNode)
            {
                Description = SeriesText.CodedBandwidthOverTime,
                Concept = GraphConcept.CodedBandwidth,
                Quantity = "Coded Bandwidth",
            };
        }

        private static string IndexName(int index) => "Index " + index.ToString(CultureInfo.InvariantCulture);

        private void AddCodingStatistics(Node statistics)
        {
            for (int s = 0; s < LspStages.All.Length; s++)
            {
                long total = _lsp[s].Sum();
                if (total == 0)
                {
                    continue;
                }

                LspStage stage = LspStages.All[s];
                Node node = statistics.Add(stage.Name, statistics.Offset, statistics.Length, NodeValue.Integer(_lsp[s].Count(c => c > 0), "entries", "entry"), stage.Description);
                for (int index = 0; index < LspEntries; index++)
                {
                    if (_lsp[s][index] > 0)
                    {
                        node.Add(IndexName(index), statistics.Offset, statistics.Length, Share(_lsp[s][index], total, "frame", "frames"), Explain.LspIndexShare);
                    }
                }

                _lspNodes[s] = node;
            }

            _pitchGainNode = Tally(statistics, "Pitch Gain Index", Explain.PitchGainTally, _pitchGains);
            _correctionNode = Tally(statistics, "Gain Correction Index", Explain.GainCorrectionTally, _corrections);

            long pitches = _pitchCoding[0] + _pitchCoding[1];
            if (pitches > 0)
            {
                Node node = statistics.Add("Pitch Coding", statistics.Offset, statistics.Length, NodeValue.Integer(_pitchCoding.Count(c => c > 0), "codings", "coding"), Explain.PitchCoding, Topics.SpeexExcitation);
                for (int i = 0; i < 2; i++)
                {
                    if (_pitchCoding[i] > 0)
                    {
                        node.Add(PitchCodings[i].Name, statistics.Offset, statistics.Length, Share(_pitchCoding[i], pitches, "frame", "frames"), PitchCodings[i].Description);
                    }
                }

                _pitchCodingNode = node;
            }
        }

        private static Node? Tally(Node statistics, string name, string description, long[] counts)
        {
            long total = counts.Sum();
            if (total == 0)
            {
                return null;
            }

            Node node = statistics.Add(name, statistics.Offset, statistics.Length, NodeValue.Integer(counts.Count(c => c > 0), "entries", "entry"), description, Topics.SpeexExcitation);
            for (int index = 0; index < counts.Length; index++)
            {
                if (counts[index] > 0)
                {
                    node.Add(IndexName(index), statistics.Offset, statistics.Length, Share(counts[index], total, "subframe", "subframes"), Explain.IndexShare);
                }
            }

            return node;
        }

        private static readonly Category[] PitchCodings =
        [
            new("Coded Pitch", Explain.PitchCoded) { Topic = Topics.SpeexExcitation },
            new("Open-Loop Pitch", Explain.PitchOpenLoop) { Topic = Topics.SpeexExcitation },
        ];

        // Writes the codes a frame holds into the packet's, and returns how many.
        private delegate int FrameCoder(FrameRecord frame, ReadOnlySpan<byte> figures, Span<byte> codes);

        private delegate void FrameEmitter(Points points, FrameRecord frame, ReadOnlySpan<byte> figures);

        // The points of a numeric series, written in two passes: the first counts them, the second fills arrays of exactly their count.
        private sealed class Points
        {
            public double[]? X;
            public double[]? Y;
            public int Count;
            public double Offset;

            public void Add(double value)
            {
                if (X is not null)
                {
                    X[Count] = Offset;
                    Y![Count] = value;
                }

                Count++;
            }
        }

        private Series? NumericSeries(string name, string unit, string description, string quantity, double[] offsets, Node? anchor, GraphConcept concept, FrameEmitter emit, ValueRange? range = null)
        {
            var points = new Points();
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    if (points.Count == 0)
                    {
                        return null;
                    }

                    points.X = new double[points.Count];
                    points.Y = new double[points.Count];
                    points.Count = 0;
                }

                for (int i = 0; i < _records.Packets.Count; i++)
                {
                    if (i % 4096 == 0)
                    {
                        context.CancellationToken.ThrowIfCancellationRequested();
                    }

                    if (_cutPackets.Contains(i))
                    {
                        continue;
                    }

                    points.Offset = offsets[i];
                    int first = _records.Packets[i].FirstFrame;
                    int frames = _records.FrameCount(i);
                    for (int f = 0; f < frames; f++)
                    {
                        ReadOnlySpan<byte> figures = _figures![first + f];
                        emit(points, _records.Frames[first + f], figures);
                    }
                }
            }

            // Series over the same points share their x values, as the bitrate series' offsets are shared.
            double[] x = points.X!;
            foreach (double[] earlier in _sharedX)
            {
                if (earlier.AsSpan().SequenceEqual(x))
                {
                    x = earlier;
                    break;
                }
            }

            if (!_sharedX.Contains(x))
            {
                _sharedX.Add(x);
            }

            return new Series(name, unit, SeriesAxis.FrameOffset, x, points.Y!, anchor) { Description = description, Quantity = quantity, Concept = concept, DeclaredRange = range };
        }

        private List<Series> CodingSeries(double[] offsets)
        {
            var series = new List<Series>();
            _sharedX.Add(offsets);
            void Add(Series? built)
            {
                if (built is not null)
                {
                    series.Add(built);
                }
            }

            if (_requests!.Count > 0)
            {
                var x = new double[_requests.Count];
                for (int i = 0; i < x.Length; i++)
                {
                    x[i] = offsets[_requests[i].Packet];
                }

                Add(StereoSeries("Stereo Balance", "dB", Explain.StereoBalanceSeries, x, r => Balance(r.Code), null));
                Add(StereoSeries("Stereo Energy Ratio", "%", Explain.StereoEnergyRatioSeries, x, r => EnergyRatios[(r.Code >> 7) & 3], ValueRange.Between(25, 50)));
            }

            Add(NumericSeries("Pitch", "samples", SeriesText.Pitch, "Pitch", offsets, _pitchCodingNode, GraphConcept.None, (p, frame, f) =>
            {
                for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
                {
                    if (SpeexSyntax.HasCodedPitch(frame.Narrowband))
                    {
                        p.Add(FigureLayout.PitchStart + f[FigureLayout.SubframePitch + sub]);
                    }
                    else if (SpeexSyntax.HasOpenLoopPitch(frame.Narrowband))
                    {
                        p.Add(FigureLayout.PitchStart + f[FigureLayout.OpenLoopPitch]);
                    }
                }
            }, ValueRange.Between(FigureLayout.PitchStart, 144)));
            Add(NumericSeries("Excitation Gain", "dB", SeriesText.ExcitationGain, "Excitation Gain", offsets, null, GraphConcept.None, (p, frame, f) =>
            {
                if (frame.Narrowband != 0)
                {
                    p.Add(Hundredths(f[FigureLayout.OpenLoopGain] * ExcitationGainStep) / 100.0);
                }
            }));
            Add(NumericSeries("Wideband Gain", "dB", SeriesText.WidebandGain, "Wideband Gain", offsets, null, GraphConcept.None, (p, frame, f) => HighGain(p, frame.Wideband, f, FigureLayout.WidebandGain)));
            Add(NumericSeries("Ultra-Wideband Gain", "dB", SeriesText.UltraWidebandGain, "Ultra-Wideband Gain", offsets, null, GraphConcept.None, (p, frame, f) => HighGain(p, frame.UltraWideband, f, FigureLayout.UltraWidebandGain)));
            Add(NumericSeries("Wideband Gain Index", "index", SeriesText.WidebandGainIndex, "Wideband Gain Index", offsets, null, GraphConcept.None, (p, frame, f) =>
            {
                if (frame.Wideband is >= 2 and <= 4)
                {
                    for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
                    {
                        p.Add(f[FigureLayout.WidebandGain + sub]);
                    }
                }
            }));
            series.AddRange(BandwidthSeries(offsets));
            return series;
        }

        // A layer of submode 1 sends a gain q for each subframe, exp(0.125 (q - 10)) in amplitude (libspeex 1.2.1, sb_celp.c).
        private static void HighGain(Points points, int submode, ReadOnlySpan<byte> figures, int at)
        {
            if (submode != 1)
            {
                return;
            }

            for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
            {
                points.Add(Hundredths((figures[at + sub] - 10) * BalanceStep) / 100.0);
            }
        }

        // A figure in hundredths of a dB from a step in billionths of a dB, in integers, rounded to the nearest with halves up.
        private static long Hundredths(long billionths)
        {
            long numerator = billionths + 5_000_000;
            long quotient = numerator / 10_000_000;
            return numerator % 10_000_000 < 0 ? quotient - 1 : quotient;
        }

        // The energy ratios of the request's 2-bit index (libspeex 1.2.1, stereo.c e_ratio_quant), in percent.
        private static readonly double[] EnergyRatios = [25.0, 31.5, 39.7, 50.0];

        // A request's bits (SpeexLayout.Stereo): the sign at 1, the 5-bit exponent from 2.
        private static double Balance(int code) => Hundredths(((code & 2) != 0 ? -1 : 1) * ((code >> 2) & 31) * BalanceStep) / 100.0;

        private Series StereoSeries(string name, string unit, string description, double[] x, Func<StereoRequest, double> value, ValueRange? range)
        {
            var y = new double[x.Length];
            for (int i = 0; i < y.Length; i++)
            {
                y[i] = value(_requests![i]);
            }

            return new Series(name, unit, SeriesAxis.FrameOffset, x, y, _stereoNode) { Description = description, Quantity = name, Concept = GraphConcept.StereoCoding, DeclaredRange = range };
        }

        private List<CategorySeries> CodingCategories(double[] offsets, Series bitrate)
        {
            var built = new List<CategorySeries>();
            var codes = new byte[SpeexSyntax.SubframesPerFrame * 64];
            for (int s = 0; s < LspStages.All.Length; s++)
            {
                if (_lspNodes[s] is not { } anchor)
                {
                    continue;
                }

                LspStage stage = LspStages.All[s];
                var categories = new List<Category>(LspEntries);
                for (int index = 0; index < LspEntries; index++)
                {
                    categories.Add(new Category(IndexName(index), Explain.LspIndex) { Topic = Topics.LineSpectralPairs });
                }

                int at = LspStages.ByteOf(stage);
                built.Add(Frames(new CategorySeriesBuilder(stage.Name, categories, "frame"), offsets, bitrate, anchor, stage.Description, Topics.LineSpectralPairs, codes,
                    (frame, figures, codes) =>
                    {
                        codes[0] = FigureLayout.HasStage(frame, stage) ? figures[at] : CategorySeries.None;
                        return 1;
                    }));
            }

            if (_pitchCodingNode is { } pitch)
            {
                built.Add(Frames(new CategorySeriesBuilder("Pitch Coding", PitchCodings, "frame"), offsets, bitrate, pitch, SeriesText.PitchCoding, Topics.SpeexExcitation, codes,
                    (frame, _, codes) =>
                    {
                        codes[0] = SpeexSyntax.HasCodedPitch(frame.Narrowband) ? (byte)0 : SpeexSyntax.HasOpenLoopPitch(frame.Narrowband) ? (byte)1 : CategorySeries.None;
                        return 1;
                    }));
            }

            if (_pitchGainNode is { } gain)
            {
                built.Add(Frames(new CategorySeriesBuilder("Pitch Gain Index", IndexCategories(PitchGainEntries, Explain.PitchGainIndexCategory), "subframe"), offsets, bitrate, gain, SeriesText.PitchGainIndex, Topics.SpeexExcitation, codes,
                    (frame, figures, codes) => Subframes(SpeexSyntax.HasPitchGain(frame.Narrowband), figures, FigureLayout.PitchGain, codes)));
            }

            if (_correctionNode is { } correction)
            {
                built.Add(Frames(new CategorySeriesBuilder("Gain Correction Index", IndexCategories(CorrectionEntries, Explain.GainCorrectionIndexCategory), "subframe"), offsets, bitrate, correction, SeriesText.GainCorrectionIndex, Topics.SpeexExcitation, codes,
                    (frame, figures, codes) => Subframes(SpeexSyntax.HasGainCorrection(frame.Narrowband), figures, FigureLayout.GainCorrection, codes)));
            }

            return built;
        }

        private static List<Category> IndexCategories(int count, string description)
        {
            var categories = new List<Category>(count);
            for (int index = 0; index < count; index++)
            {
                categories.Add(new Category(IndexName(index), description) { Topic = Topics.SpeexExcitation });
            }

            return categories;
        }

        // The four subframes' values of a frame that has them.
        private static int Subframes(bool has, ReadOnlySpan<byte> figures, int at, Span<byte> codes)
        {
            if (!has)
            {
                return 0;
            }

            figures.Slice(at, SpeexSyntax.SubframesPerFrame).CopyTo(codes);
            return SpeexSyntax.SubframesPerFrame;
        }

        // One unit per packet with the values of its frames, a packet the container cut holding none, as the submodes' series are.
        private CategorySeries Frames(CategorySeriesBuilder builder, double[] offsets, Series bitrate, Node anchor, string description, string topic, byte[] codes, FrameCoder code)
        {
            for (int i = 0; i < _records.Packets.Count; i++)
            {
                if (i % 4096 == 0)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                }

                int frames = _cutPackets.Contains(i) ? 0 : Math.Min(_records.FrameCount(i), 64);
                int first = _records.Packets[i].FirstFrame;
                int count = 0;
                for (int f = 0; f < frames; f++)
                {
                    ReadOnlySpan<byte> figures = _figures![first + f];
                    count += code(_records.Frames[first + f], figures, codes.AsSpan(count));
                }

                builder.Add(codes.AsSpan(0, count));
            }

            return builder.Build(offsets, bitrate, anchor, description, topic);
        }
    }
}
