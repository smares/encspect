using System.Numerics;

namespace Encspect.Formats.Wma;

// The codebooks of Windows Media Audio Professional, built once from the lengths ProTables holds.
internal static class ProCodes
{
    public static readonly Vlc Scale = Build(ProTables.ScaleLengths, ProTables.ScaleSymbols.Select(s => (int)s));
    public static readonly Vlc ScaleRl = Build(ProTables.ScaleRlLengths, ProTables.ScaleRlSymbols.Select(s => (int)s));
    public static readonly Vlc Coefficient0 = Build(ProTables.Coefficient0Lengths, ProTables.Coefficient0Symbols.Select(s => (int)s));
    public static readonly Vlc Coefficient1 = Build(ProTables.Coefficient1Lengths, ProTables.Coefficient1Symbols.Select(s => (int)s));
    public static readonly Vlc Vector4 = Build(ProTables.Vector4Lengths, ProTables.Vector4Symbols.Select(s => (int)s));
    public static readonly Vlc Vector2 = Build(ProTables.Vector2Lengths, ProTables.Vector2Symbols.Select(s => (int)s));
    public static readonly Vlc Vector1 = Build(ProTables.Vector1Lengths, ProTables.Vector1Symbols.Select(s => (int)s));

    private static Vlc Build(byte[] lengths, IEnumerable<int> symbols) => Vlc.FromLengths(lengths, symbols.ToArray());
}

internal enum ProFault
{
    None,
    TileHeader,
    FillBits,
    LosslessForm,
    ChannelTransform,
    VectorCount,
    ScaleFactorRun,
    NeedsMoreBits,
    LengthPrefix,
    LosslessSample,
}

// Figures over the subframes read, which the statistics sum up: every subframe counts, also those of frames that turn out invalid.
internal sealed class ProTally
{
    public long Subframes;
    public long ChannelSubframes;
    public long[] Sizes = new long[8];

    // The sizes of the subframes of the frame being read, for the series of the stream's main tally; null where nothing drains them.
    public List<byte>? FrameSizes;
    public long Groups;
    public long GroupsWithTransform;

    // In a stream of two channels, the groups of both channels and those with the transform on (sum and difference, so mid/side) in at least one band.
    public long PairGroups;
    public long MidSidePairs;
    public long BandsTransformed;
    public long BandsOfTransformedGroups;
    public long ExtendedHeaders;

    // Subframes coded losslessly, and per subframe of the frame being read, 0 where it is and 1 where it is not, for the series; null where nothing drains them.
    public long LosslessSubframes;
    public List<byte>? FrameLossless;

    // The 32 kbit/s mode (ProLowRateReader): the superframe headers, the frames whose stereo part has a set, the frames whose headers are not read and why the first of them.
    public long SuperframeHeaders;
    public long ParametricStereoFrames;
    public long RefusedFrames;
    public long BitsAfterUpper;
    public LowRateRefusal FirstRefusal;

    // The upper band layer of low-bitrate files (ProLayerReader): the subframes that code one, its bands by kind and the lowest and highest end of the layer in hertz.
    public long LayerSubframes;
    public long LayerCopies;
    public long LayerNoise;
    public long LayerCopiesWithNoise;
    public long LayerQuiet;
    public int LayerLowestEnd = int.MaxValue;
    public int LayerHighestEnd;

    // Per subframe of the frame being read, 0 where it codes a layer and 1 where it does not, for the series; null where nothing drains them.
    public List<byte>? FrameLayer;

    // The 32 kbit/s mode: whether the frame's stereo part has a set of parameters.
    public List<byte>? FrameStereo;
    public long VectorCounted;
    public long CodedChannels;
    public long ScaleFactorsSent;
    public long ScaleFactorDifferences;
    public long SecondCodebook;
    public long MinStep = long.MaxValue;
    public long MaxStep = long.MinValue;
    public long NonZero;
    public long Escapes;
    public long Damaged;

    // The figures of the frame being read, which the series take for each valid frame (ProFigures).
    public long FrameStep = long.MinValue;
    public long FrameNonZero;
    public long FrameEscapes;

    // Per subframe of the frame that codes a channel: the upper edge of its last non-zero coefficient in hertz (0 where none), and per coded channel whether its scale factors were not sent.
    public readonly List<int> FrameHertz = [];
    public readonly List<byte> FrameReuse = [];

    // Completes the lists of a frame that broke off: its last subframe counts among the subframes, and the frame among the frames, without the part that was not reached.
    public void CompleteFrame()
    {
        foreach (List<byte>? perSubframe in (ReadOnlySpan<List<byte>?>)[FrameLayer, FrameLossless])
        {
            while (perSubframe?.Count < FrameSizes!.Count)
            {
                perSubframe.Add(1);
            }
        }

        if (FrameStereo is { Count: 0 })
        {
            FrameStereo.Add(1);
        }
    }

    public void ResetFrame()
    {
        FrameHertz.Clear();
        FrameReuse.Clear();
        FrameLayer?.Clear();
        FrameStereo?.Clear();
        FrameLossless?.Clear();
        FrameStep = long.MinValue;
        FrameNonZero = 0;
        FrameEscapes = 0;
    }
}

// Reads the syntax of one frame (docs/design/wma-pro-format.md, "Frame" and "Subframe"): it finds where every field ends, which is all the
// layout needs, and keeps what the nodes show.
internal sealed class ProFrameReader(ProParameters parameters, ProTally tally) : IFrameSyntax
{
    private const int MaxPerChannel = 32;

    private readonly int _channels = parameters.Channels;
    private readonly ushort[] _lengths = new ushort[parameters.Channels * (MaxPerChannel + 1)];
    private readonly int[] _count = new int[parameters.Channels];
    private readonly int[] _done = new int[parameters.Channels];
    private readonly int[] _next = new int[parameters.Channels];
    private readonly bool[] _hasSet = new bool[parameters.Channels];
    private readonly int[] _members = new int[parameters.Channels];
    private readonly int[] _vectorCounts = new int[parameters.Channels];
    private readonly bool[] _sends = new bool[parameters.Channels];
    private readonly int[] _ends = new int[parameters.Channels];
    private readonly ProLayerReader _layerReader = new(parameters);
    private readonly ProLayer _layer = new();
    private readonly ProLowRateReader? _lowRate = parameters.IsLowRate ? new ProLowRateReader() : null;
    private readonly LowRateCoding _coding = new();

