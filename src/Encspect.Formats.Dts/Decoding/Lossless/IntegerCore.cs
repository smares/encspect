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

    public void Reset()
    {
        Array.Clear(_predictionHistory);
        Array.Clear(_synthesisHistory);
        Array.Clear(_carried);
        Array.Clear(_lfeHistory);
        _lfePrevious = 0;
        _slot = 0;
    }

    // The histories of one primary channel back to 0, for a channel that a frame did not hold.
    public void Forget(int channel)
    {
        Array.Clear(_predictionHistory, channel * Bands * Order, Bands * Order);
        Array.Clear(_synthesisHistory, channel * Slots * 2 * _size, Slots * 2 * _size);
        Array.Clear(_carried, channel * _size, _size);
    }

    // The work of a frame of blocks slots, to be charged before Decode.
    public long Units(int blocks)
    {
        long samples = blocks * Bands;
        long perChannel = SubbandUnits + (_isDoubled ? WideSynthesisUnits : SynthesisUnits);
        return (samples * _primary * perChannel) + (_hasLfe ? samples * (_isDoubled ? WideLfeUnits : LfeUnits) : 0);
    }

    // Reconstructs the frame of lent into output, channel c at c * stride, and returns the samples of each channel: 32 for each slot, 64 at twice the sampling frequency.
    // channels: the primary channels the frame holds, the first ones, where it does not hold them all; the others are left as they are, and so is their output.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public int Decode(SampleBuffers lent, Span<int> output, int stride, int? channels = null)
    {
        int held = channels ?? _primary;
        int planes = _primary + (_hasLfe ? 1 : 0);
        (int subframes, int blocks) = Check(lent, held);
        int samples = blocks * _size;
        if (stride < samples || output.Length < planes * stride)
        {
            throw new ArgumentException("The output does not hold the frame", nameof(output));
        }

        for (int channel = 0; channel < held; channel++)
        {
            Reconstruct(lent, channel, subframes);
        }

        JointIntensity(lent, held, subframes);
        bool isX96 = _isDoubled && lent.Stride >= LentLayout.Stride(subframes, hasX96: true) && lent.Channel(0)[LentLayout.X96Start(subframes)] != 0;
        if (isX96)
        {
            X96(lent, held, subframes);
        }

        ReadOnlySpan<int> header = lent.Channel(0)[..LentLayout.HeaderInts];
        ReadOnlySpan<int> taps = _isDoubled ? CoreTableData.Wide : header[5] != 0 ? CoreTableData.Perfect : CoreTableData.NonPerfect;
        Span<int> slot = stackalloc int[2 * Bands];
        slot = isX96 ? slot : slot[..Bands];
        for (int t = 0; t < blocks; t++)
        {
            _slot = (_slot + Slots - 1) % Slots;
            for (int channel = 0; channel < held; channel++)
            {
                for (int n = 0; n < slot.Length; n++)
                {
                    slot[n] = isX96 ? _high[(((channel * 2 * Bands) + n) * MaxBlocks) + t] : _subbands[(((channel * Bands) + n) * MaxBlocks) + t];
                }

                Run(slot, _synthesisHistory.AsSpan(channel * Slots * 2 * _size, Slots * 2 * _size), _carried.AsSpan(channel * _size, _size), _slot, taps, output.Slice((channel * stride) + (t * _size), _size));
            }
        }

        if (_hasLfe)
        {
            // The walk puts the LFE channel's values behind the channels its header counts.
            Lfe(lent.Channel(header[0]), subframes, output.Slice(_primary * stride, samples));
        }

        return samples;
    }

    // The slots of the frame in lent, for Units.
    public int Blocks(SampleBuffers lent, int? channels = null) => Check(lent, channels ?? _primary).Blocks;

    // The frame is the stream's: its channels, its planes' size and its subframe lengths, which the walker writes alike to every plane. The other values it stores are within
    // their tables, since it refuses a frame that has one outside (ABITS, the scale factor indexes), so nothing is checked again.
    private (int Subframes, int Blocks) Check(SampleBuffers lent, int held)
    {
        int planes = _primary + (_hasLfe ? 1 : 0);
        if (lent.IsEmpty || lent.Channels < planes || lent.Stride < LentLayout.HeaderInts)
        {
            throw new InvalidDataException("The frame was not walked into the lent buffers");
        }

        ReadOnlySpan<int> header = lent.Channel(0)[..LentLayout.HeaderInts];
        int subframes = header[1];
        bool hasLfe = header[14] != 0;
        if (header[0] < held || header[0] > _primary || (_hasLfe && !hasLfe) || subframes < 1 || lent.Stride < LentLayout.Stride(subframes))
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
                    Dequantize(plane, meta, plane.Slice(LentLayout.SamplesAt(sf, n), count), steps[abits], ssc, samples);
                }

                // The history of the subband: its last samples before this subframe, newest first. A vector coded subband is predicted too where it has a mode, unlike the
                // float decoder (docs/design/dts-xll-core.md, section 3).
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

    private int[] _high = [];
    private int[] _highHistory = [];

    // X96's values (6.2.4), 64 subbands a channel, into _high with the core's added below subband 32.
    private void X96(SampleBuffers lent, int held, int subframes)
    {
        if (_high.Length == 0)
        {
            _high = new int[_primary * 2 * Bands * MaxBlocks];
            _highHistory = new int[_primary * 2 * Bands * Order];
        }

        if (lent.Channel(0)[10] == 0)
        {
            Array.Clear(_highHistory);
        }

        ReadOnlySpan<int> steps = lent.Channel(0)[12] == 31 ? SubframeTables.StepSizeLossless : SubframeTables.StepSizeLossy;
        int start = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            int count = lent.Channel(0)[LentLayout.Subframe(sf)] * 8;
            for (int channel = 0; channel < held; channel++)
            {
                ReadOnlySpan<int> plane = lent.Channel(channel);
                for (int n = 0; n < 2 * Bands; n++)
                {
                    int meta = LentLayout.X96MetaAt(subframes, sf, n);
                    int at = LentLayout.X96SamplesAt(subframes, sf, n);
                    int abits = plane[meta];
                    int scale = plane[meta + 3];
                    Span<int> samples = _high.AsSpan((((channel * 2 * Bands) + n) * MaxBlocks) + start, count);
                    samples.Clear();
                    if (abits == 1)
                    {
                        for (int m = 0; m < count; m += 16)
                        {
                            ReadOnlySpan<sbyte> vector = VectorData.HighFrequency.Slice((plane[at + (m / 16)] & 0x3FF) * 32, 32);
                            for (int k = 0; k < Math.Min(16, count - m); k++)
                            {
                                samples[m + k] = Clip24(R((long)scale * vector[k], 4));
                            }
                        }
                    }
                    else if (abits > 1)
                    {
                        long p = (long)steps[abits - 1] * scale;
                        int excess = Math.Max(0, (64 - BitOperations.LeadingZeroCount((ulong)p)) - 23);
                        p >>= excess;
                        int shift = Math.Max(0, 22 - excess);
                        for (int m = 0; m < count; m++)
                        {
                            samples[m] = Clip24(R(plane[at + m] * p, shift));
                        }
                    }

                    Span<int> past = _highHistory.AsSpan(((channel * 2 * Bands) + n) * Order, Order);
                    if (abits >= 0 && plane[meta + 1] != 0)
                    {
                        Predict(plane[meta + 2], past, samples);
                    }

                    for (int k = 0; k < Order; k++)
                    {
                        past[k] = samples[count - 1 - k];
                    }
                }
            }

            for (int channel = 0; channel < held; channel++)
            {
                ReadOnlySpan<int> plane = lent.Channel(channel);
                int source = plane[LentLayout.X96Start(subframes) + 1] - 1;
                if (source < 0 || source >= held || source == channel)
                {
                    continue;
                }

                for (int n = 0; n < 2 * Bands; n++)
                {
                    int joint = plane[LentLayout.X96MetaAt(subframes, sf, n) + 4];
                    if (joint == 0)
                    {
                        continue;
                    }

                    long factor = CoreTableData.JointFactor[joint - 1];
                    int from = (((source * 2 * Bands) + n) * MaxBlocks) + start;
                    int to = (((channel * 2 * Bands) + n) * MaxBlocks) + start;
                    for (int m = 0; m < count; m++)
                    {
                        _high[to + m] = Clip24(R(_high[from + m] * factor, 17));
                    }

                    for (int k = 0; k < Order; k++)
                    {
                        _highHistory[(((channel * 2 * Bands) + n) * Order) + k] = _high[to + count - 1 - k];
                    }
                }
            }

            start += count;
        }

        for (int channel = 0; channel < held; channel++)
        {
            for (int n = 0; n < Bands; n++)
            {
                for (int m = 0; m < start; m++)
                {
                    int at = (((channel * 2 * Bands) + n) * MaxBlocks) + m;
                    _high[at] = Clip24((long)_high[at] + _subbands[(((channel * Bands) + n) * MaxBlocks) + m]);
                }
            }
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
            long p = step * scale;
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
    private void JointIntensity(SampleBuffers lent, int held, int subframes)
    {
        for (int channel = 0; channel < held; channel++)
        {
            ReadOnlySpan<int> plane = lent.Channel(channel);
            int source = plane[4] - 1;
            if (source < 0 || source >= held || source == channel)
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

                    long factor = CoreTableData.JointFactor[plane[meta + 6]];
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
            long scale = R(SubframeTables.ScaleFactor7[plane[LentLayout.Subframe(sf) + 3]] * CoreTableData.LfeStep, 23);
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
            output[written++] = Clip24(R((CoreTableData.DoublingFar * sample) + (CoreTableData.DoublingNear * _lfePrevious), 23));
            output[written++] = Clip24(R((CoreTableData.DoublingNear * sample) + (CoreTableData.DoublingFar * _lfePrevious), 23));
            _lfePrevious = sample;
        }
        else
        {
            output[written++] = sample;
        }
    }
}
