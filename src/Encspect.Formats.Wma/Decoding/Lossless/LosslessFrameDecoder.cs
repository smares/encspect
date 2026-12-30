using System.Numerics;
using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding.Lossless;

// The decoding state of one stream of Windows Media Audio Lossless (docs/design/wma-lossless-decoding.md; its section names are used below): the filter parameters of the last seekable
// subframe, each channel's cascaded filters, update speed and AC memory, and the multichannel filter. Everything crosses subframes and frames up to the next seekable subframe, which
// clears it. The walk has read the residuals already (they depend on running sums the parser keeps), so this adds the reconstruction only.
internal sealed class LosslessFrameDecoder : IFrameDecoder
{
    private const int MaxMembers = 8;
    private const int MaxFilters = 8;
    private const int MaxOrder = 256;

    // Work units (docs/design/wma-lossless-decoding.md, "Cost per sample"): 2 for each tap of a cascaded or the multichannel filter and each sample, and a constant for each filter and sample.
    private const long TapUnits = 2;
    private const long FilterUnits = 16;

    // The multichannel filter's order is at most 32 and a stream has at most 8 channels.
    private const int MaxMultichannel = 32 * MaxMembers;

    private readonly OutOfRangeSamples _outOfRange = new(OutOfRangeRule.Clamp);
    private readonly DecodeContext _context;
    private readonly LosslessParameters _p;
    private readonly int _channels;
    private readonly int _frame;
    private readonly int _bits;
    private readonly bool _hasV3;
    private readonly int[][] _values;
    private readonly int[][] _output;
    private readonly int[] _planar;
    private readonly Cascade[][] _cascades;
    private readonly int[] _cascadeCount;
    private readonly int[] _updateSpeed;
    private readonly int[][] _acMemory;
    private readonly int[] _acBuffer;
    private readonly bool[] _coded = new bool[MaxMembers];
    private readonly List<Subframe> _subframes = [];
    private readonly int[] _filled;
    private int _used;
    private bool _isRestarted;
    private readonly int[] _y = new int[MaxMembers];
    private int[] _acCoefficients = new int[16];
    private int _acOrder;
    private int _acScaling;
    private bool _hasAc;
    private bool _isMidSide;
    private bool _hasMultichannel;
    private int _multichannelOrder;
    private int _multichannelScaling;
    private readonly int[][] _multichannelA;
    private readonly int[][] _multichannelX;
    private readonly int[] _multichannelHistory = new int[2 * MaxMultichannel];
    private readonly int[] _multichannelSigns = new int[2 * MaxMultichannel];
    private int _multichannelAt;
    private int _step = 1;
    private IPcmSink? _sink;
    private bool _lostBefore;
    private bool _isWaiting;
    // Why the frames up to the next seekable subframe are left out of the measurements, or null.
    private WithholdReason? _spanDoubt;