    // The 32 kbit/s mode: the frame's tiles of the reconstruction domain (first sample, size, whether the subframe has a coding-domain extension).
    private readonly (int At, int Size, bool Coded)[] _tiles = new (int, int, bool)[2 * MaxPerChannel];
    private int _tileCount;
    private bool _isCodingSeen;

    // Whether the subframe's channel transform is the pair's sum and difference in every band.
    private bool _isFullTransform;

    public void Lose() => _lowRate?.Lose();

    // Whether the subframe being read sets the lossless bit, a form that is not read included.
    private bool _isLosslessBlock;

    // The subframe being read: where its fill bits start and how many they are, where its size index lies in the record, and whether the pair's transform is on.
    private int _fillAt;
    private int _fill;
    private int _sizeAt;
    private bool _isTransformed;

    private Bits _bits = null!;
    private int _limit;
    private TraceWriter _trace = null!;
    private bool _hasCounts;
    private int _reach;

    // The subframes read so far, for the statistics of the frame level (the number is also in the trace).
    public int SubframesRead { get; private set; }

    // Where a session decodes: the values of the frame being read, which the walk stores for the decoder (ProRecordWriter). Null leaves the walk as it was.
    public ProRecordWriter? Writer { get; init; }

    // Set for a frame at the end of the stream whose prefix states the packet's size: only its bits say where it ends, and what follows them in the limit is padding.
    public bool IsEndOpen { get; set; }

    public FrameOutcome Read(Bits bits, int start, int limit, int declaredLength, TraceWriter trace)
    {
        _bits = bits;
        _limit = limit;
        _trace = trace;
        trace.Clear();
        SubframesRead = 0;
        _layerReader.StartFrame();
        var result = new FrameOutcome();
        bits.Position = start;
        ProParameters p = parameters;

        if (p.HasLengthPrefix)
        {
            bits.Position += p.CountWidth;
            trace.Put(Tag.FrameLength);
            trace.Put(declaredLength);

            // A frame longer than a packet states the packet's size at most, and ends where its bits do (docs/design/wma-pro-format.md, "Frames longer than their length prefix").
            if (declaredLength == p.BlockAlignment * 8 && limit - start > declaredLength)
            {
                declaredLength = limit - start;
            }
        }

        int tileStart = bits.Position;
        bool isTileValid = ReadTileHeader();
        trace.Put(Tag.TileHeader);
        trace.Put(bits.Position - tileStart);
        if (!isTileValid)
        {
            return Finish(ref result, ProFault.TileHeader, start);
        }

        for (int c = 0; c < _channels; c++)
        {
            result.FirstSize = Math.Max(result.FirstSize, _lengths[c * (MaxPerChannel + 1)]);
            result.LastSize = Math.Max(result.LastSize, _lengths[(c * (MaxPerChannel + 1)) + _count[c] - 1]);
        }

        if (_channels > 1)
        {
            int at = bits.Position;
            int first = bits.ReadBit();
            result.HasPostprocessing = first != 0;
            if (first != 0 && bits.ReadBit() != 0)
            {
                bits.Skip(4 * _channels * _channels);
            }

            trace.Put(Tag.Postprocessing);
            trace.Put(bits.Position - at);
            trace.Put(first);
        }

        if (p.HasDynamicRange)
        {
            int gain = (int)bits.Read(8);
            trace.Put(Tag.DynamicRange);
            trace.Put(gain);
        }

        int trimAt = bits.Position;
        bool hasTrim = bits.ReadBit() != 0;
        if (hasTrim)
        {
            if (bits.ReadBit() != 0)
            {
                result.HasStartTrim = true;
                result.TrimStart = (int)bits.Read(p.TrimBits);
            }

            if (bits.ReadBit() != 0)
            {
                result.TrimEnd = (int)bits.Read(p.TrimBits);
            }
        }

        trace.Put(Tag.Trim);
        trace.Put(bits.Position - trimAt);
        trace.Put(hasTrim ? 1 : 0);
        trace.Put(result.TrimStart);
        trace.Put(result.TrimEnd);
        trace.Put(result.HasStartTrim ? 1 : 0);

        if (_lowRate is { } lowRate)
        {
            lowRate.StartFrame();
            BuildTiles();
        }

        ProFault fault = ReadSubframes();
        if (fault != ProFault.None)
        {
            return Finish(ref result, fault, start);
        }

        result.AreSubframesRead = true;
        if (p.HasLengthPrefix)
        {
            int used = bits.Position - start;
            if (used + 2 > Math.Min(declaredLength, limit - start))
            {
                return Finish(ref result, ProFault.NeedsMoreBits, start);
            }

            if (used + 2 != declaredLength && !(IsEndOpen && used + 2 <= declaredLength))
            {
                return Finish(ref result, ProFault.LengthPrefix, start);
            }

            bits.Skip(1);
            trace.Put(Tag.Padding);
            trace.Put(1);
        }
        else
        {
            int count = 0;
            while (bits.Position < limit)
            {
                count++;
                if (bits.ReadBit() != 0)
                {
                    break;
                }
            }

            trace.Put(Tag.Padding);
            trace.Put(count);
        }

        result.Trailer = bits.ReadBit() != 0;
        if (bits.Position > limit)
        {
            return Finish(ref result, ProFault.NeedsMoreBits, start);
        }

        trace.Put(Tag.Trailer);
        trace.Put(result.Trailer ? 1 : 0);
        return Finish(ref result, ProFault.None, start);
    }

    // The tiles of the first channel: a subframe above 256 samples is split into tiles of 256.
    private void BuildTiles()
    {
        _tileCount = 0;
        _isCodingSeen = false;
        int at = 0;
        for (int i = 0; i < _count[0]; i++)
        {
            int length = _lengths[i];
            int n = ProLowRate.TilesOf(length);
            for (int k = 0; k < n && _tileCount < _tiles.Length; k++)
            {
                _tiles[_tileCount++] = (at + (k * length / n), length / n, false);
            }

            at += length;
        }
    }

