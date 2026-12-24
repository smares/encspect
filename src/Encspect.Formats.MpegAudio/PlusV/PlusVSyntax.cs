namespace Encspect.Formats.MpegAudio.PlusV;

// The blocks of PlusV Specification revision 1.1 (2001-12-17): the Fat Data Block (4.1.1), the Lean Data Block (4.1.2) and the bit-code
// tables (4.3). The values the specification does not allow are faults (docs/design/mp3v.md, "Detection"); where the specification's text
// and its own programs differ, the programs are followed (table 2, row 001, checked with crafted blocks).
internal enum PlusVFault : byte
{
    None,
    Version,
    Step,
    Channels,
    PrivateBit,
    Level,
    Counter,
    FatPlace,
    Length,
    TooShort,
    PastSegment,
    Padding,
    Sync,
    Missing,
}

internal enum PlusVFieldKind : byte
{
    Sync,
    Version,
    Counter,
    Length,
    Bands,
    Step,
    Channels,
    Private,
    Transition,
    TransitionQuarter,
    Sines,
    Frequency,
    SineLevels,
    NoiseLevels,
    Padding,
    BadLevel,
}

// One field of a block, its bits counted from the first bit of the segment. Channel and Sine index the fields that repeat.
internal readonly record struct PlusVField(PlusVFieldKind Kind, int Start, int End, int Channel = 0, int Sine = 0);

// What a block leaves in force: the values after adding a lean block's differences (5.3).
internal struct PlusVState
{
    public const int SnapshotBytes = 31;

    public byte Step;
    public byte Bands;
    public byte Channels;
    public byte IsShort;
    public byte Counter;

    // Sine 0 to 3; the levels per channel, sine 0 to 3 and noise band 0 to 6.
    public Frequencies Frequency;
    public SineLevels Sine;
    public NoiseLevels Noise;

    // The modulus of the levels: 48, 96 or 192 (4.1.1).
    public readonly int Modulus => 48 << Step;

    // The step of the levels in dB (4.1.1): 4, 2 or 1.
    public readonly int StepDecibels => 4 >> Step;

    // The blocks of one MP3 frame: two of 576 output samples, or three of 384 (7.2).
    public readonly int Blocks => IsShort != 0 ? 3 : 2;

    public readonly int BlockSamples => IsShort != 0 ? 384 : 576;

    public readonly void Write(Span<byte> to)
    {
        to[0] = Step;
        to[1] = Bands;
        to[2] = Channels;
        to[3] = IsShort;
        to[4] = Counter;
        int at = 5;
        for (int s = 0; s < 4; s++)
        {
            to[at++] = Frequency[s];
        }

        for (int i = 0; i < 8; i++)
        {
            to[at++] = Sine[i];
        }

        for (int i = 0; i < 14; i++)
        {
            to[at++] = Noise[i];
        }
    }

    public static PlusVState Read(ReadOnlySpan<byte> from)
    {
        var state = new PlusVState { Step = from[0], Bands = from[1], Channels = from[2], IsShort = from[3], Counter = from[4] };
        int at = 5;
        for (int s = 0; s < 4; s++)
        {
            state.Frequency[s] = from[at++];
        }

        for (int i = 0; i < 8; i++)
        {
            state.Sine[i] = from[at++];
        }

        for (int i = 0; i < 14; i++)
        {
            state.Noise[i] = from[at++];
        }

        return state;
    }

    [System.Runtime.CompilerServices.InlineArray(4)]
    public struct Frequencies
    {
        private byte _first;
    }

    // Four sines of each of two channels: channel * 4 + sine.
    [System.Runtime.CompilerServices.InlineArray(8)]
    public struct SineLevels
    {
        private byte _first;
    }

    // Seven noise bands of each of two channels: channel * 7 + band.
    [System.Runtime.CompilerServices.InlineArray(14)]
    public struct NoiseLevels
    {
        private byte _first;
    }
}

// The header of one block that was read.
internal struct PlusVBlock
{
    public bool IsFat;
    public int Start;
    public int Length;
    public int Counter;
    public bool IsTransition;
    public int TransitionQuarter;

    // Bit s is set where sine s is active.
    public int Sines;
}

internal static class PlusVSyntax
{
    // The sync word of a Fat Data Block (4.1.1).
    public static ReadOnlySpan<byte> Sync => [0xD6, 0x53, 0xD6, 0xFD];

    public const int MaximumBlockBytes = 63;

    // The bytes of the segment that can hold one frame's blocks: three of 63.
    public const int MaximumFrameBytes = 3 * MaximumBlockBytes;

