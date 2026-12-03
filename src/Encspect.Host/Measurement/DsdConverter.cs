using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Host.Measurement;

// The conversion of one DSD bit rate (docs/design/dsd-to-pcm.md): the total decimation M, the output rate and the integer filter tables of that M.
internal sealed class DsdPlan
{
    // The output rate lies in [128 kHz, 256 kHz): 176.4 kHz for the 44.1 kHz family of DSD rates and 192 kHz for the 48 kHz family.
    private const int LowestOutputRate = 128_000;
    private const int HighestOutputRate = 256_000;

    // The passband edge as a fraction of the output rate: 200 / 441 (80 kHz at 176.4 kHz, 87,075 Hz at 192 kHz).
    private const long PassbandNumerator = 200;
    private const long PassbandDenominator = 441;

    // The most bytes of one channel taken at once, so that the stages' buffers stay small whatever a decoder's block holds.
    internal const int ChunkBytes = 4096;

    // Work units of one lookup of the first stage. A lookup is a load from a 1 KiB table that the byte picks, with its address depending on the data, and costs about
    // twice a halfband tap's multiply and add: fitted to the converter's time at the five DSD rates on linux-x64, a lookup took 0.89 ns and a halfband unit 0.49 ns, with nothing left over
    // per byte. The chains of DSD512 and DSD1024 are a large share of lookups (11 of 30 units a byte at one unit each), which a weight of 1 charged too little.
    private const int LookupUnits = 2;

    private static readonly DsdPlan?[] Cache = new DsdPlan?[5];

    private DsdPlan(int k, long bitRate)
    {
        K = k;
        Decimation = 1 << k;
        BytesPerOutput = Decimation / 8;
        BitRate = bitRate;
        OutputRate = (int)(bitRate / Decimation);
        PassbandHertz = (int)((OutputRate * PassbandNumerator * 2 + PassbandDenominator) / (2 * PassbandDenominator));
        int[] half = DsdTables.FirstStageHalves[k - 4];
        FirstBytes = half.Length * 2 / 8;
        FirstHalf = half;
        Sides = DsdTables.HalfbandSides[k - 4];
        StopbandTenths = DsdTables.StopbandMillidecibels[k - 4] / 100;
        int support = (FirstBytes - 1) / 2;
        long numerator = (long)FirstBytes * LookupUnits * (1 << (k - 3));
        for (int s = 0; s < Sides.Length; s++)
        {
            int halfLength = (2 * Sides[s].Length) - 1;
            support += halfLength << s;
            numerator += (long)(1 + (2 * Sides[s].Length)) * ((1 << (k - 3)) >> (s + 1));
        }

        SupportBytes = support;
        UnitsNumerator = numerator;
        Tables = BuildTables(half);
    }

    public int K { get; }

    // The total decimation: the bit rate over the output rate.
    public int Decimation { get; }

    // The bytes of one channel that make an output sample.
    public int BytesPerOutput { get; }

    public long BitRate { get; }

    public int OutputRate { get; }

    public int PassbandHertz { get; }

    public int StopbandTenths { get; }

    // The bytes of the first stage's window.
    public int FirstBytes { get; }

    public int[] FirstHalf { get; }

    // The taps at the odd offsets from the center, of each halfband stage, first stage first.
    public int[][] Sides { get; }

    // For each byte of the first stage's window, the sum of its eight signed taps for each byte value: the window's output is the sum of the entries its bytes pick.
    public int[][] Tables { get; }

    // How many bytes to each side of the byte an output stands for its inputs reach.
    public int SupportBytes { get; }

    // Work units for a byte of a channel, times 2^(k - 3): the first stage's lookups at LookupUnits each, and each halfband's nonzero taps over its input's bytes per sample.
    public long UnitsNumerator { get; }

    public long Units(long bytes, int channels)
    {
        long denominator = 1L << (K - 3);
        long perChannel = (bytes * UnitsNumerator) + denominator - 1;
        return (perChannel / denominator) * channels;
    }

    // The bytes of a channel the stages keep between blocks, and the ints of their buffers, for the memory bound.
    public long StateBytes
    {
        get
        {
            long bytes = FirstBytes + (4L * (ChunkBytes + FirstBytes));
            for (int s = 0; s < Sides.Length; s++)
            {
                bytes += 4L * (((ChunkBytes >> s) + (4 * Sides[s].Length) + 8));
            }

            return bytes + (4L * ((ChunkBytes / BytesPerOutput) + 2));
        }
    }

