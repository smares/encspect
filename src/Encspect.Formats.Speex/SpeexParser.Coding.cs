using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Speex;

// The coding graphs (docs/design/coding-graphs.md, "Speex"): the parameters the walk reads of each frame, kept as bytes (FrameFigures) until the series are built.
public sealed partial class SpeexParser
{
    private sealed partial class StreamState
    {
        private const int LspEntries = 64;

        // The balance's step: 10 * log10(e) / 4 dB for each step of the request's exponent (the balance is exp(0.25 * exponent), an energy ratio of the left channel to the right).
        private const double BalanceStepDecibels = 1.0857362047581294;

        private ChunkedList<FrameFigures>? _figures = new();
        private ChunkedList<StereoRequest>? _requests = new();
        private int[]? _fields;
        private readonly List<double[]> _sharedX = [];

        // Frames of each LSP stage's index, and of the frames that send their pitch coded (0) or as the open-loop pitch (1).
        private readonly long[][] _lsp = [.. LspStages.All.Select(_ => new long[LspEntries])];
        private readonly long[] _pitchCoding = new long[2];
        private readonly Node?[] _lspNodes = new Node?[LspStages.All.Length];
        private Node? _pitchCodingNode;
        private Node? _stereoNode;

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

                ReadOnlySpan<byte> bytes = figures;
                for (int s = 0; s < LspStages.All.Length; s++)
                {
                    if (FigureLayout.HasStage(frame, LspStages.All[s]))
                    {
                        _lsp[s][bytes[LspStages.ByteOf(LspStages.All[s])]]++;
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

        private static readonly Category[] PitchCodings =
        [
            new("Coded Pitch", Explain.PitchCoded) { Topic = Topics.SpeexExcitation },
            new("Open-Loop Pitch", Explain.PitchOpenLoop) { Topic = Topics.SpeexExcitation },
        ];

        private delegate byte FrameCoder(FrameRecord frame, ReadOnlySpan<byte> figures);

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

        private Series? NumericSeries(string name, string unit, string description, string quantity, double[] offsets, Node? anchor, GraphConcept concept, FrameEmitter emit)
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

            if (!ReferenceEquals(x, _sharedX.FirstOrDefault(e => ReferenceEquals(e, x))))
            {
                _sharedX.Add(x);
            }

            return new Series(name, unit, SeriesAxis.FrameOffset, x, points.Y!, anchor) { Description = description, Quantity = quantity, Concept = concept };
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

            Add(StereoSeries("Stereo Balance", "dB", Explain.StereoBalanceSeries, offsets, r => Math.Round(Balance(r.Code), 2, MidpointRounding.ToEven)));
            Add(StereoSeries("Stereo Energy Ratio", "%", Explain.StereoEnergyRatioSeries, offsets, r => EnergyRatios[(r.Code >> 7) & 3]));
            Add(NumericSeries("Pitch", "samples", SeriesText.Pitch, "Pitch", offsets, null, GraphConcept.None, (p, frame, f) =>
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
            }));
            Add(NumericSeries("Pitch Gain Index", "index", SeriesText.PitchGainIndex, "Pitch Gain Index", offsets, null, GraphConcept.None, (p, frame, f) =>
            {
                if (SpeexSyntax.HasPitchGain(frame.Narrowband))
                {
                    for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
                    {
                        p.Add(f[FigureLayout.PitchGain + sub]);
                    }
                }
            }));
            Add(NumericSeries("Innovation Gain Index", "index", SeriesText.InnovationGainIndex, "Innovation Gain Index", offsets, null, GraphConcept.None, (p, frame, f) =>
            {
                if (frame.Narrowband != 0)
                {
                    p.Add(f[FigureLayout.OpenLoopGain]);
                }
            }));
            Add(NumericSeries("Gain Correction Index", "index", SeriesText.GainCorrectionIndex, "Gain Correction Index", offsets, null, GraphConcept.None, (p, frame, f) =>
            {
                if (SpeexSyntax.HasGainCorrection(frame.Narrowband))
                {
                    for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
                    {
                        p.Add(f[FigureLayout.GainCorrection + sub]);
                    }
                }
            }));
            Add(NumericSeries("Wideband Gain Index", "index", SeriesText.WidebandGainIndex, "Wideband Gain Index", offsets, null, GraphConcept.None, (p, frame, f) =>
            {
                if (frame.Wideband is not (FrameRecord.Absent or 0))
                {
                    for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
                    {
                        p.Add(f[FigureLayout.WidebandGain + sub]);
                    }
                }
            }));
            Add(NumericSeries("Ultra-Wideband Gain Index", "index", SeriesText.UltraWidebandGainIndex, "Ultra-Wideband Gain Index", offsets, null, GraphConcept.None, (p, frame, f) =>
            {
                if (frame.UltraWideband is not (FrameRecord.Absent or 0))
                {
                    for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
                    {
                        p.Add(f[FigureLayout.UltraWidebandGain + sub]);
                    }
                }
            }));
            return series;
        }

