using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding;

// What one frame of the 32 kbit/s mode hands to the reconstruction: the coded channel's samples after the coding-domain extension, the tiles of the reconstruction domain, the stereo part
// and the upper band the frame's record holds, and which of its output to write (docs/design/wma-pro-decoding.md, "The 32 kbit/s mode").
internal sealed class LowRateInput
{
    public const int FrameLength = ProLowRate.FrameLength;

    public readonly float[] Mono = new float[FrameLength];
    public readonly byte[] Marks = new byte[FrameLength];
    public readonly (int At, int Size)[] Tiles = new (int, int)[2 * FrameLength / 128];
    public int TileCount;

    // The frame starts after lost state: its output and that of the frames after it differ from an undamaged decode for a while.
    public bool IsRestart;
    public bool HasStereo;
    public int AtTwice;
    public readonly int[] Levels = new int[LowRateStereo.Bands];
    public readonly int[] Correlations = new int[LowRateStereo.Bands];
    public readonly int[] Phases = new int[LowRateStereo.Bands];
    public bool HasUpper;
    public readonly LowRateUpper Upper = new();
    public long FirstSample;
    public int From;
    public int To;

    // Copies the tiles and the parts, not the signal, the marks or the positions.
    public void CopyTo(LowRateInput other)
    {
        Tiles.CopyTo(other.Tiles, 0);
        other.TileCount = TileCount;
        other.IsRestart = IsRestart;
        other.HasStereo = HasStereo;
        other.AtTwice = AtTwice;
        Levels.CopyTo(other.Levels, 0);
        Correlations.CopyTo(other.Correlations, 0);
        Phases.CopyTo(other.Phases, 0);
        other.HasUpper = HasUpper;
        LowRateUpper from = Upper;
        LowRateUpper to = other.Upper;
        to.Count = from.Count;
        to.Start = from.Start;
        to.RegionTiles = from.RegionTiles;
        from.Tiles.CopyTo(to.Tiles, 0);
        from.Kinds.CopyTo(to.Kinds, 0);
        from.Firsts.CopyTo(to.Firsts, 0);
        from.Values.CopyTo(to.Values, 0);
        from.IsNoise.CopyTo(to.IsNoise, 0);
        from.Exponent.CopyTo(to.Exponent, 0);
        from.IsInverted.CopyTo(to.IsInverted, 0);
        from.Vector.CopyTo(to.Vector, 0);
    }
}

// One frame of output the reconstruction completes.
internal sealed class LowRateOutput
{
    public readonly float[] Planar = new float[2 * ProLowRate.FrameLength];
    public readonly byte[] Marks = new byte[ProLowRate.FrameLength];
    public long FirstSample;
    public int From;
    public int To;
    public bool IsRestart;
}

// The second half of the mode's decoding: the coded channel's time signal goes into a second transform of tiles of 256 or 128 lines, where the upper band replaces lines; that signal goes
// into the same tiles again as complex lines, from which the stereo part makes both channels. Nothing delays the output, but a tile needs its successor's size and, for the stereo part,
// the next frame's parameters, so a frame's output is complete two frames later. The arithmetic of the filters and gains is in double precision, the transforms in single.
internal sealed class ProLowRateSynthesis
{
    private const int F = ProLowRate.FrameLength;
    private const int Ring = 8 * F;
    private const int Mask = Ring - 1;
    private const int TileRing = 256;
    private const int Slots = 4;
    private const int Lines = ProLowRate.TileLength;
    private const int LargestPower = 25;
    private const int LargestLevel = 27;

    // The levels of bands are clamped to what stays far inside the floats: a single line at full scale in a block of 2,048 is about 150 dB.
    private const double LargestDecibels = 160;
    private const int Sections = 3;
    private const double Tiny = 1e-30;

    private static readonly double[] SectionGain = [0.7, 0.6, 0.5];
    private static readonly double[] SectionSlope = [-1.2, -1.6, 1.2];
    private static readonly double Half = Math.Sqrt(0.5);
    private static readonly double Root2 = Math.Sqrt(2);

    private struct Tile
    {
        public long At;
        public int Size;
        public long Frame;
        public long Owner;
    }

    private readonly float[] _coded = new float[Ring];
    private readonly float[] _upper = new float[Ring];
    private readonly float[] _left = new float[Ring];
    private readonly float[] _right = new float[Ring];
    private long _upperCleared;
    private long _leftCleared;
    private long _rightCleared;