    // Null with the reason where the bit rate does not convert.
    public static DsdPlan? TryCreate(long bitRate, out string? reason)
    {
        reason = null;
        for (int k = 4; k <= 8; k++)
        {
            long m = 1L << k;
            long rate = bitRate / m;
            if (bitRate % m == 0 && rate >= LowestOutputRate && rate < HighestOutputRate)
            {
                return Cache[k - 4] is { } cached && cached.BitRate == bitRate ? cached : Cache[k - 4] = new DsdPlan(k, bitRate);
            }
        }

        reason = bitRate >= (long)HighestOutputRate * 256 ? "the DSD rate is above the highest the conversion takes" : "the DSD rate does not convert to a whole output rate";
        return null;
    }

    public DsdConversion Record() => new()
    {
        SourceBitRate = BitRate,
        OutputRate = OutputRate,
        Decimation = Decimation,
        PassbandHertz = PassbandHertz,
        StopbandTenths = StopbandTenths,
        FilterVersion = DsdTables.Version,
    };

    // The table of window byte p: the sum of the eight taps of that byte, each signed by its bit (1 is +1, 0 is -1, the first sample in the most significant bit).
    private static int[][] BuildTables(int[] half)
    {
        int length = half.Length * 2;
        int bytes = length / 8;
        var tables = new int[bytes][];
        for (int p = 0; p < bytes; p++)
        {
            var table = new int[256];
            for (int value = 0; value < 256; value++)
            {
                int sum = 0;
                for (int b = 0; b < 8; b++)
                {
                    int index = (8 * p) + b;
                    int tap = index < half.Length ? half[index] : half[length - 1 - index];
                    sum += ((value >> (7 - b)) & 1) != 0 ? tap : -tap;
                }

                table[value] = sum;
            }

            tables[p] = table;
        }

        return tables;
    }
}

// One channel's stages: the first stage's lookups on the bytes, then the halfbands. Each output depends only on the bytes around the one it stands for (output n
// stands for the middle of byte n * BytesPerOutput), so the result never depends on where a block starts. A segment is a run of consecutive bytes: Begin starts one with empty
// history, and the outputs that would read before its start are not made.
internal sealed class DsdChain
{
    private readonly DsdPlan _plan;
    private readonly byte[] _window;
    private readonly int[] _first;
    private readonly HalfbandStage[] _stages;
    private readonly int[] _scratchA;
    private readonly int[] _scratchB;
    private long _segmentStart;
    private long _next;

    public DsdChain(DsdPlan plan)
    {
        _plan = plan;
        _window = new byte[plan.FirstBytes - 1 + DsdPlan.ChunkBytes];
        _first = new int[DsdPlan.ChunkBytes];
        _stages = new HalfbandStage[plan.Sides.Length];
        for (int s = 0; s < _stages.Length; s++)
        {
            _stages[s] = new HalfbandStage(plan.Sides[s], (DsdPlan.ChunkBytes >> s) + 2);
        }

        int outputs = (DsdPlan.ChunkBytes / plan.BytesPerOutput) + 2;
        _scratchA = new int[DsdPlan.ChunkBytes];
        _scratchB = new int[Math.Max(outputs, DsdPlan.ChunkBytes / 2 + 2)];
    }

    // The index of the next output to be made (absolute: output n stands for byte n * BytesPerOutput); valid after Begin.
    public long NextOutput { get; private set; }

    // Starts a segment at the byte index; NextOutput is then the first output that reads only bytes of the segment.
    public void Begin(long startByte)
    {
        _segmentStart = startByte;
        _next = startByte;
        long index = startByte + ((_plan.FirstBytes - 1) / 2);
        foreach (HalfbandStage stage in _stages)
        {
            index = stage.Begin(index);
        }

        NextOutput = index;
    }

    // Takes the bytes (one per int, 0 to 255) that follow the last ones and writes the outputs they complete, scaled so that full scale is 2^26; returns how many.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public int Feed(ReadOnlySpan<int> bytes, Span<int> output)
    {
        int count = bytes.Length;
        int history = _plan.FirstBytes - 1;
        Span<byte> window = _window;
        for (int i = 0; i < count; i++)
        {
            window[history + i] = (byte)bytes[i];
        }

        int[][] tables = _plan.Tables;
        int taps = _plan.FirstBytes;
        long firstValid = _segmentStart + taps - 1;
        int made = 0;
        for (int t = 0; t < count; t++)
        {
            long global = _next + t;
            if (global < firstValid)
            {
                continue;
            }

            int sum = 0;
            for (int p = 0; p < taps; p++)
            {
                sum += tables[p][window[t + p]];
            }

            _first[made++] = (sum + 4) >> 3;
        }

        // The last bytes of the window are the history of the next call.
        window.Slice(count, history).CopyTo(window);
        _next += count;
        if (made == 0)
        {
            return 0;
        }

        int[] current = _first;
        int[] other = _scratchA;
        int length = made;
        foreach (HalfbandStage stage in _stages)
        {
            length = stage.Feed(current.AsSpan(0, length), other);
            (current, other) = (other, current == _first ? _scratchB : current);
            if (length == 0)
            {
                return 0;
            }
        }

        current.AsSpan(0, length).CopyTo(output);
        return length;
    }

