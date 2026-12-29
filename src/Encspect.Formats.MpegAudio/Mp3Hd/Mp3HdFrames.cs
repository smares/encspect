using System.Runtime.CompilerServices;

namespace Encspect.Formats.MpegAudio.Mp3Hd;

// What a granule's stored check turned out to be. NotCompared: the MP3 frame's lines are not there.
internal enum Mp3HdCheck : byte
{
    NotCompared,
    Unchecked,
    Holds,
    Fails,
}

// One granule of a lossless frame. Offsets and positions are bytes and bits from the frame's start. CheckStart is the first bit of the stored check, which ends
// with the granule's last byte; CheckValue its value, the bits inverted; CheckBits how many bits of it are stored (one less than the sum's width where one is lost to stuffing).
// CheckShift is the number of low bits of the sum that are not stored. ResidualSum is the residual's part of the sum the check covers, IsResidualZero whether the
// residual is all zero: with them the check is compared beside another MP3 frame without reading the granule again (docs/design/mp3hd.md, section 11).
internal readonly record struct Mp3HdGranule(int Offset, int CheckStart, int End, ushort CheckValue, byte CheckBits, byte StereoMode, Mp3HdCheck Check,
    byte CheckShift = 0, uint ResidualSum = 0, bool IsResidualZero = false)
{
    // Whether the check holds beside MP3 lines of this sum.
    public bool Holds(uint linesSum) => CheckValue == (unchecked(ResidualSum + linesSum) & ((1u << (CheckBits + CheckShift)) - 1)) >> CheckShift;
}

// One lossless frame: its place in the payload and its granules. The last frame may hold only the first.
// A lost frame has no granules to read; of a run of lost frames the first holds the run's bytes and the others none.
internal readonly record struct Mp3HdFrame(long Position, int Length, Mp3HdGranule First, Mp3HdGranule Second, int Granules, bool IsLost = false)
{
    public Mp3HdGranule Granule(int index) => index == 0 ? First : Second;

    public bool HasCheck(Mp3HdCheck check) => First.Check == check || (Granules > 1 && Second.Check == check);
}

// The MP3 lines of one frame as the checks take them: two granules of up to two channels, and whether they are all zero.
internal sealed class Mp3HdFrameLines
{
    public int[][] Lines { get; } = [new int[Mp3HdResidual.Lines], new int[Mp3HdResidual.Lines], new int[Mp3HdResidual.Lines], new int[Mp3HdResidual.Lines]];

    // Per granule and channel, as the lines' index: the block type (mixed blocks are type 2) and the number of coded lines, in joint stereo the larger of the two.
    public int[] BlockTypes { get; } = new int[4];

    public int[] Counts { get; } = new int[4];

    // Per granule, the sum of the lines of its channels, and whether one of them is not zero.
    public uint[] Sums { get; } = new uint[2];

    public bool[] HasLines { get; } = new bool[2];

    // Takes the sums from the lines, once they are all there.
    public void Summarize()
    {
        for (int i = 0; i < Lines.Length; i++)
        {
            foreach (int line in Lines[i])
            {
                Sums[i / 2] = unchecked(Sums[i / 2] + (uint)line);
                HasLines[i / 2] |= line != 0;
            }
        }
    }

    public void Clear()
    {
        Sums.AsSpan().Clear();
        HasLines.AsSpan().Clear();
        BlockTypes.AsSpan().Clear();
        Counts.AsSpan().Clear();
        foreach (int[] lines in Lines)
        {
            lines.AsSpan().Clear();
        }
    }
}

// Reads coded frames: per granule the stereo mode of the residual, a coded block for each channel and the check up to the byte boundary.
internal sealed class Mp3HdFrameReader(Mp3HdBitReader bits, int channels, int stereoModeWidth, long end)
{
    private readonly int[] _first = new int[Mp3HdResidual.Lines];
    private readonly int[] _second = new int[Mp3HdResidual.Lines];

    // The frame at position; lines are those of its MP3 frame (null where they are not there). False where a block cannot be read or the data end inside a
    // granule. compared and held count the compared granules that are not silence in both parts, and those of them whose check holds.
    public bool TryRead(long position, Mp3HdFrameLines? lines, out Mp3HdFrame frame, ref long compared, ref long held)
    {
        frame = default;
        long at = position;
        Mp3HdGranule first = default;
        Mp3HdGranule second = default;
        int granules = 0;
        for (int gr = 0; gr < 2 && (gr == 0 || at < end); gr++)
        {
            if (!TryReadGranule(position, at, gr, lines, out Mp3HdGranule granule, out bool isSilent))
            {
                return false;
            }

            if (granule.Check is Mp3HdCheck.Holds or Mp3HdCheck.Fails && !isSilent)
            {
                compared++;
                held += granule.Check == Mp3HdCheck.Holds ? 1 : 0;
            }

            if (gr == 0)
            {
                first = granule;
            }
            else
            {
                second = granule;
            }

            granules++;
            at = position + granule.End;
        }

        frame = new Mp3HdFrame(position, (int)(at - position), first, second, granules);
        return true;
    }