    private readonly LowRateInput[] _slots = new LowRateInput[Slots];
    private readonly Tile[] _tiles = new Tile[TileRing];
    private long _tileCount;
    private long _upperDone;
    private long _frames;
    private long _finished;

    // The first output position that needs a frame that is lost after the last one (CutAtGap).
    private long _cut = long.MaxValue;

    // The first tile of the region of the upper band of each slot's frame, and the levels and passed noise of the frame whose region is being done.
    private readonly long[] _regionStart = new long[Slots];
    private readonly double[] _levels = new double[LowRateUpper.MaxTiles * LowRateUpper.Bands];
    private readonly int[] _passed = new int[LowRateUpper.Bands];
    private int _firstSize;

    // Transforms of 128 and 256 lines and their windows' slopes.
    private readonly InverseMdct[] _inverse = new InverseMdct[2];
    private readonly InverseMdct[] _forward = new InverseMdct[2];
    private readonly float[][] _rise = new float[2][];

    private readonly float[] _block = new float[2 * Lines];
    private readonly float[] _other = new float[2 * Lines];
    private readonly float[] _window = new float[2 * Lines];
    private readonly float[] _real = new float[Lines];
    private readonly float[] _imaginary = new float[Lines];
    private readonly float[] _reversed = new float[Lines];
    private readonly double[] _source = new double[Lines];
    private readonly double[] _band = new double[Lines];

    private readonly double[] _midReal = new double[Lines];
    private readonly double[] _midImaginary = new double[Lines];
    private readonly double[] _directReal = new double[Lines];
    private readonly double[] _directImaginary = new double[Lines];
    private readonly double[] _secondReal = new double[Lines];
    private readonly double[] _secondImaginary = new double[Lines];
    private readonly double[] _gridReal = new double[Lines];
    private readonly double[] _gridImaginary = new double[Lines];
    private readonly double[][] _outReal = [new double[Lines], new double[Lines]];
    private readonly double[][] _outImaginary = [new double[Lines], new double[Lines]];
    private readonly double[] _ratio = new double[LowRateStereo.Bands];
    private readonly double[] _correlation = new double[LowRateStereo.Bands];
    private readonly double[] _phase = new double[LowRateStereo.Bands];
    private readonly AllPass[] _filters = [new(), new()];

    // The all-pass angle of every line and section.
    private static readonly double[] AngleCos = Angles(isCos: true);
    private static readonly double[] AngleSin = Angles(isCos: false);

    public ProLowRateSynthesis()
    {
        for (int i = 0; i < Slots; i++)
        {
            _slots[i] = new LowRateInput();
        }

        for (int k = 0; k < 2; k++)
        {
            int size = 128 << k;
            _inverse[k] = new InverseMdct(2 * size, (float)(-2.0 / size / 32768));
            _forward[k] = new InverseMdct(2 * size, -32768f);
            _rise[k] = new float[size];
            for (int i = 0; i < size; i++)
            {
                DetMath.SinCos((2 * i) + 1, 8 * size, out double sin, out _);
                _rise[k][i] = (float)sin;
            }
        }
    }

    private static double[] Angles(bool isCos)
    {
        var values = new double[Sections * Lines];
        int[] edges = ProLowRate.StereoEdges;
        for (int b = 0; b + 1 < edges.Length; b++)
        {
            int middle = (edges[b] + edges[b + 1]) / 2;
            for (int s = 0; s < Sections; s++)
            {
                double angle = Math.PI * (1 + (SectionSlope[s] * middle / Lines));
                double value = isCos ? DetMath.Cos(angle) : DetMath.Sin(angle);
                for (int x = edges[b]; x < edges[b + 1]; x++)
                {
                    values[(s * Lines) + x] = value;
                }
            }
        }

        return values;
    }

    public void Reset()
    {
        Array.Clear(_coded);
        _upperCleared = 0;
        _leftCleared = 0;
        _rightCleared = 0;
        Array.Clear(_upper);
        Array.Clear(_left);
        Array.Clear(_right);
        _tileCount = 0;
        _upperDone = 0;
        _frames = 0;
        _finished = 0;
        _cut = long.MaxValue;
        _filters[0].Clear();
        _filters[1].Clear();
    }

    public bool IsEmpty => _frames == _finished;

    // The frame the next Push takes, to be filled.
    public LowRateInput Next => _slots[(int)(_frames % Slots)];

