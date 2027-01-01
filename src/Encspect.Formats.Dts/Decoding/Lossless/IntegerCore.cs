using System.Numerics;
using System.Runtime.CompilerServices;
using Encspect.Core;
using static Encspect.Formats.Dts.Decoding.Lossless.IntegerSynthesis;

namespace Encspect.Formats.Dts.Decoding.Lossless;

// The core of a DTS frame reconstructed in the integer arithmetic the lossless extension's residuals were formed against (docs/design/dts-xll-core.md): the specification
// does not give it; it was found by comparison with FFmpeg's fixed-point output. Input is the values SubframeWalker stores in LentLayout planes, output 24-bit
// integers: the primary channels in AMODE's order, then the LFE channel where there is one. An instance holds the state of one stream.
internal sealed class IntegerCore
{
    public const int MaxBlocks = 128;

    // Per core sample of a channel: the subband samples with the prediction, and the filter bank of 32 or 64 subbands; per sample of the LFE channel, at the core's rate and
    // doubled (docs/design/dts-xll-core.md, "Work units").
    internal const long SubbandUnits = 5;
    internal const long SynthesisUnits = 48;
    internal const long WideSynthesisUnits = 112;
    internal const long LfeUnits = 8;
    internal const long WideLfeUnits = 4;

    private const int Order = 4;
    private const int Bands = 32;
    private const int LfeHistory = 8;
    private const int LfeInterpolation = 64;

    // Steps of D.2 are used up to ABITS 26, the highest the walker takes (Table 5-26).
    private const int MaxAbits = 26;

    // The 64-subband filter bank's arithmetic is known where the magnitudes of a slot sum to no more than this ("Overflow").
    private const long WideOverflowSum = 8L << 22;

    // round(v) of the step 0.035 * 16 in units of 2^-23, truncated.
    private const long LfeStep = 4697620;

    // The two taps of the doubling of the LFE channel, in units of 2^-23.
    private const long DoublingNear = 6291137;
    private const long DoublingFar = 2097471;

    private readonly int _primary;
    private readonly bool _hasLfe;
    private readonly bool _isDoubled;
    private readonly int _size;
    private readonly int[] _subbands;
    private readonly int[] _predictionHistory;
    private readonly int[] _synthesisHistory;
    private readonly long[] _carried;
    private readonly int[] _lfeHistory = new int[LfeHistory];
    private int _lfePrevious;
    private int _slot;

    public IntegerCore(int primary, bool hasLfe, bool isDoubled)
    {
        _primary = primary;
        _hasLfe = hasLfe;
        _isDoubled = isDoubled;
        _size = isDoubled ? 2 * Bands : Bands;
        _subbands = new int[primary * Bands * MaxBlocks];
        _predictionHistory = new int[primary * Bands * Order];
        _synthesisHistory = new int[primary * Slots * 2 * _size];
        _carried = new long[primary * _size];
    }

    // Whether the last frame held a slot of 64 subbands beyond the range its arithmetic is known in.
    public bool IsOverflowing { get; private set; }

    public void Reset()
    {
        Array.Clear(_predictionHistory);
        Array.Clear(_synthesisHistory);
        Array.Clear(_carried);
        Array.Clear(_lfeHistory);
        _lfePrevious = 0;
        _slot = 0;
    }

    // The work of a frame of blocks slots, to be charged before Decode.
    public long Units(int blocks)
    {
        long samples = blocks * Bands;
        long perChannel = SubbandUnits + (_isDoubled ? WideSynthesisUnits : SynthesisUnits);
        return (samples * _primary * perChannel) + (_hasLfe ? samples * (_isDoubled ? WideLfeUnits : LfeUnits) : 0);
    }

    // Reconstructs the frame of lent into output, channel c at c * stride, and returns the samples of each channel: 32 for each slot, 64 at twice the sampling frequency.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public int Decode(SampleBuffers lent, Span<int> output, int stride)
    {
        int planes = _primary + (_hasLfe ? 1 : 0);
        (int subframes, int blocks) = Check(lent, planes);
        int samples = blocks * _size;
        if (stride < samples || output.Length < planes * stride)
        {
            throw new ArgumentException("The output does not hold the frame", nameof(output));
        }

        IsOverflowing = false;
        for (int channel = 0; channel < _primary; channel++)
        {
            Reconstruct(lent, channel, subframes);
        }

        JointIntensity(lent, subframes);
        ReadOnlySpan<int> header = lent.Channel(0)[..LentLayout.HeaderInts];
        ReadOnlySpan<int> taps = _isDoubled ? CoreTableData.Wide : header[5] != 0 ? CoreTableData.Perfect : CoreTableData.NonPerfect;
        Span<int> slot = stackalloc int[Bands];
        for (int t = 0; t < blocks; t++)
        {
            _slot = (_slot + Slots - 1) % Slots;
            for (int channel = 0; channel < _primary; channel++)
            {
                for (int n = 0; n < Bands; n++)
                {
                    slot[n] = _subbands[(((channel * Bands) + n) * MaxBlocks) + t];
                }

                IsOverflowing |= _isDoubled && Sum(slot) > WideOverflowSum;
                Run(slot, _synthesisHistory.AsSpan(channel * Slots * 2 * _size, Slots * 2 * _size), _carried.AsSpan(channel * _size, _size), _slot, taps, output.Slice((channel * stride) + (t * _size), _size));
            }
        }

        if (_hasLfe)
        {
            Lfe(lent.Channel(_primary), subframes, output.Slice(_primary * stride, samples));
        }

        return samples;
    }

