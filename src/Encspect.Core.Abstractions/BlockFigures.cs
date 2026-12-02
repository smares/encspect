using System.Globalization;

namespace Encspect.Core;

// The figures of the blocks of Microsoft ADPCM and the frames of GSM 6.10 that the syntax shows without decoding (the entropy pass of these codings, docs/design/coding-graphs.md,
// "WAV and AIFF"): the predictor each Microsoft ADPCM block chooses, and the long-term gain, the long-term lag, the grid position and the coded maximum of each GSM 6.10 subframe. The
// WAV and AIFF parsers share it. IMA ADPCM's step index follows the signal's level, which the measurements show, so it has no figure here.
//
// Memory: one byte for each value of the first MaxSeriesUnits units (and 8 bytes of x for each of them), then counters alone.
public sealed class BlockFigures
{
    // The units a series lists; the tallies count every unit.
    public const int MaxSeriesUnits = 1 << 20;

    private static readonly Category[] Predictors = BuildPredictors();

    private static readonly Category[] Gains =
    [
        new("Gain 0", "The long-term predictor repeats the reconstructed residual of one lag back at 0.10 of its amplitude (ETSI GSM 06.10 Table 4.3b: the level 3,277 of 32,768)."),
        new("Gain 1", "The long-term predictor repeats the residual of one lag back at 0.35 of its amplitude (Table 4.3b: 11,469 of 32,768)."),
        new("Gain 2", "The long-term predictor repeats the residual of one lag back at 0.65 of its amplitude (Table 4.3b: 21,299 of 32,768)."),
        new("Gain 3", "The long-term predictor repeats the residual of one lag back at full amplitude (Table 4.3b: 32,767 of 32,768)."),
    ];

    private static readonly Category[] Lags = BuildLags();

    private static readonly Category[] Grids =
    [
        new("Grid 0", "The 13 pulses of the subframe sit at positions 0, 3, 6 and so on of its 40 samples (ETSI GSM 06.10 section 4.2.17)."),
        new("Grid 1", "The 13 pulses of the subframe sit at positions 1, 4, 7 and so on of its 40 samples."),
        new("Grid 2", "The 13 pulses of the subframe sit at positions 2, 5, 8 and so on of its 40 samples."),
        new("Grid 3", "The 13 pulses of the subframe sit at positions 3, 6, 9 and so on of its 40 samples."),
    ];

    private static readonly Category[] Amplitudes = BuildAmplitudes();

    private readonly BlockCoding _coding;
    private readonly string? _adpcmTopic;
    private readonly string? _gsmTopic;
    private readonly UnitCategoryTally? _predictors;
    private readonly UnitCategoryTally? _gains;
    private readonly UnitCategoryTally? _lags;
    private readonly UnitCategoryTally? _grids;
    private readonly UnitCategoryTally? _amplitudes;
    private readonly XList _x = new();

    private BlockFigures(BlockCoding coding, string? adpcmTopic, string? gsmTopic)
    {
        _coding = coding;
        _adpcmTopic = adpcmTopic;
        _gsmTopic = gsmTopic;
        if (coding.Kind == BlockKind.MicrosoftAdpcm)
        {
            _predictors = new UnitCategoryTally("Block Predictors", Predictors, "block and channel", GraphConcept.Prediction, isVariable: true);
        }
        else
        {
            _gains = new UnitCategoryTally("Long-Term Gains", Gains, "subframe", GraphConcept.Prediction, isVariable: true);
            _lags = new UnitCategoryTally("Long-Term Lags", Lags, "subframe", GraphConcept.Prediction, isVariable: true);
            _grids = new UnitCategoryTally("RPE Grid Positions", Grids, "subframe", GraphConcept.None, isVariable: true);
            _amplitudes = new UnitCategoryTally("Block Amplitudes", Amplitudes, "subframe", GraphConcept.None, isVariable: true);
        }
    }

    // The figures for a layout, or null for the codings that have none (IMA ADPCM) and for a refused layout.
    public static BlockFigures? For(BlockCoding coding, string? adpcmTopic, string? gsmTopic) =>
        coding.Refusal is null && coding.Kind is BlockKind.MicrosoftAdpcm or BlockKind.Gsm610 or BlockKind.Gsm610Wav49 ? new BlockFigures(coding, adpcmTopic, gsmTopic) : null;

