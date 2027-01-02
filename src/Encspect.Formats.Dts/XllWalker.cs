using System.Numerics;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// Where the walk over a frame's band data found its first problem of a kind; Segment, Set and the frequency band count from 0.
internal readonly record struct XllPlace(int Segment, int Set, string Detail, int Band = 0);

// What the walk over the band data of one lossless frame found: the first segment whose codes do not fit, and the first band data
// CRC-16 that fails; and of the CRC-16 words the frame stores, how many it compared and how many of those fail.
internal readonly record struct XllWalk(XllPlace? Invalid, XllPlace? CrcFailure, int StoredCrcs = 0, int CheckedCrcs = 0, int FailedCrcs = 0)
{
    public XllCodings Codings { get; init; }
}

// What the walk needs of a frame whose headers and navigation index are sound: the sets, the segments, the band data of its frequency bands in the unit's bytes (its
// Length, from DataAt; the band data end at DataLimit) and its sizes, band by band, segment by segment and set by set. All sets have the same number of bands.
internal sealed record XllWalkPlan(IReadOnlyList<XllSetFacts> Sets, XllCommon Common, int DataAt, int DataLimit, int Length, int[] Sizes, int Bands)
{
    public const int MaxBands = 2;

    // The samples of each channel in one frequency band of the frame.
    public int BandSamples => 1 << (Common.SegmentsLog + Common.SamplesLog);

    // The samples of each channel of the frame, at the sets' sampling frequency.
    public int Samples => BandSamples * Bands;
}