    // The header and the subframe lengths are those of the stream's channels and of the planes: a frame that is not refused here cannot be read out of bounds.
    private (int Subframes, int Blocks) Check(SampleBuffers lent, int planes)
    {
        if (lent.IsEmpty || lent.Channels < planes || lent.Stride < LentLayout.HeaderInts)
        {
            throw new InvalidDataException("The frame was not walked into the lent buffers");
        }

        ReadOnlySpan<int> header = lent.Channel(0)[..LentLayout.HeaderInts];
        int subframes = header[1];
        bool hasLfe = header[14] != 0;
        if (header[0] != _primary || hasLfe != _hasLfe || subframes < 1 || lent.Stride < LentLayout.Stride(subframes))
        {
            throw new InvalidDataException("The frame's channels are not the stream's");
        }

        if (_hasLfe && header[9] != 2)
        {
            throw new InvalidDataException($"The LFE channel's interpolation LFF {header[9]} is not decoded");
        }

        int blocks = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            int ssc = lent.Channel(0)[LentLayout.Subframe(sf)];
            if (ssc is < 1 or > 4)
            {
                throw new InvalidDataException($"A subframe of {ssc} subsubframes");
            }

            blocks += ssc * 8;
        }

        return blocks <= MaxBlocks ? (subframes, blocks) : throw new InvalidDataException($"The frame holds {blocks} slots");
    }

    // The subband samples of one channel (5.6): the quantization indexes scaled, the high-frequency vectors, and the prediction (C.3.3), all clipped to 24 bits.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Reconstruct(SampleBuffers lent, int channel, int subframes)
    {
        ReadOnlySpan<int> plane = lent.Channel(channel);
        Span<int> history = _predictionHistory.AsSpan(channel * Bands * Order, Bands * Order);
        if (lent.Channel(0)[10] == 0)
        {
            history.Clear();
        }

        ReadOnlySpan<int> steps = lent.Channel(0)[12] == 31 ? SubframeTables.StepSizeLossless : SubframeTables.StepSizeLossy;
        int start = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            int ssc = plane[LentLayout.Subframe(sf)];
            int count = ssc * 8;
            for (int n = 0; n < Bands; n++)
            {
                int meta = LentLayout.MetaAt(sf, n);
                int abits = plane[meta];
                Span<int> samples = _subbands.AsSpan((((channel * Bands) + n) * MaxBlocks) + start, count);
                if (abits == LentLayout.Vq)
                {
                    HighFrequency(plane[LentLayout.SamplesAt(sf, n)], plane[meta + 4], samples);
                }
                else if (abits <= 0)
                {
                    samples.Clear();
                }
                else
                {
                    Dequantize(plane, meta, plane.Slice(LentLayout.SamplesAt(sf, n), count), steps[Math.Min(abits, MaxAbits)], ssc, samples);
                }

                // The history of the subband: its last samples before this subframe, newest first.
                Span<int> past = history.Slice(n * Order, Order);
                if (plane[meta + 1] != 0)
                {
                    Predict(plane[meta + 2], past, samples);
                }

                for (int k = 0; k < Order; k++)
                {
                    past[k] = samples[count - 1 - k];
                }
            }

            start += count;
        }
    }

    // index * (step * ((scale factor * ADJ) >> 4)), the product reduced to 23 bits first.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Dequantize(ReadOnlySpan<int> plane, int meta, ReadOnlySpan<int> indexes, int step, int ssc, Span<int> samples)
    {
        ReadOnlySpan<int> adjustments = [16, 18, 20, 23];
        int adjustment = adjustments[plane[meta + 7] & 3];
        int transient = plane[meta + 3] == 0 ? ssc : plane[meta + 3];
        int first = 0;
        for (int part = 0; part < 2; part++)
        {
            int end = part == 0 ? Math.Min(transient * 8, samples.Length) : samples.Length;
            long scale = Clip24(((long)plane[meta + 4 + part] * adjustment) >> 4);
            long p = Math.Max(0, step) * scale;
            int excess = Math.Max(0, (64 - BitOperations.LeadingZeroCount((ulong)p)) - 23);
            p >>= excess;
            int shift = Math.Max(0, 22 - excess);
            for (int m = first; m < end; m++)
            {
                samples[m] = Clip24(R(indexes[m] * p, shift));
            }

            first = end;
        }
    }

    // D.10.2: the vector's elements are multiples of 2^-4.
    private static void HighFrequency(int index, int scale, Span<int> samples)
    {
        ReadOnlySpan<sbyte> vector = VectorData.HighFrequency.Slice((index & 0x3FF) * 32, 32);
        for (int m = 0; m < samples.Length; m++)
        {
            samples[m] = Clip24(R((long)scale * vector[m], 4));
        }
    }

    // C.3.3: the next samples are predicted from the clipped value.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Predict(int index, ReadOnlySpan<int> past, Span<int> samples)
    {
        ReadOnlySpan<short> coefficients = VectorData.Adpcm.Slice((index & 0xFFF) * Order, Order);
        for (int m = 0; m < samples.Length; m++)
        {
            long sum = 0;
            for (int k = 0; k < Order; k++)
            {
                sum += (long)coefficients[k] * (m - k - 1 >= 0 ? samples[m - k - 1] : past[k - m]);
            }

            samples[m] = Clip24((long)samples[m] + Clip24(R(sum, 13)));
        }
    }

    // C.3.4: the subbands above a channel's own that it copies from its source channel, scaled by the factor of the index (D.3).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void JointIntensity(SampleBuffers lent, int subframes)
    {
        for (int channel = 0; channel < _primary; channel++)
        {
            ReadOnlySpan<int> plane = lent.Channel(channel);
            int source = plane[4] - 1;
            if (source < 0 || source >= _primary || source == channel)
            {
                continue;
            }

            int start = 0;
            for (int sf = 0; sf < subframes; sf++)
            {
                int count = plane[LentLayout.Subframe(sf)] * 8;
                for (int n = 0; n < Bands; n++)
                {
                    int meta = LentLayout.MetaAt(sf, n);
                    if (plane[meta] != LentLayout.Joint)
                    {
                        continue;
                    }

                    long factor = CoreTableData.JointFactor[Math.Clamp(plane[meta + 6], 0, CoreTableData.JointFactor.Length - 1)];
                    int from = (((source * Bands) + n) * MaxBlocks) + start;
                    int to = (((channel * Bands) + n) * MaxBlocks) + start;
                    for (int m = 0; m < count; m++)
                    {
                        _subbands[to + m] = Clip24(R(_subbands[from + m] * factor, 17));
                    }

                    // The copied samples are what a later frame predicts the subband from (C.3.3 and C.3.4 work on the same array).
                    for (int k = 0; k < Order; k++)
                    {
                        _predictionHistory[(((channel * Bands) + n) * Order) + k] = _subbands[to + count - 1 - k];
                    }
                }

                start += count;
            }
        }
    }

    // The decimated samples times the step and the scale factor, interpolated by 64 (5.6, C.3.7), and doubled where the sampling frequency is.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Lfe(ReadOnlySpan<int> plane, int subframes, Span<int> output)
    {
        int written = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            int ssc = plane[LentLayout.Subframe(sf)];
            int index = Math.Clamp(plane[LentLayout.Subframe(sf) + 3], 0, SubframeTables.ScaleFactor7.Length - 4);
            long scale = R(SubframeTables.ScaleFactor7[index] * LfeStep, 23);
            // 4 decimated samples in each subsubframe (LFF 2).
            for (int d = 0; d < 4 * ssc; d++)
            {
                for (int i = LfeHistory - 1; i > 0; i--)
                {
                    _lfeHistory[i] = _lfeHistory[i - 1];
                }

                _lfeHistory[0] = Clip24((plane[LentLayout.LfeAt(sf) + d] * scale) >> 4);
                for (int k = 0; k < LfeInterpolation; k++)
                {
                    long sum = 0;
                    for (int j = 0; j < LfeHistory; j++)
                    {
                        sum += (long)CoreTableData.Lfe[(LfeInterpolation * j) + k] * _lfeHistory[j];
                    }

                    Write(Clip24(R(sum, 23)), output, ref written);
                }
            }
        }
    }

    private void Write(int sample, Span<int> output, ref int written)
    {
        if (_isDoubled)
        {
            output[written++] = Clip24(R((DoublingFar * sample) + (DoublingNear * _lfePrevious), 23));
            output[written++] = Clip24(R((DoublingNear * sample) + (DoublingFar * _lfePrevious), 23));
            _lfePrevious = sample;
        }
        else
        {
            output[written++] = sample;
        }
    }
}