    private FrameOutcome Finish(ref FrameOutcome result, ProFault fault, int start)
    {
        if (fault != ProFault.None)
        {
            _lowRate?.Lose();
        }

        result.Fault = (int)fault;
        result.Bits = _bits.Position - start;
        _trace.Put(Tag.End);
        return result;
    }

    private bool ReadTileHeader()
    {
        ProParameters p = parameters;
        int frame = p.FrameLength;
        int min = p.MinSubframe;
        Array.Clear(_count);
        Array.Clear(_done);
        Array.Clear(_next);
        Array.Clear(_hasSet);
        bool isAligned = p.MaxSubframes == 1 || _bits.ReadBit() != 0;
        var takes = new bool[_channels];
        while (true)
        {
            int smallest = int.MaxValue;
            bool isFinished = true;
            for (int c = 0; c < _channels; c++)
            {
                smallest = Math.Min(smallest, _done[c]);
                isFinished &= _done[c] == frame;
            }

            if (isFinished)
            {
                return true;
            }

            int candidates = 0;
            for (int c = 0; c < _channels; c++)
            {
                if (_done[c] == smallest)
                {
                    candidates++;
                }
            }

            bool isLast = smallest == frame - min;
            bool any = false;
            for (int c = 0; c < _channels; c++)
            {
                takes[c] = false;
                if (_done[c] != smallest)
                {
                    continue;
                }

                takes[c] = isAligned || candidates == 1 || isLast || _bits.ReadBit() != 0;
                any |= takes[c];
            }

            int length;
            if (isLast)
            {
                length = min;
            }
            else
            {
                if (_bits.Position >= _limit)
                {
                    return false;
                }

                int width = p.LengthCodeWidth;
                if (p.SubframeCountBits is 2 or 4)
                {
                    length = _bits.ReadBit() == 0 ? frame : frame >> ((int)_bits.Read(width - 1) + 1);
                }
                else
                {
                    length = frame >> (int)_bits.Read(width);
                }

                if (length < min || length > frame)
                {
                    return false;
                }
            }

            if (!any)
            {
                if (_bits.Position > _limit)
                {
                    return false;
                }

                continue;
            }

            for (int c = 0; c < _channels; c++)
            {
                if (!takes[c])
                {
                    continue;
                }

                if (_count[c] >= MaxPerChannel || _done[c] + length > frame)
                {
                    return false;
                }

                _lengths[(c * (MaxPerChannel + 1)) + _count[c]++] = (ushort)length;
                _done[c] += length;
            }
        }
    }

    private ProFault ReadSubframes()
    {
        ProParameters p = parameters;
        Array.Clear(_done);
        Array.Clear(_next);
        ProRecordWriter? writer = Writer;
        writer?.Clear();
        int countAt = writer?.Add(0) ?? 0;
        int stored = 0;
        while (true)
        {
            int start = int.MaxValue;
            for (int c = 0; c < _channels; c++)
            {
                start = Math.Min(start, _done[c]);
            }

            if (start >= p.FrameLength)
            {
                writer?.Set(countAt, stored);
                if (_lowRate is { } state)
                {
                    EndLowRateFrame(state, writer);
                }

                return ProFault.None;
            }

            int length = 0;
            int members = 0;
            for (int c = 0; c < _channels; c++)
            {
                if (_done[c] != start)
                {
                    continue;
                }

                int next = _lengths[(c * (MaxPerChannel + 1)) + _next[c]];
                if (length == 0)
                {
                    length = next;
                }

                if (next == length)
                {
                    _members[members++] = c;
                }
            }

            int size = BitOperations.Log2((uint)(p.FrameLength / length));
            uint mask = 0;
            for (int i = 0; i < members; i++)
            {
                mask |= 1u << _members[i];
            }

            _trace.Put(Tag.Subframe);
            _trace.Put(mask);
            _trace.Put(size);
            _trace.Put(start);
            SubframesRead++;
            tally.Subframes++;
            tally.ChannelSubframes += members;
            tally.Sizes[size]++;
            tally.FrameSizes?.Add((byte)size);

            writer?.Add((int)mask);
            _sizeAt = writer?.Add(size) ?? 0;
            writer?.Add(start);
            stored++;
            _isLosslessBlock = false;
            ProFault fault = ReadSubframe(members, length, size);
            tally.FrameLossless?.Add(_isLosslessBlock ? (byte)0 : (byte)1);
            if (fault == ProFault.None)
            {
                if (_lowRate is { } state)
                {
                    ReadLowRate(state, members, length, size, start);
                }
                else
                {
                    ReadLayer(members, length, size);
                }
            }

            _trace.Put(Tag.End);
            if (fault != ProFault.None)
            {
                return fault;
            }

            if (_bits.Position > _limit)
            {
                return ProFault.NeedsMoreBits;
            }

            for (int i = 0; i < members; i++)
            {
                int c = _members[i];
                _done[c] += length;
                _next[c]++;
            }
        }
    }