    // One halfband stage decimating by 2: input sample i (absolute) is the sample at the stage's input rate; the output at absolute index q is the filter centered on input 2q.
    private sealed class HalfbandStage(int[] side, int capacity)
    {
        private const long Center = 1L << 29;
        private const long Rounding = 1L << 29;
        private readonly int[] _buffer = new int[capacity + (4 * side.Length) + 8];
        private readonly int _half = (2 * side.Length) - 1;
        private long _firstIndex;
        private int _count;
        private long _nextCenter;

        // Starts at the input index of the first valid input and returns the index of the first output.
        public long Begin(long startIndex)
        {
            _firstIndex = startIndex;
            _count = 0;
            _nextCenter = (startIndex + _half + 1) & ~1L;
            return _nextCenter >> 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public int Feed(ReadOnlySpan<int> input, int[] output)
        {
            input.CopyTo(_buffer.AsSpan(_count));
            _count += input.Length;
            long last = _firstIndex + _count - 1;
            int made = 0;
            int h = _half;
            while (_nextCenter + h <= last)
            {
                int center = (int)(_nextCenter - _firstIndex);
                long sum = Center * _buffer[center];
                for (int j = 0; j < side.Length; j++)
                {
                    int offset = (2 * j) + 1;
                    sum += (long)side[j] * (_buffer[center + offset] + _buffer[center - offset]);
                }

                output[made++] = (int)((sum + Rounding) >> 30);
                _nextCenter += 2;
            }

            // Keep the samples the next center still reads.
            long keepFrom = _nextCenter - h;
            int drop = (int)Math.Max(0, Math.Min(_count, keepFrom - _firstIndex));
            if (drop > 0)
            {
                _buffer.AsSpan(drop, _count - drop).CopyTo(_buffer);
                _count -= drop;
                _firstIndex += drop;
            }

            return made;
        }
    }
}

// The converter of one stream: takes the DSD blocks the measurer is given, in byte positions, and hands PCM blocks at the output rate to the measurer, with the
// outputs that its filter cannot make (docs/design/dsd-to-pcm.md, "Damage, gaps and ends") withheld with their reasons. A segment is a run of consecutive bytes; where
// one ends because the next block jumps, a failed unit begins or the stream ends, the outputs standing for its last SupportBytes bytes are not made, and likewise
// those of the first SupportBytes bytes of the next.
internal sealed class DsdConverter
{
    private readonly DsdPlan _plan;
    private readonly int _channels;
    private readonly DsdChain[] _chains;
    private readonly CancellationToken _token;
    private readonly Action<long, long, WithholdReason> _withhold;
    private readonly Func<PcmBlock, bool> _emit;
    private readonly Func<long, bool> _charge;
    private readonly int[] _scratch;
    private readonly float[] _floats;
    private readonly int _maxOutputs;

    private bool _isStarted;
    private bool _isOpen;
    private long _expected;
    private long _segmentStart;
    private long _fedEnd;
    private long _nextOutput;
    private WithholdReason _leftReason = WithholdReason.FilterEdge;

    // The left edge of the open segment, withheld when its first output is made or the segment ends, whichever comes first, so that it never reaches past the segment's end.
    private bool _hasLeftEdge;
    private long _leftBegin;
    private long _leftFirst;
    private WithholdReason _leftEdgeReason;

    public DsdConverter(DsdPlan plan, int channels, CancellationToken token, Action<long, long, WithholdReason> withhold, Func<PcmBlock, bool> emit, Func<long, bool> charge)
    {
        _plan = plan;
        _channels = channels;
        _token = token;
        _withhold = withhold;
        _emit = emit;
        _charge = charge;
        _chains = new DsdChain[channels];
        for (int c = 0; c < channels; c++)
        {
            _chains[c] = new DsdChain(plan);
        }

        _maxOutputs = (DsdPlan.ChunkBytes / plan.BytesPerOutput) + 2;
        _scratch = new int[_maxOutputs];
        _floats = new float[_maxOutputs * channels];
    }

