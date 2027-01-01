using System.Numerics;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// Where the walk over a frame's band data found its first problem of a kind; Segment and Set count from 0.
internal readonly record struct XllPlace(int Segment, int Set, string Detail);

// What the walk over the band data of one lossless frame found: the first segment whose codes do not fit, and the first band data
// CRC-16 that fails.
internal readonly record struct XllWalk(XllPlace? Invalid, XllPlace? CrcFailure);

// Reads the codes of every segment of frequency band 0 of a lossless frame (8.5.2, C.8) without keeping a value: each segment of each
// channel set must end where the navigation index says, after the least significant part and the CRC words (8.4.4; a least
// significant part of no bytes may or may not have its own CRC-16), and where the
// stream stores a CRC-16 at the end of the most significant part, it is compared (Table 8-2; the CRC over the least significant part
// and of the extension bands is not). One instance per analysis: it keeps the buffers it reuses from frame to frame.
internal sealed class XllWalker
{
    private const int MaxSetChannels = 16;
    private const int MaxSegmentSamples = 1 << 16;

    private byte[] _file = [];
    private byte[] _data = [];
    private readonly bool[] _isIsolated = new bool[MaxSegmentSamples];
    private readonly List<CodingParameters> _sets = [];

    // The sizes in bytes of the band data of band 0, segment by segment and set by set, as the navigation index gives them.
    public List<int> Sizes { get; } = [];

    // The bytes [start, start + length) of a unit, unpacked from its form; the buffer is reused at the next call.
    public ReadOnlySpan<byte> Load(ISource source, long unitOffset, StreamForm form, int unitLength, int start, int length)
    {
        (int from, int to) = UnitSyntax.WordBounds(form, unitLength, start, length);
        if (to <= from)
        {
            return [];
        }

        if (_file.Length < to - from)
        {
            _file = new byte[Math.Max(to - from, _file.Length * 2)];
            _data = new byte[_file.Length];
        }

        int read = source.Read(unitOffset + from, _file.AsSpan(0, to - from));
        Forms.Unpack(_file.AsSpan(0, read), form, _data.AsSpan(0, read));
        int skip = start - from;
        return skip >= read ? [] : _data.AsSpan(skip, Math.Min(length, read - skip));
    }

    // Data holds the band data of band 0, as long as Sizes adds up to. Segment length is the samples of a segment of the first set
    // (8.3.1), and crcMode is nBandDataCRCEn.
    public XllWalk Walk(ReadOnlySpan<byte> data, IReadOnlyList<XllSetFacts> sets, int segments, int segmentSamples, int crcMode, CancellationToken cancellation)
    {
        while (_sets.Count < sets.Count)
        {
            _sets.Add(new CodingParameters());
        }

        XllPlace? invalid = null;
        XllPlace? crcFailure = null;
        int position = 0;
        for (int segment = 0; segment < segments; segment++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int i = 0; i < sets.Count; i++)
            {
                XllSetFacts set = sets[i];
                XllBandParameters parameters = set.Parameters!;
                int size = Sizes[(segment * sets.Count) + i];
                ReadOnlySpan<byte> block = data.Slice(position, size);
                position += size;
                int samples = SegmentSamplesOf(set, sets[0], segmentSamples);
                int crc = crcMode >= 1 ? 2 : 0;
                // Modes 2 and 3 put a CRC-16 behind the least significant part (Table 8-2) where there is one.
                int lsbCrc = crcMode >= 2 && parameters.LsbSize > 0 ? 2 : 0;
                int msbLength = size - parameters.LsbSize - lsbCrc - crc;
                if (msbLength < 0)
                {
                    invalid ??= new XllPlace(segment, i, $"the segment's {Counts.Bytes(size)} do not hold the least significant part and the CRC-16 words");
                    continue;
                }

                // Table 8-2 does not say whether an empty least significant part has its CRC-16, that of no bytes (0xFFFF), in modes 2 and
                // 3, so both layouts are taken.
                bool mayHaveEmptyPartCrc = crcMode >= 2 && parameters.LsbSize == 0 && msbLength >= 2 && block[^2] == 0xFF && block[^1] == 0xFF;
                bool isEndKnown = false;

                // After a segment that does not fit, the state that later segments reuse is uncertain: only their CRC-16 words are read.
                if (invalid is null)
                {
                    int used = 0;
                    string? problem = samples <= 0
                        ? "its samples in a segment are no whole number of the first channel set's"
                        : ReadSegment(block[..msbLength], set, sets.Count, _sets[i], segment, samples, out used);
                    if (problem is null && used >= 0 && used != msbLength)
                    {
                        if (mayHaveEmptyPartCrc && used == msbLength - 2)
                        {
                            msbLength = used;
                        }
                        else
                        {
                            problem = $"the codes end {Counts.Bytes(msbLength - used)} before the end of the most significant part";
                        }
                    }

                    isEndKnown = problem is null && used >= 0;
                    if (problem is null && ((long)samples * parameters.TotalLsbWidth + 7) / 8 > parameters.LsbSize)
                    {
                        problem = "the codes of the least significant part run past its size";
                    }

                    if (problem is not null)
                    {
                        invalid = new XllPlace(segment, i, problem);
                    }
                }

                // Where the codes do not say which layout it is, either one may hold.
                if (crc > 0 && crcFailure is null && Crc16.Compute(block[..(msbLength + crc)]) != 0 &&
                    (isEndKnown || !mayHaveEmptyPartCrc || Crc16.Compute(block[..msbLength]) != 0))
                {
                    crcFailure = new XllPlace(segment, i, string.Empty);
                }
            }
        }

