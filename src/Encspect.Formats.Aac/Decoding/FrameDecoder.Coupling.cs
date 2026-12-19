using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// Coupling channel elements (ISO/IEC 14496-3 4.6.8.3; the gain element's sign and exponent as ISO/IEC 13818-7:2006/Cor.1:2009 12.3.3 gives them). A dependently switched element is
// decoded to a spectrum and added to its targets' spectra before or after their TNS (its coupling domain); an independently switched one is decoded all the way to samples, with a
// filter bank state of its own, and added to its targets' samples.
internal sealed partial class FrameDecoder
{
    // The most coupling channel elements one block is decoded with: the walk stores 32 slots for them (BlockRecord.MaxCouplingSlots), each element at least one.
    private const int MaxCoupling = BlockRecord.MaxCouplingSlots;
    private const int CouplingUnits = 2;

    // cc_scale_table (Table 4.172) as eighths of an octave: 2^(1/8), 2^(1/4), 2^(1/2) and 2.
    private static readonly int[] CouplingScaleEighths = [1, 2, 4, 8];

    // The running sum of a gain element list, held to this: the gain is 2 to a multiple of it at most.
    private const int CouplingExponentLimit = 120;

    private readonly int[] _cceHeader = new int[MaxCoupling];
    private readonly int[] _cceLists = new int[MaxCoupling];
    private readonly float[] _couplingGains = new float[512];
    private readonly int[] _targetChannels = new int[16];
    private readonly int[] _targetLists = new int[16];
    private int _cceCount;
    private bool _hasIndependentCoupling;

    private void FindCoupling(ReadOnlySpan<int> record)
    {
        _cceCount = 0;
        _hasIndependentCoupling = false;
        int slots = record[BlockRecord.CouplingSlots];
        int first = Math.Max(1, record[BlockRecord.Slots]) + record[BlockRecord.SbrSlots] + record[BlockRecord.MpsSlots];
        for (int s = 0; s < slots; s++)
        {
            int kind = record[((first + s) * BlockRecord.Stride) + BlockRecord.Kind];
            if (kind == BlockRecord.KindCoupling && _cceCount < MaxCoupling)
            {
                _cceHeader[_cceCount] = first + s;
                _cceLists[_cceCount] = 0;
                _cceCount++;
            }
            else if (kind == BlockRecord.KindCouplingGain && _cceCount > 0)
            {
                _cceLists[_cceCount - 1]++;
            }
        }

        for (int i = 0; i < _cceCount; i++)
        {
            ReadOnlySpan<int> slot = record.Slice(_cceHeader[i] * BlockRecord.Stride, BlockRecord.Stride);
            if (slot[BlockRecord.TnsFilters] > BlockRecord.TnsMaxFilters)
            {
                _lostBefore = true;
                throw new InvalidDataException("a coupling channel element has more TNS filters than the decoder takes");
            }

            int v = _channels + i;
            _spectrum[v] ??= new float[_lines];
            _overlap[v] ??= new float[_lines];
            _isSilent[v] = IsSilent(slot);
            _hasIndependentCoupling |= slot[BlockRecord.CceIndependent] != 0;
        }

        // The elements that the block does not hold have no state to carry over.
        for (int v = _channels + _cceCount; v < _channels + MaxCoupling; v++)
        {
            if (_overlap[v] is { } overlap)
            {
                Array.Clear(overlap);
            }

            _previousShape[v] = FirstShape;
        }
    }

    private void ResetCoupling()
    {
        for (int v = _channels; v < _channels + MaxCoupling; v++)
        {
            if (_overlap[v] is { } overlap)
            {
                Array.Clear(overlap);
            }

            _previousShape[v] = FirstShape;
        }
    }

    private long CouplingWork(ReadOnlySpan<int> record)
    {
        long units = 0;
        for (int i = 0; i < _cceCount; i++)
        {
            ReadOnlySpan<int> slot = record.Slice(_cceHeader[i] * BlockRecord.Stride, BlockRecord.Stride);
            bool isShort = slot[BlockRecord.WindowSequence] == 2;
            ushort[] offsets = isShort ? _shortOffsets : _longOffsets;
            int coded = offsets[Math.Min(slot[BlockRecord.MaxSfb], isShort ? _shortBands : _longBands)] * (isShort ? 8 : 1);
            units += (long)CouplingUnits * _lines * (1 + _cceLists[i]);
            if (_isSilent[_channels + i])
            {
                continue;
            }

            units += (long)DequantizeUnits * coded;
            units += (long)(isShort ? ShortTransformUnits : LongTransformUnits) * _lines;
            units += (long)OddFactorUnits * OddFactor(isShort ? _shortLines : _lines) * _lines;
            units += (long)OverlapUnits * _lines;
            if ((slot[BlockRecord.Flags] & BlockRecord.FlagTns) != 0)
            {
                int filters = Math.Min(slot[BlockRecord.TnsFilters], BlockRecord.TnsMaxFilters);
                for (int f = 0; f < filters; f++)
                {
                    units += (long)Math.Min(slot[BlockRecord.Tns + (f * BlockRecord.TnsFilterInts) + 2], _maxTnsOrder) * (isShort ? _shortLines : _lines);
                }
            }
        }

        return units;
    }

