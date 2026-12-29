using System.Numerics;
using System.Runtime.CompilerServices;

namespace Encspect.Formats.MpegAudio.Mp3Hd;

// The MP3 lines the lossless data were coded against: each granule's quantized values through the integer inverse quantizer and joint stereo of the clean-room
// description, in the order the values are coded (short blocks band by band, each window after window). All arithmetic is 32-bit and wraps, products are 64-bit.
// One instance serves one stream and keeps the intensity stereo positions that a later granule of another block type reads, from every two-channel frame.
internal sealed class Mp3HdLines
{
    private const int Lines = Mp3HdResidual.Lines;
    private const int LongBands = 22;
    private const int ShortBands = 13;

    // The first short band of a mixed block.
    private const int MixedShortStart = 3;
    private const int IllegalPosition = 7;
    private const int SqrtHalf = 0x5A82797F;

    private static readonly byte[] Pretab = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 3, 2, 0];

    // The right channel's scalefactors last read for long bands and for the windows of short bands, the positions of intensity stereo.
    private readonly int[] _longPositions = new int[LongBands];
    private readonly int[] _shortPositions = new int[ShortBands * 3];
    private bool _hasLongBlock;
    private bool _hasShortBlock;

    // The positions not read again since a lost frame: the lost frame may have written others.
    private readonly bool[] _isLongStale = new bool[LongBands];
    private readonly bool[] _isShortStale = new bool[ShortBands * 3];

    // Whether a granule since Lose or the last ClearStaleRead was given intensity stereo by a stale position. Its lines may be wrong, and no check shows it: intensity
    // stereo splits the left channel's line in two, and another position keeps their sum.
    public bool HasReadStale { get; private set; }

    public void ClearStaleRead() => HasReadStale = false;

    // Frames of the stream are missing before the next one.
    public void Lose()
    {
        _isLongStale.AsSpan().Fill(true);
        _isShortStale.AsSpan().Fill(true);
    }

    public Mp3HdLines()
    {
        _longPositions.AsSpan().Fill(IllegalPosition);
        _shortPositions.AsSpan().Fill(IllegalPosition);
    }

    // Turns the quantized values of one channel of a granule into lines. z is the number of lines the granule codes; the values from there on are not read.
    // Returns the number of lines up to the last nonzero quantized value, in the coded order, at least 1 where z is not 0.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int Dequantize(in GranuleSyntax gr, ReadOnlySpan<int> values, ReadOnlySpan<int> scalefactors, int z, Span<int> lines)
    {
        lines.Clear();
        int n = Math.Min(z, Lines);
        while (n > 0 && values[n - 1] == 0)
        {
            n--;
        }

        n = z > 0 ? Math.Max(n, 1) : 0;
        ReadOnlySpan<byte> widths = Layer3Syntax.BandWidths(gr);
        int start = 0;
        for (int entry = 0; entry < widths.Length && widths[entry] != 0 && start < n; entry++)
        {
            int width = Math.Min(widths[entry], Lines - start);
            bool isLong = entry < gr.LongBandCount;
            int band = isLong ? entry : ((entry - gr.LongBandCount) / 3) + (gr.LongBandCount > 0 ? 3 : 0);
            int window = isLong ? 0 : (entry - gr.LongBandCount) % 3;
            int factor = scalefactors[entry] + (isLong && band < LongBands ? gr.Preflag * Pretab[band] : 0);
            int exponent = 210 - gr.GlobalGain + (isLong ? 0 : 8 * gr.SubblockGain(window)) + (2 * (1 + gr.ScalefacScale) * factor);
            if ((uint)exponent <= 127)
            {
                int gain = Mp3HdTables.Gain[exponent & 15];
                int shift = 4 * (exponent >> 4);
                for (int i = start; i < start + width && i < n; i++)
                {
                    lines[i] = Line(values[i], gain, shift);
                }
            }

            start += width;
        }

        return n;
    }

    // One line: the quantized value i at gain m and shift s, both of the exponent.
    internal static int Line(int i, int m, int s)
    {
        int a = Math.Abs(i);
        if (a == 0)
        {
            return 0;
        }

        unchecked
        {
            if (a == 1)
            {
                return (i > 0 ? m : -m) >> Math.Min(s + 3, 31);
            }

            if (a <= 255)
            {
                int value = MulHigh(Mp3HdTables.Power43[a], m);
                value = s >= 9 ? value >> (s - 9) : value << (9 - s);
                return i < 0 ? -value : value;
            }

            // Values from 256 on: between two entries of the table, linearly.
            int n = BitOperations.Log2((uint)a) - 7;
            int high = Math.Min(a >> n, 255);
            int low = a & ((1 << n) - 1);
            int t = Mp3HdTables.Power43[1 << Math.Min(n, 8)];
            int c = 2 * MulHigh(Mp3HdTables.Power43[high], t);
            int first = 2 * MulHigh(i < 0 ? -c : c, m);
            int d = (int)(((long)(Mp3HdTables.Power43[high + 1] - Mp3HdTables.Power43[high]) * low) >> n);
            int second = 2 * MulHigh(2 * MulHigh(d, t), m);
            int sum = first + (i < 0 ? -second : second);
            return s > 18 ? sum >> (s - 19 > 31 ? 31 : s - 19) : sum << (19 - s);
        }
    }

    private static int MulHigh(int a, int b) => (int)(((long)a * b) >> 32);

    // What joint stereo needs of one channel of a granule.
    internal readonly record struct Channel(GranuleSyntax Granule, int Count);

    // The stereo step of one two-channel granule. channelMode is the header's; only joint stereo (1) changes the lines, but the right channel's scalefactors of
    // a granule of any mode are the positions a later one may read.
    public bool ApplyStereo(int channelMode, int modeExtension, in Channel left, in Channel right, ReadOnlySpan<int> rightValues, ReadOnlySpan<int> rightScalefactors, Span<int> leftLines, Span<int> rightLines)
    {
        if (channelMode == 1)
        {
            return JointStereo((modeExtension & 2) != 0, (modeExtension & 1) != 0, left, right, rightValues, rightScalefactors, leftLines, rightLines);
        }

        Remember(right.Granule, rightScalefactors);
        return true;
    }

    // Mid/side and intensity stereo on the lines of a joint stereo granule. values and scalefactors are those of the right channel, leftValues those of the left.
    // False where an intensity position is above 7, which MP3 does not define.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool JointStereo(bool isMidSide, bool isIntensity, in Channel left, in Channel right, ReadOnlySpan<int> rightValues, ReadOnlySpan<int> rightScalefactors, Span<int> leftLines, Span<int> rightLines)
    {
        GranuleSyntax l = left.Granule;
        GranuleSyntax r = right.Granule;
        bool isRightShort = r.BlockType == Layer3Syntax.ShortBlockType;
        bool isRightOnlyLong = !isRightShort || (r.MixedBlock != 0 && right.Count <= LongStart(r, 7));
        bool isLeftShort = l.BlockType == Layer3Syntax.ShortBlockType;
        bool isLeftMixed = isLeftShort && l.MixedBlock != 0;

        // nl: the long bands of a channel that start below its count. A channel of short blocks has none.
        int leftLong = !isLeftShort ? Below(l, l.LongBandCount, left.Count) : 0;
        int rightLong = !isRightShort || isRightOnlyLong ? Below(r, r.LongBandCount, right.Count) : 0;

        Span<int> rightWindows = stackalloc int[3];
        rightWindows.Clear();
        int rightShort = isRightShort && !isRightOnlyLong ? ShortCounts(r, right.Count, rightValues, rightWindows) : 0;
        int leftShort = isLeftShort ? ShortCounts(l, left.Count, default, default) : 0;
        Remember(r, rightScalefactors);

        ReadOnlySpan<byte> widths = Layer3Syntax.BandWidths(l);
        int start = 0;
        for (int entry = 0; entry < widths.Length && widths[entry] != 0; entry++)
        {
            int width = Math.Min(widths[entry], Lines - start);
            bool isLong = entry < l.LongBandCount;
            int band = isLong ? entry : ((entry - l.LongBandCount) / 3) + (l.LongBandCount > 0 ? 3 : 0);
            int window = isLong ? 0 : (entry - l.LongBandCount) % 3;
            bool usesIntensity;
            int position;
            int illegal = IllegalPosition;
            bool isStale;
            if (isLong)
            {
                usesIntensity = isIntensity && band >= rightLong && (!isLeftMixed || isRightOnlyLong);
                bool isFixed = band >= LongBands - 1 && rightLong == LongBands - 1;
                int from = Math.Min(band, LongBands - 2);
                position = isFixed ? 0 : _longPositions[from];
                isStale = !isFixed && _isLongStale[from];
            }
            else
            {
                usesIntensity = isIntensity && band >= rightWindows[window];
                bool isFixed = band >= ShortBands - 1 && rightWindows[window] == ShortBands - 1;
                int from = (Math.Min(band, ShortBands - 2) * 3) + window;
                position = isFixed ? 0 : _shortPositions[from];
                isStale = !isFixed && _isShortStale[from];
                if (band == ShortBands - 1 && rightWindows[2] == ShortBands - 1)
                {
                    illegal = 1;
                }
            }

            // From the larger of the two counts on, both channels keep their own lines; a mixed block's long bands have no such limit.
            bool isTreated = isLong ? isLeftMixed || band < Math.Max(leftLong, rightLong) : band < Math.Max(leftShort, rightShort);
            if (!isTreated)
            {
                start += width;
                continue;
            }

            HasReadStale |= usesIntensity && isStale;
            if (usesIntensity && position != illegal)
            {
                if (position > IllegalPosition)
                {
                    return false;
                }

                int toLeft = Mp3HdTables.Intensity[position];
                int toRight = Mp3HdTables.Intensity[position + 7];
                for (int i = start; i < start + width; i++)
                {
                    int value = leftLines[i];
                    leftLines[i] = unchecked(2 * MulHigh(value, toLeft));
                    rightLines[i] = unchecked(2 * MulHigh(value, toRight));
                }
            }
            else if (isMidSide)
            {
                for (int i = start; i < start + width; i++)
                {
                    int mid = leftLines[i];
                    int side = rightLines[i];
                    leftLines[i] = unchecked(2 * MulHigh(mid + side, SqrtHalf));
                    rightLines[i] = unchecked(2 * MulHigh(mid - side, SqrtHalf));
                }
            }

            start += width;
        }

        return true;
    }

    // Where the long band starts, in lines.
    private static int LongStart(in GranuleSyntax gr, int band)
    {
        ReadOnlySpan<byte> widths = Layer3Syntax.BandWidths(gr);
        int start = 0;
        for (int i = 0; i < band && i < gr.LongBandCount; i++)
        {
            start += widths[i];
        }

        return start;
    }

    private static int Below(in GranuleSyntax gr, int bands, int count)
    {
        ReadOnlySpan<byte> widths = Layer3Syntax.BandWidths(gr);
        int start = 0;
        int below = 0;
        for (int i = 0; i < bands && start < count; i++)
        {
            below = i + 1;
            start += widths[i];
        }

        return below;
    }

    // ns: the short bands whose first line in the coded order lies below the count; and, where windows is given, for each window the band after the last one with a
    // nonzero quantized value in it.
    private static int ShortCounts(in GranuleSyntax gr, int count, ReadOnlySpan<int> values, Span<int> windows)
    {
        ReadOnlySpan<byte> widths = Layer3Syntax.BandWidths(gr);
        int start = 0;
        for (int i = 0; i < gr.LongBandCount; i++)
        {
            start += widths[i];
        }

        // In a mixed block, a window's last band with a value also counts short bands 0 to 2, taken in the layout of short blocks from line 0 (four lines a window
        // at every MPEG-1 rate). The short bands a mixed block has come after them and override.
        for (int band = 0; !windows.IsEmpty && gr.MixedBlock != 0 && band < MixedShortStart; band++)
        {
            for (int window = 0; window < 3; window++)
            {
                if (values.Slice((12 * band) + (4 * window), 4).ContainsAnyExcept(0))
                {
                    windows[window] = band + 1;
                }
            }
        }

        // A mixed block whose lines reach past long band 7's start counts short bands 0 to 2 as well, which have their first lines below that.
        int bands = gr.MixedBlock != 0 && count > LongStart(gr, 7) ? MixedShortStart : 0;
        for (int entry = gr.LongBandCount; entry < widths.Length && widths[entry] != 0; entry++)
        {
            int band = ((entry - gr.LongBandCount) / 3) + (gr.LongBandCount > 0 ? 3 : 0);
            int window = (entry - gr.LongBandCount) % 3;
            if (window == 0 && start < count)
            {
                bands = band + 1;
            }

            int width = widths[entry];
            if (!windows.IsEmpty && band < bands && values.Slice(start, Math.Min(width, Lines - start)).ContainsAnyExcept(0))
            {
                windows[window] = band + 1;
            }

            start += width;
        }

        return bands;
    }

    private void Remember(in GranuleSyntax r, ReadOnlySpan<int> scalefactors)
    {
        ReadOnlySpan<byte> widths = Layer3Syntax.BandWidths(r);
        for (int entry = 0; entry < widths.Length && widths[entry] != 0; entry++)
        {
            if (entry < r.LongBandCount)
            {
                _longPositions[Math.Min(entry, LongBands - 1)] = scalefactors[entry];
                _isLongStale[Math.Min(entry, LongBands - 1)] = false;
            }
            else
            {
                int band = ((entry - r.LongBandCount) / 3) + (r.LongBandCount > 0 ? 3 : 0);
                int at = (Math.Min(band, ShortBands - 1) * 3) + ((entry - r.LongBandCount) % 3);
                _shortPositions[at] = scalefactors[entry];
                _isShortStale[at] = false;
            }
        }

        // Short bands 0 to 2, which a mixed block does not have, are at position 0 where no short or mixed block came before it.
        if (r.BlockType == Layer3Syntax.ShortBlockType && r.MixedBlock != 0 && !_hasShortBlock)
        {
            _shortPositions.AsSpan(0, 3 * MixedShortStart).Clear();
        }

        _hasShortBlock |= r.BlockType == Layer3Syntax.ShortBlockType;

        // The long bands above a mixed block's: 0, a legal position, where only mixed blocks have come.
        if (r.BlockType == Layer3Syntax.ShortBlockType && r.MixedBlock != 0 && !_hasLongBlock)
        {
            _longPositions.AsSpan(r.LongBandCount).Clear();
        }

        _hasLongBlock |= r.BlockType != Layer3Syntax.ShortBlockType;
    }
}
