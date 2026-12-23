namespace Encspect.Formats.Wma;

// The upper band layer that low-bitrate files keep in the extended header's bits (docs/design/wma-pro-decoding.md, "The layer of low-bitrate files"; the syntax follows Tables 35, 37,
// 38 and 44 of Microsoft's patent US 7,885,819 B2, the values were found against Microsoft's decoder as a black box): the header of a subframe's layer and, per channel, its bands.
// Only what Microsoft's encoder was seen to write is read; anything else is NotRebuilt, never a guess. Integers only, so the walk computes the same on every platform.

internal enum LayerResult
{
    // The bits say that the subframe codes no layer.
    None,
    Read,

    // Header options or codes Microsoft's encoder was not seen to write, or the open silent-channel case.
    NotRebuilt,
}

internal enum LayerBandKind
{
    Copy,
    Noise,
    CopyWithNoise,
    Quiet,
}

// One band of a channel: its lines [From, To), its kind, its level (twice the level, since the lowest is -0.5), the shape and where it comes from.
internal struct LayerBand
{
    public int From;
    public int To;
    public LayerBandKind Kind;
    public int Level2;

    // 0, 1 and 2 for the exponents 0.5, 1 and 2.
    public int Exponent;
    public bool IsInverted;

    // The first line of the channel's coded lines a copy takes, or the first value of the noise table that noise and a quiet band take.
    public int SourceAt;

    // For a copy with noise: the level of the noise and the first value of the noise table it takes.
    public int NoiseLevel2;
    public int NoiseAt;
}

// The layer of one subframe: per member of the subframe its coded start line, the bands and the bits they take.
internal sealed class ProLayer
{
    public const int Members = 2;
    public const int MaxBands = 16;

    public int HeaderBits;
    public readonly int[] Start = new int[Members];
    public readonly int[] Count = new int[Members];
    public readonly int[] Bits = new int[Members];
    public readonly LayerBand[][] Bands = [new LayerBand[MaxBands], new LayerBand[MaxBands]];
}

// The state of the layer across the subframes of one frame: a frame's first coded subframe states the end of the layer and two more header values, which the later ones keep.
internal sealed class ProLayerReader(ProParameters parameters)
{
    // A level above this is outside what a stream of Microsoft's encoder holds (the highest first level code is 170, 120 dB), and is not rebuilt.
    public const int MaxLevel = 255;

    private const int Weights = 16;
    private static readonly int[] BandWeights = [1, 1, 2, 2, 4, 4, 4, 4, 8, 8, 8, 8, 8, 8, 8, 8];
    private static readonly Vlc FirstCodes = new(ProLayerTables.FirstCodes, ProLayerTables.FirstLengths);
    private static readonly Vlc DifferenceCodes = new(ProLayerTables.DifferenceCodes, ProLayerTables.DifferenceLengths);

    private bool _isBroken;
    private bool _hasEnd;
    private int _endIndex;
    private int _endChannels;
    private bool _hasNoiseHeader;
    private bool _hasOverlay;

    public void StartFrame()
    {
        _isBroken = false;
        _hasEnd = false;
        _hasNoiseHeader = false;
        _hasOverlay = false;
    }

    // The end of the layer in lines of a subframe of length lines: 32 steps between 4 kHz and half the sampling rate, the middle of step index, rounded down.
    public static int EndLine(int index, int rate, int length) =>
        (int)(length * ((64L * 8000) + (((2L * index) + 1) * (rate - 8000))) / (64L * rate));