    private ProFault ReadSubframe(int members, int length, int size)
    {
        ProParameters p = parameters;
        Bits bits = _bits;

        int at = bits.Position;
        int fill = 0;
        _fill = 0;
        _isTransformed = false;
        Array.Clear(_ends);
        if (bits.ReadBit() != 0)
        {
            int n = (int)bits.Read(2);
            if (n == 0)
            {
                int k = (int)bits.Read(4);
                n = (int)bits.Read(k) + 1;
            }

            fill = n;
            if (bits.Position + n > _limit)
            {
                _trace.Put(Tag.ExtendedHeader);
                _trace.Put(bits.Position - at);
                _trace.Put(fill);
                return ProFault.FillBits;
            }

            _fillAt = bits.Position;
            _fill = n;
            bits.Skip(n);
            tally.ExtendedHeaders++;

            // Cleared where the layer is read (ReadLayer).
            Writer?.Set(_sizeAt, size | ProRecordWriter.ExtendedHeader);
        }

        _trace.Put(Tag.ExtendedHeader);
        _trace.Put(bits.Position - at);
        _trace.Put(fill);

        bool isLossless = bits.ReadBit() != 0;
        _isLosslessBlock = isLossless;
        _trace.Put(Tag.LosslessBit);
        _trace.Put(isLossless ? 1 : 0);
        if (isLossless)
        {
            // Only the form that was seen is read: without an extended header, two channels and 16 bits.
            return fill == 0 && p.Channels == 2 && p.SampleSize == 16 ? ReadLossless(members, length, size) : ProFault.LosslessForm;
        }

        int bands = p.BandEdges[size].Length - 1;
        if (_channels > 1 && !ReadTransform(members, bands))
        {
            return ProFault.ChannelTransform;
        }

        at = bits.Position;
        uint sent = 0;
        bool isAnySent = false;
        for (int i = 0; i < members; i++)
        {
            bool isSent = bits.ReadBit() != 0;
            _sends[i] = isSent;
            isAnySent |= isSent;
            if (isSent)
            {
                sent |= 1u << i;
            }
        }

        _trace.Put(Tag.CoefficientsSent);
        _trace.Put(bits.Position - at);
        _trace.Put(sent);
        Writer?.Add((int)sent);
        if (!isAnySent)
        {
            return ProFault.None;
        }

        at = bits.Position;
        bool hasCounts = bits.ReadBit() != 0;
        _hasCounts = hasCounts;
        int countWidth = BitOperations.Log2((uint)((length + 3) / 4)) + 1;
        bool isCountValid = true;
        for (int i = 0; i < members; i++)
        {
            _vectorCounts[i] = length;
            if (hasCounts)
            {
                _vectorCounts[i] = (int)bits.Read(countWidth) * 4;
                isCountValid &= _vectorCounts[i] <= length;
            }
        }

        _trace.Put(Tag.VectorCounts);
        _trace.Put(bits.Position - at);
        _trace.Put(hasCounts ? 1 : 0);
        if (hasCounts)
        {
            for (int i = 0; i < members; i++)
            {
                _trace.Put(_vectorCounts[i]);
            }

            tally.VectorCounted++;
        }

        if (!isCountValid)
        {
            return ProFault.VectorCount;
        }

        ReadQuantizationStep(members);
        return ReadScaleFactorsAndCoefficients(members, length, size, bands);
    }

    // A lossless subframe (docs/design/wma-pro-format.md, "Lossless subframes"): a head of 20 bits that has one known value, then for each channel a Rice parameter, the first sample
    // and a Rice code for each further one, the residual of a first-order predictor. The samples are the folded ones of the block, which the decoder unfolds without a transform.
    private ProFault ReadLossless(int members, int length, int size)
    {
        const int Head = 0x3F400;
        const int HeadBits = 20;
        const int Factor = 61;
        const int LargestSample = 1 << 23;
        Bits bits = _bits;
        int at = bits.Position;
        if ((int)bits.Read(HeadBits) != Head)
        {
            return ProFault.LosslessForm;
        }

        ProRecordWriter? writer = Writer;
        writer?.Set(_sizeAt, size | ProRecordWriter.IsLossless);
        _trace.Put(Tag.LosslessHead);
        _trace.Put(bits.Position - at);
        _trace.Put(Head);
        for (int i = 0; i < members; i++)
        {
            at = bits.Position;
            int k = (int)bits.Read(5);
            int first = (int)bits.Read(17);
            first = (first << 15) >> 15;
            writer?.Add(first);
            long previous = first;
            for (int n = 1; n < length; n++)
            {
                long q = 0;
                while (bits.Position < _limit && bits.ReadBit() != 0)
                {
                    q++;
                }

                long u = (q << k) | bits.Read(k);
                if (bits.Position > _limit)
                {
                    return ProFault.NeedsMoreBits;
                }

                long residual = (u & 1) != 0 ? -((u + 1) >> 1) : u >> 1;
                previous = (((Factor * previous) + 32) >> 6) + residual;
                if (previous is < -LargestSample or > LargestSample)
                {
                    return ProFault.LosslessSample;
                }

                writer?.Add((int)previous);
            }

            _trace.Put(Tag.LosslessChannel);
            _trace.Put(i);
            _trace.Put(bits.Position - at);
            _trace.Put(k);
            _trace.PutSigned(first);
        }

        tally.LosslessSubframes++;
        return ProFault.None;
    }

    // The upper band layer in the subframe's extended header, read after the coefficients, whose last lines it starts at. The record's mark that the header is not rebuilt is
    // taken back where the layer is read or the bits say there is none.
    private void ReadLayer(int members, int length, int size)
    {
        ProLayer layer = _layer;
        LayerResult result = LayerResult.NotRebuilt;
        bool isKnown = parameters.HasUpperBandLayer;
        if (_fill > 0 && isKnown)
        {
            Bits bits = _bits;
            int at = bits.Position;
            bits.Position = _fillAt;
            result = _layerReader.Read(bits, _fillAt + _fill, length, _ends.AsSpan(0, members), _sends.AsSpan(0, members), _isTransformed, layer);
            bits.Position = at;
        }

        tally.FrameLayer?.Add(result == LayerResult.Read && _fill > 0 ? (byte)0 : (byte)1);
        if (_fill == 0 || !isKnown)
        {
            return;
        }

        _trace.Put(Tag.Layer);
        _trace.Put((int)result);
        _trace.Put(_fill);
        if (result == LayerResult.NotRebuilt)
        {
            return;
        }

        ProRecordWriter? writer = Writer;
        writer?.Set(_sizeAt, size | (result == LayerResult.Read ? ProRecordWriter.HasLayer : 0));
        if (result == LayerResult.None)
        {
            return;
        }

        tally.LayerSubframes++;
        _trace.Put(layer.HeaderBits);
        int channels = 0;
        for (int i = 0; i < members; i++)
        {
            channels += layer.Count[i] > 0 ? 1 : 0;
        }

        _trace.Put(channels);
        Span<int> kinds = stackalloc int[4];
        for (int i = 0; i < members; i++)
        {
            int count = layer.Count[i];
            writer?.Add(layer.Start[i]);
            writer?.Add(count);
            if (count == 0)
            {
                continue;
            }

            kinds.Clear();
            foreach (ref readonly LayerBand band in layer.Bands[i].AsSpan(0, count))
            {
                kinds[(int)band.Kind]++;
                writer?.Add(band.From);
                writer?.Add(band.To);
                writer?.Add((int)band.Kind);
                writer?.Add(band.Level2);
                writer?.Add(band.Exponent);
                writer?.Add(band.IsInverted ? 1 : 0);
                writer?.Add(band.SourceAt);
                writer?.Add(band.NoiseLevel2);
                writer?.Add(band.NoiseAt);
            }

            tally.LayerCopies += kinds[(int)LayerBandKind.Copy];
            tally.LayerNoise += kinds[(int)LayerBandKind.Noise];
            tally.LayerCopiesWithNoise += kinds[(int)LayerBandKind.CopyWithNoise];
            tally.LayerQuiet += kinds[(int)LayerBandKind.Quiet];

            int top = layer.Bands[i][count - 1].To;
            int hertz = (int)((((long)parameters.SampleRate * top) + length) / (2L * length));
            tally.LayerLowestEnd = Math.Min(tally.LayerLowestEnd, hertz);
            tally.LayerHighestEnd = Math.Max(tally.LayerHighestEnd, hertz);
            _trace.Put(_members[i]);
            _trace.Put(layer.Bits[i]);
            _trace.Put(count);
            for (int k = 0; k < kinds.Length; k++)
            {
                _trace.Put(kinds[k]);
            }

            _trace.Put((((long)parameters.SampleRate * layer.Start[i]) + length) / (2L * length));
            _trace.Put(hertz);
        }
    }

