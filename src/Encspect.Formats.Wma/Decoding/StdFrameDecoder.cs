using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding;

// The decoding state of one stream of Windows Media Audio version 1 or 2: per channel the overlap buffer of two frames, the exponents the channel received last (blocks that send
// none reuse them), and the noise generator's position. The section names are those of docs/design/wma-standard-decoding.md.
internal sealed class StdFrameDecoder : IFrameDecoder
{
    // The values of a gain that the dequantization can carry in double precision: 10^(1000 / 20) is 10^50, far beyond what a sample of 16 bits can hold.
    private const int MaxGain = 1000;

    private const double SpectrumLimit = 1e30;

    // Work units (docs/design/lossy-decoders.md, "Work units per format"): the dequantization 2 for each line, mid/side 1, noise substitution 3, the line spectral pair curve 12,
    // the inverse transform 2 per bit of the window's length for each output sample, the window and the overlap 2 for each.
    private const int DequantizeUnits = 2;
    private const int StereoUnits = 1;
    private const int NoiseUnits = 3;
    private const uint NoiseSeed = 0x80000000u;
    private const int CurveUnits = 12;
    private const int OverlapUnits = 2;

    private readonly DecodeContext _context;
    private readonly StdParameters _p;
    private readonly int _channels;
    private readonly int _frame;
    private readonly int _sizes;
    private readonly float[][] _overlap;
    private readonly float[][] _spectrum;
    private readonly float[][] _exponents;
    private readonly float[][] _held;
    private readonly int[] _heldSize;
    private readonly double[] _heldLargest;
    private readonly double[] _largest;
    private readonly bool[] _isTainted;
    private readonly bool[] _isFromFailedFrame;
    private readonly float[] _y;
    private readonly float[] _planar;
    private readonly byte[] _marks;
    private readonly InverseMdct[] _transforms;
    private readonly float[][] _windows;
    private readonly double[][] _angles;
    private uint _noiseState = NoiseSeed;
    private uint _noisePrevious = NoiseSeed;
    private readonly double _noiseAmplitude;
    private readonly double _noiseScale;
    private readonly float[] _bandPowers = new float[160];
    private readonly Block[] _blocks = [.. Enumerable.Range(0, 16).Select(_ => new Block())];
    private readonly double[] _highPower = new double[16];
    private IPcmSink? _sink;
    private bool _lostBefore;
    private bool _followsFailedUnit;
    private bool _frameFails;
    private bool _hasLast;
    private int _lastSize;
    private int _lastNext;
    private long _lastFirstSample = -1;

    public StdFrameDecoder(DecodeContext context, StdParameters parameters)
    {
        _context = context;
        _p = parameters;
        _channels = parameters.Channels;
        _frame = parameters.FrameLength;
        _sizes = parameters.SizeCount;
        _overlap = new float[_channels][];
        _spectrum = new float[_channels][];
        _exponents = new float[_channels][];
        _held = new float[_channels][];
        for (int c = 0; c < _channels; c++)
        {
            _overlap[c] = new float[2 * _frame];
            _spectrum[c] = new float[_frame];
            _exponents[c] = new float[_frame];
            _held[c] = new float[_frame];
        }

        _heldSize = new int[_channels];
        Array.Fill(_heldSize, -1);
        _heldLargest = new double[_channels];
        Array.Fill(_heldLargest, 1.0);
        _largest = new double[_channels];
        _isTainted = new bool[_channels];
        _isFromFailedFrame = new bool[_channels];
        _y = new float[2 * _frame];
        _planar = new float[_channels * _frame];
        _marks = new byte[2 * _frame];
        _transforms = new InverseMdct[_sizes];
        _windows = new float[_sizes][];
        _angles = new double[_sizes][];
        for (int k = 0; k < _sizes; k++)
        {
            int length = _frame >> k;
            _transforms[k] = new InverseMdct(2 * length, -1f / 32768f);
            float[] window = new float[length];
            for (int i = 0; i < length; i++)
            {
                DetMath.SinCos((2 * i) + 1, 8 * length, out double sin, out _);
                window[i] = (float)sin;
            }

            _windows[k] = window;
            double[] angle = new double[length];
            for (int x = 0; x < length; x++)
            {
                DetMath.SinCos(x, 2 * length, out _, out double cos);
                angle[x] = 2 * cos;
            }

            _angles[k] = angle;
        }

        for (int v = -60; v <= 95; v++)
        {
            _bandPowers[v + 60] = (float)DetMath.Pow(10, v / 16.0);
        }

        // The noise generator of Microsoft's decoder (docs/design/wma-standard-decoding.md, "The noise generator"): a value is the step between two consecutive states of a linear
        // congruential sequence, scaled to 2.5 times the amplitude over 2^32.
        _noiseAmplitude = parameters.UsesScaleFactorExponents ? 0.02 : 0.04;
        _noiseScale = 2.5 * _noiseAmplitude / 4294967296.0;
    }