    public LosslessFrameDecoder(DecodeContext context, LosslessParameters parameters)
    {
        _context = context;
        _p = parameters;
        _channels = parameters.Channels;
        _frame = parameters.FrameLength;
        _bits = parameters.SampleSize;
        _hasV3 = parameters.HasLpcFlags;
        _values = new int[_channels][];
        _output = new int[_channels][];
        _cascades = new Cascade[_channels][];
        _cascadeCount = new int[_channels];
        _updateSpeed = new int[_channels];
        _acMemory = new int[_channels][];
        for (int c = 0; c < _channels; c++)
        {
            _values[c] = new int[_frame];
            _output[c] = new int[_frame];
            _cascades[c] = [.. Enumerable.Range(0, MaxFilters).Select(_ => new Cascade())];
            _acMemory[c] = new int[16];
        }

        _filled = new int[_channels];
        _multichannelA = new int[_channels][];
        _multichannelX = new int[_channels][];
        for (int c = 0; c < _channels; c++)
        {
            _multichannelA[c] = new int[MaxMultichannel];
            _multichannelX[c] = new int[_channels];
        }

        _planar = new int[_channels * _frame];
        _acBuffer = new int[16 + _frame];
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
    {
        _outOfRange.Report(_context, "wma.sample-out-of-range", _bits, "the stream's header states", "frame");
        return [];
    }

    // What one subframe's values lie at in the record.
    private sealed class Subframe
    {
        public int Start;
        public int Length;
        public int Members;
        public bool IsSeekable;
        public bool IsRaw;
        public int ParametersAt;
        public int CodedMask;
        public bool HasLpc;
        public int ZeroLowBits;
        public int DataAt;
    }

    // One cascaded filter (docs/design/wma-lossless-decoding.md, "Cascaded LMS filters"): coefficients, and the history and update entries in a window of N places in a buffer of 2N.
    private sealed class Cascade
    {
        public int Order;
        public int Scaling;
        public int[] Coefficients = new int[MaxOrder];
        public int[] History = new int[2 * MaxOrder];
        public int[] Entries = new int[2 * MaxOrder];
        public int At;
        public long Filtered;

        public void Clear(int order, int scaling)
        {
            Order = order;
            Scaling = scaling;
            Array.Clear(Coefficients, 0, order);
            Array.Clear(History, 0, 2 * order);
            Array.Clear(Entries, 0, 2 * order);
            At = order;
            Filtered = 0;
        }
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
        if (frame.FollowsGap || _lostBefore)
        {
            // What a lost frame took with it: every state up to the next seekable subframe (docs/design/wma-lossless-decoding.md, "What crosses a lost frame").
            _isWaiting = true;
            _spanDoubt = null;
        }

        _lostBefore = false;
        int trimEnd;
        try
        {
            trimEnd = Parse(record);
        }
        catch (InvalidDataException)
        {
            Lose();
            throw;
        }

        int count = _used;
        int written = Math.Clamp(_frame - trimEnd, 0, _frame);
        bool isWithheld = false;
        int first = 0;
        if (_isWaiting)
        {
            first = FirstSeekable(count);
            if (first < 0)
            {
                // No state to rebuild from: a frame of raw samples only needs none, but is written once the walk has reached a packet whose seekable bit is set after the loss (where
                // Microsoft's decoder restarts and then decodes on); the frames of the packets before it are not decoded, and one read there with stale sums is no frame.
                bool isRaw = _isRestarted && AllRaw(count);
                first = isRaw ? 0 : count;
                isWithheld = !isRaw;
            }
            else
            {
                isWithheld = first > 0;
                _isWaiting = false;
            }
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        // Declared before a span is withheld: a stream withheld whole has no other call, and its spans would reach no measurer.
        _sink ??= _context.DeclareOutput(new PcmFormat(_p.SampleRate, _channels, _bits, SampleFormat.Integer) { ChannelLayout = WmaStreams.Layout(_p.ChannelMask, _channels) });
        if (isWithheld && first == count)
        {
            _context.Withhold(frame.FirstSample, written, WithholdReason.AfterGap);
            return 0;
        }

        _context.AddWork(DecodeWork.ForSample((_bits + 7) / 8) * written * _channels);
        for (int i = first; i < count; i++)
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

        if (isWithheld)
        {
            _context.Withhold(frame.FirstSample, written, WithholdReason.AfterGap);
            return 0;
        }

        // Frames left unread before this one (CodedFrame.IsInDoubt) leave the state it decodes from in doubt. The host leaves such a frame out whole; the span set here
        // carries the doubt into the frames after it, where it holds no seekable subframe, as a failed container check does.
        if (frame.IsInDoubt)
        {
            _spanDoubt = WithholdReason.DamagedData;
        }

        // Such frames are written and left out of the measurements, up to the next seekable subframe.
        if (_spanDoubt is { } reason)
        {
            // The span ends at the first seekable subframe: the positions before it depend on the failed frame's state, those from it on do not.
            int seekable = FirstSeekable(count);
            int span = seekable < 0 ? written : Math.Min(written, _subframes[seekable].Start);
            _context.WithholdFromMeasurements(frame.FirstSample, span, reason);
            if (seekable >= 0)
            {
                _spanDoubt = null;
            }
        }

        if (frame.FailsChecksum)
        {
            _spanDoubt = WithholdReason.ChecksumFailed;
        }

        for (int c = 0; c < _channels; c++)
        {
            Array.Copy(_output[c], 0, _planar, c * _frame, _frame);
        }

        long outside = _outOfRange.Count;
        _outOfRange.Confine(_planar, _frame, _channels, written, _bits, frame.FirstSample, frame);
        // No encoder's input lies outside the depth: a frame that decodes beyond it is damaged, and so is the state it leaves to the frames up to the next seekable subframe.
        if (_outOfRange.Count > outside)
        {
            _context.WithholdFromMeasurements(frame.FirstSample, written, WithholdReason.DamagedData);
            _spanDoubt ??= WithholdReason.DamagedData;
        }

        _sink.Write(new PcmBlock(frame.FirstSample, written, _channels, _frame, _planar));
        return written;
    }

    private int FirstSeekable(int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (_subframes[i].IsSeekable)
            {
                return i;
            }
        }

        return -1;
    }

    private bool AllRaw(int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (!_subframes[i].IsRaw)
            {
                return false;
            }
        }

        return true;
    }