// Reads the codes of every segment of the frequency bands of a lossless frame (8.5.2, C.8), keeping a value only where a decode session lends planes (XllLentLayout): each segment of each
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

    // The channel segments of the frame being walked, by how they are coded.
    private int _rice;
    private int _hybrid;
    private int _linear;
    private readonly bool[] _isIsolated = new bool[MaxSegmentSamples];
    private readonly List<CodingParameters> _sets = [];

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

    // Data holds the band data of the plan's bands, as long as the plan's sizes add up to. Where lent is not empty its planes take the values (the headers are written
    // here too), and every set then has the first set's sampling frequency.
    public XllWalk Walk(ReadOnlySpan<byte> data, XllWalkPlan plan, in SampleBuffers lent, CancellationToken cancellation)
    {
        IReadOnlyList<XllSetFacts> sets = plan.Sets;
        int segments = 1 << plan.Common.SegmentsLog;
        int segmentSamples = 1 << plan.Common.SamplesLog;
        int crcMode = plan.Common.BandCrc;
        int channelCount = 0;
        foreach (XllSetFacts set in sets)
        {
            channelCount += set.Channels;
        }

        if (!lent.IsEmpty)
        {
            for (int band = 0; band < plan.Bands; band++)
            {
                XllLentLayout.WriteHeaders(sets, plan.BandSamples, plan.Common.FixedLsbWidth, lent, band, band * channelCount);
            }
        }

        while (_sets.Count < sets.Count * plan.Bands)
        {
            _sets.Add(new CodingParameters());
        }

        XllPlace? invalid = null;
        XllPlace? crcFailure = null;
        int position = 0;
        int stored = 0;
        int compared = 0;
        int failed = 0;
        (_rice, _hybrid, _linear) = (0, 0, 0);
        int index = 0;
        for (int band = 0; band < plan.Bands; band++)
        {
            for (int segment = 0; segment < segments; segment++)
            {
                cancellation.ThrowIfCancellationRequested();
                int plane = band * channelCount;
                for (int i = 0; i < sets.Count; i++)
                {
                    XllSetFacts set = sets[i];
                    int firstPlane = plane;
                    plane += set.Channels;
                    XllBandParameters parameters = band == 0 ? set.Parameters! : set.Parameters!.Upper!;
                    int size = plan.Sizes[index++];
                    ReadOnlySpan<byte> block = data.Slice(position, size);
                    position += size;
                    int samples = SegmentSamplesOf(set, sets[0], segmentSamples);
                    // Table 8-2: band 0 has a CRC-16 behind its most significant part and, in modes 2 and 3, behind its least significant part; a band above
                    // it has one only in mode 3, at its end.
                    bool isBase = band == 0;
                    int crc = isBase && crcMode >= 1 ? 2 : 0;
                    int lsbCrc = isBase && crcMode >= 2 && parameters.LsbSize > 0 ? 2 : 0;
                    int endCrc = !isBase && crcMode == 3 ? 2 : 0;
                    int msbLength = size - parameters.LsbSize - lsbCrc - crc - endCrc;
                    // A CRC-16 over a least significant part is stored and not compared: its range is not confirmed (docs/design/dts-xll-decoding.md, decision 5).
                    stored += (crc > 0 ? 1 : 0) + (lsbCrc > 0 ? 1 : 0) + (endCrc > 0 ? 1 : 0);
                    if (msbLength < 0)
                    {
                        invalid ??= new XllPlace(segment, i, $"the segment's {Counts.Bytes(size)} do not hold the least significant part and the CRC-16 words", band);
                        continue;
                    }

                    // Table 8-2 does not say whether an empty least significant part has its CRC-16, that of no bytes (0xFFFF), in modes 2 and
                    // 3, so both layouts are taken.
                    bool mayHaveEmptyPartCrc = isBase && crcMode >= 2 && parameters.LsbSize == 0 && msbLength >= 2 && block[^2] == 0xFF && block[^1] == 0xFF;
                    bool isEndKnown = false;

                    // After a segment that does not fit, the state that later segments reuse is uncertain: only their CRC-16 words are read.
                    if (invalid is null)
                    {
                        int used = 0;
                        string? problem = samples <= 0
                            ? "its samples in a segment are no whole number of the first channel set's"
                            : ReadSegment(block[..msbLength], set, parameters, sets.Count, _sets[(band * sets.Count) + i], segment, samples, band > 0 && segment == 0, lent, firstPlane, out used);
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
                            invalid = new XllPlace(segment, i, problem, band);
                        }
                        else if (!lent.IsEmpty && parameters.LsbSize > 0)
                        {
                            ReadLeastSignificant(block.Slice(msbLength + crc, parameters.LsbSize), set.Channels, parameters.LsbWidths, lent, firstPlane, plan.BandSamples, segment, samples);
                        }
                    }

                    // Where the codes do not say which layout it is, either one may hold.
                    if (crc > 0 || (endCrc > 0 && parameters.LsbSize == 0))
                    {
                        compared++;
                        if (Crc16.Compute(block[..(msbLength + crc + endCrc)]) != 0 && (isEndKnown || !mayHaveEmptyPartCrc || Crc16.Compute(block[..msbLength]) != 0))
                        {
                            failed++;
                            crcFailure ??= new XllPlace(segment, i, string.Empty, band);
                        }
                    }
                }
            }
        }

        return new XllWalk(invalid, crcFailure, stored, compared, failed) { Codings = new XllCodings(_rice, _hybrid, _linear) };
    }

    // 8.5.2.5: the least significant values of a set's segment, channel after channel in original order, LsbWidths bits each, unsigned; checked by the caller to fit.
    private static void ReadLeastSignificant(ReadOnlySpan<byte> bytes, int channels, byte[] widths, in SampleBuffers lent, int firstPlane, int frameSamples, int segment, int samples)
    {
        var bits = new BitCursor(bytes);
        for (int channel = 0; channel < channels; channel++)
        {
            Span<int> values = lent.Channel(firstPlane + channel).Slice(XllLentLayout.HeaderInts + frameSamples + (segment * samples), samples);
            int width = widths[channel];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = (int)bits.Read(width);
            }
        }
    }

    // 8.3.1: nSmplInSeg of a later set is the first set's, scaled by the sampling frequencies per band; 0 where that is no whole number.
    private static int SegmentSamplesOf(XllSetFacts set, XllSetFacts first, int segmentSamples)
    {
        long numerator = (long)segmentSamples * set.SampleRate * first.FrequencyBands;
        long denominator = (long)first.SampleRate * set.FrequencyBands;
        return denominator > 0 && numerator % denominator == 0 && numerator / denominator <= MaxSegmentSamples ? (int)(numerator / denominator) : 0;
    }

    // 8.5.2.2 to 8.5.2.4: one set's codes of one segment of one band; null where they fit the bytes, else what is wrong. Used is the bytes they take, or
    // -1 for hybrid Rice codes in a segment whose samples are no power of two: 8.5.2.3 gives no width for their positions there.
    private string? ReadSegment(ReadOnlySpan<byte> bytes, XllSetFacts set, XllBandParameters parameters, int setCount, CodingParameters state, int segment, int samples, bool hasHistory, in SampleBuffers lent, int firstPlane, out int used)
    {
        used = 0;
        var bits = new BitCursor(bytes);
        int channels = set.Channels;

        // 8.3.2: the width of the coding parameters, from the storage width, one more where there are several sets; one more too in a set of two or more frequency bands,
        // which the specification does not say (docs/design/dts-xll-decoding.md).
        int width = set.StorageWidth > 16 ? 5 : set.StorageWidth > 8 ? 4 : 3;
        if ((setCount > 1 || set.FrequencyBands > 1) && width < 5)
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
            if (!state.IsRice[p])
            {
                _linear++;
            }
            else if (state.Isolated[p] == 0)
            {
                _rice++;
            }
            else
            {
                _hybrid++;
            }

            int first = state.Part1[p];
            if (first > samples)
            {
                return "part 1 is longer than the segment";
            }

            int rest = samples - first;
            Span<int> residuals = lent.IsEmpty ? default : lent.Channel(firstPlane + channel).Slice(XllLentLayout.HeaderInts + (segment * samples), samples);
            Span<int> head = residuals.IsEmpty ? default : residuals[..first];
            Span<int> tail = residuals.IsEmpty ? default : residuals[first..];
            if (!state.IsRice[p])
            {
                ReadLinear(ref bits, state.Width1[p], first, head);
                ReadLinear(ref bits, state.Width2[p], rest, tail);
            }
            else if (!ReadRice(ref bits, state.Width1[p], first, head))
            {
                return TooLarge;
            }
            else if (state.Isolated[p] == 0)
            {
                if (!ReadRice(ref bits, state.Width2[p], rest, tail))
                {
                    return TooLarge;
                }
            }
            else if (!BitOperations.IsPow2(samples))
            {
                used = -1;
                return null;
            }
            else if (ReadHybrid(ref bits, state.Width2[p], state.Isolated[p], rest, BitOperations.Log2((uint)samples), tail) is { } problem)
            {
                return problem;
            }

            if (bits.IsOverrun)
            {
                return PastEnd;
            }
        }

        if (hasHistory)
        {
            ReadHistory(ref bits, channels, lent, firstPlane);
        }

        if (bits.IsOverrun)
        {
            return PastEnd;
        }

        bits.AlignToByte();
        used = bits.Position / 8;
        return null;
    }

    // 8.5.2.4: the decimator history of frequency band 1, behind the codes of its first segment: the width of a value less one in 5 bits, then seven values of each
    // channel in that many bits, signed.
    private static void ReadHistory(ref BitCursor bits, int channels, in SampleBuffers lent, int firstPlane)
    {
        int width = (int)bits.Read(5) + 1;
        for (int channel = 0; channel < channels; channel++)
        {
            Span<int> history = lent.IsEmpty ? default : lent.Channel(firstPlane + channel).Slice(XllLentLayout.History, XllLentLayout.HistoryLength);
            for (int i = 0; i < XllLentLayout.HistoryLength; i++)
            {
                int value = (int)(bits.Read(width) << (32 - width)) >> (32 - width);
                if (!history.IsEmpty)
                {
                    history[i] = value;
                }
            }
        }
    }

    private const string PastEnd = "the codes run past its end";
    private const string TooLarge = "a code holds a value of more than 32 bits";

    // 8.5.2.2: a linear code's nonzero width stands for one more bit.
    private static int CodeWidth(int abit, bool isRice) => isRice || abit == 0 ? abit : abit + 1;

    // 8.5.2.3: the isolated samples of a hybrid Rice channel are listed before the codes, each position in locationBits from the start
    // of part 2, and coded linearly in isolatedWidth bits.
    private string? ReadHybrid(ref BitCursor bits, int parameter, int isolatedWidth, int length, int locationBits, Span<int> values)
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

            if (!ReadRice(ref bits, parameter, run, values.IsEmpty ? default : values.Slice(i - run, run)))
            {
                return TooLarge;
            }

            run = 0;
            ReadLinear(ref bits, isolatedWidth, 1, values.IsEmpty ? default : values.Slice(i, 1));
        }

        return ReadRice(ref bits, parameter, run, values.IsEmpty ? default : values.Slice(length - run, run)) ? null : TooLarge;
    }

    // C.8: a linear code is an unsigned value of width bits that stands for a signed one; without a destination the codes are passed over.
    private static void ReadLinear(ref BitCursor bits, int width, int count, Span<int> destination)
    {
        if (destination.IsEmpty)
        {
            bits.Skip(count * width);
            return;
        }

        for (int i = 0; i < count; i++)
        {
            uint code = bits.Read(width);
            destination[i] = (int)(code >> 1) ^ -(int)(code & 1);
        }
    }

    // Reads count Rice codes of parameter, into destination where it is not empty; false where a value needs more than 32 bits. Past the end the cursor is overrun.
    private static bool ReadRice(ref BitCursor bits, int parameter, int count, Span<int> destination)
    {
        bool hasMinimum = false;
        int done = bits.ReadRice(parameter, count, destination, ref hasMinimum);
        uint largest = uint.MaxValue >> parameter;
        int limit = (int)Math.Min(largest + 1L, int.MaxValue);
        for (; done < count && !bits.IsOverrun; done++)
        {
            int zeros = bits.CountZeros(limit);
            if (zeros > largest)
            {
                return false;
            }

            uint low = bits.Read(parameter);
            if (!destination.IsEmpty)
            {
                uint code = ((uint)zeros << parameter) | low;
                destination[done] = (int)(code >> 1) ^ -(int)(code & 1);
            }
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