    // The 32 kbit/s mode's parts in the subframe's extended header, read after the coefficients: the coding-domain extension starts at the first channel's last coded line, and the upper
    // band of the frame's last subframe covers tiles of the frame's region. Where a header holds a form that is not read, the frame is marked and nothing is guessed.
    private void ReadLowRate(ProLowRateReader state, int members, int length, int size, int start)
    {
        bool isFinal = start + length >= parameters.FrameLength;
        bool isCoded = false;
        bool isLayer = false;
        int headers = state.IsSuperframeStart ? 1 : 0;
        bool isSecondSent = members != 2 || _sends[1] || !_isFullTransform;
        if (_fill > 0)
        {
            Bits bits = _bits;
            int at = bits.Position;
            bits.Position = _fillAt;
            bool isRefused = state.Refusal != LowRateRefusal.None;
            state.Read(bits, _fillAt + _fill, length, start == 0, isFinal, _sends[0] || (members > 1 && _sends[1]), _ends[0], isSecondSent, _isCodingSeen,
                _tiles.AsSpan(0, _tileCount), _coding, out isCoded);
            if (isSecondSent)
            {
                state.RefuseSecondChannel();
            }

            bits.Position = at;
            tally.SuperframeHeaders += state.IsSuperframeStart && headers == 0 ? 1 : 0;
            isLayer = isCoded || (isFinal && state.HasUpper);
            if (!isRefused)
            {
                TraceLowRate(state, isCoded, isFinal, length, headers);
            }
        }
        else if (isSecondSent)
        {
            state.RefuseSecondChannel();
        }

        _isCodingSeen |= isCoded;
        for (int i = 0; i < _tileCount; i++)
        {
            if (_tiles[i].At >= start && _tiles[i].At < start + length)
            {
                _tiles[i].Coded = isCoded;
            }
        }

        tally.FrameLayer?.Add(isLayer ? (byte)0 : (byte)1);
        if (_fill == 0)
        {
            return;
        }

        ProRecordWriter? writer = Writer;
        writer?.Set(_sizeAt, size | (isCoded ? ProRecordWriter.HasCoding : 0));
        if (isLayer)
        {
            tally.LayerSubframes++;
        }

        if (!isCoded)
        {
            return;
        }

        writer?.Add(_coding.Start);
        writer?.Add(_coding.Count);
        for (int i = 0; i < _coding.Count; i++)
        {
            ref readonly LowRateBand band = ref _coding.Bands[i];
            writer?.Add(band.From);
            writer?.Add(band.To);
            writer?.Add((int)band.Kind);
            writer?.Add(band.Level);
            writer?.Add(band.Exponent);
            writer?.Add(band.IsInverted ? 1 : 0);
            writer?.Add(band.Vector);
            writer?.Add(band.NoiseVector);
            writer?.Add(band.NoiseLevel);
            CountBand(band.Kind);
        }

        CountEnd((int)((long)parameters.SampleRate * _coding.Bands[_coding.Count - 1].To / (2L * length)));
    }

    private void CountBand(LowRateKind kind)
    {
        switch (kind)
        {
            case LowRateKind.Copy:
                tally.LayerCopies++;
                break;
            case LowRateKind.Noise:
                tally.LayerNoise++;
                break;
            case LowRateKind.CopyWithNoise:
                tally.LayerCopiesWithNoise++;
                break;
            default:
                tally.LayerQuiet++;
                break;
        }
    }

    private void CountEnd(int hertz)
    {
        tally.LayerLowestEnd = Math.Min(tally.LayerLowestEnd, hertz);
        tally.LayerHighestEnd = Math.Max(tally.LayerHighestEnd, hertz);
    }

    private static int UpperHertz(int line) => line * ProLowRate.SampleRate / (2 * ProLowRate.TileLength);