    private ref struct Bits(ReadOnlySpan<byte> data, int position, int end)
    {
        private readonly ReadOnlySpan<byte> _data = data;

        public int Position = position;

        public bool IsOver { get; private set; }

        public int Read(int count)
        {
            if (Position + count > end)
            {
                IsOver = true;
                Position = end;
                return 0;
            }

            int value = 0;
            for (int i = 0; i < count; i++, Position++)
            {
                value = (value << 1) | ((_data[Position >> 3] >> (7 - (Position & 7))) & 1);
            }

            return value;
        }

        // A code of table 1 (table 0), 2 or 3 (4.3): up to four zeros ended by a 1 pick a row, and the row's bits give a two's
        // complement value, small non-negative values first, then the negative ones.
        public int Difference(int table)
        {
            int zeros = 0;
            while (zeros < 4 && Read(1) == 0 && !IsOver)
            {
                zeros++;
            }

            (int bits, int low) = (table, zeros) switch
            {
                (0, 0) => (1, 0),
                (0, 1) => (1, 1),
                (0, 2) => (2, 2),
                (0, 3) => (3, 4),
                (0, _) => (5, 8),
                (1, 0) => (2, 0),
                (1, 1) => (2, 2),
                (1, 2) => (3, 4),
                (1, 3) => (4, 8),
                (1, _) => (6, 16),
                (_, 0) => (3, 0),
                (_, 1) => (3, 4),
                (_, 2) => (4, 8),
                (_, 3) => (5, 16),
                _ => (7, 32),
            };
            int code = Read(bits);
            return code < 1 << (bits - 1) ? low + code : code - (1 << bits) - low;
        }
    }

    // Whether the segment's bytes hold no block: fewer than three, or only the filler the programs leave (0x55) or zeros.
    public static bool IsAbsent(ReadOnlySpan<byte> data, int length)
    {
        if (length < 3)
        {
            return true;
        }

        return !data.ContainsAnyExcept((byte)0x55) || !data.ContainsAnyExcept((byte)0);
    }

    public static bool StartsWithSync(ReadOnlySpan<byte> data) => data.StartsWith(Sync);