    // A frame that is not decoded leaves the state of a lost one behind.
    private void Lose()
    {
        _lostBefore = true;
        _spanDoubt = null;
    }

    // Finds where each subframe's values lie in the record and checks that they are all there; returns the end trim.
    private int Parse(ReadOnlySpan<int> r)
    {
        if (r.Length < 2)
        {
            throw new InvalidDataException("the walk stored no subframes");
        }

        int trimEnd = r[0];
        _isRestarted = (r[1] & LosslessRecordWriter.RestartedFlag) != 0;
        int count = r[1] & (LosslessRecordWriter.RestartedFlag - 1);
        if (count < 1 || count > _channels * 32)
        {
            throw new InvalidDataException("the walk stored no subframes");
        }

        int at = 2;
        int[] filled = _filled;
        Array.Clear(filled);
        _used = 0;
        for (int i = 0; i < count; i++)
        {
            while (_subframes.Count <= i)
            {
                _subframes.Add(new Subframe());
            }

            Subframe s = _subframes[i];
            s.Start = At(r, at++);
            s.Length = At(r, at++);
            s.Members = At(r, at++);
            s.HasLpc = false;
            s.ParametersAt = 0;
            int flags = At(r, at++);
            s.IsSeekable = (flags & LosslessRecordWriter.SeekableFlag) != 0;
            s.IsRaw = (flags & LosslessRecordWriter.RawFlag) != 0;
            if (s.Length < 1 || s.Length > _frame || s.Start < 0 || s.Start + s.Length > _frame || s.Members <= 0 || (s.Members >> _channels) != 0)
            {
                throw new InvalidDataException("a subframe's length or channels are not the stream's");
            }

            for (int c = 0; c < _channels; c++)
            {
                if ((s.Members & (1 << c)) != 0)
                {
                    if (filled[c] != s.Start)
                    {
                        throw new InvalidDataException("the walk's subframes do not add up to the frame");
                    }

                    filled[c] += s.Length;
                }
            }

            if (s.IsSeekable)
            {
                s.ParametersAt = at;
                at = SkipParameters(r, at);
            }

            if (s.IsRaw)
            {
                s.CodedMask = (1 << _channels) - 1;
                s.ZeroLowBits = At(r, at++);
                s.DataAt = at;
                at += _channels * s.Length;
            }
            else
            {
                s.CodedMask = At(r, at++);
                s.HasLpc = At(r, at++) != 0;
                s.ZeroLowBits = At(r, at++);
                s.DataAt = at;
                if ((s.CodedMask >> _channels) != 0)
                {
                    throw new InvalidDataException("a coded channel is not the stream's");
                }

                at += BitOperations.PopCount((uint)s.CodedMask) * s.Length;
            }

            if (at > r.Length || s.ZeroLowBits is < 0 or > 32)
            {
                throw new InvalidDataException("the walk's values end inside a subframe");
            }

            _used = i + 1;
        }

        for (int c = 0; c < _channels; c++)
        {
            if (filled[c] != _frame)
            {
                throw new InvalidDataException("the walk's subframes do not add up to the frame");
            }
        }

        return trimEnd;

        static int At(ReadOnlySpan<int> r, int index) => (uint)index < (uint)r.Length ? r[index] : throw new InvalidDataException("the walk's values end inside a subframe");
    }