    private void TraceLowRate(ProLowRateReader state, bool isCoded, bool isFinal, int length, int headers)
    {
        _trace.Put(Tag.LowRate);
        _trace.Put((int)state.Refusal);
        _trace.Put(_fill);
        if (state.Refusal != LowRateRefusal.None)
        {
            return;
        }

        _trace.Put(state.SuperframeBits);
        _trace.Put(state.IsSuperframeStart && headers == 0 ? 1 : 0);
        _trace.Put(state.StartLine);
        _trace.Put(state.StereoBits);
        bool hasStereo = isFinal && state.Stereo.IsPresent;
        _trace.Put(hasStereo ? 1 : 0);
        if (hasStereo)
        {
            _trace.Put(state.Stereo.AtTwice);
            _trace.Put(_tileCount);
        }

        _trace.Put(state.CodingBits);
        _trace.Put(isCoded ? 1 : 0);
        if (isCoded)
        {
            _trace.Put(_coding.Count);
            Span<int> kinds = stackalloc int[4];
            kinds.Clear();
            for (int i = 0; i < _coding.Count; i++)
            {
                kinds[(int)_coding.Bands[i].Kind]++;
            }

            for (int k = 0; k < kinds.Length; k++)
            {
                _trace.Put(kinds[k]);
            }

            _trace.Put(((long)parameters.SampleRate * _coding.Start) / (2L * length));
            _trace.Put(((long)parameters.SampleRate * _coding.Bands[_coding.Count - 1].To) / (2L * length));
        }

        _trace.Put(state.UpperBits);
        bool hasUpper = isFinal && state.HasUpper;
        _trace.Put(hasUpper ? 1 : 0);
        if (hasUpper)
        {
            LowRateUpper upper = state.Upper;
            int noise = 0;
            foreach (bool isNoise in upper.IsNoise)
            {
                noise += isNoise ? 1 : 0;
            }

            _trace.Put(upper.Count);
            _trace.Put(upper.RegionTiles);
            _trace.Put(upper.Start);
            _trace.Put(noise);
            _trace.Put(UpperHertz(upper.Start));
            _trace.Put(UpperHertz(ProLowRate.UpperEnd));
        }
    }

    // Closes a frame of the 32 kbit/s mode: the decoder's record of the stereo part and the upper band, the tallies, and the tiles that wait for the next frame.
    private void EndLowRateFrame(ProLowRateReader state, ProRecordWriter? writer)
    {
        LowRateStatus status = state.Refusal != LowRateRefusal.None ? LowRateStatus.Refused : state.IsIncomplete ? LowRateStatus.Incomplete : state.Status;
        if (status != LowRateStatus.Read)
        {
            tally.RefusedFrames++;
            if (tally.FirstRefusal == LowRateRefusal.None)
            {
                tally.FirstRefusal = state.Refusal;
            }
        }

        tally.BitsAfterUpper += state.HasBitsAfterUpper ? 1 : 0;
        writer?.Add((int)status | (state.IsRegionUnknownAtStart ? ProRecordWriter.IsRestart : 0));
        if (status is LowRateStatus.Read or LowRateStatus.Incomplete)
        {
            LowRateStereo stereo = state.Stereo;
            writer?.Add(stereo.IsPresent ? 1 : 0);
            if (stereo.IsPresent)
            {
                tally.ParametricStereoFrames++;
                writer?.Add(stereo.AtTwice);
                for (int b = 0; b < LowRateStereo.Bands; b++)
                {
                    writer?.Add(stereo.Levels[b]);
                }

                for (int b = 0; b < LowRateStereo.Bands; b++)
                {
                    writer?.Add(stereo.Correlations[b]);
                }

                for (int b = 0; b < LowRateStereo.Bands; b++)
                {
                    writer?.Add(stereo.Phases[b]);
                }
            }

            writer?.Add(state.HasUpper ? 1 : 0);
            if (state.HasUpper)
            {
                LowRateUpper upper = state.Upper;
                writer?.Add(upper.Count);
                writer?.Add(upper.RegionTiles);
                writer?.Add(upper.Start);
                for (int t = 0; t < upper.Count; t++)
                {
                    writer?.Add(upper.Tiles[t]);
                    writer?.Add(upper.Kinds[t]);
                    writer?.Add(upper.Firsts[t]);
                }

                for (int i = 0; i < upper.Count * LowRateUpper.Bands; i++)
                {
                    writer?.Add(upper.Values[i]);
                }

                for (int b = 0; b < LowRateUpper.Bands; b++)
                {
                    writer?.Add(upper.IsNoise[b] ? 1 : 0);
                    writer?.Add(upper.Exponent[b]);
                    writer?.Add(upper.IsInverted[b] ? 1 : 0);
                    writer?.Add(upper.Vector[b]);
                    CountBand(upper.IsNoise[b] ? LowRateKind.Noise : LowRateKind.Copy);
                }

                CountEnd(UpperHertz(ProLowRate.UpperEnd));
            }
        }

        tally.FrameStereo?.Add((status is LowRateStatus.Read or LowRateStatus.Incomplete) && state.Stereo.IsPresent ? (byte)0 : (byte)1);
        state.EndFrame(_tiles.AsSpan(0, _tileCount));
    }

    // A group of both channels of a stream of two channels, read without a fault.
    internal static bool IsPair(int size, bool isValid, int channels) => size == 2 && isValid && channels == 2;

    // The transform of such a pair is sum and difference, mid/side, where it is on in at least one band (onBands is -1 where it is off).
    internal static bool IsMidSide(int onBands) => onBands > 0;