        // The energy ratios of the request's 2-bit index (libspeex 1.2.1, stereo.c e_ratio_quant), in percent.
        private static readonly double[] EnergyRatios = [25.0, 31.5, 39.7, 50.0];

        // A request's bits (SpeexLayout.Stereo): the sign at 1, the 5-bit exponent from 2.
        private static double Balance(int code) => ((code & 2) != 0 ? -1 : 1) * ((code >> 2) & 31) * BalanceStepDecibels;

        private Series? StereoSeries(string name, string unit, string description, double[] offsets, Func<StereoRequest, double> value)
        {
            if (_requests!.Count == 0)
            {
                return null;
            }

            var x = new double[_requests.Count];
            var y = new double[_requests.Count];
            for (int i = 0; i < x.Length; i++)
            {
                x[i] = offsets[_requests[i].Packet];
                y[i] = value(_requests[i]);
            }

            return new Series(name, unit, SeriesAxis.FrameOffset, x, y, _stereoNode) { Description = description, Quantity = name, Concept = GraphConcept.StereoCoding };
        }

        private List<CategorySeries> CodingCategories(double[] offsets, Series bitrate)
        {
            var built = new List<CategorySeries>();
            var codes = new byte[CategorySeries.MaxValuesPerUnit];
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
                    (frame, figures) => FigureLayout.HasStage(frame, stage) ? figures[at] : CategorySeries.None));
            }

            if (_pitchCodingNode is { } pitch)
            {
                built.Add(Frames(new CategorySeriesBuilder("Pitch Coding", PitchCodings, "frame"), offsets, bitrate, pitch, SeriesText.PitchCoding, Topics.SpeexExcitation, codes,
                    (frame, _) => SpeexSyntax.HasCodedPitch(frame.Narrowband) ? (byte)0 : SpeexSyntax.HasOpenLoopPitch(frame.Narrowband) ? (byte)1 : CategorySeries.None));
            }

            return built;
        }

        // One unit per packet with a value per frame, a packet the container cut holding none, as the submodes' series are.
        private CategorySeries Frames(CategorySeriesBuilder builder, double[] offsets, Series bitrate, Node anchor, string description, string topic, byte[] codes, FrameCoder code)
        {
            for (int i = 0; i < _records.Packets.Count; i++)
            {
                if (i % 4096 == 0)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                }

                int frames = _cutPackets.Contains(i) ? 0 : Math.Min(_records.FrameCount(i), codes.Length);
                int first = _records.Packets[i].FirstFrame;
                for (int f = 0; f < frames; f++)
                {
                    ReadOnlySpan<byte> figures = _figures![first + f];
                    codes[f] = code(_records.Frames[first + f], figures);
                }

                builder.Add(codes.AsSpan(0, frames));
            }

            return builder.Build(offsets, bitrate, anchor, description, topic);
        }
    }
}