    // The residual of one granule of a frame read before, after the lossless stereo step, for the decoder. False where it cannot be read.
    public bool TryReadResidual(long position, in Mp3HdFrame frame, int granule, Span<int> left, Span<int> right)
    {
        bits.Start(position + frame.Granule(granule).Offset);
        uint mode = 0;
        if (channels == 2 && stereoModeWidth > 0)
        {
            if (!bits.TryRead(stereoModeWidth, out mode))
            {
                return false;
            }

            mode = ~mode & ((1u << stereoModeWidth) - 1);
        }

        if (!Mp3HdResidual.TryRead(bits, _first) || (channels == 2 && !Mp3HdResidual.TryRead(bits, _second)))
        {
            return false;
        }

        for (int i = 0; i < Mp3HdResidual.Lines; i++)
        {
            if (channels == 1)
            {
                left[i] = _first[i];
                continue;
            }

            (left[i], right[i]) = Stereo(mode, _first[i], _second[i]);
        }

        return true;
    }

    // The stereo modes of the residual, a and b the first and second block.
    private static (int Left, int Right) Stereo(uint mode, int a, int b) => unchecked(mode switch
    {
        1 => (a - (b / 2) + b, a - (b / 2)),
        2 => (a, a - b),
        3 => (a + b, a),
        _ => (a, b),
    });

    private bool TryReadGranule(long frameStart, long start, int gr, Mp3HdFrameLines? lines, out Mp3HdGranule granule, out bool isSilent)
    {
        granule = default;
        isSilent = false;
        bits.Start(start);
        uint mode = 0;
        if (channels == 2 && stereoModeWidth > 0)
        {
            if (!bits.TryRead(stereoModeWidth, out mode))
            {
                return false;
            }

            mode = ~mode & ((1u << stereoModeWidth) - 1);
        }

        if (!Mp3HdResidual.TryRead(bits, _first) || (channels == 2 && !Mp3HdResidual.TryRead(bits, _second)))
        {
            return false;
        }

        (long field, int unread) = bits.Locate();
        uint stored = 0;
        int length = 0;
        long last = field;
        int startBit;
        if (unread > 0)
        {
            // In a byte with a stuffed bit after its third bit, more than four unread bits lie around that bit.
            startBit = (int)((field - frameStart) * 8) + 8 - unread - (unread > 4 && bits.WidthOf(field) == 7 ? 1 : 0);
            if (!bits.TryRead(unread, out stored))
            {
                return false;
            }

            length = unread;
        }
        else
        {
            startBit = (int)((field - frameStart) * 8);
            last = field - 1;
        }

        if (unread < 4)
        {
            last++;
            int width = bits.WidthOf(last);
            if (width == 0 || !bits.TryRead(width, out uint more))
            {
                return false;
            }

            stored = (stored << width) | more;
            length += width;
        }

        int shift = bits.WidthOf(last) == 7 ? 1 : 0;
        uint value = ~stored & ((1u << length) - 1);
        uint residual = Sum(mode, out bool isResidualZero);
        granule = new Mp3HdGranule((int)(start - frameStart), startBit, (int)(last + 1 - frameStart), (ushort)value, (byte)length, (byte)mode, Mp3HdCheck.NotCompared,
            (byte)shift, residual, isResidualZero);
        if (value == (1u << (length + shift)) - 1)
        {
            granule = granule with { Check = Mp3HdCheck.Unchecked };
        }
        else if (lines is not null)
        {
            isSilent = isResidualZero && !lines.HasLines[gr];
            granule = granule with { Check = granule.Holds(lines.Sums[gr]) ? Mp3HdCheck.Holds : Mp3HdCheck.Fails };
        }

        return true;
    }

    // The sum over all channels and lines of the residual after its stereo step, wrapping at 32 bits.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private uint Sum(uint mode, out bool isZero)
    {
        uint sum = 0;
        int any = 0;
        for (int i = 0; i < Mp3HdResidual.Lines; i++)
        {
            int a = _first[i];
            if (channels == 1)
            {
                sum = unchecked(sum + (uint)a);
                any |= a;
                continue;
            }

            int b = _second[i];
            (int l, int r) = Stereo(mode, a, b);
            sum = unchecked(sum + (uint)(l + r));
            any |= a | b;
        }

        isZero = any == 0;
        return sum;
    }
}