    private bool ReadTransform(int members, int bands)
    {
        Bits bits = _bits;
        int at = bits.Position;
        _isFullTransform = false;
        bool isUnsupported = bits.ReadBit() != 0;
        if (isUnsupported)
        {
            _trace.Put(Tag.ChannelTransform);
            _trace.Put(bits.Position - at);
            _trace.Put(0);
            return false;
        }

        // The groups are traced after the total, which is known at the end.
        var groups = new List<(uint Mask, int Bits, int Bands)>(4);
        ProRecordWriter? writer = Writer;
        int groupsAt = writer?.Add(0) ?? 0;
        Span<int> matrix = stackalloc int[40];
        int matrixCount = 0;
        uint remaining = (1u << members) - 1;
        bool isValid = true;
        while (remaining != 0 && groups.Count < members)
        {
            int groupAt = bits.Position;
            int left = BitOperations.PopCount(remaining);
            uint group = remaining;
            if (left > 2)
            {
                group = 0;
                for (int i = 0; i < members; i++)
                {
                    if ((remaining & (1u << i)) != 0 && bits.ReadBit() != 0)
                    {
                        group |= 1u << i;
                    }
                }
            }

            int size = BitOperations.PopCount(group);
            bool isOn = false;
            int kind = 0;
            if (size == 2)
            {
                if (bits.ReadBit() == 0)
                {
                    isOn = true;
                    kind = ProRecordWriter.OnDefault;
                }
                else if (bits.ReadBit() != 0)
                {
                    isValid = false;
                }
            }
            else if (size > 2 && bits.ReadBit() != 0)
            {
                isOn = true;
                kind = ProRecordWriter.OnDefault;
                if (bits.ReadBit() != 0)
                {
                    kind = ProRecordWriter.OnMatrix;
                    int angles = size * (size - 1) / 2;
                    if (writer is null || angles + size > matrix.Length)
                    {
                        bits.Skip((angles * 6) + size);
                        matrixCount = -1;
                    }
                    else
                    {
                        for (int i = 0; i < angles; i++)
                        {
                            matrix[i] = (int)bits.Read(6);
                        }

                        for (int i = 0; i < size; i++)
                        {
                            matrix[angles + i] = bits.ReadBit();
                        }

                        matrixCount = angles + size;
                    }
                }
            }

            _isTransformed |= isOn && isValid && size == 2 && members == 2;
            int onBands = -1;
            uint bandMask = 0;
            if (isOn && isValid)
            {
                onBands = 0;
                if (bits.ReadBit() != 0)
                {
                    onBands = bands;
                    bandMask = (1u << bands) - 1;
                }
                else
                {
                    for (int b = 0; b < bands; b++)
                    {
                        int on = bits.ReadBit();
                        onBands += on;
                        bandMask |= (uint)on << b;
                    }
                }
            }

            _isFullTransform |= size == 2 && members == 2 && kind == ProRecordWriter.OnDefault && onBands == bands;
            groups.Add((group, bits.Position - groupAt, onBands));
            tally.Groups++;
            if (IsPair(size, isValid, parameters.Channels))
            {
                tally.PairGroups++;
                tally.MidSidePairs += IsMidSide(onBands) ? 1 : 0;
            }

            if (onBands >= 0)
            {
                tally.GroupsWithTransform++;
                tally.BandsTransformed += onBands;
                tally.BandsOfTransformedGroups += bands;
            }

            remaining &= ~group;
            if (!isValid)
            {
                break;
            }

            if (writer is not null)
            {
                writer.Add((int)group);
                writer.Add(isOn ? kind : 0);
                writer.Add((int)bandMask);
                if (isOn && kind == ProRecordWriter.OnMatrix)
                {
                    // More than 8 members cannot occur (a stream has at most 8 channels), so the matrix always fits.
                    for (int i = 0; i < matrixCount; i++)
                    {
                        writer.Add(matrix[i]);
                    }
                }
            }
            matrixCount = 0;
        }

        writer?.Set(groupsAt, groups.Count);
        _trace.Put(Tag.ChannelTransform);
        _trace.Put(bits.Position - at);
        _trace.Put(groups.Count + 1);
        foreach ((uint mask, int length, int on) in groups)
        {
            _trace.Put(mask);
            _trace.Put(length);
            _trace.Put(on + 1);
        }

        return isValid;
    }

    private void ReadQuantizationStep(int members)
    {
        ProParameters p = parameters;
        Bits bits = _bits;
        int at = bits.Position;
        long step = (90 * p.SampleSize) >> 4;
        int value = (int)bits.Read(6);
        if (value >= 32)
        {
            value -= 64;
        }

        step += value;
        if (value is 31 or -32)
        {
            long sum = 0;
            int last = -1;
            bool isStopped = false;
            while (_limit - bits.Position > 5)
            {
                last = (int)bits.Read(5);
                sum += last;
                if (last != 31)
                {
                    isStopped = true;
                    break;
                }
            }

            if (!isStopped)
            {
                sum += last >= 0 ? last : value;
            }

            step += value > 0 ? sum : -sum;
        }

        ProRecordWriter? writer = Writer;
        writer?.Add((int)Math.Clamp(step, int.MinValue, int.MaxValue));
        if (members > 1)
        {
            int k = (int)bits.Read(3);
            for (int i = 0; i < members; i++)
            {
                int modifier = 0;
                if (bits.ReadBit() != 0)
                {
                    modifier = (int)bits.Read(k) + 1;
                }

                writer?.Add(modifier);
            }
        }
        else
        {
            writer?.Add(0);
        }

        _trace.Put(Tag.QuantizationStep);
        _trace.Put(bits.Position - at);
        _trace.PutSigned(step);
        tally.MinStep = Math.Min(tally.MinStep, step);
        tally.MaxStep = Math.Max(tally.MaxStep, step);
        tally.FrameStep = Math.Max(tally.FrameStep, step);
    }

    private ProFault ReadScaleFactorsAndCoefficients(int members, int length, int size, int bands)
    {
        Bits bits = _bits;
        for (int i = 0; i < members; i++)
        {
            int c = _members[i];
            int at = bits.Position;
            bool isSent = _next[c] == 0 || bits.ReadBit() != 0;
            int mode = 2;
            int step = 0;
            bool isInvalid = false;
            ProRecordWriter? writer = Writer;
            if (isSent)
            {
                if (!_hasSet[c])
                {
                    mode = 0;
                    step = (int)bits.Read(2) + 1;
                    writer?.Add(0);
                    writer?.Add(step);
                    for (int b = 0; b < bands; b++)
                    {
                        int symbol = ProCodes.Scale.Read(bits);
                        writer?.Add(symbol - 60);
                    }
                }
                else
                {
                    mode = 1;
                    writer?.Add(1);
                    int changesAt = writer?.Add(0) ?? 0;
                    int changes = 0;
                    int index = 0;
                    while (index < bands)
                    {
                        int symbol = ProCodes.ScaleRl.Read(bits);
                        if (symbol == 1)
                        {
                            break;
                        }

                        int run;
                        int level;
                        bool isPositive;
                        if (symbol <= 0)
                        {
                            int escape = (int)bits.Read(14);
                            run = (escape >> 1) & 31;
                            level = escape >> 6;
                            isPositive = (escape & 1) != 0;
                        }
                        else
                        {
                            run = ProTables.ScaleRlRun[symbol];
                            level = ProTables.ScaleRlLevel[symbol];
                            isPositive = bits.ReadBit() != 0;
                        }

                        index += run;
                        if (index >= bands)
                        {
                            isInvalid = true;
                            break;
                        }

                        if (writer is not null)
                        {
                            writer.Add(index);
                            writer.Add(isPositive ? level : -level);
                            changes++;
                        }

                        index++;
                    }

                    writer?.Set(changesAt, changes);
                }

                _hasSet[c] = true;
            }
            else
            {
                writer?.Add(2);
            }

            _trace.Put(Tag.ScaleFactors);
            _trace.Put(i);
            _trace.Put(bits.Position - at);
            _trace.Put(mode);
            _trace.Put(step);
            if (isInvalid)
            {
                return ProFault.ScaleFactorRun;
            }

            if (_sends[i])
            {
                tally.FrameReuse.Add(mode == 2 ? (byte)0 : (byte)1);
                tally.CodedChannels++;
                if (mode != 2)
                {
                    tally.ScaleFactorsSent++;
                }

                if (mode == 1)
                {
                    tally.ScaleFactorDifferences++;
                }
            }
        }

        _reach = 0;
        for (int i = 0; i < members; i++)
        {
            if (!_sends[i])
            {
                continue;
            }

            if (bits.Position >= _limit)
            {
                Writer?.Reserve(length);
                continue;
            }

            ReadChannelCoefficients(i, length);
        }

        tally.FrameHertz.Add(_reach == 0 ? 0 : (int)((((long)parameters.SampleRate * _reach) + length) / (2L * length)));
        return ProFault.None;
    }