        return new XllWalk(invalid, crcFailure);
    }

    // 8.3.1: nSmplInSeg of a later set is the first set's, scaled by the sampling frequencies per band; 0 where that is no whole number.
    private static int SegmentSamplesOf(XllSetFacts set, XllSetFacts first, int segmentSamples)
    {
        long numerator = (long)segmentSamples * set.SampleRate * first.FrequencyBands;
        long denominator = (long)first.SampleRate * set.FrequencyBands;
        return denominator > 0 && numerator % denominator == 0 && numerator / denominator <= MaxSegmentSamples ? (int)(numerator / denominator) : 0;
    }

    // 8.5.2.2, 8.5.2.3: one set's codes of one segment; null where they fit the bytes, else what is wrong. Used is the bytes they take, or
    // -1 for hybrid Rice codes in a segment whose samples are no power of two: 8.5.2.3 gives no width for their positions there.
    private string? ReadSegment(ReadOnlySpan<byte> bytes, XllSetFacts set, int setCount, CodingParameters state, int segment, int samples, out int used)
    {
        used = 0;
        var bits = new BitCursor(bytes);
        int channels = set.Channels;
        XllBandParameters parameters = set.Parameters!;

        // 8.3.2: the width of the coding parameters, from the storage width, one more where there are several sets.
        int width = set.StorageWidth > 16 ? 5 : set.StorageWidth > 8 ? 4 : 3;
        if (setCount > 1 && width < 5)
        {
            width++;
        }

        if (segment == 0 || !bits.ReadBit())
        {
            state.IsCommon = bits.ReadBit();
            int count = state.IsCommon ? 1 : channels;
            for (int i = 0; i < count; i++)
            {
                state.IsRice[i] = bits.ReadBit();
                state.Isolated[i] = 0;
                if (!state.IsCommon && state.IsRice[i] && bits.ReadBit())
                {
                    state.Isolated[i] = (int)bits.Read(width) + 1;
                }
            }

            int highest = 0;
            foreach (byte order in parameters.AdaptiveOrders)
            {
                highest = Math.Max(highest, order);
            }

            for (int i = 0; i < count; i++)
            {
                state.Part1[i] = 0;
                if (segment == 0)
                {
                    state.Width1[i] = CodeWidth((int)bits.Read(width), state.IsRice[i]);
                    state.Part1[i] = state.IsCommon ? highest : parameters.AdaptiveOrders[i];
                }

                state.Width2[i] = CodeWidth((int)bits.Read(width), state.IsRice[i]);
            }
        }

        for (int channel = 0; channel < channels; channel++)
        {
            int p = state.IsCommon ? 0 : channel;
            int first = state.Part1[p];
            if (first > samples)
            {
                return "part 1 is longer than the segment";
            }

            int rest = samples - first;
            if (!state.IsRice[p])
            {
                bits.Skip(first * state.Width1[p]);
                bits.Skip(rest * state.Width2[p]);
            }
            else if (!SkipRice(ref bits, state.Width1[p], first))
            {
                return TooLarge;
            }
            else if (state.Isolated[p] == 0)
            {
                if (!SkipRice(ref bits, state.Width2[p], rest))
                {
                    return TooLarge;
                }
            }
            else if (!BitOperations.IsPow2(samples))
            {
                used = -1;
                return null;
            }
            else if (SkipHybrid(ref bits, state.Width2[p], state.Isolated[p], rest, BitOperations.Log2((uint)samples)) is { } problem)
            {
                return problem;
            }

            if (bits.IsOverrun)
            {
                return PastEnd;
            }
        }

        if (bits.IsOverrun)
        {
            return PastEnd;
        }

        bits.AlignToByte();
        used = bits.Position / 8;
        return null;
    }

    private const string PastEnd = "the codes run past its end";
    private const string TooLarge = "a code holds a value of more than 32 bits";

    // 8.5.2.2: a linear code's nonzero width stands for one more bit.
    private static int CodeWidth(int abit, bool isRice) => isRice || abit == 0 ? abit : abit + 1;

    // 8.5.2.3: the isolated samples of a hybrid Rice channel are listed before the codes, each position in locationBits from the start
    // of part 2, and coded linearly in isolatedWidth bits.
    private string? SkipHybrid(ref BitCursor bits, int parameter, int isolatedWidth, int length, int locationBits)
    {
        Array.Clear(_isIsolated, 0, length);
        int listed = (int)bits.Read(locationBits);
        for (int n = 0; n < listed; n++)
        {
            int at = (int)bits.Read(locationBits);
            if (at >= length)
            {
                return "an isolated sample is past the end of the segment";
            }

            _isIsolated[at] = true;
        }

        int run = 0;
        for (int i = 0; i < length; i++)
        {
            if (!_isIsolated[i])
            {
                run++;
                continue;
            }

            if (!SkipRice(ref bits, parameter, run))
            {
                return TooLarge;
            }

            run = 0;
            bits.Skip(isolatedWidth);
        }

        return SkipRice(ref bits, parameter, run) ? null : TooLarge;
    }

    // Passes over count Rice codes of parameter; false where a value needs more than 32 bits. Past the end the cursor is overrun.
    private static bool SkipRice(ref BitCursor bits, int parameter, int count)
    {
        bool hasMinimum = false;
        int done = bits.ReadRice(parameter, count, default, ref hasMinimum);
        uint largest = uint.MaxValue >> parameter;
        int limit = (int)Math.Min(largest + 1L, int.MaxValue);
        for (; done < count && !bits.IsOverrun; done++)
        {
            if (bits.CountZeros(limit) > largest)
            {
                return false;
            }

            bits.Skip(parameter);
        }

        return true;
    }

    // The coding parameters of one channel set, which a later segment may reuse (bUseSegStateCodeParm).
    private sealed class CodingParameters
    {
        public bool IsCommon { get; set; }

        public bool[] IsRice { get; } = new bool[MaxSetChannels];

        // The width of an isolated sample's linear code, or 0 without hybrid Rice coding.
        public int[] Isolated { get; } = new int[MaxSetChannels];

        public int[] Width1 { get; } = new int[MaxSetChannels];

        public int[] Width2 { get; } = new int[MaxSetChannels];

        // The samples of part 1, which are coded with Width1.
        public int[] Part1 { get; } = new int[MaxSetChannels];
    }
}