    // Reads the layer of a subframe of length lines from the bits up to end (the extended header's fill bits). ends: per member the line after its last coded nonzero line;
    // sends: whether it sends coefficients; isTransformed: whether the pair's channel transform is on.
    public LayerResult Read(Bits bits, int end, int length, ReadOnlySpan<int> ends, ReadOnlySpan<bool> sends, bool isTransformed, ProLayer layer)
    {
        int at = bits.Position;
        if (end - at < 2 || bits.ReadBit() != 0)
        {
            return Fail();
        }

        if (bits.ReadBit() == 0)
        {
            return LayerResult.None;
        }

        if (_isBroken || ends.Length > ProLayer.Members)
        {
            return Fail();
        }

        // A channel takes part where it has a coded line; with the channel transform both do, from the larger of the two ends.
        Span<int> starts = stackalloc int[ProLayer.Members];
        starts.Clear();
        ends.CopyTo(starts);
        if (isTransformed && ends.Length == 2)
        {
            starts[0] = starts[1] = Math.Max(ends[0], ends[1]);
        }

        Span<int> channels = stackalloc int[ProLayer.Members];
        int count = 0;
        for (int i = 0; i < ends.Length; i++)
        {
            layer.Start[i] = starts[i];
            layer.Count[i] = 0;
            layer.Bits[i] = 0;
            if (starts[i] > 0)
            {
                channels[count++] = i;
            }
            else if (sends[i])
            {
                // A channel sent with no line: whether the sent bit or the lines decide whether it takes part is not known.
                return Fail();
            }
        }

        channels = channels[..count];
        if (count == 0)
        {
            return Fail();
        }

        if (!_hasEnd)
        {
            _endIndex = (int)bits.Read(5);
            if ((count > 1 && bits.ReadBit() != 0) || bits.Read(2) != 0)
            {
                return Fail();
            }

            _hasEnd = true;
            _endChannels = count;
        }
        else if (count > 1 && _endChannels == 1)
        {
            // A frame whose first coded layer has one channel and a later one two is not covered: whether the "one vector for both channels" bit belongs here is not known.
            return Fail();
        }

        // Split subframe.
        if (bits.ReadBit() != 0)
        {
            return Fail();
        }

        Span<int> flags = stackalloc int[ProLayer.Members];
        bool hasNoise = false;
        for (int i = 0; i < count; i++)
        {
            flags[i] = (int)bits.Read(3);
            hasNoise |= (flags[i] & 2) != 0;
        }

        if (hasNoise && !_hasNoiseHeader)
        {
            // Random noise vectors 0 and the threshold 3.
            if (bits.ReadBit() != 0 || bits.Read(2) != 3)
            {
                return Fail();
            }

            _hasNoiseHeader = true;
        }

        // Vector range and the two prediction flags.
        if (bits.Read(4) != 0)
        {
            return Fail();
        }

        for (int i = 0; i < count; i++)
        {
            if (bits.ReadBit() == 0)
            {
                return Fail();
            }

            if (!_hasOverlay)
            {
                if (bits.ReadBit() != 0)
                {
                    return Fail();
                }

                _hasOverlay = true;
            }
        }

        // Uniform and arbitrary bands, then the number of bands less 1 and, for two channels, that both use one configuration.
        if (bits.Read(2) != 0)
        {
            return Fail();
        }

        int bandCount = (int)bits.Read(4) + 1;
        if ((count > 1 && bits.ReadBit() == 0) || bits.Position > end)
        {
            return Fail();
        }

        layer.HeaderBits = bits.Position - at;
        int top = EndLine(_endIndex, parameters.SampleRate, length);
        int resolution = -1;
        int level = 0;
        int firstLevel = 0;
        bool hasFirst = false;
        for (int c = 0; c < count; c++)
        {
            int member = channels[c];
            int start = starts[member];
            if (start > top || top > length)
            {
                return Fail();
            }

            int from = bits.Position;
            int flag = flags[c];
            int weights = 0;
            for (int b = 0; b < bandCount; b++)
            {
                weights += BandWeights[b];
            }

            long unit = ((long)(top - start) << Weights) / weights;
            int edge = start;
            int before = 0;
            for (int b = 0; b < bandCount; b++)
            {
                before += BandWeights[b];
                int next = b == bandCount - 1 ? top : start + (int)((before * unit) >> Weights);
                ref LayerBand band = ref layer.Bands[member][b];
                band = default;
                band.From = edge;
                band.To = next;
                band.Exponent = 1;
                edge = next;

                if (!hasFirst)
                {
                    int first = FirstCodes.Read(bits);
                    if (first < 0)
                    {
                        return Fail();
                    }

                    level = firstLevel = 2 * ProLayerTables.FirstValues[first];
                    hasFirst = true;
                }
                else
                {
                    int difference = DifferenceCodes.Read(bits);
                    if (difference < 0)
                    {
                        return Fail();
                    }

                    level = (b == 0 ? firstLevel : level) + (4 * ProLayerTables.DifferenceValues[difference]) - 2;
                }

                level = Math.Max(level, -1);
                if (level > 2 * MaxLevel || bits.Position > end)
                {
                    return Fail();
                }

                band.Level2 = level;
                if (level < 2)
                {
                    band.Kind = LayerBandKind.Quiet;
                    continue;
                }

                band.Kind = bits.ReadBit() != 0 ? LayerBandKind.Noise
                    : (flag & 2) != 0 && bits.ReadBit() != 0 ? LayerBandKind.CopyWithNoise
                    : LayerBandKind.Copy;
                int places = start - (band.To - band.From) + 1;
                if (band.Kind != LayerBandKind.Noise && resolution < 0)
                {
                    resolution = (int)bits.Read(2);
                }

                if ((flag & 4) != 0 && band.Kind != LayerBandKind.CopyWithNoise)
                {
                    band.Exponent = bits.ReadBit() == 0 ? 0 : bits.ReadBit() == 0 ? 1 : 2;
                }

                if ((flag & 1) != 0)
                {
                    band.IsInverted = bits.ReadBit() != 0;
                }

                if (band.Kind == LayerBandKind.Noise)
                {
                    band.SourceAt = (4 * (int)bits.Read(6)) + 2;
                }
                else
                {
                    int width = places <= 1 ? 0 : Math.Min(6, 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(places - 1)));
                    int vector = (int)bits.Read(width);
                    if (places is > 1 and <= 64 && vector >= places)
                    {
                        return Fail();
                    }

                    band.SourceAt = places > 64 ? CopyStart(vector, resolution, places) : vector;
                }

                if (band.Kind == LayerBandKind.CopyWithNoise)
                {
                    band.NoiseAt = (4 * (int)bits.Read(6)) + 2;
                    int difference = DifferenceCodes.Read(bits);
                    if (difference < 0)
                    {
                        return Fail();
                    }

                    band.NoiseLevel2 = level + (4 * ProLayerTables.DifferenceValues[difference]) - 2;
                    if (band.NoiseLevel2 > 2 * MaxLevel)
                    {
                        return Fail();
                    }
                }

                if (bits.Position > end)
                {
                    return Fail();
                }
            }

            layer.Count[member] = bandCount;
            layer.Bits[member] = bits.Position - from;
        }

        return bits.Position == end ? LayerResult.Read : Fail();

        LayerResult Fail()
        {
            _isBroken = true;
            return LayerResult.NotRebuilt;
        }
    }

    // Where a copy of a band starts when more than 64 places are possible: the resolution says how wide a window below the layer the 6-bit vector spans.
    private static int CopyStart(int vector, int resolution, int places)
    {
        int window = resolution switch
        {
            0 => places,
            1 => Math.Max(places - (places >> 1), Math.Min(places, 64)),
            2 => Math.Min(places, 128),
            _ => Math.Min(places, 256),
        };
        return places - window + (window <= 64 ? vector : (int)(((((2L * vector) + 1) * window) + 64) / 128));
    }
}