    public DsdPlan Plan => _plan;

    // The first output index whose byte is at or after the byte position.
    public long OutputAtOrAfter(long bytePosition) => (bytePosition + _plan.BytesPerOutput - 1) / _plan.BytesPerOutput;

    // A block of DSD bytes (planar, one byte per int); false once the conversion has stopped (the budget, a canceled token, the measurer's stop).
    public bool Write(long position, int length, int stride, ReadOnlySpan<int> bytes)
    {
        if (length == 0)
        {
            return true;
        }

        if (!_isOpen || position != _expected)
        {
            bool isGap = _isStarted && position != _expected;
            if (_isOpen)
            {
                Close(WithholdReason.FilterEdge);
            }

            Open(position, !_isStarted ? WithholdReason.FilterEdge : isGap ? WithholdReason.AfterGap : _leftReason);
        }

        for (int done = 0; done < length; done += DsdPlan.ChunkBytes)
        {
            if (_token.IsCancellationRequested)
            {
                return false;
            }

            int count = Math.Min(DsdPlan.ChunkBytes, length - done);
            if (!_charge(_plan.Units(count, _channels)))
            {
                return false;
            }

            int made = 0;
            for (int c = 0; c < _channels; c++)
            {
                made = _chains[c].Feed(bytes.Slice((c * stride) + done, count), _scratch);
                ToFloats(c * made, made);
            }

            _fedEnd += count;
            _expected += count;
            if (made > 0)
            {
                FlushLeftEdge(_nextOutput);
                long at = _nextOutput;
                _nextOutput += made;
                if (!_emit(new PcmBlock(at, made, _channels, made, _floats.AsSpan(0, made * _channels))))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Bytes [first, end) belong to a failed unit: they are written but not measured, so the outputs that stand for them and those next to them are withheld ("checksum failed").
    public void Damage(long first, long end)
    {
        if (_isOpen)
        {
            // Next to the failed unit the open segment's last outputs depend on it; before a gap that comes first they only lack bytes.
            Close(first == _expected ? WithholdReason.ChecksumFailed : WithholdReason.FilterEdge);
        }

        long from = OutputAtOrAfter(first);
        long to = OutputAtOrAfter(end);
        if (to > from)
        {
            _withhold(from, to - from, WithholdReason.ChecksumFailed);
        }

        _isStarted = true;
        _expected = end;
        _leftReason = WithholdReason.ChecksumFailed;
    }

    // The stream's end: the open segment's last outputs are withheld.
    public void End()
    {
        if (_isOpen)
        {
            Close(WithholdReason.FilterEdge);
        }
    }

    private void Open(long position, WithholdReason leftReason)
    {
        _isOpen = true;
        _isStarted = true;
        _segmentStart = position;
        _fedEnd = position;
        _expected = position;
        foreach (DsdChain chain in _chains)
        {
            chain.Begin(position);
        }

        long first = _chains[0].NextOutput;
        long begin = OutputAtOrAfter(position);
        _nextOutput = first;
        (_hasLeftEdge, _leftBegin, _leftFirst, _leftEdgeReason) = (first > begin, begin, first, leftReason);
    }

    // Withholds the open segment's left edge up to the first output made, or to where the segment ends.
    private void FlushLeftEdge(long upTo)
    {
        if (!_hasLeftEdge)
        {
            return;
        }

        _hasLeftEdge = false;
        long end = Math.Min(_leftFirst, upTo);
        if (end > _leftBegin)
        {
            _withhold(_leftBegin, end - _leftBegin, _leftEdgeReason);
        }
    }

    // The outputs standing for the segment's bytes that were not made, on the right side: from the first one past the last made to the one before the next segment's.
    private void Close(WithholdReason rightReason)
    {
        _isOpen = false;
        long end = OutputAtOrAfter(_fedEnd);
        FlushLeftEdge(end);
        long from = Math.Max(_nextOutput, OutputAtOrAfter(_segmentStart));
        if (_nextOutput == _leftFirst)
        {
            // Nothing was made: the left edge took the outputs up to the first one that could be, and the right edge starts there.
            from = Math.Max(from, Math.Min(_leftFirst, end));
        }

        if (end > from)
        {
            _withhold(from, end - from, rightReason);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ToFloats(int at, int count)
    {
        for (int i = 0; i < count; i++)
        {
            _floats[at + i] = (float)((double)_scratch[i] * (1.0 / 67108864.0));
        }
    }
}