    // A refused frame: marks it and the frame before it, whose output depends on it, and since a refusal is often the first sign of damage in that frame before, also the end of the
    // frame two before, which depends on that one.
    public void MarkNeighbors(byte mark)
    {
        long before = _frames - 2;
        if (before >= _finished)
        {
            byte[] marks = _slots[(int)(before % Slots)].Marks;
            for (int i = (int)Math.Clamp(FirstDependent(_frames - 1) - (before * F), 0, F); i < marks.Length; i++)
            {
                if (marks[i] == 0)
                {
                    marks[i] = mark;
                }
            }
        }

        for (long f = Math.Max(_finished, _frames - 1); f <= _frames; f++)
        {
            byte[] marks = _slots[(int)(f % Slots)].Marks;
            for (int i = 0; i < marks.Length; i++)
            {
                if (marks[i] == 0)
                {
                    marks[i] = mark;
                }
            }
        }
    }

    // Takes the frame in Next; true where that completes a frame of output.
    public bool Push(LowRateOutput output)
    {
        LowRateInput frame = Next;
        long index = _frames++;
        long start = index * F;
        for (int i = 0; i < F; i++)
        {
            _coded[(int)((start + i) & Mask)] = frame.Mono[i];
        }

        _filters[0].Flush();
        _filters[1].Flush();
        for (int i = 0; i < frame.TileCount; i++)
        {
            (int at, int size) = frame.Tiles[i];
            long owner = ProLowRate.IsOfFrame(at, size) ? index : index + 1;
            _tiles[_tileCount++ % TileRing] = new Tile { At = start + at, Size = size, Frame = index, Owner = owner };
        }

        ApplyUpper(index - 1);
        if (index < 2)
        {
            return false;
        }

        Finish(index - 2, output);
        return true;
    }

    // Frames are lost after the last one pushed.
    public void CutAtGap()
    {
        if (_frames > 0 && _cut == long.MaxValue)
        {
            _cut = FirstDependent(_frames);
        }
    }

    // The first output position that needs the frame of this number or one after it: the tiles whose window reaches beyond it belong to that frame's upper band and read its coded
    // signal, and every output tile whose window meets theirs depends on both.
    private long FirstDependent(long frames)
    {
        long oldest = Math.Max(0, _tileCount - TileRing);
        long beyond = long.MaxValue;
        for (long i = _tileCount - 1; i >= oldest && _tiles[i % TileRing].Owner >= frames; i--)
        {
            Tile tile = _tiles[i % TileRing];
            beyond = tile.At + (F / 2) - (tile.Size / 2);
        }

        if (beyond == long.MaxValue)
        {
            return frames * F;
        }

        for (long i = oldest; i < _tileCount; i++)
        {
            Tile tile = _tiles[i % TileRing];
            long place = tile.At + (F / 2) - (tile.Size / 2);
            if (place + (2 * tile.Size) > beyond)
            {
                return place;
            }
        }

        return frames * F;
    }

    private void MarkCut(byte[] marks, long first, int count)
    {
        for (int i = (int)Math.Clamp(_cut - first, 0, count); i < count; i++)
        {
            marks[i] = 1;
        }
    }

    // At the end of the stream or before a gap: the frames that wait, one at a time (false when none is left). The coded signal and the upper band's signal count as 0 beyond the last frame.
    public bool Flush(LowRateOutput output)
    {
        if (IsEmpty)
        {
            return false;
        }

        long end = _frames * F;
        if (_upperDone < _tileCount)
        {
            for (int i = 0; i < 3 * F; i++)
            {
                _coded[(int)((end + i) & Mask)] = 0;
            }

            ApplyUpper(_frames);
            ClearUpper(end + (3 * F));
            for (int i = 0; i < 3 * F; i++)
            {
                _upper[(int)((end + i) & Mask)] = 0;
            }
        }

        Finish(_finished, output);
        return true;
    }

    // The samples the channels' synthesis adds after the last frame, for the tail of the stream.
    public void Tail(LowRateOutput output, int count)
    {
        long end = _frames * F;
        Read(end, count, output);
        Array.Clear(output.Marks, 0, count);
        MarkCut(output.Marks, end, count);
        output.FirstSample = 0;
        output.From = 0;
        output.To = count;
        output.IsRestart = false;
    }

