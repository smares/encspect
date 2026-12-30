using System.Numerics;
using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding;

// The decoding state of one stream of Windows Media Audio Professional: per channel the accumulation of two frames of output positions, the second half of its last subframe's
// transform that waits for the next subframe's length, and the last scale factor set it sent. The section names are those of docs/design/wma-pro-decoding.md.
internal sealed class ProFrameDecoder : IFrameDecoder
{
    // The band multipliers 10^(E / 20) are tabled for the exponents the clamp allows ("Determinism").
    private const int MinExponent = -128;
    private const int MaxExponent = 384;
    private const double LnTenOverTwenty = 2.302585092994046 / 20;

    private const int MaxMembers = 8;
    private const int MaxBands = 32;

    // Work units (docs/design/wma-pro-decoding.md, "Cost per sample").
    private const int DequantizeUnits = 2;
    private const int OverlapUnits = 2;
    private const int LayerUnits = 4;
    private const int LowRateUnits = 320;

    // The frames of output after a restart that the measurements of a stream of the 32 kbit/s mode leave out: what the second signal's filter holds starts empty, and after this many
    // frames the output is within 3 x 10^-5 of full scale of the undamaged decode (the largest over 600 restarts in 25 encodes: 3.2 x 10^-4 in the seventh frame, 2.3 x 10^-5 in the eighth).
    private const int RestartFrames = 9;

    // The values a band of the upper band layer takes in the record, and the lowest noise level read: (level + 2 d - 1) reaches it from the lowest difference.
    private const int BandValues = 9;
    private const int LowestNoiseLevel = -1000;

    private static readonly int[][] DefaultMatrices =
    [
        [148, 181, 105, 148, -181, 105, 148, 0, -209],
        [128, 167, 128, 69, 128, 69, -128, -167, 128, -69, -128, 167, 128, -167, 128, -69],
        [114, 154, 131, 95, 50, 114, 95, -50, -154, -131, 114, 0, -162, 0, 162, 114, -95, -50, 154, -131, 114, -154, 131, -95, 50],
        [105, 143, 128, 105, 74, 38, 105, 105, 0, -105, -148, -105, 105, 38, -128, -105, 74, 143, 105, -38, -128, 105, 74, -143, 105, -105, 0, 105, -148, 105, 105, -143, 128, -105, 74, -38],
    ];

    private readonly DecodeContext _context;
    private readonly ProParameters _p;
    private readonly int _channels;
    private readonly int _frame;
    private readonly int _sizes;
    private readonly float[][] _accumulation;
    private readonly float[][] _tail;
    private readonly int[] _tailLength;
    private readonly bool[] _isTailSilent;
    private readonly int[][] _lastSet;
    private readonly int[] _lastSize;
    private readonly int[] _lastStep;
    private readonly bool[] _isLastStale;
    private readonly int[] _firstLength;
    private readonly int[] _filled;
    private readonly float[][] _lines;
    private readonly int[][] _set;
    private readonly float[] _y;
    private readonly double[] _source;
    private readonly double[] _band;
    private readonly float[] _planar;
    private readonly byte[] _marks;
    private readonly InverseMdct[] _transforms;
    private readonly float[][] _rise;
    private readonly int[][][] _carry;
    private readonly float[] _gains = new float[MaxExponent - MinExponent + 1];
    private readonly double[] _angleSines = new double[33];
    private readonly float[] _matrix = new float[MaxMembers * MaxMembers];
    private readonly float[] _values = new float[MaxMembers];
    private readonly bool[] _isNonZero = new bool[MaxMembers];
    private readonly List<Subframe> _subframes = [];
    private IPcmSink? _sink;
    private bool _lostBefore;

    // The samples still to withhold after a gap (Emit).
    private int _skip;
    private long _lastFirstSample = -1;
    private bool _followsFailedUnit;
    private bool _hasLast;

    // The 32 kbit/s mode: the reconstruction after the coded channel, the frame's parts as parsed, where its record holds them, and the frames whose headers were not read.
    private readonly ProLowRateSynthesis? _lowRate;
    private readonly LowRateInput? _parsed;
    private readonly LowRateOutput? _lowOutput;
    private LowRateStatus _lowStatus;
    private long _refusedFrames;
    private long _firstRefusedOffset;
    private int _from;
    private int _to;
    private bool _isLastFrame;
    private bool _isBeforeLoss;
    private int _restartFrames;

    // The 32 kbit/s mode: the frames still to leave out after one that failed its check, whose signal the recursive filters of the stereo part carry on.
    private int _framesAfterFailed;

    // The subframes decoded, and those of them with an extended header (Finish).
    private long _decodedSubframes;
    private long _extendedSubframes;
    private long _firstExtendedOffset;