    // Reads the blocks of bytes bytes that start at start in the reader's file; a last block that the data cuts short counts as far as its header or its whole frames go.
    public void Walk(ByteReader reader, long start, long bytes)
    {
        ArgumentNullException.ThrowIfNull(reader);
        bytes = Math.Min(bytes, reader.End - start);
        int size = _coding.BlockBytes;
        if (size < 1 || bytes < 1 || start < reader.Start)
        {
            return;
        }

        byte[] block = new byte[size];
        Span<int> values = stackalloc int[Gsm610Syntax.Values];
        Span<byte> codes = stackalloc byte[Gsm610Syntax.Subframes];
        Span<byte> lags = stackalloc byte[Gsm610Syntax.Subframes];
        Span<byte> grids = stackalloc byte[Gsm610Syntax.Subframes];
        Span<byte> amplitudes = stackalloc byte[Gsm610Syntax.Subframes];
        long count = 0;
        for (long at = 0; at < bytes; at += size)
        {
            if ((count++ & 1023) == 0)
            {
                reader.CancellationToken.ThrowIfCancellationRequested();
            }

            int length = (int)Math.Min(size, bytes - at);
            reader.Position = start + at;
            reader.Read(block.AsSpan(0, length));
            ReadOnlySpan<byte> data = block.AsSpan(0, length);
            if (_coding.Kind == BlockKind.MicrosoftAdpcm)
            {
                int channels = _coding.Channels;
                if (length < 7 * channels)
                {
                    continue;
                }

                var predictors = new byte[channels];
                for (int c = 0; c < channels; c++)
                {
                    predictors[c] = (byte)(data[c] < _coding.Coefficients.Count && data[c] < Predictors.Length - 1 ? data[c] : Predictors.Length - 1);
                }

                AddUnit(_predictors!, predictors);
                _x.AddIfRoom(start + at);
                continue;
            }

            int frames = _coding.Kind == BlockKind.Gsm610 ? (length >= Gsm610Syntax.FrameBytes ? 1 : 0) : length >= Gsm610Syntax.WaveBlockBytes ? 2 : length >= Gsm610Syntax.FrameBytes ? 1 : 0;
            for (int f = 0; f < frames; f++)
            {
                if (_coding.Kind == BlockKind.Gsm610)
                {
                    if ((data[0] >> 4) != Gsm610Syntax.Magic)
                    {
                        continue;
                    }

                    Gsm610Syntax.Unpack(data, 4, false, values);
                }
                else
                {
                    Gsm610Syntax.Unpack(data, f * 260, true, values);
                }

                for (int j = 0; j < Gsm610Syntax.Subframes; j++)
                {
                    int b = Gsm610Syntax.SubframeStart + (j * Gsm610Syntax.SubframeValues);
                    int lag = values[b];
                    lags[j] = (byte)(lag is < 40 or > 120 ? Lags.Length - 1 : (lag - 40) / 10);
                    codes[j] = (byte)values[b + 1];
                    grids[j] = (byte)values[b + 2];
                    amplitudes[j] = (byte)(values[b + 3] >> 3);
                }

                AddUnit(_gains!, codes);
                AddUnit(_lags!, lags);
                AddUnit(_grids!, grids);
                AddUnit(_amplitudes!, amplitudes);
                _x.AddIfRoom(start + at + (f * 32.5));
            }
        }
    }

    // One unit of a tally: listed in its series while the series has room (the x of the units is added after every tally has its unit), else only counted.
    private void AddUnit(UnitCategoryTally tally, ReadOnlySpan<byte> codes)
    {
        if (_x.Count < MaxSeriesUnits)
        {
            tally.AddAll(codes);
        }
        else
        {
            tally.CountAll(codes);
        }
    }