    private void ClearUpper(long to)
    {
        for (; _upperCleared < to; _upperCleared++)
        {
            _upper[(int)(_upperCleared & Mask)] = 0;
        }
    }

    // Puts the tiles whose frame of the upper band is at most last into the reconstruction domain.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ApplyUpper(long last)
    {
        while (_upperDone < _tileCount)
        {
            ref Tile tile = ref _tiles[_upperDone % TileRing];
            if (tile.Owner > last)
            {
                return;
            }

            int size = tile.Size;
            int k = size == 128 ? 0 : 1;
            long place = tile.At + (F / 2) - (size / 2);
            BuildWindow(_upperDone, size);
            for (int i = 0; i < 2 * size; i++)
            {
                _block[i] = _coded[(int)((place + i) & Mask)] * _window[i];
            }

            _forward[k].Forward(_block.AsSpan(0, 2 * size), _real);
            long previousOwner = _upperDone > 0 ? _tiles[(_upperDone - 1) % TileRing].Owner : -1;
            if (previousOwner != tile.Owner)
            {
                _regionStart[(int)(tile.Owner % Slots)] = _upperDone;
            }

            LowRateInput owner = _slots[(int)(tile.Owner % Slots)];
            if (tile.Owner < _frames && owner.HasUpper)
            {
                AddUpper(owner.Upper, (int)(_upperDone - _regionStart[(int)(tile.Owner % Slots)]), size);
            }

            _inverse[k].Transform(_real.AsSpan(0, size), _block);
            ClearUpper(place + (2 * size));
            for (int i = 0; i < 2 * size; i++)
            {
                _upper[(int)((place + i) & Mask)] += _block[i] * _window[i];
            }

            _upperDone++;
        }
    }

    // The window of tile index: slopes of the sine window follow the smaller neighbor, as in the ordinary transform.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void BuildWindow(long index, int size)
    {
        int before = index > 0 ? _tiles[(index - 1) % TileRing].Size : size;
        int after = index + 1 < _tileCount ? _tiles[(index + 1) % TileRing].Size : size;
        int rising = Math.Min(before, size);
        int falling = Math.Min(size, after);
        float[] w = _window;
        for (int i = 0; i < 2 * size; i++)
        {
            w[i] = 1;
        }

        int start = (size - rising) / 2;
        float[] rise = _rise[rising == 128 ? 0 : 1];
        for (int i = 0; i < start; i++)
        {
            w[i] = 0;
        }

        for (int i = 0; i < rising; i++)
        {
            w[start + i] = rise[i];
        }

        int end = (size - falling) / 2;
        float[] fall = _rise[falling == 128 ? 0 : 1];
        for (int i = 0; i < falling; i++)
        {
            w[size + end + i] = fall[falling - 1 - i];
        }

        for (int i = size + end + falling; i < 2 * size; i++)
        {
            w[i] = 0;
        }
    }

    // The upper band of one covered tile of the region (place in the region), over the lines in _real.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void AddUpper(LowRateUpper upper, int place, int size)
    {
        int covered = -1;
        for (int i = 0; i < upper.Count; i++)
        {
            if (upper.Tiles[i] == place)
            {
                covered = i;
                break;
            }
        }

        if (covered < 0)
        {
            return;
        }

        if (covered == 0)
        {
            Levels(upper);
            Array.Clear(_passed);
            _firstSize = size;
        }

        int start = upper.Start * size / Lines;
        int top = ProLowRate.UpperEnd * size / Lines;
        Span<int> edges = stackalloc int[LowRateUpper.Bands + 1];
        ProLowRate.Edges(start, top, LowRateUpper.Bands, edges);
        int firstStart = upper.Start * _firstSize / Lines;
        Span<int> firstEdges = stackalloc int[LowRateUpper.Bands + 1];
        ProLowRate.Edges(firstStart, ProLowRate.UpperEnd * _firstSize / Lines, LowRateUpper.Bands, firstEdges);
        for (int x = 0; x < size; x++)
        {
            _source[x] = _real[x];
        }

        for (int b = 0; b < LowRateUpper.Bands; b++)
        {
            int from = edges[b];
            int width = edges[b + 1] - from;
            Span<double> target = _band.AsSpan(0, width);
            if (upper.IsNoise[b])
            {
                Noise((4 * upper.Vector[b]) + 2 + _passed[b], target);
            }
            else
            {
                int starts = firstStart + 1 - (firstEdges[b + 1] - firstEdges[b]);
                int position = starts <= 64 ? upper.Vector[b] : (int)((((2L * upper.Vector[b]) + 1) * starts + 64) / 128);
                position = Math.Max(0, position * size / _firstSize);
                Copy(position, start, target);
            }

            Shape(target, upper.Exponent[b], upper.IsInverted[b]);
            Scale(target, _levels[(covered * LowRateUpper.Bands) + b]);
            for (int x = 0; x < width; x++)
            {
                _real[from + x] = (float)target[x];
            }

            _passed[b] += width;
        }

        Array.Clear(_real, edges[LowRateUpper.Bands], size - edges[LowRateUpper.Bands]);
    }