    // The element's channel stream is decoded as a single channel element's is, its TNS included, whichever coupling domain it names: the domain says where in the target's
    // decoding the spectrum is added (14496-3 4.6.8.3.3: the embedded single_channel_element() is decoded into a buffer first).
    private void DequantizeCoupling(ReadOnlySpan<int> record)
    {
        for (int i = 0; i < _cceCount; i++)
        {
            int v = _channels + i;
            ReadOnlySpan<int> slot = record.Slice(_cceHeader[i] * BlockRecord.Stride, BlockRecord.Stride);
            Dequantize(v, slot);
            if (slot[BlockRecord.CceIndependent] == 0 && (slot[BlockRecord.Flags] & BlockRecord.FlagTns) != 0)
            {
                TemporalNoiseShaping(_spectrum[v], v, slot, false);
            }
        }
    }

    // The dependently switched elements whose coupling domain is the one asked for: their spectra are added to the targets' spectra.
    private void CoupleDependent(ReadOnlySpan<int> record, bool afterTns)
    {
        for (int i = 0; i < _cceCount; i++)
        {
            ReadOnlySpan<int> slot = record.Slice(_cceHeader[i] * BlockRecord.Stride, BlockRecord.Stride);
            if (slot[BlockRecord.CceIndependent] != 0 || (slot[BlockRecord.CceDomain] != 0) != afterTns)
            {
                continue;
            }

            int v = _channels + i;
            if (_isSilent[v])
            {
                continue;
            }

            Span<int> channels = _targetChannels;
            Span<int> lists = _targetLists;
            int count = Targets(record, i, channels, lists);
            for (int t = 0; t < count; t++)
            {
                CouplingGains(record, i, lists[t], _couplingGains);
                AddCoupled(_spectrum[channels[t]], _spectrum[v], slot, _couplingGains);
            }
        }
    }

    // The independently switched elements: each is decoded to samples, which are added to the targets' samples at the element's gain.
    private void CoupleIndependent(ReadOnlySpan<int> record)
    {
        for (int i = 0; i < _cceCount; i++)
        {
            ReadOnlySpan<int> slot = record.Slice(_cceHeader[i] * BlockRecord.Stride, BlockRecord.Stride);
            if (slot[BlockRecord.CceIndependent] == 0)
            {
                continue;
            }

            int v = _channels + i;
            if ((slot[BlockRecord.Flags] & BlockRecord.FlagTns) != 0)
            {
                TemporalNoiseShaping(_spectrum[v], v, slot, false);
            }

            Synthesize(v, slot);
            Span<int> channels = _targetChannels;
            Span<int> lists = _targetLists;
            int count = Targets(record, i, channels, lists);
            ReadOnlySpan<float> source = _planar.AsSpan(v * _lines, _lines);
            for (int t = 0; t < count; t++)
            {
                CouplingGains(record, i, lists[t], _couplingGains);
                float gain = _couplingGains[0];
                AddScaled(_planar.AsSpan(channels[t] * _lines, _lines), source, gain);
            }
        }
    }


    // The channels the element couples to, with the gain element list each uses (0 for the first, which has no gain elements): the lists follow
    // the targets in order, a single channel element or a pair with one list for the channels taking one, a pair with cc_l and cc_r both set taking one for each (Table 4.171).
    private int Targets(ReadOnlySpan<int> record, int index, Span<int> channelsOut, Span<int> listsOut)
    {
        int found = 0;
        ReadOnlySpan<int> slot = record.Slice(_cceHeader[index] * BlockRecord.Stride, BlockRecord.Stride);
        int targets = Math.Min(slot[BlockRecord.CceTargets], 8);
        int list = 0;
        for (int t = 0; t < targets; t++)
        {
            int at = BlockRecord.CceTarget + (t * BlockRecord.CceTargetInts);
            bool pair = slot[at] != 0;
            int tag = slot[at + 1];
            int channel = -1;
            for (int ch = 0; ch < _channels; ch++)
            {
                ReadOnlySpan<int> candidate = record.Slice(ch * BlockRecord.Stride, BlockRecord.Stride);
                if (candidate[BlockRecord.Tag] == tag && candidate[BlockRecord.Kind] == (pair ? BlockRecord.KindPairFirst : BlockRecord.KindSingle))
                {
                    channel = ch;
                    break;
                }
            }

            if (!pair)
            {
                if (channel >= 0)
                {
                    channelsOut[found] = channel; listsOut[found++] = list;
                }

                list++;
                continue;
            }

            bool left = slot[at + 2] != 0;
            bool right = slot[at + 3] != 0;
            if (left && right)
            {
                if (channel >= 0)
                {
                    channelsOut[found] = channel; listsOut[found++] = list;
                    channelsOut[found] = channel + 1; listsOut[found++] = list + 1;
                }

                list += 2;
            }
            else
            {
                if (channel >= 0)
                {
                    if (!left && !right)
                    {
                        channelsOut[found] = channel; listsOut[found++] = list;
                        channelsOut[found] = channel + 1; listsOut[found++] = list;
                    }
                    else
                    {
                        channelsOut[found] = left ? channel : channel + 1; listsOut[found++] = list;
                    }
                }

                list++;
            }
        }

        return found;
    }