    // The tally nodes, in the statistics.
    public void AddTo(Node statistics, Func<string, NodeValue?, string, string?, Node> cover)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(cover);
        _nodes.Clear();
        Add(_predictors, statistics, cover, "How many blocks, in each channel, use each pair of prediction coefficients of the format chunk's list: the block header's predictor index (Microsoft's ADPCM format).", _adpcmTopic, "block", "blocks");
        Add(_gains, statistics, cover, "How many subframes of 40 samples use each of the four long-term gains (ETSI GSM 06.10 Table 1.1, the 2-bit field bc).", _gsmTopic, "subframe", "subframes");
        Add(_lags, statistics, cover, "How many subframes use a long-term lag in each band of ten samples, from 40 to 120 (the 7-bit field Nc); a lag outside that range is not used, and the decoder keeps the previous one.", _gsmTopic, "subframe", "subframes");
        Add(_grids, statistics, cover, "How many subframes place their 13 pulses at each of the four grid positions (the 2-bit field Mc).", _gsmTopic, "subframe", "subframes");
        Add(_amplitudes, statistics, cover, "How many subframes have a coded block maximum in each group of eight values of its 6 bits (the field xmaxc, whose top three bits are an exponent group).", _gsmTopic, "subframe", "subframes");
    }

    private readonly Dictionary<UnitCategoryTally, Node> _nodes = [];

    private void Add(UnitCategoryTally? tally, Node statistics, Func<string, NodeValue?, string, string?, Node> cover, string description, string? topic, string unit, string plural)
    {
        if (tally?.AddTo(statistics, cover, description, topic, unit, plural) is { } node)
        {
            _nodes[tally] = node;
        }
    }

    // The category series that equal the tallies, in the order of the tally nodes.
    public IReadOnlyList<CategorySeries> Build()
    {
        var series = new List<CategorySeries>();
        ReadOnlyMemory<double> x = _x.Values.ToArray();
        foreach ((UnitCategoryTally tally, Node node) in _nodes)
        {
            string description = tally == _predictors ? "The pair of prediction coefficients each block uses, for each channel, along the file." : "The value of each subframe of 40 samples along the file, four to a frame: " + node.Description;
            if (tally.Build(x, node, description, tally == _predictors ? _adpcmTopic : _gsmTopic) is { } built)
            {
                series.Add(built);
            }
        }

        return series;
    }

    private static Category[] BuildPredictors()
    {
        var categories = new Category[BlockCoding.MaxCoefficientPairs - 1];
        for (int i = 0; i < categories.Length - 1; i++)
        {
            categories[i] = new Category("Coefficient Set " + i.ToString(CultureInfo.InvariantCulture), "The block predicts each sample from the two before it with the pair of coefficients at this index of the format chunk's list (Microsoft's ADPCM format).");
        }

        categories[^1] = new Category("Past The Listed Sets", "The block's predictor index is past the format chunk's list, which the format does not allow; the decoder takes the last pair.") { IsReserved = true };
        return categories;
    }

    private static Category[] BuildLags()
    {
        var categories = new Category[9];
        for (int i = 0; i < 8; i++)
        {
            int low = 40 + (i * 10);
            int high = i == 7 ? 120 : low + 9;
            categories[i] = new Category($"{low} To {high} Samples", $"The long-term lag of the subframe is {low} to {high} samples: how far back the predictor looks in the reconstructed residual (ETSI GSM 06.10 section 4.2.11).");
        }

        categories[8] = new Category("Not Used", "The lag field holds a value outside 40 to 120, which the decoder replaces with the previous subframe's lag.") { IsReserved = true };
        return categories;
    }

    private static Category[] BuildAmplitudes()
    {
        var categories = new Category[8];
        for (int i = 0; i < 8; i++)
        {
            categories[i] = new Category($"Maximum {i * 8} To {(i * 8) + 7}", $"The coded block maximum of the subframe (xmaxc) is {i * 8} to {(i * 8) + 7}: its top three bits, the exponent group, are {i} (ETSI GSM 06.10 section 4.2.15).");
        }

        return categories;
    }

    private sealed class XList
    {
        public List<double> Values { get; } = [];

        public int Count => Values.Count;

        public void AddIfRoom(double x)
        {
            if (Values.Count < MaxSeriesUnits)
            {
                Values.Add(x);
            }
        }
    }
}