    private void Copy(int position, int below, Span<double> target)
    {
        for (int i = 0; i < target.Length; i++)
        {
            target[i] = position + i < below ? _source[position + i] : 0;
        }
    }

    private static void Noise(int first, Span<double> target)
    {
        ReadOnlySpan<float> noise = ProLayerNoise.Values;
        for (int i = 0; i < target.Length; i++)
        {
            target[i] = first + i < noise.Length ? noise[first + i] : 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Shape(Span<double> x, int exponent, bool isInverted)
    {
        if (exponent == 0)
        {
            for (int i = 0; i < x.Length; i++)
            {
                x[i] = x[i] < 0 ? -Math.Sqrt(-x[i]) : Math.Sqrt(x[i]);
            }
        }
        else if (exponent == 2)
        {
            for (int i = 0; i < x.Length; i++)
            {
                x[i] *= Math.Abs(x[i]);
            }
        }

        if (isInverted)
        {
            for (int i = 0; i < x.Length; i++)
            {
                x[i] = -x[i];
            }
        }
    }

    // Scales the lines to an RMS of level dB; lines that are all 0 stay.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Scale(Span<double> x, double level)
    {
        double sum = 0;
        for (int i = 0; i < x.Length; i++)
        {
            sum += x[i] * x[i];
        }

        if (!(sum > 0))
        {
            return;
        }

        double gain = Amplitude(level) / Math.Sqrt(sum / x.Length);
        for (int i = 0; i < x.Length; i++)
        {
            x[i] *= gain;
        }
    }

    // 10^(level / 20), the level held to what the codes of a stream that decodes can mean.
    public static double Amplitude(double level) => DetMath.Exp(Math.Clamp(level, -600, LargestDecibels) * (2.302585092994046 / 20));

    // The levels in dB of the covered tiles' six bands, from the values in steps of 3 dB: a difference is from the band's last level that is not interpolated, and the line between two
    // levels runs over the places of the tiles in the frame's region, those the part does not cover included.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Levels(LowRateUpper upper)
    {
        double[] levels = _levels;
        int count = upper.Count;
        const int B = LowRateUpper.Bands;
        for (int b = 0; b < B; b++)
        {
            int point = 0;
            for (int t = 0; t < count; t++)
            {
                int value = upper.Values[(t * B) + b];
                if (upper.Kinds[t] == LowRateUpper.Interpolated && value == LowRateUpper.NoValue)
                {
                    continue;
                }

                double level = upper.Kinds[t] == LowRateUpper.Own
                    ? b > 0 ? levels[(t * B) + b - 1] + value : upper.Firsts[t]
                    : levels[(point * B) + b] + value;
                double from = levels[(point * B) + b];
                for (int u = point; u <= t; u++)
                {
                    levels[(u * B) + b] = t == 0 || u == t ? level
                        : from + ((upper.Tiles[u] - upper.Tiles[point]) * (level - from) / (upper.Tiles[t] - upper.Tiles[point]));
                }

                point = t;
            }

            for (int u = point + 1; u < count; u++)
            {
                levels[(u * B) + b] = levels[(point * B) + b];
            }
        }

        for (int i = 0; i < count * B; i++)
        {
            levels[i] *= 3;
        }
    }

    // The stereo part over the tiles of frame index and the output of its positions.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Finish(long index, LowRateOutput output)
    {
        LowRateInput frame = _slots[(int)(index % Slots)];
        long first = _upperDone;
        while (first > 0 && _tiles[(first - 1) % TileRing].Frame >= index)
        {
            first--;
        }

        for (long i = first; i < _tileCount && _tiles[i % TileRing].Frame <= index; i++)
        {
            Tile tile = _tiles[i % TileRing];
            if (tile.Frame != index)
            {
                continue;
            }

            Transforms(i, tile, frame);
        }

        long start = index * F;
        ClearChannel(_left, ref _leftCleared, start + F);
        ClearChannel(_right, ref _rightCleared, start + F);
        Read(start, F, output);
        frame.Marks.CopyTo(output.Marks, 0);
        MarkCut(output.Marks, start, F);
        output.FirstSample = frame.FirstSample;
        output.From = frame.From;
        output.To = frame.To;
        output.IsRestart = frame.IsRestart;
        _finished = index + 1;
    }

    private void Read(long start, int count, LowRateOutput output)
    {
        ClearChannel(_left, ref _leftCleared, start + count);
        ClearChannel(_right, ref _rightCleared, start + count);
        for (int i = 0; i < count; i++)
        {
            output.Planar[i] = _left[(int)((start + i) & Mask)];
            output.Planar[F + i] = _right[(int)((start + i) & Mask)];
        }
    }

    private static void ClearChannel(float[] ring, ref long cleared, long to)
    {
        for (; cleared < to; cleared++)
        {
            ring[(int)(cleared & Mask)] = 0;
        }
    }

    // One tile: complex lines of the upper band's signal, the channels made from them, and their synthesis.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Transforms(long index, Tile tile, LowRateInput frame)
    {
        int size = tile.Size;
        int k = size == 128 ? 0 : 1;
        long place = tile.At + (F / 2) - (size / 2);
        BuildWindow(index, size);
        for (int i = 0; i < 2 * size; i++)
        {
            float x = _upper[(int)((place + i) & Mask)] * _window[i];
            _block[i] = x;
            _other[i] = (i & 1) == 0 ? x : -x;
        }

        _forward[k].Forward(_block.AsSpan(0, 2 * size), _real);
        _forward[k].Forward(_other.AsSpan(0, 2 * size), _reversed);
        for (int x = 0; x < size; x++)
        {
            _midReal[x] = _real[x];
            _midImaginary[x] = _reversed[size - 1 - x];
        }

        if (frame.HasStereo)
        {
            Stereo(index, tile, frame);
        }
        else
        {
            for (int c = 0; c < 2; c++)
            {
                Array.Copy(_midReal, _outReal[c], size);
                Array.Copy(_midImaginary, _outImaginary[c], size);
            }
        }

        Synthesize(_left, ref _leftCleared, 0, k, size, place);
        Synthesize(_right, ref _rightCleared, 1, k, size, place);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Synthesize(float[] ring, ref long cleared, int channel, int k, int size, long place)
    {
        double[] real = _outReal[channel];
        double[] imaginary = _outImaginary[channel];
        for (int x = 0; x < size; x++)
        {
            _real[x] = (float)real[x];
            _reversed[x] = (float)imaginary[size - 1 - x];
        }

        _inverse[k].Transform(_real.AsSpan(0, size), _block);
        _inverse[k].Transform(_reversed.AsSpan(0, size), _other);
        ClearChannel(ring, ref cleared, place + (2 * size));
        for (int i = 0; i < 2 * size; i++)
        {
            float second = (i & 1) == 0 ? _other[i] : -_other[i];
            ring[(int)((place + i) & Mask)] += 0.5f * (_block[i] + second) * _window[i];
        }
    }

    // The parameters of tile index: on straight lines between the sets of the frames around it that have one, and the values of the nearest set before the first and after the last.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Parameters(long index, Tile tile, LowRateInput frame)
    {
        double at = TileOfFrame(index, tile.Frame) + 0.5;
        double own = frame.AtTwice / 2.0;
        LowRateInput? other = null;
        long otherFrame;
        double otherAt;
        if (at >= own)
        {
            otherFrame = tile.Frame + 1;
            LowRateInput next = _slots[(int)(otherFrame % Slots)];
            if (otherFrame < _frames && next.HasStereo)
            {
                other = next;
            }
        }
        else
        {
            otherFrame = tile.Frame - 1;
            if (otherFrame >= 0 && _slots[(int)(otherFrame % Slots)] is { HasStereo: true } previous)
            {
                other = previous;
            }
        }

        otherAt = other is null ? 0 : other.AtTwice / 2.0 + (otherFrame > tile.Frame ? frame.TileCount : -other.TileCount);
        double f = other is null ? 0 : (at - own) / (otherAt - own);
        for (int b = 0; b < LowRateStereo.Bands; b++)
        {
            double level = Ratio(frame.Levels[b]);
            double correlation = 1 - (frame.Correlations[b] / 10.0);
            double phase = frame.Phases[b] > 4 ? frame.Phases[b] - 8 : frame.Phases[b];
            if (other is not null)
            {
                double turn = (other.Phases[b] > 4 ? other.Phases[b] - 8 : other.Phases[b]) - phase;
                turn = turn > 4 ? turn - 8 : turn < -4 ? turn + 8 : turn;
                level += f * (Ratio(other.Levels[b]) - level);
                correlation += f * (1 - (other.Correlations[b] / 10.0) - correlation);
                phase += f * turn;
            }

            _ratio[b] = level;
            _correlation[b] = correlation;
            _phase[b] = phase;
        }
    }

    private static double Ratio(int level) => DetMath.Exp(Math.Clamp(level, -LargestLevel, LargestLevel) * (2.302585092994046 / 10));

    private int TileOfFrame(long index, long frame)
    {
        int n = 0;
        while (index - n - 1 >= 0 && _tiles[(index - n - 1) % TileRing].Frame == frame)
        {
            n++;
        }

        return n;
    }

    // Both channels' complex lines from the coded channel's ("Stereo part"): each the coded lines times the band's gain and angle, plus or minus the second signal of those lines.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Stereo(long index, Tile tile, LowRateInput frame)
    {
        int size = tile.Size;
        Parameters(index, tile, frame);
        for (int c = 0; c < 2; c++)
        {
            for (int b = 0; b < LowRateStereo.Bands; b++)
            {
                int from = ProLowRate.StereoEdges[b] * size / Lines;
                int end = ProLowRate.StereoEdges[b + 1] * size / Lines;
                if (end == from)
                {
                    continue;
                }

                double l = _ratio[b];
                double corr = _correlation[b];
                double angle = -Math.PI / 4 * _phase[b];
                double sine = DetMath.Sin(angle);
                double cosine = DetMath.Cos(angle);
                sine = Math.Abs(sine) < 1e-9 ? 0 : sine;
                double along = l + (corr * cosine);
                along = Math.Abs(along) < 1e-9 ? 0 : along;
                double power = Math.Min(4 * l * l / Math.Max((l * l) + 1 + (2 * l * corr * cosine), 1e-9), LargestPower * l);
                double scale = Math.Sqrt(power / ((l * l) + (2 * l * corr) + 1));
                double second = Math.Sqrt(Math.Max(0, 1 - (corr * corr)));
                double across = corr * sine;
                double norm = Math.Sqrt((along * along) + (across * across));
                double turnReal = norm > 0 ? along / norm : 1;
                double turnImaginary = norm > 0 ? across / norm : 0;
                double share = l + corr;
                if (c == 1)
                {
                    share = (1 / l) + corr;
                    double real = (turnReal * cosine) + (turnImaginary * sine);
                    double imaginary = (turnImaginary * cosine) - (turnReal * sine);
                    turnReal = real;
                    turnImaginary = imaginary;
                    second = -second;
                }

                double gainReal = scale * share * turnReal;
                double gainImaginary = scale * share * turnImaginary;
                double mix = second / share;
                for (int x = from; x < end; x++)
                {
                    _directReal[x] = (_midReal[x] * gainReal) - (_midImaginary[x] * gainImaginary);
                    _directImaginary[x] = (_midReal[x] * gainImaginary) + (_midImaginary[x] * gainReal);
                    _secondReal[x] = mix;
                }
            }

            double[] outReal = _outReal[c];
            double[] outImaginary = _outImaginary[c];
            Array.Copy(_secondReal, outImaginary, size);
            Decorrelate(_filters[c], size);
            for (int x = 0; x < size; x++)
            {
                double mix = outImaginary[x];
                outReal[x] = _directReal[x] + (mix * _secondReal[x]);
                outImaginary[x] = _directImaginary[x] + (mix * _secondImaginary[x]);
            }
        }
    }

    // The second signal of the direct lines, into _secondReal and _secondImaginary: the tile before, through up to three all-pass sections per line, then scaled down where it is
    // stronger than the band. Tiles of 128 lines are spread to 256 and folded back.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Decorrelate(AllPass filter, int size)
    {
        if (size == Lines)
        {
            Array.Copy(_directReal, _gridReal, Lines);
            Array.Copy(_directImaginary, _gridImaginary, Lines);
        }
        else
        {
            for (int x = 0; x < size; x++)
            {
                int next = Math.Min(x + 1, size - 1);
                _gridReal[2 * x] = Root2 * _directReal[x];
                _gridImaginary[2 * x] = Root2 * _directImaginary[x];
                _gridReal[(2 * x) + 1] = Half * (_directReal[x] + _directReal[next]);
                _gridImaginary[(2 * x) + 1] = Half * (_directImaginary[x] + _directImaginary[next]);
            }
        }

        filter.Run(_gridReal, _gridImaginary);
        if (size == Lines)
        {
            Array.Copy(_gridReal, _secondReal, Lines);
            Array.Copy(_gridImaginary, _secondImaginary, Lines);
        }
        else
        {
            for (int x = 0; x < size; x++)
            {
                _secondReal[x] = Root2 * (_gridReal[2 * x] + _gridReal[(2 * x) + 1]);
                _secondImaginary[x] = Root2 * (_gridImaginary[2 * x] + _gridImaginary[(2 * x) + 1]);
            }
        }

        for (int b = 0; b < LowRateStereo.Bands; b++)
        {
            int from = ProLowRate.StereoEdges[b] * size / Lines;
            int end = ProLowRate.StereoEdges[b + 1] * size / Lines;
            double direct = 0;
            double second = 0;
            for (int x = from; x < end; x++)
            {
                direct += (_directReal[x] * _directReal[x]) + (_directImaginary[x] * _directImaginary[x]);
                second += (_secondReal[x] * _secondReal[x]) + (_secondImaginary[x] * _secondImaginary[x]);
            }

            double gain = Math.Min(1, Math.Sqrt(direct / Math.Max(second, Tiny)));
            for (int x = from; x < end; x++)
            {
                _secondReal[x] *= gain;
                _secondImaginary[x] *= gain;
            }
        }
    }

    // The state of one channel's all-pass sections: the previous tile's lines and, per section, its inputs and outputs of up to three tiles back.
    private sealed class AllPass
    {
        private const int Depth = 3;

        private readonly double[] _previousReal = new double[Lines];
        private readonly double[] _previousImaginary = new double[Lines];
        private readonly double[] _state = new double[Sections * Depth * Lines * 4];
        private long _tiles;

        public void Clear()
        {
            Array.Clear(_previousReal);
            Array.Clear(_previousImaginary);
            Array.Clear(_state);
            _tiles = 0;
        }

        public void Flush()
        {
            FlushArray(_previousReal);
            FlushArray(_previousImaginary);
            FlushArray(_state);
        }

        private static void FlushArray(double[] values)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (Math.Abs(values[i]) < Tiny)
                {
                    values[i] = 0;
                }
            }
        }

        // Replaces the tile's lines with the second signal's and keeps them for the next.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Run(double[] real, double[] imaginary)
        {
            double[] state = _state;
            for (int x = 0; x < Lines; x++)
            {
                double yr = _previousReal[x];
                double yi = _previousImaginary[x];
                _previousReal[x] = real[x];
                _previousImaginary[x] = imaginary[x];
                int count = x >= 140 ? 1 : x >= 72 ? 2 : Sections;
                for (int s = 0; s < count; s++)
                {
                    // Section s delays s + 1 tiles: its slot of that many tiles back is the one this tile takes.
                    int at = (((s * Depth) + (int)(_tiles % (s + 1))) * Lines + x) * 4;
                    double g = SectionGain[s];
                    double wr = AngleCos[(s * Lines) + x];
                    double wi = AngleSin[(s * Lines) + x];
                    double backReal = state[at];
                    double backImaginary = state[at + 1];
                    double outReal = state[at + 2];
                    double outImaginary = state[at + 3];
                    double zr = (g * yr) - ((wr * backReal) - (wi * backImaginary)) + (g * ((wr * outReal) - (wi * outImaginary)));
                    double zi = (g * yi) - ((wr * backImaginary) + (wi * backReal)) + (g * ((wr * outImaginary) + (wi * outReal)));
                    state[at] = yr;
                    state[at + 1] = yi;
                    state[at + 2] = zr;
                    state[at + 3] = zi;
                    yr = zr;
                    yi = zi;
                }

                real[x] = yr;
                imaginary[x] = yi;
            }

            _tiles++;
        }
    }
}