    // The end of a seekable subframe's parameters, checking their counts.
    private int SkipParameters(ReadOnlySpan<int> r, int at)
    {
        int flags = At(r, at++);
        if ((flags & 1) != 0)
        {
            int order = At(r, at++);
            at++;
            if (order is < 1 or > 16)
            {
                throw new InvalidDataException("the AC filter's order is not 1 to 16");
            }

            at += order;
        }

        if ((flags & 4) != 0)
        {
            int order = At(r, at++);
            at++;
            if (At(r, at++) != 0)
            {
                at += (order * _channels * _channels) + (_channels * (_channels - 1) / 2);
            }
        }

        bool hasCoefficients = At(r, at++) != 0;
        for (int c = 0; c < _channels; c++)
        {
            int n = At(r, at++);
            if (n is < 1 or > MaxFilters)
            {
                throw new InvalidDataException("a channel's count of cascaded filters is not 1 to 8");
            }

            for (int i = 0; i < n; i++)
            {
                int order = At(r, at++);
                if (order is < 8 or > MaxOrder)
                {
                    throw new InvalidDataException("a cascaded filter's order is not one the decoder reads");
                }
            }

            at += n;
            if (hasCoefficients)
            {
                for (int i = 0; i < n; i++)
                {
                    int kept = At(r, at++);
                    at += kept;
                }
            }
        }

        at += 2;
        if (at > r.Length)
        {
            throw new InvalidDataException("the walk's values end inside a subframe");
        }

        return at;

        static int At(ReadOnlySpan<int> r, int index) => (uint)index < (uint)r.Length ? r[index] : throw new InvalidDataException("the walk's values end inside a subframe");
    }

    // Reads and applies one subframe: a seekable one clears and sets the state first, then the stages run ("Order of the stages") and the values go to the output.
    private void Process(Subframe s, ReadOnlySpan<int> r)
    {
        int length = s.Length;
        if (s.IsSeekable)
        {
            ApplyParameters(r, s.ParametersAt);
        }

        int at = s.DataAt;
        if (s.IsRaw)
        {
            for (int c = 0; c < _channels; c++)
            {
                r.Slice(at, length).CopyTo(_values[c]);
                at += length;
            }

            Output(s);
            return;
        }

        if (s.HasLpc)
        {
            throw new InvalidDataException("a subframe with LPC parameters, which the decoder cannot rebuild");
        }

        for (int c = 0; c < _channels; c++)
        {
            _coded[c] = (s.CodedMask & (1 << c)) != 0;
            if (_coded[c])
            {
                r.Slice(at, length).CopyTo(_values[c]);
                at += length;
            }
            else
            {
                Array.Clear(_values[c], 0, length);
            }
        }

        // The floor of the frame covers the output; the filters are charged here, per subframe and channel, before they run: 2 units a tap and a constant for each filter and sample (the
        // window's copies and the loop around the sums), so that the high orders and the multichannel filter are covered by their weight.
        for (int c = 0; c < _channels; c++)
        {
            if (!_coded[c])
            {
                continue;
            }

            long taps = 0;
            for (int f = 0; f < _cascadeCount[c]; f++)
            {
                taps += _cascades[c][f].Order;
            }

            long units = ((TapUnits * taps) + (FilterUnits * _cascadeCount[c])) * length;
            if (_hasMultichannel)
            {
                units += ((TapUnits * ((_multichannelOrder * _channels) + c)) + FilterUnits) * length;
            }

            _context.AddWork(units);
        }

        if (_hasAc)
        {
            _context.AddWork((long)_acOrder * length * _channels);
        }

        for (int c = 0; c < _channels; c++)
        {
            if (_coded[c])
            {
                RunCascades(c, length, s.IsSeekable);
            }
        }

        if (_hasMultichannel)
        {
            RunMultichannel(length);
        }

        if (_isMidSide && _channels == 2 && (_coded[0] || _coded[1]))
        {
            UndoMidSide(length);
        }

        if (_hasAc)
        {
            for (int c = 0; c < _channels; c++)
            {
                RunAc(c, length);
            }
        }

        if (_step != 1)
        {
            for (int c = 0; c < _channels; c++)
            {
                Scale(_values[c], length, _step);
            }
        }

        Output(s);
    }