    private void ReadChannelCoefficients(int member, int length)
    {
        Bits bits = _bits;
        int at = bits.Position;
        int codebook = bits.ReadBit();
        if (codebook != 0)
        {
            tally.SecondCodebook++;
        }

        Vlc table = codebook == 0 ? ProCodes.Coefficient0 : ProCodes.Coefficient1;
        int vectorLimit = _vectorCounts[member];
        bool hasCounts = _hasCounts;
        int nonZero = 0;
        int escapes = 0;
        bool isDamaged = false;
        int position = 0;
        int zeros = 0;
        bool isSwitched = false;
        int zeroLimit = length >> 8;
        Span<int> values = stackalloc int[4];
        ProRecordWriter? writer = Writer;
        int lines = writer?.Reserve(length) ?? 0;
        int lastNonZero = 0;

        // As lastNonZero, but for values that are not 0: an escape may code the level 0, which does not move the start of the upper band layer.
        int lastValue = 0;
        while (position + 3 < vectorLimit && !isSwitched)
        {
            int code = ProCodes.Vector4.Read(bits);
            if (code <= 0)
            {
                for (int pair = 0; pair < 2; pair++)
                {
                    int code2 = ProCodes.Vector2.Read(bits);
                    if (code2 <= 0)
                    {
                        for (int single = 0; single < 2; single++)
                        {
                            int value = ProCodes.Vector1.Read(bits);
                            if (value == 100)
                            {
                                value = (int)Math.Min(100L + LargeValue(bits), int.MaxValue);
                            }

                            values[(pair * 2) + single] = value;
                        }
                    }
                    else
                    {
                        values[pair * 2] = ((code2 - 1) >> 4) & 15;
                        values[(pair * 2) + 1] = (code2 - 1) & 15;
                    }
                }
            }
            else
            {
                values[0] = ((code - 1) >> 12) & 15;
                values[1] = ((code - 1) >> 8) & 15;
                values[2] = ((code - 1) >> 4) & 15;
                values[3] = (code - 1) & 15;
            }

            for (int i = 0; i < 4; i++)
            {
                if (values[i] != 0)
                {
                    int isPositive = bits.ReadBit();
                    writer?.Set(lines + position + i, isPositive != 0 ? values[i] : -values[i]);
                    lastNonZero = Math.Max(lastNonZero, position + i + 1);
                    lastValue = lastNonZero;
                    nonZero++;
                    zeros = 0;
                }
                else if (++zeros > zeroLimit && !hasCounts)
                {
                    isSwitched = true;
                }
            }

            position += 4;
        }

        while (position < length)
        {
            int symbol = table.Read(bits);
            if (symbol == 1)
            {
                break;
            }

            int run;
            int level;
            if (symbol <= 0)
            {
                level = LargeValue(bits);
                escapes++;
                if (bits.ReadBit() == 0)
                {
                    run = 0;
                }
                else if (bits.ReadBit() == 0)
                {
                    run = (int)bits.Read(2) + 1;
                }
                else if (bits.ReadBit() == 0)
                {
                    run = (int)bits.Read(BitOperations.Log2((uint)(length - 1)) + 1) + 4;
                }
                else
                {
                    isDamaged = true;
                    break;
                }
            }
            else
            {
                run = codebook == 0 ? ProTables.Coefficient0Run[symbol] : ProTables.Coefficient1Run[symbol];
                level = codebook == 0 ? ProTables.Coefficient0Level[symbol] : ProTables.Coefficient1Level[symbol];
            }

            int sign = bits.ReadBit();
            position += run;
            if (position >= length)
            {
                isDamaged = true;
                break;
            }

            writer?.Set(lines + position, sign != 0 ? level : -level);
            lastNonZero = Math.Max(lastNonZero, position + 1);
            if (level != 0)
            {
                lastValue = position + 1;
            }

            nonZero++;
            position++;
        }

        _reach = Math.Max(_reach, lastNonZero);
        _ends[member] = lastValue;
        tally.NonZero += nonZero;
        tally.Escapes += escapes;
        tally.FrameNonZero += nonZero;
        tally.FrameEscapes += escapes;
        if (isDamaged)
        {
            tally.Damaged++;
        }

        _trace.Put(Tag.Coefficients);
        _trace.Put(member);
        _trace.Put(bits.Position - at);
        _trace.Put(nonZero);
        _trace.Put(escapes);
        _trace.Put(codebook);
        _trace.Put(isDamaged ? 1 : 0);
    }

    private static int LargeValue(Bits bits)
    {
        if (bits.ReadBit() == 0)
        {
            return (int)bits.Read(8);
        }

        if (bits.ReadBit() == 0)
        {
            return (int)bits.Read(16);
        }

        return bits.ReadBit() == 0 ? (int)bits.Read(24) : (int)bits.Read(31);
    }
}