    public ProFrameDecoder(DecodeContext context, ProParameters parameters)
    {
        _context = context;
        _p = parameters;
        _channels = parameters.Channels;
        _frame = parameters.FrameLength;
        _sizes = parameters.SubframeCountBits + 1;
        _accumulation = new float[_channels][];
        _tail = new float[_channels][];
        _lastSet = new int[_channels][];
        _lines = new float[MaxMembers][];
        _set = new int[MaxMembers][];
        for (int c = 0; c < _channels; c++)
        {
            _accumulation[c] = new float[2 * _frame];
            _tail[c] = new float[_frame];
            _lastSet[c] = new int[MaxBands];
        }

        for (int i = 0; i < MaxMembers; i++)
        {
            _lines[i] = new float[_frame];
            _set[i] = new int[MaxBands];
        }

        _tailLength = new int[_channels];
        _isTailSilent = new bool[_channels];
        _lastSize = new int[_channels];
        _lastStep = new int[_channels];
        _isLastStale = new bool[_channels];
        _firstLength = new int[_channels];
        _filled = new int[_channels];
        _y = new float[2 * _frame];
        _source = new double[_frame];
        _band = new double[_frame];
        _planar = new float[_channels * _frame];
        _marks = new byte[2 * _frame];
        _transforms = new InverseMdct[_sizes];
        _rise = new float[_sizes][];
        for (int k = 0; k < _sizes; k++)
        {
            int length = _frame >> k;

            // 2 / L and 2^-(B - 1) are powers of two, so the factor is exact and applying it inside the transform changes no bit.
            float scale = (float)(-2.0 / length * DetMath.PowerOfTwo(1 - parameters.SampleSize));
            _transforms[k] = new InverseMdct(2 * length, scale);
            float[] rise = new float[length];
            for (int i = 0; i < length; i++)
            {
                DetMath.SinCos((2 * i) + 1, 8 * length, out double sin, out _);
                rise[i] = (float)sin;
            }

            _rise[k] = rise;
        }

        for (int e = MinExponent; e <= MaxExponent; e++)
        {
            _gains[e - MinExponent] = (float)DetMath.Exp(e * LnTenOverTwenty);
        }

        for (int i = 0; i <= 32; i++)
        {
            DetMath.SinCos(i, 128, out double sin, out _);
            _angleSines[i] = sin;
        }

        _carry = new int[_sizes][][];
        for (int k = 0; k < _sizes; k++)
        {
            _carry[k] = new int[_sizes][];
            int[] edges = _p.BandEdges[k];
            for (int source = 0; source < _sizes; source++)
            {
                int[] sourceEdges = _p.BandEdges[source];
                int[] map = new int[edges.Length - 1];
                for (int b = 0; b < map.Length; b++)
                {
                    long middle = (((long)(edges[b] + edges[b + 1] - 1)) << k) / 2;
                    int v = 0;
                    while (v < sourceEdges.Length - 2 && ((long)sourceEdges[v + 1] << source) < middle)
                    {
                        v++;
                    }

                    map[b] = v;
                }

                _carry[k][source] = map;
            }
        }

        if (parameters.IsLowRate)
        {
            _lowRate = new ProLowRateSynthesis();
            _parsed = new LowRateInput();
            _lowOutput = new LowRateOutput();
        }

        Reset();
        Array.Fill(_lastSize, -1);
        Array.Fill(_lastStep, 1);
        Array.Clear(_isLastStale);
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
    {
        if (_refusedFrames > 0)
        {
            string count = Counts.Of(_refusedFrames, "frame", "frames");
            _context.AddFinding(Severity.Info, "decode.extended-header-not-decoded",
                $"{count} of the 32 kbit/s mode, first at 0x{_firstRefusedOffset:X}, hold headers that are not read, so their output, that of the frames beside them and that of the frames up to the next superframe header are withheld, and the frames after those are left out of the measurements.",
                null, (int)Math.Min(_refusedFrames, int.MaxValue));
        }

        if (_extendedSubframes > 0)
        {
            string which = _extendedSubframes == 1
                ? $"1 of {Counts.Of(_decodedSubframes, "decoded subframe", "decoded subframes")} has an extended header that is not rebuilt, in the frame at 0x{_firstExtendedOffset:X}."
                : $"{Counts.Number(_extendedSubframes)} of {Counts.Number(_decodedSubframes)} decoded subframes have an extended header that is not rebuilt, first in the frame at 0x{_firstExtendedOffset:X}.";
            string why = _p.HasUpperBandLayer
                ? $"{(_extendedSubframes == 1 ? "Its" : "Their")} header options or codes are ones Microsoft's encoder was not seen to write."
                : "The stream's codec-specific data, channel count, sampling rate or frame length are not those of the form Encspect rebuilds.";
            _context.AddFinding(Severity.Info, "decode.extended-header-not-decoded",
                $"{which} {why} Microsoft's decoder rebuilds sound from such bits: mostly above the range the coefficients cover, in some files all of the sound. The decoded audio and its measurements, the spectral cutoff among them, leave that sound out.",
                null, (int)Math.Min(_extendedSubframes, int.MaxValue));
        }

        return [];
    }

    // What one subframe's values lie at in the record.
    private sealed class Subframe
    {
        public int Mask;
        public int Size;
        public bool HasExtendedHeader;
        public bool HasLayer;
        public bool IsLossless;
        public bool HasCoding;
        public int CodingStart;
        public int CodingCount;
        public int CodingAt;
        public readonly int[] LayerStart = new int[MaxMembers];
        public readonly int[] LayerCount = new int[MaxMembers];
        public readonly int[] LayerAt = new int[MaxMembers];
        public int Start;
        public int Sent;
        public int Count;
        public int Step;
        public int GroupCount;
        public readonly int[] Channel = new int[MaxMembers];
        public readonly int[] Modifier = new int[MaxMembers];
        public readonly int[] ScaleFactorsAt = new int[MaxMembers];
        public readonly int[] LinesAt = new int[MaxMembers];
        public readonly int[] GroupMembers = new int[MaxMembers];
        public readonly int[] GroupKind = new int[MaxMembers];
        public readonly int[] GroupBands = new int[MaxMembers];
        public readonly int[] GroupMatrixAt = new int[MaxMembers];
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

        bool isAfterMissingInput = (record[0] & ProRecordWriter.AfterMissingInput) != 0;
        bool follows = frame.FollowsGap || _lostBefore || isAfterMissingInput;
        _lostBefore = false;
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
            tail = FlushBeforeGap(out int beyond);
            _skip += isAfterMissingInput ? beyond : 0;
            Reset();
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        Charge(count);
        Array.Clear(_firstLength);
        for (int i = 0; i < count; i++)
        {
            try
            {
                Process(_subframes[i], record);
            }
            catch (InvalidDataException)
            {
                Lose();
                throw;
            }

            _context.CancellationToken.ThrowIfCancellationRequested();
        }

        _hasLast = true;
        _decodedSubframes += count;
        for (int i = 0; i < count; i++)
        {
            if (_subframes[i].HasExtendedHeader && _extendedSubframes++ == 0)
            {
                _firstExtendedOffset = frame.Bytes.FileStart;
            }
        }

        // The first positions of the frame's output that a frame before it shapes: the overlap of each channel's first subframe with the one before, whose window is the shorter one's
        // ("What crosses a lost frame"). After a gap they hold what the lost frame's state would have added.
        int firstLength = 0;
        for (int c = 0; c < _channels; c++)
        {
            firstLength = Math.Max(firstLength, _firstLength[c]);
        }

        int span = Math.Min((_frame / 2) + (firstLength / 2), _frame);
        if (follows)
        {
            Array.Fill(_marks, (byte)1, 0, span);
        }
        else if (_followsFailedUnit)
        {
            Mark(0, span, 2);
        }

        _followsFailedUnit = frame.FailsChecksum;

        for (int c = 0; c < _channels; c++)
        {
            Array.Copy(_accumulation[c], 0, _planar, c * _frame, _frame);
            Array.Copy(_accumulation[c], _frame, _accumulation[c], 0, _frame);
            Array.Clear(_accumulation[c], _frame, _frame);
        }

        _lastFirstSample = frame.FirstSample;
        int written = tail + (_lowRate is null ? Emit(frame.FirstSample, _from, _to) : Reconstruct(frame));
        if (_lowRate is not null && _isLastFrame)
        {
            written += FlushSynthesis(_isBeforeLoss);
        }

        Array.Copy(_marks, _frame, _marks, 0, _frame);
        Array.Clear(_marks, _frame, _frame);
        return written;
    }

    // Where a frame follows a gap, the part of the last overlap that no subframe changes any more is written after the last frame before the gap, as at the end of the stream:
    // Microsoft's decoder outputs every value that is complete (docs/design/wma-pro-decoding.md, "What crosses a lost frame").
    // Returns the samples written; positions: how many the tail holds past the dropped first frames, withheld ones included.
    private int FlushBeforeGap(out int positions)
    {
        positions = 0;
        int before = _lowRate is null ? 0 : FlushSynthesis(isBeforeGap: true);
        if (!_hasLast || _lastFirstSample < 0)
        {
            return before;
        }

        _hasLast = false;
        int longest = 0;
        for (int c = 0; c < _channels; c++)
        {
            longest = Math.Max(longest, _tailLength[c]);
        }

        int count = (_frame - longest) / 2;
        if (count <= 0)
        {
            return before;
        }

        positions = count;
        if (_lowRate is not null)
        {
            return before + EmitTail(_lastFirstSample + _frame, count);
        }

        _context.AddWork(DecodeWork.ForSample(4) * count * _channels);
        for (int c = 0; c < _channels; c++)
        {
            Array.Copy(_accumulation[c], 0, _planar, c * _frame, _frame);
        }

        // The tail is the end of the last frame's overlap: its positions keep the marks the last frame's subframes set (scale factors kept from before a gap), and where that frame
        // failed its checksum, what depends on it is left out of the measurements.
        if (_followsFailedUnit)
        {
            Mark(0, count, 2);
        }

        int written = Emit(_lastFirstSample + _frame, 0, count);
        return written;
    }

    // The part of the last overlap that no subframe changes any more, at the end of the stream; frame.Samples is what the feed states of it.
    private int Flush(in CodedFrame frame)
    {
        int before = _lowRate is null ? 0 : FlushSynthesis(_isBeforeLoss);
        if (!_hasLast)
        {
            return before;
        }

        _hasLast = false;
        int count = Math.Min(frame.Samples, _frame);
        if (count <= 0)
        {
            return before;
        }

        if (_lowRate is not null)
        {
            return before + EmitTail(frame.FirstSample, count);
        }

        _context.AddWork(DecodeWork.ForSample(4) * count * _channels);
        for (int c = 0; c < _channels; c++)
        {
            Array.Copy(_accumulation[c], 0, _planar, c * _frame, _frame);
        }

        if (_followsFailedUnit)
        {
            Mark(0, count, 2);
        }

        return Emit(frame.FirstSample, 0, count);
    }

    // The 32 kbit/s mode: the frame's coded channel and parts go to the reconstruction, which gives a frame of output two frames later.
    private int Reconstruct(in CodedFrame frame)
    {
        LowRateInput input = _lowRate!.Next;
        _parsed!.CopyTo(input);
        Array.Copy(_planar, 0, input.Mono, 0, _frame);
        input.FirstSample = frame.FirstSample;
        input.From = _from;
        input.To = _to;
        if (_lowStatus != LowRateStatus.Read)
        {
            Array.Fill(input.Marks, (byte)1);
        }
        else
        {
            Array.Copy(_marks, input.Marks, _frame);
        }

        if (frame.FailsChecksum)
        {
            _framesAfterFailed = RestartFrames;
        }
        else if (_framesAfterFailed > 0)
        {
            _framesAfterFailed--;
            MarkFailed(input.Marks);
        }

        if (_lowStatus == LowRateStatus.Refused && _refusedFrames++ == 0)
        {
            _firstRefusedOffset = frame.Bytes.FileStart;
        }

        // The output of the frames around depends on this one's input and parameters.
        if (_lowStatus is LowRateStatus.Refused or LowRateStatus.Incomplete)
        {
            _lowRate.MarkNeighbors(1);
        }
        else if (frame.FailsChecksum)
        {
            _lowRate.MarkNeighbors(2);
        }

        return _lowRate.Push(_lowOutput!) ? EmitOutput(_lowOutput!) : 0;
    }

    // isBeforeGap: frames are lost after the last one, so what needs them is withheld; at the end of the stream they count as silence, as in Microsoft's decoder.
    private int FlushSynthesis(bool isBeforeGap)
    {
        if (isBeforeGap)
        {
            _lowRate!.CutAtGap();
        }

        int written = 0;
        while (_lowRate!.Flush(_lowOutput!))
        {
            written += EmitOutput(_lowOutput!);
        }

        return written;
    }

    private int EmitTail(long first, int count)
    {
        _context.AddWork(DecodeWork.ForSample(4) * count * _channels);
        _lowRate!.Tail(_lowOutput!, count);
        _lowOutput!.FirstSample = first;
        if (_framesAfterFailed > 0)
        {
            MarkFailed(_lowOutput.Marks);
        }

        return EmitOutput(_lowOutput);
    }

    private static void MarkFailed(byte[] marks)
    {
        for (int i = 0; i < marks.Length; i++)
        {
            if (marks[i] == 0)
            {
                marks[i] = 2;
            }
        }
    }

    private int EmitOutput(LowRateOutput output)
    {
        Array.Copy(output.Planar, 0, _planar, 0, 2 * _frame);
        if (output.IsRestart)
        {
            _restartFrames = RestartFrames;
        }

        if (_restartFrames > 0)
        {
            _restartFrames--;
            for (int i = output.From; i < output.To; i++)
            {
                if (output.Marks[i] == 0)
                {
                    output.Marks[i] = 3;
                }
            }
        }

        return Emit(output.FirstSample, output.From, output.To, output.Marks);
    }

    // Writes the planar frame's samples from first to end (positions within it), leaving out the runs that depend on lost state.
    private int Emit(long first, int from, int end, byte[]? marks = null)
    {
        marks ??= _marks;
        _sink ??= _context.DeclareOutput(new PcmFormat(_p.SampleRate, _channels, 32, SampleFormat.Float32) { ChannelLayout = Layout() });
        int written = 0;
        int i = from;
        while (i < end)
        {
            byte mark = marks[i];
            int j = i + 1;
            while (j < end && marks[j] == mark)
            {
                j++;
            }

            int length = j - i;
            // After a gap Microsoft's decoder withholds as many samples as it wrote beyond a frame boundary before it, which are the first this one would write
            // (docs/design/samples-definition.md, question 9 (d)).
            if (mark != 1 && _skip > 0)
            {
                length = Math.Min(length, _skip);
                _skip -= length;
                _context.Withhold(first + i, length, WithholdReason.AfterGap);
                i += length;
                continue;
            }

            if (mark == 1)
            {
                _context.Withhold(first + i, length, WithholdReason.AfterGap);
            }
            else
            {
                if (mark >= 2)
                {
                    // 2: a failed checksum. 3: the 32 kbit/s mode running in after lost state.
                    _context.WithholdFromMeasurements(first + i, length, mark == 2 ? WithholdReason.ChecksumFailed : WithholdReason.StartUpFilter);
                }

                _sink.Write(new PcmBlock(first + i, length, _channels, _frame, _planar.AsSpan(i)));
                written += length;
            }

            i = j;
        }

        return written;
    }

    private IReadOnlyList<Speaker>? Layout() => WmaStreams.Layout(_p.ChannelMask, _channels);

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

    // A frame that is not decoded leaves the overlap of a lost one behind.
    private void Lose()
    {
        _lostBefore = true;
        _followsFailedUnit = false;
        _hasLast = false;
    }

    // Starts every channel as the stream's start does: nothing to overlap with and the last subframe as long as the frame. The last scale factor sets stay, as the frame's first
    // set for a channel replaces them; one used before that is withheld.
    private void Reset()
    {
        for (int c = 0; c < _channels; c++)
        {
            Array.Clear(_accumulation[c]);
            _tailLength[c] = _frame;
            _isTailSilent[c] = true;
            _isLastStale[c] = true;
        }

        Array.Clear(_marks);
        _followsFailedUnit = false;
        _framesAfterFailed = 0;
        _lowRate?.Reset();
    }

    // Finds where each subframe's values lie in the record and checks that they are all there.
    private int Parse(ReadOnlySpan<int> r)
    {
        if (r.Length < 3)
        {
            throw new InvalidDataException("the walk stored no subframes");
        }

        _from = Math.Clamp(r[0] & ~ProRecordWriter.AfterMissingInput, 0, _frame);
        _isLastFrame = (r[1] & ProRecordWriter.IsLastFrame) != 0;
        _isBeforeLoss = (r[1] & ProRecordWriter.IsBeforeLoss) != 0;
        _to = Math.Clamp(r[1] & ~(ProRecordWriter.IsLastFrame | ProRecordWriter.IsBeforeLoss), _from, _frame);
        int count = r[2];
        if (count < 1 || count > _channels * 32)
        {
            throw new InvalidDataException("the walk stored no subframes");
        }

        int at = 3;
        int[] filled = _filled;
        Array.Clear(filled);
        for (int i = 0; i < count; i++)
        {
            while (_subframes.Count <= i)
            {
                _subframes.Add(new Subframe());
            }

            Subframe s = _subframes[i];
            s.Mask = At(r, at++);
            int size = At(r, at++);
            s.HasExtendedHeader = (size & ProRecordWriter.ExtendedHeader) != 0;
            s.HasLayer = (size & ProRecordWriter.HasLayer) != 0;
            s.IsLossless = (size & ProRecordWriter.IsLossless) != 0;
            s.HasCoding = (size & ProRecordWriter.HasCoding) != 0;
            s.Size = size & ~(ProRecordWriter.ExtendedHeader | ProRecordWriter.HasLayer | ProRecordWriter.IsLossless | ProRecordWriter.HasCoding);
            s.Start = At(r, at++);
            if ((uint)s.Size >= (uint)_sizes || s.Mask <= 0 || (s.Mask >> _channels) != 0)
            {
                throw new InvalidDataException("a subframe's size or channels are not the stream's");
            }

            int length = _frame >> s.Size;
            s.Count = BitOperations.PopCount((uint)s.Mask);
            int member = 0;
            for (int c = 0; c < _channels; c++)
            {
                if ((s.Mask & (1 << c)) != 0)
                {
                    s.Channel[member++] = c;
                    if (filled[c] != s.Start || s.Start + length > _frame)
                    {
                        throw new InvalidDataException("the walk's subframes do not add up to the frame");
                    }

                    filled[c] += length;
                }
            }

            s.GroupCount = 0;
            s.Sent = 0;
            if (s.IsLossless)
            {
                for (int m = 0; m < s.Count; m++)
                {
                    s.LinesAt[m] = at;
                    at += length;
                }

                if (at > r.Length)
                {
                    throw new InvalidDataException("the walk's values end inside a subframe");
                }

                continue;
            }

            if (_channels > 1)
            {
                s.GroupCount = At(r, at++);
                if ((uint)s.GroupCount > (uint)s.Count)
                {
                    throw new InvalidDataException("a subframe has more channel groups than channels");
                }

                for (int g = 0; g < s.GroupCount; g++)
                {
                    s.GroupMembers[g] = At(r, at++);
                    s.GroupKind[g] = At(r, at++);
                    s.GroupBands[g] = At(r, at++);
                    int n = BitOperations.PopCount((uint)s.GroupMembers[g]);
                    if (s.GroupMembers[g] < 0 || (s.GroupMembers[g] >> s.Count) != 0 || s.GroupKind[g] is < 0 or > 2)
                    {
                        throw new InvalidDataException("a channel group's members are not the subframe's");
                    }

                    s.GroupMatrixAt[g] = at;
                    if (s.GroupKind[g] == ProRecordWriter.OnMatrix)
                    {
                        at += (n * (n - 1) / 2) + n;
                        if (at > r.Length)
                        {
                            throw new InvalidDataException("the walk's values end inside a subframe");
                        }
                    }
                }
            }

            s.Sent = At(r, at++);
            if (s.Sent != 0)
            {
                s.Step = At(r, at++);
                for (int m = 0; m < s.Count; m++)
                {
                    s.Modifier[m] = At(r, at++);
                }

                int bands = _p.BandEdges[s.Size].Length - 1;
                for (int m = 0; m < s.Count; m++)
                {
                    s.ScaleFactorsAt[m] = at;
                    int mode = At(r, at++);
                    if (mode == 0)
                    {
                        at += 1 + bands;
                    }
                    else if (mode == 1)
                    {
                        int changes = At(r, at++);
                        if (changes < 0 || changes > bands)
                        {
                            throw new InvalidDataException("a scale factor set has more changes than bands");
                        }

                        at += 2 * changes;
                    }
                    else if (mode != 2)
                    {
                        throw new InvalidDataException("a scale factor set has an unknown mode");
                    }

                    if (at > r.Length)
                    {
                        throw new InvalidDataException("the walk's values end inside a subframe");
                    }
                }

                for (int m = 0; m < s.Count; m++)
                {
                    s.LinesAt[m] = -1;
                    if ((s.Sent & (1 << m)) != 0)
                    {
                        s.LinesAt[m] = at;
                        at += length;
                    }
                }

                if (at > r.Length)
                {
                    throw new InvalidDataException("the walk's values end inside a subframe");
                }
            }

            if (s.HasLayer)
            {
                at = ParseLayer(s, r, at, length);
            }

            if (s.HasCoding)
            {
                at = ParseCoding(s, r, at, length);
            }
        }

        if (_lowRate is not null)
        {
            ParseLowRate(r, at, count);
        }

        for (int c = 0; c < _channels; c++)
        {
            if (filled[c] != _frame)
            {
                throw new InvalidDataException("the walk's subframes do not add up to the frame");
            }
        }

        return count;

        static int At(ReadOnlySpan<int> r, int index) => (uint)index < (uint)r.Length ? r[index] : throw new InvalidDataException("the walk's values end inside a subframe");
    }

    private static int ParseCoding(Subframe s, ReadOnlySpan<int> r, int at, int length)
    {
        if (at + 2 > r.Length)
        {
            throw new InvalidDataException("the walk's values end inside a subframe");
        }

        int start = r[at];
        int count = r[at + 1];
        at += 2;
        if (start < 0 || start > length || count < 1 || count > LowRateCoding.MaxBands || at + (count * BandValues) > r.Length)
        {
            throw new InvalidDataException("a coding-domain extension is outside its subframe");
        }

        s.CodingStart = start;
        s.CodingCount = count;
        s.CodingAt = at;
        for (int b = 0; b < count; b++, at += BandValues)
        {
            if (r[at] < start || r[at + 1] < r[at] || r[at + 1] > length || (uint)r[at + 2] > (uint)LowRateKind.Quiet || (uint)r[at + 4] > 2
                || (uint)r[at + 6] > 63 || (uint)r[at + 7] > 63)
            {
                throw new InvalidDataException("a coding-domain extension's band is outside its ranges");
            }
        }

        return at;
    }

    // The frame's parts of the 32 kbit/s mode, after its subframes, and the tiles of its first channel.
    private void ParseLowRate(ReadOnlySpan<int> r, int at, int count)
    {
        LowRateInput parsed = _parsed!;
        parsed.TileCount = 0;
        for (int i = 0; i < count; i++)
        {
            Subframe s = _subframes[i];
            if ((s.Mask & 1) == 0)
            {
                continue;
            }

            int length = _frame >> s.Size;
            int n = ProLowRate.TilesOf(length);
            for (int t = 0; t < n; t++)
            {
                if (parsed.TileCount == parsed.Tiles.Length)
                {
                    throw new InvalidDataException("a frame has more tiles than the reconstruction holds");
                }

                parsed.Tiles[parsed.TileCount++] = (s.Start + (t * length / n), length / n);
            }
        }

        int Value(ReadOnlySpan<int> values) => (uint)at < (uint)values.Length ? values[at++] : throw new InvalidDataException("the walk's values end inside a frame's parts");

        int status = Value(r);
        if ((uint)status >= 2 * ProRecordWriter.IsRestart)
        {
            throw new InvalidDataException("a frame's parts have an unknown state");
        }

        _lowStatus = (LowRateStatus)(status & (ProRecordWriter.IsRestart - 1));
        parsed.IsRestart = (status & ProRecordWriter.IsRestart) != 0;
        parsed.HasStereo = false;
        parsed.HasUpper = false;
        if (_lowStatus is not (LowRateStatus.Read or LowRateStatus.Incomplete))
        {
            return;
        }

        parsed.HasStereo = Value(r) != 0;
        if (parsed.HasStereo)
        {
            parsed.AtTwice = Math.Clamp(Value(r), 0, 2 * parsed.TileCount);
            for (int b = 0; b < LowRateStereo.Bands; b++)
            {
                parsed.Levels[b] = Math.Clamp(Value(r), -1000, 1000);
            }

            for (int b = 0; b < LowRateStereo.Bands; b++)
            {
                parsed.Correlations[b] = Math.Clamp(Value(r), 0, 10);
            }

            for (int b = 0; b < LowRateStereo.Bands; b++)
            {
                parsed.Phases[b] = Value(r) & 7;
            }
        }

        parsed.HasUpper = Value(r) != 0;
        if (!parsed.HasUpper)
        {
            return;
        }

        LowRateUpper upper = parsed.Upper;
        upper.Count = Value(r);
        upper.RegionTiles = Value(r);
        upper.Start = Value(r);
        if (upper.Count < 1 || upper.Count > LowRateUpper.MaxTiles || upper.Start is < 0 or >= ProLowRate.UpperEnd)
        {
            throw new InvalidDataException("an upper band is outside its ranges");
        }

        for (int t = 0; t < upper.Count; t++)
        {
            upper.Tiles[t] = Value(r);
            upper.Kinds[t] = Value(r);
            upper.Firsts[t] = Value(r);
            if ((uint)upper.Tiles[t] >= LowRateUpper.MaxTiles || (t > 0 && upper.Tiles[t] <= upper.Tiles[t - 1]) || (uint)upper.Kinds[t] > LowRateUpper.Interpolated
                || upper.Firsts[t] is < 0 or > 40)
            {
                throw new InvalidDataException("an upper band's tiles are outside their ranges");
            }
        }

        for (int i = 0; i < upper.Count * LowRateUpper.Bands; i++)
        {
            upper.Values[i] = Value(r);
        }

        for (int b = 0; b < LowRateUpper.Bands; b++)
        {
            upper.IsNoise[b] = Value(r) != 0;
            upper.Exponent[b] = Value(r);
            upper.IsInverted[b] = Value(r) != 0;
            upper.Vector[b] = Value(r);
            if ((uint)upper.Exponent[b] > 2 || (uint)upper.Vector[b] > 63)
            {
                throw new InvalidDataException("an upper band's vector is outside its ranges");
            }
        }
    }

    // The coding-domain extension of the first channel, over its dequantized lines: each band copies the coded lines below it or takes noise, is shaped and scaled to its level.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Extend(Subframe s, ReadOnlySpan<int> r, int member)
    {
        float[] lines = _lines[member];
        int start = s.CodingStart;
        for (int x = 0; x < start; x++)
        {
            _source[x] = lines[x];
        }

        ReadOnlySpan<float> noise = ProLayerNoise.Values;
        int at = s.CodingAt;
        for (int b = 0; b < s.CodingCount; b++, at += BandValues)
        {
            int from = r[at];
            int width = r[at + 1] - from;
            var kind = (LowRateKind)r[at + 2];
            double level = ProLowRateSynthesis.Amplitude(r[at + 3]);
            int exponent = r[at + 4];
            bool isInverted = r[at + 5] != 0;
            int vector = r[at + 6];
            Span<double> target = _band.AsSpan(0, width);
            if (kind is LowRateKind.Noise or LowRateKind.Quiet)
            {
                int first = kind == LowRateKind.Quiet ? 0 : (4 * vector) + 2;
                for (int i = 0; i < width; i++)
                {
                    target[i] = first + i < noise.Length ? noise[first + i] : 0;
                }
            }
            else
            {
                int starts = start - width + 1;
                int position = starts <= 64 ? vector : (int)(((((2L * vector) + 1) * starts) + 64) / 128);
                position = Math.Max(0, position);
                for (int i = 0; i < width; i++)
                {
                    target[i] = position + i < start ? _source[position + i] : 0;
                }
            }

            if (kind == LowRateKind.CopyWithNoise)
            {
                MixNoise(target, level, ProLowRateSynthesis.Amplitude(r[at + 8]), (4 * r[at + 7]) + 2, isInverted, noise);
            }
            else
            {
                ShapeToLevel(target, exponent, isInverted, level);
            }

            for (int i = 0; i < width; i++)
            {
                lines[from + i] = (float)target[i];
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ShapeToLevel(Span<double> target, int exponent, bool isInverted, double level)
    {
        double sum = 0;
        for (int i = 0; i < target.Length; i++)
        {
            double x = target[i];
            x = exponent == 0 ? (x < 0 ? -Math.Sqrt(-x) : Math.Sqrt(x)) : exponent == 2 ? x * Math.Abs(x) : x;
            target[i] = isInverted ? -x : x;
            sum += x * x;
        }

        if (!(sum > 0))
        {
            return;
        }

        double gain = level / Math.Sqrt(sum / target.Length);
        for (int i = 0; i < target.Length; i++)
        {
            target[i] *= gain;
        }
    }

    // A copy with noise: the lines that are 0 take the noise table at their own places, scaled to the noise level, and the others share what is left of the band's level.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void MixNoise(Span<double> target, double level, double noiseLevel, int first, bool isInverted, ReadOnlySpan<float> noise)
    {
        int width = target.Length;
        int empty = 0;
        double noiseSum = 0;
        double keptSum = 0;
        for (int i = 0; i < width; i++)
        {
            if (target[i] == 0)
            {
                empty++;
                double n = first + i < noise.Length ? noise[first + i] : 0;
                noiseSum += n * n;
            }
            else
            {
                keptSum += target[i] * target[i];
            }
        }

        double share = width == 0 ? 0 : (double)empty / width;
        double noiseGain = empty > 0 ? noiseLevel / Math.Max(Math.Sqrt(noiseSum / empty), 1e-30) : 0;
        double gain = share < 1 && keptSum > 0 ? (level - (share * noiseLevel)) / ((1 - share) * Math.Sqrt(keptSum / (width - empty))) : 0;
        if (isInverted)
        {
            gain = -gain;
        }

        for (int i = 0; i < width; i++)
        {
            target[i] = target[i] == 0 ? (first + i < noise.Length ? noise[first + i] * noiseGain : 0) : target[i] * gain;
        }
    }

    // Finds the bands of the upper band layer that follow a subframe's lines and checks them: every line, place and level in the range the walk reads them in.
    private static int ParseLayer(Subframe s, ReadOnlySpan<int> r, int at, int length)
    {
        if (s.Sent == 0 || s.Count > ProLayer.Members)
        {
            throw new InvalidDataException("a subframe without coded lines has an upper band layer");
        }

        for (int m = 0; m < s.Count; m++)
        {
            if (at + 2 > r.Length)
            {
                throw new InvalidDataException("the walk's values end inside a subframe");
            }

            int start = r[at];
            int count = r[at + 1];
            at += 2;
            if (start < 0 || start > length || count < 0 || count > ProLayer.MaxBands || at + (count * BandValues) > r.Length)
            {
                throw new InvalidDataException("an upper band layer is outside its subframe");
            }

            s.LayerStart[m] = start;
            s.LayerCount[m] = count;
            s.LayerAt[m] = at;
            for (int b = 0; b < count; b++, at += BandValues)
            {
                LayerBand band = BandAt(r, at);
                bool isNoise = band.Kind is LayerBandKind.Noise or LayerBandKind.Quiet;
                if (band.From < start || band.To < band.From || band.To > length || (uint)band.Kind > (uint)LayerBandKind.Quiet || (uint)band.Exponent > 2
                    || band.Level2 < -1 || band.Level2 > 2 * ProLayerReader.MaxLevel || band.SourceAt < 0 || band.SourceAt > (isNoise ? 254 : length)
                    || (band.Kind == LayerBandKind.CopyWithNoise && (band.NoiseAt < 0 || band.NoiseAt > 254 || band.NoiseLevel2 < LowestNoiseLevel || band.NoiseLevel2 > 2 * ProLayerReader.MaxLevel)))
                {
                    throw new InvalidDataException("an upper band layer's band is outside its ranges");
                }
            }
        }

        return at;
    }

    private static LayerBand BandAt(ReadOnlySpan<int> r, int at) => new()
    {
        From = r[at],
        To = r[at + 1],
        Kind = (LayerBandKind)r[at + 2],
        Level2 = r[at + 3],
        Exponent = r[at + 4],
        IsInverted = r[at + 5] != 0,
        SourceAt = r[at + 6],
        NoiseLevel2 = r[at + 7],
        NoiseAt = r[at + 8],
    };

    // The upper band layer of one channel, over its dequantized lines (16 bits' scale is what the levels and the noise are in; a sample size of 24 bits has lines 256 times as large).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void RebuildLayer(Subframe s, ReadOnlySpan<int> r, int member)
    {
        float[] lines = _lines[member];
        int start = s.LayerStart[member];
        double toSixteen = DetMath.PowerOfTwo(16 - _p.SampleSize);
        double fromSixteen = DetMath.PowerOfTwo(_p.SampleSize - 16);
        for (int x = 0; x < start; x++)
        {
            _source[x] = lines[x] * toSixteen;
        }

        int at = s.LayerAt[member];
        for (int b = 0; b < s.LayerCount[member]; b++, at += BandValues)
        {
            LayerBand band = BandAt(r, at);
            Span<double> target = _band.AsSpan(0, band.To - band.From);
            ProUpperBand.Rebuild(in band, _source.AsSpan(0, start), target);
            for (int i = 0; i < target.Length; i++)
            {
                lines[band.From + i] = (float)(target[i] * fromSixteen);
            }
        }
    }

    // The work of the frame before it is done: the floor of every output sample, and the stages of each subframe.
    private void Charge(int count)
    {
        long units = DecodeWork.ForSample(4) * _frame * _channels;
        if (_lowRate is not null)
        {
            // Nine transforms of 128 or 256 lines and the all-pass filters of two channels for each tile, over the frame's samples.
            units += (long)LowRateUnits * _frame;
        }

        for (int i = 0; i < count; i++)
        {
            Subframe s = _subframes[i];
            int length = _frame >> s.Size;
            units += (long)OverlapUnits * length * s.Count;
            if (s.IsLossless)
            {
                units += (long)DequantizeUnits * length * s.Count;
                continue;
            }

            if (s.HasCoding)
            {
                units += (long)LayerUnits * length;
            }

            if (s.HasLayer)
            {
                for (int m = 0; m < s.Count; m++)
                {
                    // The copy of the coded lines below the layer and the bands above it: at most a subframe's lines in each channel that takes part.
                    units += s.LayerCount[m] > 0 ? (long)LayerUnits * length : 0;
                }
            }
            if (s.Sent == 0)
            {
                continue;
            }

            int[] edges = _p.BandEdges[s.Size];
            int transformed = s.Sent;
            for (int g = 0; g < s.GroupCount; g++)
            {
                if (s.GroupKind[g] == 0)
                {
                    continue;
                }

                int n = BitOperations.PopCount((uint)s.GroupMembers[g]);
                long on = 0;
                for (int b = 0; b < edges.Length - 1; b++)
                {
                    if ((s.GroupBands[g] & (1 << b)) != 0)
                    {
                        on += edges[b + 1] - edges[b];
                    }
                }

                units += (long)n * n * on;
                if (_channels == 2 && n == 2)
                {
                    units += 2 * (length - on);
                }

                if ((s.GroupMembers[g] & s.Sent) != 0 && on > 0)
                {
                    transformed |= s.GroupMembers[g];
                }
            }

            if (s.HasLayer)
            {
                for (int m = 0; m < s.Count; m++)
                {
                    // A channel with a layer is transformed whether or not it sends lines or a group gives it any.
                    transformed |= s.LayerCount[m] > 0 ? 1 << m : 0;
                }
            }

            int bits = BitOperations.Log2((uint)(2 * length));
            units += (long)(DequantizeUnits + (2 * bits)) * length * BitOperations.PopCount((uint)transformed);
        }

        _context.AddWork(units);
    }

    private void Process(Subframe s, ReadOnlySpan<int> r)
    {
        int length = _frame >> s.Size;
        for (int m = 0; m < s.Count; m++)
        {
            int c = s.Channel[m];
            if (_firstLength[c] == 0)
            {
                _firstLength[c] = length;
            }
        }

        if (s.IsLossless)
        {
            for (int m = 0; m < s.Count; m++)
            {
                Unfold(r.Slice(s.LinesAt[m], length), _y);
                Place(s.Channel[m], s.Size, s.Start, true);
            }

            return;
        }

        if (s.Sent == 0)
        {
            for (int m = 0; m < s.Count; m++)
            {
                Place(s.Channel[m], s.Size, s.Start, false);
            }

            return;
        }

        for (int m = 0; m < s.Count; m++)
        {
            float[] lines = _lines[m];
            if (s.LinesAt[m] >= 0)
            {
                ToFloats(r.Slice(s.LinesAt[m], length), lines);
            }
            else
            {
                Array.Clear(lines, 0, length);
            }

            _isNonZero[m] = s.LinesAt[m] >= 0;
        }

        ApplyGroups(s, r, length);
        for (int m = 0; m < s.Count; m++)
        {
            ReadScaleFactors(s, r, m);
        }

        for (int m = 0; m < s.Count; m++)
        {
            bool isNonZero = _isNonZero[m] && Dequantize(s, m, length);
            if (s.HasLayer && s.LayerCount[m] > 0)
            {
                RebuildLayer(s, r, m);
                isNonZero = true;
            }

            if (s.HasCoding && s.Channel[m] == 0)
            {
                Extend(s, r, m);
                isNonZero = true;
            }

            if (isNonZero)
            {
                _transforms[s.Size].Transform(_lines[m].AsSpan(0, length), _y);
            }

            Place(s.Channel[m], s.Size, s.Start, isNonZero);
        }
    }

    // A lossless subframe's samples are its folded ones, so the transform's output is their mirroring alone: the inverse MDCT of the lines that are their DCT-IV,
    // y = -2^(1-B) times the samples unfolded to the window (docs/design/wma-pro-decoding.md, "Lossless subframes"). The values are integers below 2^24, so exact.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Unfold(ReadOnlySpan<int> u, float[] y)
    {
        float scale = (float)-DetMath.PowerOfTwo(1 - _p.SampleSize);
        int n = u.Length;
        int quarter = n / 2;
        for (int i = 0; i < quarter; i++)
        {
            y[i] = u[i + quarter] * scale;
        }

        for (int i = quarter; i < quarter + n; i++)
        {
            y[i] = -u[(3 * quarter) - 1 - i] * scale;
        }

        for (int i = quarter + n; i < 2 * n; i++)
        {
            y[i] = -u[i - (3 * quarter)] * scale;
        }
    }

    // The coded values as single precision floats: integers up to 2^24 are exact and larger ones round to nearest even.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ToFloats(ReadOnlySpan<int> values, float[] lines)
    {
        for (int x = 0; x < values.Length; x++)
        {
            lines[x] = values[x];
        }
    }

    // The channel transforms of the subframe's groups, band by band ("Channel transforms").
    private void ApplyGroups(Subframe s, ReadOnlySpan<int> r, int length)
    {
        int[] edges = _p.BandEdges[s.Size];
        Span<int> members = stackalloc int[MaxMembers];
        for (int g = 0; g < s.GroupCount; g++)
        {
            if (s.GroupKind[g] == 0)
            {
                continue;
            }

            int n = 0;
            for (int m = 0; m < s.Count; m++)
            {
                if ((s.GroupMembers[g] & (1 << m)) != 0)
                {
                    members[n++] = m;
                }
            }

            BuildMatrix(s, r, g, n);
            bool isStereo = _channels == 2 && n == 2;
            bool isAnyNonZero = false;
            for (int i = 0; i < n; i++)
            {
                isAnyNonZero |= _isNonZero[members[i]];
            }

            if (!isAnyNonZero)
            {
                continue;
            }

            for (int b = 0; b < edges.Length - 1; b++)
            {
                if ((s.GroupBands[g] & (1 << b)) != 0)
                {
                    TransformBand(members, n, edges[b], edges[b + 1]);
                }
                else if (isStereo)
                {
                    ScaleBand(members, edges[b], edges[b + 1]);
                }
            }

            for (int i = 0; i < n; i++)
            {
                _isNonZero[members[i]] = true;
            }
        }
    }

    // T applied to the members' values of lines from to end: row j of T is output member j, each product rounded and the sum taken in member order from 0.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void TransformBand(ReadOnlySpan<int> members, int n, int from, int end)
    {
        float[] matrix = _matrix;
        float[] values = _values;
        for (int x = from; x < end; x++)
        {
            for (int i = 0; i < n; i++)
            {
                values[i] = _lines[members[i]][x];
            }

            for (int j = 0; j < n; j++)
            {
                float sum = 0;
                for (int i = 0; i < n; i++)
                {
                    sum += matrix[(j * n) + i] * values[i];
                }

                _lines[members[j]][x] = sum;
            }
        }
    }

    // The bands of a stereo stream's pair that the transform is off in: both channels are scaled by 181/128.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ScaleBand(ReadOnlySpan<int> members, int from, int end)
    {
        const float Factor = 181f / 128f;
        float[] first = _lines[members[0]];
        float[] second = _lines[members[1]];
        for (int x = from; x < end; x++)
        {
            first[x] *= Factor;
            second[x] *= Factor;
        }
    }

    // The group's matrix, n x n in _matrix: the pair's, the default one of three to six members or the one built from the angles sent ("Matrices sent as angles").
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void BuildMatrix(Subframe s, ReadOnlySpan<int> r, int group, int n)
    {
        float[] t = _matrix;
        if (s.GroupKind[group] == ProRecordWriter.OnMatrix)
        {
            ReadOnlySpan<int> data = r.Slice(s.GroupMatrixAt[group], (n * (n - 1) / 2) + n);
            Span<double> d = stackalloc double[MaxMembers * MaxMembers];
            int angles = n * (n - 1) / 2;
            for (int j = 0; j < n; j++)
            {
                d[(j * n) + j] = data[angles + j] != 0 ? 1 : -1;
            }

            for (int i = 1; i < n; i++)
            {
                for (int x = 0; x < i; x++)
                {
                    int angle = data[(i * (i - 1) / 2) + x] & 63;
                    double sin;
                    double cos;
                    if (angle < 32)
                    {
                        sin = _angleSines[angle];
                        cos = _angleSines[32 - angle];
                    }
                    else
                    {
                        sin = _angleSines[64 - angle];
                        cos = -_angleSines[angle - 32];
                    }

                    for (int y = 0; y <= i; y++)
                    {
                        double a = d[(x * n) + y];
                        double b = d[(i * n) + y];
                        double first = sin * a;
                        double second = cos * b;
                        double third = cos * a;
                        double fourth = sin * b;
                        d[(x * n) + y] = first - second;
                        d[(i * n) + y] = third + fourth;
                    }
                }
            }

            // Microsoft's decoder holds the matrices in steps of 1/256 (found against its output, docs/design/wma-pro-decoding.md, "As built against Microsoft's PCM"): the finished matrix, computed in
            // double precision (single precision makes an entry of 184.4999925/256 a tie; rounding that tie to even would give Microsoft's 184 as well), is rounded to the nearest multiple, halves away from zero.
            for (int i = 0; i < n * n; i++)
            {
                t[i] = (float)(Math.Round(d[i] * 256, MidpointRounding.AwayFromZero) / 256);
            }

            return;
        }

        if (n == 2)
        {
            float q = _channels == 2 ? 1f : 181f / 256f;
            t[0] = q;
            t[1] = -q;
            t[2] = q;
            t[3] = q;
            return;
        }

        if (n < 3 || n > 6)
        {
            throw new InvalidDataException($"a group of {Counts.Number(n)} channels with no matrix sent has no default matrix");
        }

        int[] table = DefaultMatrices[n - 3];
        for (int i = 0; i < n * n; i++)
        {
            t[i] = table[i] / 256f;
        }
    }

    // The channel's scale factor set of this subframe, in _set[member] ("Scale factors").
    private void ReadScaleFactors(Subframe s, ReadOnlySpan<int> r, int member)
    {
        int c = s.Channel[member];
        int size = s.Size;
        int bands = _p.BandEdges[size].Length - 1;
        int[] set = _set[member];
        int at = s.ScaleFactorsAt[member];
        int mode = r[at];
        if (mode == 0)
        {
            int step = r[at + 1];
            int running = 45 / Math.Max(step, 1);
            for (int b = 0; b < bands; b++)
            {
                running += r[at + 2 + b];
                set[b] = running;
            }

            Store(c, set, size, bands);
            _lastStep[c] = Math.Max(step, 1);
            _isLastStale[c] = false;
            return;
        }

        Carry(c, size, set, bands);
        if (mode == 1)
        {
            int changes = r[at + 1];
            for (int i = 0; i < changes; i++)
            {
                int band = r[at + 2 + (2 * i)];
                if ((uint)band >= (uint)bands)
                {
                    throw new InvalidDataException("a scale factor change is outside the subframe's bands");
                }

                set[band] += r[at + 3 + (2 * i)];
            }

            Store(c, set, size, bands);
        }
        else if (_isLastStale[c])
        {
            // The set may come from before a gap: the subframe's window is withheld.
            int length = _frame >> size;
            Mark(s.Start + (_frame / 2) - (length / 2), 2 * length, 1);
        }
    }

    private void Store(int channel, int[] set, int size, int bands)
    {
        Array.Copy(set, _lastSet[channel], bands);
        _lastSize[channel] = size;
    }

    // The channel's last sent set carried over to another size ("Carrying a set over to another size"); 0 in every band where none was sent.
    private void Carry(int channel, int size, int[] target, int bands)
    {
        int source = _lastSize[channel];
        if (source < 0)
        {
            Array.Clear(target, 0, bands);
            return;
        }

        if (source == size)
        {
            Array.Copy(_lastSet[channel], target, bands);
            return;
        }

        int[] map = _carry[size][source];
        for (int b = 0; b < bands; b++)
        {
            target[b] = _lastSet[channel][map[b]];
        }
    }

    // X = c' x 10^(E / 20) with E = Q - (S - s) x t for every line of each band; false where every line is 0.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool Dequantize(Subframe s, int member, int length)
    {
        int[] edges = _p.BandEdges[s.Size];
        int bands = edges.Length - 1;
        int[] set = _set[member];
        int largest = set[0];
        for (int b = 1; b < bands; b++)
        {
            largest = Math.Max(largest, set[b]);
        }

        long quantization = (long)s.Step + s.Modifier[member];
        int step = _lastStep[s.Channel[member]];
        float[] lines = _lines[member];
        bool isNonZero = false;
        for (int b = 0; b < bands; b++)
        {
            long exponent = quantization - ((long)(largest - set[b]) * step);
            float gain = _gains[(int)Math.Clamp(exponent, MinExponent, MaxExponent) - MinExponent];
            for (int x = edges[b]; x < edges[b + 1]; x++)
            {
                float value = lines[x] * gain;
                lines[x] = value;
                isNonZero |= value != 0;
            }
        }

        return isNonZero;
    }

    // Adds the channel's subframe to its accumulation: the earlier subframe's second half with its falling window, then this one's first half with the rising one, and keeps this
    // one's second half for the next ("Windows and overlap"). y is the transform's output where the subframe has values, else all 0.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Place(int channel, int size, int start, bool hasValues)
    {
        int length = _frame >> size;
        float[] accumulation = _accumulation[channel];
        float[] tail = _tail[channel];
        int before = _tailLength[channel];
        int overlap = Math.Min(before, length);
        float[] rise = _rise[BitOperations.Log2((uint)(_frame / overlap))];
        if (!_isTailSilent[channel])
        {
            int at = start + (_frame / 2) - (before / 2);
            int whole = (before - overlap) / 2;
            for (int t = 0; t < whole; t++)
            {
                accumulation[at + t] += tail[t];
            }

            for (int t = 0; t < overlap; t++)
            {
                accumulation[at + whole + t] += tail[whole + t] * rise[overlap - 1 - t];
            }
        }

        if (hasValues)
        {
            float[] y = _y;
            int at = start + (_frame / 2) - (length / 2);
            int whole = (length - overlap) / 2;
            for (int i = 0; i < overlap; i++)
            {
                accumulation[at + whole + i] += y[whole + i] * rise[i];
            }

            for (int i = whole + overlap; i < length; i++)
            {
                accumulation[at + i] += y[i];
            }

            Array.Copy(y, length, tail, 0, length);
        }

        _isTailSilent[channel] = !hasValues;
        _tailLength[channel] = length;
    }
}