    // Reads the block at offset. data holds the segment's first bytes and length is the whole segment's: a block that ends past it is a fault.
    // state holds the values in force and is changed only where the block reads whole. trace gets the fields where it is not null.
    public static PlusVFault Read(ReadOnlySpan<byte> data, int length, int offset, ref PlusVState state, bool isFat, out PlusVBlock block, List<PlusVField>? trace = null)
    {
        block = new PlusVBlock { IsFat = isFat, Start = offset };
        int lengthBit = isFat ? (offset * 8) + 34 : (offset * 8) + 2;
        if (offset + (isFat ? 7 : 2) > data.Length)
        {
            return PlusVFault.PastSegment;
        }

        var header = new Bits(data, isFat ? (offset * 8) + 32 : offset * 8, data.Length * 8);
        if (isFat)
        {
            if (!data[offset..].StartsWith(Sync))
            {
                return PlusVFault.Sync;
            }

            trace?.Add(new(PlusVFieldKind.Sync, offset * 8, (offset * 8) + 32));
            int version = header.Read(2);
            trace?.Add(new(PlusVFieldKind.Version, header.Position - 2, header.Position));
            if (version != 0)
            {
                // The stated length is shown with the version that was not read further.
                header.Read(6);
                trace?.Add(new(PlusVFieldKind.Length, lengthBit, header.Position));
                return PlusVFault.Version;
            }
        }
        else
        {
            block.Counter = header.Read(2);
            trace?.Add(new(PlusVFieldKind.Counter, header.Position - 2, header.Position));
        }

        block.Length = header.Read(6);
        trace?.Add(new(PlusVFieldKind.Length, lengthBit, header.Position));
        if (block.Length < 3)
        {
            return PlusVFault.Length;
        }

        if (offset + block.Length > length || offset + block.Length > data.Length)
        {
            return PlusVFault.PastSegment;
        }

        var bits = new Bits(data, header.Position, (offset + block.Length) * 8);
        PlusVState next = state;
        if (isFat)
        {
            int start = bits.Position;
            next.Bands = (byte)bits.Read(3);
            trace?.Add(new(PlusVFieldKind.Bands, start, bits.Position));
            start = bits.Position;
            int step = bits.Read(2);
            trace?.Add(new(PlusVFieldKind.Step, start, bits.Position));
            if (step == 3)
            {
                return PlusVFault.Step;
            }

            next.Step = (byte)step;
            start = bits.Position;
            next.Channels = (byte)bits.Read(3);
            trace?.Add(new(PlusVFieldKind.Channels, start, bits.Position));
            if (next.Channels is < 1 or > 2)
            {
                return PlusVFault.Channels;
            }

            start = bits.Position;
            int reserved = bits.Read(1);
            next.IsShort = (byte)bits.Read(1);
            trace?.Add(new(PlusVFieldKind.Private, start, bits.Position));
            if (reserved != 0)
            {
                return PlusVFault.PrivateBit;
            }
        }
        else if (block.Counter == 3 || block.Counter != next.Counter)
        {
            return PlusVFault.Counter;
        }

        int at = bits.Position;
        block.IsTransition = bits.Read(1) == 1;
        trace?.Add(new(PlusVFieldKind.Transition, at, bits.Position));
        if (block.IsTransition)
        {
            at = bits.Position;
            block.TransitionQuarter = bits.Read(2);
            trace?.Add(new(PlusVFieldKind.TransitionQuarter, at, bits.Position));
        }

        at = bits.Position;
        block.Sines = bits.Read(4);
        trace?.Add(new(PlusVFieldKind.Sines, at, bits.Position));
        for (int s = 3; s >= 0; s--)
        {
            bool isActive = ((block.Sines >> s) & 1) != 0;
            if (isFat)
            {
                next.Frequency[s] = 0;
            }

            if (!isActive)
            {
                continue;
            }

            at = bits.Position;
            next.Frequency[s] = (byte)(isFat ? bits.Read(7) : (next.Frequency[s] + bits.Difference(2)) & 127);
            trace?.Add(new(PlusVFieldKind.Frequency, at, bits.Position, Sine: s));
        }

        for (int c = 0; c < next.Channels; c++)
        {
            at = bits.Position;
            for (int s = 3; s >= 0; s--)
            {
                int i = (c * 4) + s;
                if (((block.Sines >> s) & 1) == 0)
                {
                    // A sine that is off has the level 0, so that the next difference counts from 0 (5.3.2).
                    next.Sine[i] = 0;
                }
                else if (isFat)
                {
                    int value = bits.Read(6 + next.Step);
                    if (value >= next.Modulus)
                    {
                        trace?.Add(new(PlusVFieldKind.BadLevel, bits.Position - 6 - next.Step, bits.Position, c));
                        return PlusVFault.Level;
                    }

                    next.Sine[i] = (byte)value;
                }
                else
                {
                    next.Sine[i] = (byte)(((next.Sine[i] + bits.Difference(next.Step)) % next.Modulus + next.Modulus) % next.Modulus);
                }
            }

            if (bits.Position > at)
            {
                trace?.Add(new(PlusVFieldKind.SineLevels, at, bits.Position, c));
            }

            at = bits.Position;
            for (int band = 0; band < 7; band++)
            {
                int i = (c * 7) + band;
                if (band >= next.Bands)
                {
                    next.Noise[i] = 0;
                }
                else if (isFat)
                {
                    int value = bits.Read(6 + next.Step);
                    if (value >= next.Modulus)
                    {
                        trace?.Add(new(PlusVFieldKind.BadLevel, bits.Position - 6 - next.Step, bits.Position, c));
                        return PlusVFault.Level;
                    }

                    next.Noise[i] = (byte)value;
                }
                else
                {
                    next.Noise[i] = (byte)(((next.Noise[i] + bits.Difference(next.Step)) % next.Modulus + next.Modulus) % next.Modulus);
                }
            }

            if (bits.Position > at)
            {
                trace?.Add(new(PlusVFieldKind.NoiseLevels, at, bits.Position, c));
            }
        }

        if (bits.IsOver)
        {
            return PlusVFault.TooShort;
        }

        int end = (offset + block.Length) * 8;
        for (at = bits.Position; at < end; at++)
        {
            if (((data[at >> 3] >> (7 - (at & 7))) & 1) != 0)
            {
                trace?.Add(new(PlusVFieldKind.Padding, bits.Position, end));
                return PlusVFault.Padding;
            }
        }

        if (end > bits.Position)
        {
            trace?.Add(new(PlusVFieldKind.Padding, bits.Position, end));
        }

        next.Counter = (byte)(isFat ? 1 : (block.Counter + 1) % 3);
        state = next;
        return PlusVFault.None;
    }

    // The header of a lean block whose values cannot be read, the block before being unknown: the counter, the length, the transition and
    // the active sines. False where it cannot be a lean block's (counter 3, a length below 3 or past the segment).
    public static bool ReadLeanHeader(ReadOnlySpan<byte> data, int length, int offset, out PlusVBlock block, List<PlusVField>? trace = null)
    {
        block = new PlusVBlock { Start = offset };
        if (offset + 2 > data.Length)
        {
            return false;
        }

        var bits = new Bits(data, offset * 8, data.Length * 8);
        block.Counter = bits.Read(2);
        block.Length = bits.Read(6);
        if (block.Counter == 3 || block.Length < 3 || offset + block.Length > length || offset + block.Length > data.Length)
        {
            return false;
        }

        trace?.Add(new(PlusVFieldKind.Counter, offset * 8, (offset * 8) + 2));
        trace?.Add(new(PlusVFieldKind.Length, (offset * 8) + 2, (offset * 8) + 8));
        int at = bits.Position;
        block.IsTransition = bits.Read(1) == 1;
        trace?.Add(new(PlusVFieldKind.Transition, at, bits.Position));
        if (block.IsTransition)
        {
            at = bits.Position;
            block.TransitionQuarter = bits.Read(2);
            trace?.Add(new(PlusVFieldKind.TransitionQuarter, at, bits.Position));
        }

        at = bits.Position;
        block.Sines = bits.Read(4);
        trace?.Add(new(PlusVFieldKind.Sines, at, bits.Position));
        return true;
    }
}