    // The gain per band (group g and band sfb at g * 64 + sfb) of a gain element list; an independently switched element has one gain, at 0. The first list has none coded and
    // couples at a gain of one.
    private void CouplingGains(ReadOnlySpan<int> record, int index, int list, Span<float> gains)
    {
        ReadOnlySpan<int> slot = record.Slice(_cceHeader[index] * BlockRecord.Stride, BlockRecord.Stride);
        if (list == 0 || list > _cceLists[index])
        {
            gains.Fill(1f);
            return;
        }

        ReadOnlySpan<int> gain = record.Slice((_cceHeader[index] + list) * BlockRecord.Stride, BlockRecord.Stride);
        int eighths = CouplingScaleEighths[slot[BlockRecord.CceScale] & 3];
        if ((gain[BlockRecord.Flags] & BlockRecord.GainCommon) != 0)
        {
            gains.Fill(CouplingGain(1, Math.Clamp(gain[BlockRecord.GlobalGain], -CouplingExponentLimit, CouplingExponentLimit), eighths));
            return;
        }

        bool hasSign = slot[BlockRecord.CceSign] != 0;
        int groups = slot[BlockRecord.Groups];
        int maxSfb = Math.Min(slot[BlockRecord.MaxSfb], 63);
        int sum = 0;
        for (int g = 0; g < groups && g < 8; g++)
        {
            for (int sfb = 0; sfb <= maxSfb && sfb < 64; sfb++)
            {
                int at = (g * 64) + sfb;
                gains[at] = 1f;
                if (sfb >= maxSfb || slot[BlockRecord.Codebooks + at] == 0)
                {
                    continue;
                }

                int difference = gain[BlockRecord.ScaleFactors + at];
                if (hasSign)
                {
                    sum = Math.Clamp(sum + (difference >> 1), -CouplingExponentLimit, CouplingExponentLimit);
                    gains[at] = CouplingGain(1 - (2 * (sum & 1)), sum, eighths);
                }
                else
                {
                    sum = Math.Clamp(sum + difference, -CouplingExponentLimit, CouplingExponentLimit);
                    gains[at] = CouplingGain(1, sum, eighths);
                }
            }
        }
    }

    private static float CouplingGain(int sign, int exponent, int eighths) => sign * (float)DetMath.Pow(2.0, -exponent * eighths / 8.0);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AddScaled(Span<float> dest, ReadOnlySpan<float> source, float gain)
    {
        for (int n = 0; n < dest.Length; n++)
        {
            dest[n] += gain * source[n];
        }
    }

    // dest += gain * source over the bands the element codes (a band whose codebook is zero is skipped), the windows of each group together.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void AddCoupled(float[] dest, float[] source, ReadOnlySpan<int> slot, ReadOnlySpan<float> gains)
    {
        bool isShort = slot[BlockRecord.WindowSequence] == 2;
        int maxSfb = Math.Min(slot[BlockRecord.MaxSfb], isShort ? _shortBands : _longBands);
        if (!isShort)
        {
            for (int sfb = 0; sfb < maxSfb; sfb++)
            {
                if (slot[BlockRecord.Codebooks + sfb] == 0)
                {
                    continue;
                }

                float gain = gains[sfb];
                for (int k = _longOffsets[sfb]; k < _longOffsets[sfb + 1]; k++)
                {
                    dest[k] += gain * source[k];
                }
            }

            return;
        }

        int groups = slot[BlockRecord.Groups];
        int lengths = slot[BlockRecord.GroupLengths];
        int window = 0;
        for (int g = 0; g < groups; g++)
        {
            int length = (lengths >> (4 * g)) & 15;
            for (int sfb = 0; sfb < maxSfb; sfb++)
            {
                if (slot[BlockRecord.Codebooks + (g * 64) + sfb] == 0)
                {
                    continue;
                }

                float gain = gains[(g * 64) + sfb];
                for (int w = 0; w < length; w++)
                {
                    int at = ((window + w) * _shortLines) + _shortOffsets[sfb];
                    for (int k = 0; k < _shortOffsets[sfb + 1] - _shortOffsets[sfb]; k++)
                    {
                        dest[at + k] += gain * source[at + k];
                    }
                }
            }

            window += length;
        }
    }
}