    // The subframe's channels to the frame's output, each value times 2^P (wrapped to 32 bits). A value outside the sample size is left to the confinement of the whole frame; only
    // the channels the subframe holds write ("Channels a subframe does not hold").
    private void Output(Subframe s)
    {
        int shift = s.ZeroLowBits;
        for (int c = 0; c < _channels; c++)
        {
            if ((s.Members & (1 << c)) == 0)
            {
                continue;
            }

            int[] values = _values[c];
            int[] output = _output[c];
            for (int n = 0; n < s.Length; n++)
            {
                output[s.Start + n] = shift >= 32 ? 0 : values[n] << shift;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Scale(int[] values, int length, int step)
    {
        for (int n = 0; n < length; n++)
        {
            values[n] *= step;
        }
    }

    // A seekable subframe's parameters: everything is cleared, then the parameters are set, and the coefficients they send replace the cleared ones.
    private void ApplyParameters(ReadOnlySpan<int> r, int at)
    {
        for (int c = 0; c < _channels; c++)
        {
            Array.Clear(_acMemory[c]);
            for (int f = 0; f < MaxFilters; f++)
            {
                _cascades[c][f].Order = 0;
                _cascades[c][f].Filtered = 0;
            }
        }

        int flags = r[at++];
        _hasAc = (flags & 1) != 0;
        _isMidSide = (flags & 2) != 0;
        _hasMultichannel = (flags & 4) != 0;
        if (_hasAc)
        {
            _acOrder = r[at++];
            _acScaling = r[at++];
            for (int i = 0; i < _acOrder; i++)
            {
                _acCoefficients[i] = (short)r[at++];
            }
        }

        if (_hasMultichannel)
        {
            _multichannelOrder = r[at++];
            _multichannelScaling = r[at++];
            bool hasValues = r[at++] != 0;
            int n = _multichannelOrder * _channels;
            for (int c = 0; c < _channels; c++)
            {
                Array.Clear(_multichannelA[c], 0, n);
                Array.Clear(_multichannelX[c]);
            }

            if (hasValues)
            {
                for (int c = 0; c < _channels; c++)
                {
                    for (int k = 0; k < n; k++)
                    {
                        _multichannelA[c][k] = (short)r[at++];
                    }
                }

                for (int c = 1; c < _channels; c++)
                {
                    for (int j = 0; j < c; j++)
                    {
                        _multichannelX[c][j] = (short)r[at++];
                    }
                }
            }

            Array.Clear(_multichannelHistory, 0, 2 * n);
            Array.Clear(_multichannelSigns, 0, 2 * n);
            _multichannelAt = n;
        }

        bool hasCoefficients = r[at++] != 0;
        Span<int> orders = stackalloc int[MaxFilters];
        Span<int> scalings = stackalloc int[MaxFilters];
        for (int c = 0; c < _channels; c++)
        {
            int n = r[at++];
            _cascadeCount[c] = n;
            for (int i = 0; i < n; i++)
            {
                orders[i] = r[at++];
            }

            for (int i = 0; i < n; i++)
            {
                scalings[i] = r[at++];
                _cascades[c][i].Clear(orders[i], scalings[i]);
            }

            if (hasCoefficients)
            {
                for (int i = 0; i < n; i++)
                {
                    int kept = r[at++];
                    for (int j = 0; j < kept; j++)
                    {
                        _cascades[c][i].Coefficients[j] = (short)r[at++];
                    }
                }
            }
        }

        at++;
        _step = r[at];
    }

    // The channel's cascaded filters over the subframe, the last first, each over all of it ("Cascaded LMS filters", "Update speed").
    private void RunCascades(int channel, int length, bool isSeekable)
    {
        int speed = isSeekable ? 16 : 8;
        int[] values = _values[channel];
        for (int f = _cascadeCount[channel] - 1; f >= 0; f--)
        {
            Cascade cascade = _cascades[channel][f];
            if (speed != _updateSpeed[channel])
            {
                ChangeSpeed(cascade, speed);
            }

            Run(cascade, values, length, speed, _bits);
            cascade.Filtered += length;
        }

        _updateSpeed[channel] = speed;
    }

    // The stored update entries after a change of the speed: doubled (to 16) or halved toward 0 (to 8), as 16 bits. With the V3 RTM flag all N entries; without it the first t + 1 of the
    // window, t = (s - 1) mod N for the s samples the filter has filtered since it was cleared, none where s is 0.
    private void ChangeSpeed(Cascade cascade, int speed)
    {
        int n = cascade.Order;
        int count = _hasV3 ? n : cascade.Filtered == 0 ? 0 : (int)((cascade.Filtered - 1) % n) + 1;
        for (int j = 0; j < count; j++)
        {
            int d = cascade.Entries[cascade.At + j];
            cascade.Entries[cascade.At + j] = speed == 16 ? (short)(d * 2) : d / 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Run(Cascade filter, int[] values, int length, int speed, int bits)
    {
        int n = filter.Order;
        int q = filter.Scaling;
        int round = (1 << q) >> 1;
        int[] a = filter.Coefficients;
        int[] h = filter.History;
        int[] d = filter.Entries;
        int at = filter.At;
        int low = -(1 << (bits - 1));
        int high = (1 << (bits - 1)) - 1;
        int first = n >> 4;
        int second = n >> 3;
        for (int i = 0; i < length; i++)
        {
            int e = values[i];
            int p = round + Dot(a, 0, h, at, n);
            if (e > 0)
            {
                Update(a, d, at, n, true);
            }
            else if (e < 0)
            {
                Update(a, d, at, n, false);
            }

            int x = e + (p >> q);
            if (at == 0)
            {
                Array.Copy(h, 0, h, n, n);
                Array.Copy(d, 0, d, n, n);
                at = n;
            }

            at--;
            h[at] = Math.Clamp(x, low, high);
            d[at] = Math.Sign(x) * speed;
            d[at + first] >>= 2;
            d[at + second] >>= 1;
            values[i] = x;
        }

        filter.At = at;
    }

    // The sum of the products of a[from..] and b[start..], n of them, wrapped to 32 bits.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int Dot(int[] a, int from, int[] b, int start, int n)
    {
        int i = 0;
        int sum = 0;
        if (Vector.IsHardwareAccelerated && n >= Vector<int>.Count)
        {
            Vector<int> total = Vector<int>.Zero;
            for (; i + Vector<int>.Count <= n; i += Vector<int>.Count)
            {
                total += new Vector<int>(a, from + i) * new Vector<int>(b, start + i);
            }

            sum = Vector.Sum(total);
        }

        for (; i < n; i++)
        {
            sum += a[from + i] * b[start + i];
        }

        return sum;
    }

    // a[j] becomes a[j] + d[at + j] (or minus it), wrapped to 16 bits.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Update(int[] a, int[] d, int at, int n, bool isAdd)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated && n >= Vector<int>.Count)
        {
            for (; i + Vector<int>.Count <= n; i += Vector<int>.Count)
            {
                var x = new Vector<int>(a, i);
                var y = new Vector<int>(d, at + i);
                Vector<int> sum = isAdd ? x + y : x - y;
                Vector.ShiftRightArithmetic(Vector.ShiftLeft(sum, 16), 16).CopyTo(a, i);
            }
        }

        for (; i < n; i++)
        {
            a[i] = (short)(isAdd ? a[i] + d[at + i] : a[i] - d[at + i]);
        }
    }

    // The multichannel filter over the subframe, sample by sample across all channels ("Multichannel LMS filter").
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void RunMultichannel(int length)
    {
        int channels = _channels;
        int n = _multichannelOrder * channels;
        int z = _multichannelScaling;
        int round = (1 << z) >> 1;
        int[] history = _multichannelHistory;
        int[] signs = _multichannelSigns;
        int at = _multichannelAt;
        int low = -(1 << (_bits - 1));
        int high = (1 << (_bits - 1)) - 1;
        Span<int> e = stackalloc int[MaxMembers];
        int[] y = _y;
        for (int i = 0; i < length; i++)
        {
            for (int c = 0; c < channels; c++)
            {
                e[c] = _values[c][i];
            }

            for (int c = 0; c < channels; c++)
            {
                if (_coded[c])
                {
                    int p = Dot(_multichannelA[c], 0, history, at, n);
                    int[] cross = _multichannelX[c];
                    for (int j = 0; j < c; j++)
                    {
                        p += cross[j] * y[j];
                    }

                    y[c] = e[c] + ((p + round) >> z);
                }
                else
                {
                    y[c] = e[c];
                }
            }

            for (int c = 0; c < channels; c++)
            {
                if (e[c] == 0)
                {
                    continue;
                }

                bool isAdd = e[c] > 0;
                Update(_multichannelA[c], signs, at, n, isAdd);
                int[] cross = _multichannelX[c];
                for (int j = 0; j < c; j++)
                {
                    int sign = Math.Sign(y[j]);
                    cross[j] = (short)(isAdd ? cross[j] + sign : cross[j] - sign);
                }
            }

            if (at == 0)
            {
                Array.Copy(history, 0, history, n, n);
                Array.Copy(signs, 0, signs, n, n);
                at = n;
            }

            at -= channels;
            for (int c = 0; c < channels; c++)
            {
                history[at + c] = Math.Clamp(y[c], low, high);
                signs[at + c] = Math.Sign(y[c]);
                _values[c][i] = y[c];
            }
        }

        _multichannelAt = at;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void UndoMidSide(int length)
    {
        int[] left = _values[0];
        int[] right = _values[1];
        for (int i = 0; i < length; i++)
        {
            left[i] -= right[i] >> 1;
            right[i] += left[i];
        }
    }

    // The AC filter over a channel: y(n) = x(n) + ((sum of c[j] y(n - 1 - j)) >> T), feeding back its own outputs, with the channel's last outputs kept for the next subframe.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void RunAc(int channel, int length)
    {
        int order = _acOrder;
        int[] buffer = _acBuffer;
        int[] memory = _acMemory[channel];
        int[] values = _values[channel];
        Array.Copy(memory, 0, buffer, 0, order);
        for (int n = 0; n < length; n++)
        {
            int sum = 0;
            for (int j = 0; j < order; j++)
            {
                sum += _acCoefficients[j] * buffer[order + n - 1 - j];
            }

            int y = values[n] + (sum >> _acScaling);
            buffer[order + n] = y;
            values[n] = y;
        }

        Array.Copy(buffer, length, memory, 0, order);
    }
}