    // The next noise value; the state moves on by one for every value taken and is never reset.
    private float NextNoise()
    {
        _noiseState = unchecked((_noiseState * 1664525u) + 1013904223u);
        double value = (double)((long)_noiseState - (long)_noisePrevious) * _noiseScale;
        _noisePrevious = _noiseState;
        return (float)value;
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

    // What one block's values lie at in the record.
    private struct Chan
    {
        public bool IsCoded;
        public int Mask;
        public int LevelsAt;
        public int ExponentsAt;
        public int CoefficientsAt;
    }

    private sealed class Block
    {
        public int Size;
        public int Previous;
        public int Next;
        public int Flags;
        public int Gain;
        public bool IsExponentsSent;
        public readonly Chan[] Channels = new Chan[2];

        public int CodedCount => (Channels[0].IsCoded ? 1 : 0) + (Channels[1].IsCoded ? 1 : 0);
    }

    public int Decode(in CodedFrame frame)
    {
        SampleBuffers lent = _context.LentBuffers;
        if (!frame.IsWalked || lent.IsEmpty)
        {
            _context.AddFinding(Severity.Info, "decode.frame-too-large", $"The frame at 0x{frame.Bytes.FileStart:X} holds more values than the host lends buffers for, so it is not decoded.", frame.Node);
            Lose();
            return 0;
        }

        ReadOnlySpan<int> record = lent.Narrow;
        if (record.Length == 1 && record[0] == -1)
        {
            return Flush(frame);
        }

        bool follows = frame.FollowsGap || _lostBefore;
        _lostBefore = false;
        _frameFails = frame.FailsChecksum;
        int count;
        try
        {
            count = Parse(record);
        }
        catch (InvalidDataException)
        {
            Lose();
            throw;
        }

        int tail = 0;
        if (follows)
        {
            tail = FlushBeforeGap();
            Reset();
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        Charge(count);

        int position = 0;
        for (int i = 0; i < count; i++)
        {
            ProcessBlock(_blocks[i], record, position);
            position += _frame >> _blocks[i].Size;
        }

        Block last = _blocks[count - 1];
        _hasLast = true;
        _lastSize = last.Size;
        _lastNext = last.Next;

        // The span of the frame's first output samples that the overlap of a frame before it shapes: the blocks before the first one's window and its overlap with the previous
        // block, whose window is the shorter one's (docs/design/wma-standard-decoding.md, "What crosses a lost frame").
        int firstLength = _frame >> _blocks[0].Size;
        int span = (_frame / 2) + (Math.Min(firstLength, _frame >> _blocks[0].Previous) / 2);
        if (follows)
        {
            Array.Fill(_marks, (byte)1, 0, Math.Min(span, _frame));
        }
        else if (_followsFailedUnit)
        {
            Mark(0, Math.Min(span, _frame), 2);
        }

        _followsFailedUnit = frame.FailsChecksum;

        long index = frame.FirstSample / _frame;
        int written = tail;
        _lastFirstSample = frame.FirstSample;
        for (int c = 0; c < _channels; c++)
        {
            Array.Copy(_overlap[c], 0, _planar, c * _frame, _frame);
            Array.Copy(_overlap[c], _frame, _overlap[c], 0, _frame);
            Array.Clear(_overlap[c], _frame, _frame);
        }

        if (index >= (_p.UsesBitReservoir ? 2 : 1))
        {
            written += Emit(frame.FirstSample, _frame);
        }

        Array.Copy(_marks, _frame, _marks, 0, _frame);
        Array.Clear(_marks, _frame, _frame);
        return written;
    }

    // Where a frame follows a gap, the part of the last block's overlap that no block changes any more is written as at the end of the stream, after the last frame
    // before the gap: Microsoft's decoder outputs every value that is complete (docs/design/wma-standard-decoding.md, "What crosses a lost frame").
    private int FlushBeforeGap()
    {
        if (!_hasLast || !_p.UsesBitReservoir || _lastFirstSample < 0)
        {
            return 0;
        }

        int own = (_frame - Math.Min(_frame >> _lastSize, _frame >> _lastNext)) / 2;
        _hasLast = false;
        if (own <= 0)
        {
            return 0;
        }

        for (int c = 0; c < _channels; c++)
        {
            Array.Copy(_overlap[c], 0, _planar, c * _frame, _frame);
        }

        byte[] saved = (byte[])_marks.Clone();
        Array.Clear(_marks);

        // The tail is the end of the last frame's overlap: where that frame failed its checksum, what depends on it is left out of the measurements.
        if (_followsFailedUnit)
        {
            Mark(0, own, 2);
        }

        int written = Emit(_lastFirstSample + _frame, own);
        saved.CopyTo(_marks, 0);
        return written;
    }

    // The part of the last block's overlap that no block changes any more, at the end of the stream; frame.Samples is what the parser counts of it.
    private int Flush(in CodedFrame frame)
    {
        if (!_hasLast || !_p.UsesBitReservoir)
        {
            return 0;
        }

        int own = (_frame - Math.Min(_frame >> _lastSize, _frame >> _lastNext)) / 2;
        int count = Math.Min(frame.Samples, own);
        _hasLast = false;
        if (count <= 0)
        {
            return 0;
        }

        for (int c = 0; c < _channels; c++)
        {
            Array.Copy(_overlap[c], 0, _planar, c * _frame, _frame);
        }

        if (_followsFailedUnit)
        {
            Mark(0, count, 2);
        }

        return Emit(frame.FirstSample, count);
    }

    // Writes the first count samples of the planar frame at a position, leaving out the runs that depend on lost state.
    private int Emit(long first, int count)
    {
        _sink ??= _context.DeclareOutput(new PcmFormat(_p.SampleRate, _channels, 32, SampleFormat.Float32) { ChannelLayout = _channels == 1 ? ChannelLayouts.Mono : ChannelLayouts.Stereo });
        int written = 0;
        int i = 0;
        while (i < count)
        {
            byte mark = _marks[i];
            int j = i + 1;
            while (j < count && _marks[j] == mark)
            {
                j++;
            }

            int length = j - i;
            if (mark == 1)
            {
                _context.Withhold(first + i, length, WithholdReason.AfterGap);
            }
            else
            {
                if (mark == 2)
                {
                    _context.WithholdFromMeasurements(first + i, length);
                }

                _sink.Write(new PcmBlock(first + i, length, _channels, _frame, _planar.AsSpan(i)));
                written += length;
            }

            i = j;
        }

        return written;
    }

    // Marks output positions of the two-frame window: 1 withholds them (after a gap), 2 leaves them out of the measurements; a mark never weakens one that is set.
    private void Mark(int from, int length, byte mark)
    {
        for (int i = Math.Max(from, 0); i < Math.Min(from + length, _marks.Length); i++)
        {
            if (mark == 1 || _marks[i] == 0)
            {
                _marks[i] = mark;
            }
        }
    }

    // A frame that is not decoded leaves the overlap and the exponents of a lost one behind.
    private void Lose()
    {
        _lostBefore = true;
        _followsFailedUnit = false;
        _hasLast = false;
    }

    private void Reset()
    {
        for (int c = 0; c < _channels; c++)
        {
            Array.Clear(_overlap[c]);
            _isTainted[c] = true;
        }

        Array.Clear(_marks);
        _followsFailedUnit = false;
    }

    // Finds where each block's values lie in the record and checks that they are all there.
    private int Parse(ReadOnlySpan<int> r)
    {
        if (r.Length < 1 || r[0] is < 1 or > 16)
        {
            throw new InvalidDataException("the walk stored no blocks");
        }

        int count = r[0];
        int at = 1;
        int filled = 0;
        for (int i = 0; i < count; i++)
        {
            if (at + 5 > r.Length)
            {
                throw new InvalidDataException("the walk's values end inside a block");
            }

            Block b = _blocks[i];
            Array.Clear(b.Channels);
            b.Size = r[at];
            b.Previous = r[at + 1];
            b.Next = r[at + 2];
            b.Flags = r[at + 3];
            b.Gain = r[at + 4];
            at += 5;
            if ((uint)b.Size >= (uint)_sizes || (uint)b.Previous >= (uint)_sizes || (uint)b.Next >= (uint)_sizes)
            {
                throw new InvalidDataException("a block's size is not one of the stream's");
            }

            int length = _frame >> b.Size;
            filled += length;
            b.Channels[0].IsCoded = (b.Flags & StdRecordWriter.CodedFlag) != 0;
            b.Channels[1].IsCoded = _channels == 2 && (b.Flags & (StdRecordWriter.CodedFlag << 1)) != 0;
            b.IsExponentsSent = (b.Flags & StdRecordWriter.ExponentsSentFlag) != 0;
            if (b.CodedCount == 0)
            {
                continue;
            }

            if (_p.UsesNoiseSubstitution)
            {
                for (int c = 0; c < _channels; c++)
                {
                    if (b.Channels[c].IsCoded)
                    {
                        b.Channels[c].Mask = At(r, at++);
                    }
                }

                for (int c = 0; c < _channels; c++)
                {
                    if (b.Channels[c].IsCoded)
                    {
                        b.Channels[c].LevelsAt = at;
                        at += System.Numerics.BitOperations.PopCount((uint)b.Channels[c].Mask);
                    }
                }
            }

            if (b.IsExponentsSent)
            {
                for (int c = 0; c < _channels; c++)
                {
                    if (b.Channels[c].IsCoded)
                    {
                        b.Channels[c].ExponentsAt = at;
                        at += _p.UsesScaleFactorExponents ? 1 + length : 10;
                    }
                }
            }

            for (int c = 0; c < _channels; c++)
            {
                if (b.Channels[c].IsCoded)
                {
                    b.Channels[c].CoefficientsAt = at;
                    at += length;
                }
            }

            if (at > r.Length)
            {
                throw new InvalidDataException("the walk's values end inside a block");
            }
        }

        if (filled != _frame)
        {
            throw new InvalidDataException("the walk's blocks do not add up to the frame");
        }

        return count;

        static int At(ReadOnlySpan<int> r, int index) => (uint)index < (uint)r.Length ? r[index] : throw new InvalidDataException("the walk's values end inside a block");
    }

    // The work of the frame before it is done: the floor of every output sample, and the stages of each block.
    private void Charge(int count)
    {
        long units = DecodeWork.ForSample(4) * _frame * _channels;
        for (int i = 0; i < count; i++)
        {
            Block b = _blocks[i];
            int length = _frame >> b.Size;
            int bits = System.Numerics.BitOperations.Log2((uint)(2 * length));
            units += (long)OverlapUnits * length * _channels;
            if (b.CodedCount == 0)
            {
                continue;
            }

            units += (long)(DequantizeUnits + (_p.UsesNoiseSubstitution ? NoiseUnits : 0)) * length * b.CodedCount;
            units += (long)2 * bits * length * _channels;
            if ((b.Flags & StdRecordWriter.MidSideFlag) != 0)
            {
                units += (long)StereoUnits * length * _channels;
            }

            if (!_p.UsesScaleFactorExponents && b.IsExponentsSent)
            {
                units += (long)CurveUnits * length * b.CodedCount;
            }
        }

        _context.AddWork(units);
    }

    public static long TraceAt;
    public static long TraceFrom = long.Parse(Environment.GetEnvironmentVariable("WMAFROM") ?? "0"), TraceTo = long.Parse(Environment.GetEnvironmentVariable("WMATO") ?? "0");
    private static string Codes(float[] x, int n) { var sb = new System.Text.StringBuilder(); int prev = -999, cnt = 0; for (int i = 0; i <= n; i++) { int v = i < n ? (int)Math.Round(16 * Math.Log10(x[i])) : -998; if (v != prev) { if (cnt > 0) sb.Append($"{prev}x{cnt} "); prev = v; cnt = 0; } cnt++; } return sb.ToString(); }
    private void ProcessBlock(Block b, ReadOnlySpan<int> r, int position)
    {
        int length = _frame >> b.Size;
        TraceAt += length;
        if (Environment.GetEnvironmentVariable("WMATRACE") != null) Console.Error.WriteLine($"block at={TraceAt - length} len={length} sent={b.IsExponentsSent} coded={b.CodedCount} ms={(b.Flags & StdRecordWriter.MidSideFlag) != 0} c0={b.Channels[0].IsCoded} c1={b.Channels.Length>1 && b.Channels[1].IsCoded} held={string.Join(',', _heldSize)}");
        for (int c = 0; c < _channels; c++)
        {
            Array.Clear(_spectrum[c], 0, length);
        }

        bool isTainted = false;
        bool isFromFailed = false;
        if (b.CodedCount > 0)
        {
            double gain = Math.Min(b.Gain, MaxGain);
            for (int c = 0; c < _channels; c++)
            {
                Chan ch = b.Channels[c];
                if (!ch.IsCoded)
                {
                    continue;
                }

                if (b.IsExponentsSent)
                {
                    Load(c, b.Size, length, r, ch);
                    _isTainted[c] = false;
                    _isFromFailedFrame[c] = _frameFails;
                }
                else
                {
                    isTainted |= _isTainted[c] || _heldSize[c] < 0;
                    isFromFailed |= _isFromFailedFrame[c];
                    if (Environment.GetEnvironmentVariable("WMATRACE") != null) Console.Error.WriteLine($"reuse at={TraceAt - length} frame={(TraceAt - length) / _frame} len={length} sent={b.IsExponentsSent} ms={(b.Flags & StdRecordWriter.MidSideFlag) != 0} blk={b.Size} c={c} held={_heldSize[c]}");
                    Reuse(c, b.Size, length);
                    if (Environment.GetEnvironmentVariable("WMATRACE") != null && TraceAt - length >= TraceFrom && TraceAt - length < TraceTo) Console.Error.WriteLine($"REUSE at={TraceAt - length} c={c} size={b.Size} held={_heldSize[c]} M={_largest[c]:F1}({16 * Math.Log10(_largest[c]):F0}) x=" + Codes(_exponents[c], length));
                }

                Dequantize(c, b.Size, length, gain, r, ch, !b.IsExponentsSent);
            }

            if (b.IsExponentsSent)
            {
                for (int c = 0; c < _channels; c++)
                {
                    if (!b.Channels[c].IsCoded)
                    {
                        Convert(c, b.Size, length);
                    }
                }
            }

            if ((b.Flags & StdRecordWriter.MidSideFlag) != 0 && _channels == 2)
            {
                float[] first = _spectrum[0];
                float[] second = _spectrum[1];
                MidSide(first, second, length);
            }
        }

        if (Environment.GetEnvironmentVariable("WMADUMP") is string dump)
        {
            for (int c = 0; c < _channels; c++)
            {
                System.IO.File.AppendAllText(dump, $"{TraceAt - length} {length} {c} {b.Previous} {b.Next} " + string.Join(' ', _spectrum[c].Take(length).Select(v => v.ToString("R"))) + "\n");
            }
        }

        for (int c = 0; c < _channels; c++)
        {
            Synthesize(c, b.Size, b.Previous, b.Next, length, position);
        }

        int windowAt = (_frame / 2) + position - (length / 2);
        if (isFromFailed)
        {
            Mark(windowAt, 2 * length, 2);
        }

        if (isTainted)
        {
            Mark(windowAt, 2 * length, 1);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void MidSide(float[] first, float[] second, int length)
    {
        for (int x = 0; x < length; x++)
        {
            float a = first[x];
            float b = second[x];
            first[x] = a + b;
            second[x] = a - b;
        }
    }

    // The exponents a block sends (Exponents): the scale factor codes' values per line, or the line spectral pair curve; they replace what the channel held.
    private void Load(int c, int size, int length, ReadOnlySpan<int> r, Chan ch)
    {
        float[] x = _exponents[c];
        double largest;
        if (_p.UsesScaleFactorExponents)
        {
            int at = ch.ExponentsAt;
            largest = _bandPowers[Math.Clamp(r[at] + 60, 0, 155)];
            for (int i = 0; i < length; i++)
            {
                x[i] = _bandPowers[Math.Clamp(r[at + 1 + i] + 60, 0, 155)];
            }
        }
        else
        {
            largest = Curve(r.Slice(ch.ExponentsAt, 10), _angles[size], x, length);
        }

        _largest[c] = largest;
        if (Environment.GetEnvironmentVariable("WMATRACE") != null && TraceAt - length >= TraceFrom && TraceAt - length < TraceTo) Console.Error.WriteLine($"LOAD at={TraceAt - length} c={c} size={size} M={largest:F1}({16 * Math.Log10(largest):F0}) x=" + Codes(x, length));
        Array.Copy(x, _held[c], length);
        _heldSize[c] = size;
        _heldLargest[c] = largest;
    }

    // The line spectral pair curve (Line spectral pairs): the exponent of each line, and the largest of them.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static double Curve(ReadOnlySpan<int> indexes, double[] angles, float[] x, int length)
    {
        Span<double> lambda = stackalloc double[10];
        for (int j = 0; j < 10; j++)
        {
            float[] row = Tables.LspCodebook[j];
            lambda[j] = row[Math.Clamp(indexes[j], 0, row.Length - 1)];
        }

        double largest = 0;
        for (int i = 0; i < length; i++)
        {
            double w = angles[i];
            double p = 0.5 * (w - lambda[1]) * (w - lambda[3]) * (w - lambda[5]) * (w - lambda[7]) * (w - lambda[9]);
            double q = 0.5 * (w - lambda[0]) * (w - lambda[2]) * (w - lambda[4]) * (w - lambda[6]) * (w - lambda[8]);
            double z = Math.Max((p * p * (2 - w)) + (q * q * (2 + w)), 1e-37);
            double value = 1.0 / Math.Sqrt(Math.Sqrt(z));
            x[i] = (float)value;
            largest = Math.Max(largest, x[i]);
        }

        return largest;
    }

    // A channel not coded in a block that sends exponents (A channel not coded when exponents are sent): the exponents it holds of a longer block are converted to the block's size, each
    // band of the size's list taking the largest held value over the held lines it covers. Held exponents of a shorter block are left as they are (not determined).
    private void Convert(int c, int size, int length)
    {
        int e = _heldSize[c];
        string cv = Environment.GetEnvironmentVariable("WMAVAR") ?? "";
        if (cv.Contains('N') && _p.UsesNoiseSubstitution && e >= 0 && e != size)
        {
            int lastH = (_frame >> e) - 1;
            float lg = 0; for (int i = 0; i <= lastH; i++) lg = Math.Max(lg, _held[c][i]);
            for (int i = 0; i < length; i++) { _held[c][i] = lg; _exponents[c][i] = lg; }
            _heldSize[c] = size;
            return;
        }
        if (e > size && cv.Contains('F') && e >= 0)
        {
            int lastH = (_frame >> e) - 1;
            float lg = 0; for (int i = 0; i <= lastH; i++) lg = Math.Max(lg, _held[c][i]);
            for (int i = 0; i < length; i++) _held[c][i] = lg;
            _heldSize[c] = size;
            return;
        }
        if (e > size && (cv.Contains('u') || cv.Contains('U')) && e >= 0)
        {
            int dn = e - size;
            int lastH = (_frame >> e) - 1;
            float[] hh = _held[c];
            float[] cx = _exponents[c];
            if (cv.Contains('u'))
            {
                for (int i = 0; i < length; i++) cx[i] = hh[Math.Min(i >> dn, lastH)];
            }
            else
            {
                int[] bs = _p.ExponentBands[size];
                int ln = 0;
                for (int band = 0; ln < length; band++)
                {
                    int width = band < bs.Length && bs[band] > 0 ? bs[band] : 4;
                    int to2 = Math.Min(ln + width, length);
                    float lg = 0;
                    for (int i = Math.Min(ln >> dn, lastH); i <= Math.Min(((to2 - 1) >> dn), lastH); i++) lg = Math.Max(lg, hh[i]);
                    for (int i = ln; i < to2; i++) cx[i] = lg;
                    ln = to2;
                }
            }
            Array.Copy(cx, hh, length);
            _heldSize[c] = size;
            return;
        }
        if (e < 0 || e >= size)
        {
            return;
        }

        float[] held = _held[c];
        int shift = size - e;
        int last = (_frame >> e) - 1;
        int[] bands = _p.ExponentBands[size];
        float[] converted = _exponents[c];
        int line = 0;
        for (int band = 0; line < length; band++)
        {
            int width = band < bands.Length && bands[band] > 0 ? bands[band] : 4;
            int to = Math.Min(line + width, length);
            float largest = 0;
            for (int i = Math.Min(line << shift, last); i <= Math.Min((to << shift) - 1, last); i++)
            {
                largest = Math.Max(largest, held[i]);
            }

            for (int i = line; i < to; i++)
            {
                converted[i] = largest;
            }

            line = to;
        }

        if (Environment.GetEnvironmentVariable("WMATRACE") != null && TraceAt - length >= TraceFrom && TraceAt - length < TraceTo) Console.Error.WriteLine($"CONVERT at={TraceAt - length} c={c} size={size} x=" + Codes(converted, length));
        Array.Copy(converted, held, length);
        _heldSize[c] = size;
    }

    // The exponents a block reuses (Exponents of another block size): the held values at the index of the line of the other block at the same frequency.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Reuse(int c, int size, int length)
    {
        float[] x = _exponents[c];
        float[] held = _held[c];
        int e = _heldSize[c];
        _largest[c] = _heldLargest[c];
        if (e < 0)
        {
            Array.Clear(x, 0, length);
            return;
        }

        int heldLength = _frame >> e;
        int last = heldLength - 1;
        if (e <= size)
        {
            int shift = size - e;
            string v2 = Environment.GetEnvironmentVariable("WMAVAR") ?? "";
            for (int i = 0; i < length; i++)
            {
                if (shift > 0 && v2.Contains('x')) { float mx = 0; for (int j = i << shift; j < (i + 1) << shift && j <= last; j++) mx = Math.Max(mx, held[j]); x[i] = mx; }
                else if (shift > 0 && v2.Contains('a')) { double sm = 0; for (int j = i << shift; j < (i + 1) << shift && j <= last; j++) sm += held[j]; x[i] = (float)(sm / (1 << shift)); }
                else if (shift > 0 && v2.Contains('c')) { x[i] = held[Math.Min((i << shift) + (1 << shift) / 2, last)]; }
                else x[i] = held[Math.Min(i << shift, last)];
            }

            return;
        }

        int down = e - size;
        if (Environment.GetEnvironmentVariable("WMATRACE") != null && TraceAt - length >= 10000 && TraceAt - length < 12000) Console.Error.WriteLine($"  c={c} e={e} k={size} first={_p.FirstCoefficient} end={_p.CoefficientEnds[size]} heldEnd={_p.CoefficientEnds[e]} high=[{string.Join(',', _p.HighBands[size])}] heldHigh=[{string.Join(',', _p.HighBands[e])}] held=[{string.Join(' ', held.Take(_frame >> e).Select(v => v.ToString("F1")))}] M={_heldLargest[c]:F1}");
        string var = Environment.GetEnvironmentVariable("WMAVAR") ?? "";
        if (!_p.UsesNoiseSubstitution || var.Contains('s'))
        {
            // One segment from the first coded line (the offsets of the lines count from it).
            for (int i = 0; i < length; i++)
            {
                x[i] = held[Math.Min(i >> down, last)];
            }

            if (var.Contains('m'))
            {
                double mx = 0; for (int i = 0; i < length; i++) mx = Math.Max(mx, x[i]); _largest[c] = mx;
            }
            return;
        }

        int first = _p.FirstCoefficient;
        int end = _p.CoefficientEnds[size];
        int[] high = _p.HighBands[size];
        int highStart = end - high.Sum();
        int at = 0;
        for (int i = 0; i < Math.Min(first, length); i++)
        {
            x[i] = held[Math.Min(i >> down, last)];
        }

        int baseAt = first >> down;
        at = first;
        for (int i = first; i < highStart && i < length; i++)
        {
            x[i] = held[Math.Min(baseAt + ((i - first) >> down), last)];
        }

        baseAt += (Math.Max(highStart, first) - first) >> down;
        at = highStart;
        foreach (int width in high)
        {
            for (int i = 0; i < width && at + i < length; i++)
            {
                x[at + i] = held[Math.Min(baseAt + (i >> down), last)];
            }

            baseAt += width >> down;
            at += width;
        }

        float tail = held[Math.Clamp(baseAt - 1, 0, last)];
        for (int i = end; i < length; i++)
        {
            x[i] = tail;
        }
    }

    // Dequantization (Dequantization) of a coded channel into its spectrum, with the noise substitution of the stream where it has one.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Dequantize(int c, int size, int length, double gain, ReadOnlySpan<int> r, Chan ch, bool isReused)
    {
        int first = _p.FirstCoefficient;
        int end = _p.CoefficientEnds[size];
        float[] x = _exponents[c];
        float[] spectrum = _spectrum[c];
        double normalization = _p.Version == 2 ? 2.0 / length : Math.Sqrt(2.0 / length);
        double largest = _largest[c];
        double m = DetMath.Pow(10, gain / 20) / largest * normalization;
        ReadOnlySpan<int> levels = r.Slice(ch.CoefficientsAt, length);
        if (!_p.UsesNoiseSubstitution)
        {
            for (int i = first; i < end && i < length; i++)
            {
                // The exponent of the line itself in both versions: Microsoft's decoder, which FFmpeg's three lines lower in version 1 differs from (wma-standard-decoding.md, "What Microsoft's output showed").
                spectrum[i] = Limit(levels[i] * (double)x[i] * m);
            }

            return;
        }

        int[] high = _p.HighBands[size];
        int highStart = end - high.Sum();
        for (int i = 0; i < first && i < length; i++)
        {
            spectrum[i] = Limit(NextNoise() * (double)x[i] * m);
        }

        for (int i = first; i < highStart && i < length; i++)
        {
            spectrum[i] = Limit((levels[i] + (double)NextNoise()) * x[i] * m);
        }

        // The power of each flagged high band, and the noise levels of the flagged ones (Noise substitution).
        int flagged = System.Numerics.BitOperations.PopCount((uint)ch.Mask);
        double lastPower = 1;
        if (flagged > 0)
        {
            int lastBand = 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)ch.Mask);
            BandPowers(c, size, high, highStart, isReused);
            lastPower = _highPower[lastBand];
        }

        double amplitude = _noiseAmplitude;
        int level = 0;
        int line = highStart;
        for (int band = 0; band < high.Length; band++)
        {
            bool isFlagged = (ch.Mask & (1 << band)) != 0;
            double mj = 0;
            if (isFlagged)
            {
                double db = Math.Clamp(r[ch.LevelsAt + level++], -1000, 1000);
                mj = Math.Sqrt(_highPower[band] / lastPower) * DetMath.Pow(10, db / 20) / (largest * amplitude) * normalization;
            }

            for (int i = 0; i < high[band] && line + i < length; i++)
            {
                int l = line + i;
                double noise = NextNoise();
                spectrum[l] = isFlagged ? Limit(noise * (double)x[l] * mj) : Limit((levels[l] + noise) * x[l] * m);
            }

            line += high[band];
        }

        // Lines from E_k on take one value: where the block reuses the exponents of a shorter block, the one Reuse stored at their start (the held value at the final base less 1).
        bool isFromShorter = isReused && _heldSize[c] > size && end < length;
        double edge = x[Math.Clamp(isFromShorter ? end : end - 1, 0, length - 1)];
        for (int i = end; i < length; i++)
        {
            spectrum[i] = Limit(NextNoise() * edge * m);
        }
    }

    // The mean of the squared exponents over each high band: the exponents of the block itself, or where it reuses those of a shorter block the held ones at the index its own
    // chain of bases gives (Exponents of another block size).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void BandPowers(int c, int size, int[] high, int highStart, bool isReused)
    {
        float[] x = _exponents[c];
        int e = _heldSize[c];
        bool isChained = isReused && e > size && !(Environment.GetEnvironmentVariable("WMAVAR") ?? "").Contains('p');
        float[] held = _held[c];
        int down = isChained ? e - size : 0;
        int last = isChained ? (_frame >> e) - 1 : 0;
        int baseAt = isChained ? highStart >> down : 0;
        int line = highStart;
        for (int band = 0; band < high.Length; band++)
        {
            double sum = 0;
            for (int i = 0; i < high[band]; i++)
            {
                double v = isChained ? held[Math.Min(baseAt + (i >> down), last)] : x[line + i];
                sum += v * v;
            }

            _highPower[band] = high[band] > 0 ? sum / high[band] : 1;
            if (isChained)
            {
                baseAt += high[band] >> down;
            }

            line += high[band];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static float Limit(double value) => (float)Math.Clamp(value, -SpectrumLimit, SpectrumLimit);

    // The inverse transform, the window and the overlap of a channel's block (Windows and overlap).
    private void Synthesize(int c, int size, int previous, int next, int length, int position)
    {
        float[] spectrum = _spectrum[c];
        float[] y = _y;
        bool isSilent = true;
        for (int i = 0; i < length; i++)
        {
            if (spectrum[i] != 0)
            {
                isSilent = false;
                break;
            }
        }

        if (isSilent)
        {
            Array.Clear(y, 0, 2 * length);
        }
        else
        {
            _transforms[size].Transform(spectrum.AsSpan(0, length), y.AsSpan(0, 2 * length));
        }

        int a = (_frame / 2) + position - (length / 2);
        Overlap(_overlap[c], y, a, length, _frame >> previous, _frame >> next, _windows[size], _windows[previous], _windows[next]);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Overlap(float[] o, float[] y, int a, int length, int previousLength, int nextLength, float[] own, float[] previous, float[] next)
    {
        if (length <= previousLength)
        {
            for (int i = 0; i < length; i++)
            {
                o[a + i] += y[i] * own[i];
            }
        }
        else
        {
            int d = (length - previousLength) / 2;
            for (int i = d; i < d + previousLength; i++)
            {
                o[a + i] += y[i] * previous[i - d];
            }

            for (int i = d + previousLength; i < length; i++)
            {
                o[a + i] = y[i];
            }
        }

        if (length <= nextLength)
        {
            for (int i = 0; i < length; i++)
            {
                o[a + length + i] = y[length + i] * own[length - 1 - i];
            }
        }
        else
        {
            int d = (length - nextLength) / 2;
            for (int i = 0; i < d; i++)
            {
                o[a + length + i] = y[length + i];
            }

            for (int i = d; i < d + nextLength; i++)
            {
                o[a + length + i] = y[length + i] * next[nextLength - 1 - (i - d)];
            }

            for (int i = d + nextLength; i < length; i++)
            {
                o[a + length + i] = 0;
            }
        }
    }
}
