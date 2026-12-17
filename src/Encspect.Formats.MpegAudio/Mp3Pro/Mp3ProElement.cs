using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Pro;

// The header of an element (the layout of "The element" in docs/design/mp3pro.md).
internal sealed record SbrHeader(
    int Field1, int AmplitudeResolution, int StartFrequency, int StopFrequency, int CrossoverBand, int Reserved, bool HasPatchField,
    bool HasExtra1, bool HasExtra2, int PseudoStereoWidth, int FrequencyScale, int AlterScale, int NoiseBandsPerOctave,
    int LimiterBands, int LimiterGains, int InterpolationFrequency, int SmoothingMode, int ExtraBit, int Bits)
{
    // The fields that rebuild the tables when they change.
    public bool SameTables(SbrHeader other) =>
        StartFrequency == other.StartFrequency && StopFrequency == other.StopFrequency && CrossoverBand == other.CrossoverBand
        && FrequencyScale == other.FrequencyScale && AlterScale == other.AlterScale && NoiseBandsPerOctave == other.NoiseBandsPerOctave;

    public bool SameAs(SbrHeader other) => this with { Bits = 0 } == other with { Bits = 0 };

    // The settings a header without the extra fields takes.
    public const int DefaultFrequencyScale = 2;
    public const int DefaultAlterScale = 1;
    public const int DefaultNoiseBands = 2;
    public const int DefaultLimiterBands = 2;
    public const int DefaultLimiterGains = 2;
    public const int DefaultInterpolation = 1;
    public const int DefaultSmoothing = 1;
}

internal enum SbrFrameClass { FixFix, FixVar, VarFix, VarVar }

// The time grid of one channel; borders are in the 9 time slots of the frame, each two QMF slots.
internal sealed class SbrGrid
{
    public SbrFrameClass Class { get; init; }

    public int Envelopes { get; init; }

    public int[] Borders { get; init; } = [];

    public int[] Resolutions { get; init; } = [];

    public int Pointer { get; init; }

    public int NoiseEnvelopes => Envelopes == 1 ? 1 : 2;
}

// Per sub-item (a band from FirstBand on): the width (4 or 5), the scale index and one signed magnitude per slot of the range (docs/design/mp3pro.md, "The element").
internal sealed record SbrBlockComponent(int FirstBand, int Bands, int RangeCode, bool Fades)
{
    public int[] Widths { get; init; } = [];

    public int[] Scales { get; init; } = [];

    public int[][] Values { get; init; } = [];
}

// What an element holds after its header, per channel.
internal sealed class SbrChannel
{
    public required SbrGrid Grid { get; init; }

    public required int[] EnvelopeDirections { get; init; }

    public required int[] NoiseDirections { get; init; }

    public int InverseFiltering { get; set; }

    public int FrameField { get; set; }

    // The raw values: per envelope the coded first value or differences, signed (the balance channel's not yet doubled).
    public int[][] Envelopes { get; set; } = [];

    public int[][] Noise { get; set; } = [];

    public List<SbrBlockComponent> Block { get; } = [];

    public int ExtendedBytes { get; set; } = -1;
}

internal sealed class SbrData
{
    public bool Continuity { get; set; }

    public bool PseudoStereo { get; set; }

    public bool Coupled { get; set; }

    public SbrChannel[] Channels { get; set; } = [];

    // The 3-bit field per channel, or -1 where the header does not switch it on.
    public int[] PatchFields { get; } = [-1, -1];

    public int BitsRead { get; set; }
}

// Where each field of the channel data lies, in segment bits, for the nodes that rebuild an element.
internal sealed class SbrTrace
{
    public List<SbrMark> Marks { get; } = [];

    public void Add(string name, int channel, int start, int end) => Marks.Add(new SbrMark(name, channel, start, end));
}

internal readonly record struct SbrMark(string Name, int Channel, int Start, int End);

internal enum SbrFault
{
    None,
    Overrun,
    Grid,
    TooManyValues,
    BlockRange,
    ExtendedData,
    Length,
    Header,
    Huffman,
}

// Where an element is and what it says in its first bits.
internal readonly record struct SbrFraming(bool HasElement, bool HasHeader, bool IsMono, int Length, int BodyBit, int SegmentBytes, SbrNoElement Reason)
{
    // The segment's end in bits.
    public int SegmentBits => SegmentBytes * 8;
}

internal enum SbrNoElement
{
    None,
    NoRange,
    Prefix,
    MonoFlag,
    NoCrcBit,
    TooShort,
    RunsPast,
}

// Bits of a segment, counted from the segment's first bit. A read past the end returns zeros and sets Overrun.
internal ref struct SbrBits(ReadOnlySpan<byte> data, int position)
{
    private readonly ReadOnlySpan<byte> _data = data;

    public int Position = position;

    public bool Overrun;

    public readonly int Length => _data.Length * 8;

    public int Read(int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++)
        {
            int bit = Position >> 3;
            if (bit >= _data.Length)
            {
                Overrun = true;
                value <<= 1;
            }
            else
            {
                value = (value << 1) | ((_data[bit] >> (7 - (Position & 7))) & 1);
            }

            Position++;
        }

        return value;
    }
}

internal static class Mp3ProElement
{
    // The CRC-8 of the element: x^8 + x^6 + x^2 + 1, register set to all ones, most significant bit first, not inverted; 7 bits are stored.
    public static int Crc(ReadOnlySpan<byte> data, int firstBit, int bitCount)
    {
        int register = 0xFF;
        for (int i = 0; i < bitCount; i++)
        {
            int position = firstBit + i;
            int bit = (data[position >> 3] >> (7 - (position & 7))) & 1;
            int feedback = ((register >> 7) & 1) ^ bit;
            register = (register << 1) & 0xFF;
            if (feedback != 0)
            {
                register ^= 0x45;
            }
        }

        return register & 0x7F;
    }

    // The bits the CRC covers after element bit 12, by the prefix: 60, 92, 108 or 140, fewer where the element ends first.
    public static int CoveredBits(bool isMono, bool hasHeader, int bitsAfterCrc) =>
        Math.Min(bitsAfterCrc, isMono ? (hasHeader ? 92 : 60) : (hasHeader ? 140 : 108));

    // Frames the segment from its first bytes: head holds up to 4 of them (fewer where the range is shorter), range is the segment range's length in bytes.
    public static SbrFraming Frame(ReadOnlySpan<byte> head, int range, bool coreIsMono)
    {
        static SbrFraming None(SbrNoElement reason) => new(false, false, false, 0, 0, 0, reason);

        if (range < 2 || head.Length < 2)
        {
            return None(SbrNoElement.NoRange);
        }

        int prefix = head[0] >> 4;
        if ((prefix >> 2) != 3)
        {
            return None(SbrNoElement.Prefix);
        }

        bool hasHeader = (prefix & 2) != 0;
        bool isMono = (prefix & 1) != 0;
        if (isMono != coreIsMono)
        {
            return None(SbrNoElement.MonoFlag);
        }

        int length = ((head[0] & 0x0F) << 4) | (head[1] >> 4);
        int bodyBit = 12;
        int segment = 2 + length;
        if (length == 255)
        {
            if (head.Length < 3)
            {
                return None(SbrNoElement.RunsPast);
            }

            length = 255 + (((head[1] & 0x0F) << 4) | (head[2] >> 4));
            bodyBit = 20;
            segment = 3 + length;
        }

        if (segment > range)
        {
            return None(SbrNoElement.RunsPast);
        }

        int crcBit = bodyBit >> 3;
        if (head.Length <= crcBit || ((head[crcBit] >> (7 - (bodyBit & 7))) & 1) == 0)
        {
            return None(SbrNoElement.NoCrcBit);
        }

        if (length < 2)
        {
            return new SbrFraming(true, hasHeader, isMono, length, bodyBit, segment, SbrNoElement.TooShort);
        }

        return new SbrFraming(true, hasHeader, isMono, length, bodyBit, segment, SbrNoElement.None);
    }

    // The stored and the computed CRC of a framed element whose bytes are all in segment.
    public static (int Stored, int Computed) Crc(ReadOnlySpan<byte> segment, SbrFraming framing)
    {
        int crcStart = framing.BodyBit + 1;
        int stored = 0;
        for (int i = 0; i < 7; i++)
        {
            int position = crcStart + i;
            stored = (stored << 1) | ((segment[position >> 3] >> (7 - (position & 7))) & 1);
        }

        int first = framing.BodyBit + 8;
        int count = CoveredBits(framing.IsMono, framing.HasHeader, Math.Max(0, framing.SegmentBits - first));
        return (stored, Crc(segment, first, count));
    }

    public static SbrHeader ReadHeader(ref SbrBits bits, bool isMono)
    {
        int start = bits.Position;
        int field1 = bits.Read(2);
        int amplitude = bits.Read(1);
        int startFrequency = bits.Read(4);
        int stopFrequency = bits.Read(4);
        int crossover = bits.Read(3);
        int reserved = bits.Read(2);
        bool hasPatchField = bits.Read(1) == 1;
        bool extra1 = bits.Read(1) == 1;
        bool extra2 = bits.Read(1) == 1;
        int width = isMono ? bits.Read(2) : 0;
        int frequencyScale = SbrHeader.DefaultFrequencyScale;
        int alterScale = SbrHeader.DefaultAlterScale;
        int noiseBands = SbrHeader.DefaultNoiseBands;
        if (extra1)
        {
            frequencyScale = bits.Read(2);
            alterScale = bits.Read(1);
            noiseBands = bits.Read(2);
        }

        int limiterBands = SbrHeader.DefaultLimiterBands;
        int limiterGains = SbrHeader.DefaultLimiterGains;
        int interpolation = SbrHeader.DefaultInterpolation;
        int smoothing = SbrHeader.DefaultSmoothing;
        int extraBit = 0;
        if (extra2)
        {
            limiterBands = bits.Read(2);
            limiterGains = bits.Read(2);
            interpolation = bits.Read(1);
            smoothing = bits.Read(1);
            extraBit = bits.Read(1);
        }

        return new SbrHeader(field1, amplitude, startFrequency, stopFrequency, crossover, reserved, hasPatchField, extra1, extra2, width, frequencyScale, alterScale, noiseBands,
            limiterBands, limiterGains, interpolation, smoothing, extraBit, bits.Position - start);
    }

    private static int BitLength(int n) => 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)n);

    private static int RoundHalfUp(int numerator, int denominator) => ((2 * numerator) + denominator) / (2 * denominator);

    // The grid of one channel, or null with the fault set.
    public static SbrGrid? ReadGrid(ref SbrBits bits)
    {
        var frameClass = (SbrFrameClass)bits.Read(2);
        int count;
        int[] borders;
        int[] resolutions;
        int pointer = 0;
        switch (frameClass)
        {
            case SbrFrameClass.FixFix:
                {
                    int code = bits.Read(2);
                    if (code == 3)
                    {
                        return null;
                    }

                    count = 1 << code;
                    int resolution = bits.Read(1);
                    borders = new int[count + 1];
                    for (int i = 0; i <= count; i++)
                    {
                        borders[i] = RoundHalfUp(i * 9, count);
                    }

                    resolutions = new int[count];
                    Array.Fill(resolutions, resolution);
                    break;
                }

            case SbrFrameClass.FixVar:
            case SbrFrameClass.VarFix:
                {
                    int absolute = bits.Read(3);
                    int relative = bits.Read(2);
                    var steps = new int[relative];
                    for (int i = 0; i < relative; i++)
                    {
                        steps[i] = (2 * bits.Read(2)) + 2;
                    }

                    count = relative + 1;
                    pointer = bits.Read(BitLength(count));
                    resolutions = new int[count];
                    for (int i = 0; i < count; i++)
                    {
                        resolutions[i] = bits.Read(1);
                    }

                    borders = new int[count + 1];
                    if (frameClass == SbrFrameClass.FixVar)
                    {
                        Array.Reverse(resolutions);
                        borders[count] = 9 + absolute;
                        for (int i = 0; i < relative; i++)
                        {
                            borders[count - 1 - i] = borders[count - i] - steps[i];
                        }
                    }
                    else
                    {
                        borders[0] = absolute;
                        for (int i = 0; i < relative; i++)
                        {
                            borders[i + 1] = borders[i] + steps[i];
                        }

                        borders[count] = 9;
                    }

                    break;
                }

            default:
                {
                    int leading = bits.Read(3);
                    int trailing = bits.Read(3);
                    int forward = bits.Read(2);
                    int backward = bits.Read(2);
                    var forwardSteps = new int[forward];
                    var backwardSteps = new int[backward];
                    for (int i = 0; i < forward; i++)
                    {
                        forwardSteps[i] = (2 * bits.Read(2)) + 2;
                    }

                    for (int i = 0; i < backward; i++)
                    {
                        backwardSteps[i] = (2 * bits.Read(2)) + 2;
                    }

                    count = forward + backward + 1;
                    pointer = bits.Read(BitLength(count));
                    resolutions = new int[count];
                    for (int i = 0; i < count; i++)
                    {
                        resolutions[i] = bits.Read(1);
                    }

                    borders = new int[count + 1];
                    borders[0] = leading;
                    borders[count] = 9 + trailing;
                    for (int i = 0; i < forward; i++)
                    {
                        borders[i + 1] = borders[i] + forwardSteps[i];
                    }

                    for (int i = 0; i < backward; i++)
                    {
                        borders[count - 1 - i] = borders[count - i] - backwardSteps[i];
                    }

                    break;
                }
        }

        if (bits.Overrun || count > 4 || pointer > count || borders[0] > 3 || borders[count] > 12)
        {
            return null;
        }

        for (int i = 0; i < count; i++)
        {
            if (borders[i + 1] <= borders[i])
            {
                return null;
            }
        }

        return new SbrGrid { Class = frameClass, Envelopes = count, Borders = borders, Resolutions = resolutions, Pointer = pointer };
    }

    // The envelopes of one channel; false where a codeword does not decode.
    private static bool ReadEnvelopes(ref SbrBits bits, SbrChannel channel, Mp3ProBands tables, int amplitude, bool isBalance, ref int values)
    {
        SbrGrid grid = channel.Grid;
        var result = new int[grid.Envelopes][];
        SbrHuffman time = SbrHuffman.Envelope(amplitude, isBalance, true);
        SbrHuffman frequency = SbrHuffman.Envelope(amplitude, isBalance, false);
        int fixedWidth = amplitude == 1 ? (isBalance ? 5 : 6) : (isBalance ? 6 : 7);
        for (int e = 0; e < grid.Envelopes; e++)
        {
            int bands = grid.Resolutions[e] == 1 ? tables.HighBands : tables.LowBands;
            var row = new int[bands];
            values += bands;
            if (channel.EnvelopeDirections[e] == 0)
            {
                row[0] = bits.Read(fixedWidth);
                for (int k = 1; k < bands; k++)
                {
                    if (!frequency.TryRead(ref bits, out row[k]))
                    {
                        return false;
                    }
                }
            }
            else
            {
                for (int k = 0; k < bands; k++)
                {
                    if (!time.TryRead(ref bits, out row[k]))
                    {
                        return false;
                    }
                }
            }

            result[e] = row;
        }

        channel.Envelopes = result;
        return !bits.Overrun;
    }

    private static bool TracedEnvelopes(ref SbrBits bits, SbrChannel channel, int index, Mp3ProBands tables, int amplitude, bool isBalance, ref int values, SbrTrace? trace)
    {
        int at = bits.Position;
        bool read = ReadEnvelopes(ref bits, channel, tables, amplitude, isBalance, ref values);
        trace?.Add("Envelope Data", index, at, bits.Position);
        return read;
    }

    private static bool TracedNoise(ref SbrBits bits, SbrChannel channel, int index, Mp3ProBands tables, bool isBalance, SbrTrace? trace)
    {
        int at = bits.Position;
        bool read = ReadNoise(ref bits, channel, tables, isBalance);
        trace?.Add("Noise Floor Data", index, at, bits.Position);
        return read;
    }

    private static bool ReadNoise(ref SbrBits bits, SbrChannel channel, Mp3ProBands tables, bool isBalance)
    {
        SbrGrid grid = channel.Grid;
        var result = new int[grid.NoiseEnvelopes][];
        SbrHuffman time = isBalance ? SbrHuffman.NoiseBalanceTime : SbrHuffman.NoiseTime;
        SbrHuffman frequency = isBalance ? SbrHuffman.Envelope(1, true, false) : SbrHuffman.Envelope(1, false, false);
        int bands = tables.NoiseBands;
        for (int q = 0; q < grid.NoiseEnvelopes; q++)
        {
            var row = new int[bands];
            if (channel.NoiseDirections[q] == 0)
            {
                row[0] = bits.Read(5);
                for (int k = 1; k < bands; k++)
                {
                    if (!frequency.TryRead(ref bits, out row[k]))
                    {
                        return false;
                    }
                }
            }
            else
            {
                for (int k = 0; k < bands; k++)
                {
                    if (!time.TryRead(ref bits, out row[k]))
                    {
                        return false;
                    }
                }
            }

            result[q] = row;
        }

        channel.Noise = result;
        return !bits.Overrun;
    }

    private static bool ReadBlock(ref SbrBits bits, SbrChannel channel)
    {
        if (bits.Read(1) == 0)
        {
            return !bits.Overrun;
        }

        int components = bits.Read(2) + 1;
        for (int c = 0; c < components; c++)
        {
            int first = bits.Read(6);
            int sub = bits.Read(2) + 1;
            int range = bits.Read(2);
            if (range == 0)
            {
                return false;
            }

            int slots = range == 3 ? 18 : 9;
            bool fades = bits.Read(1) == 1;
            var widths = new int[sub];
            var scales = new int[sub];
            var values = new int[sub][];
            for (int s = 0; s < sub; s++)
            {
                int width = 4 + bits.Read(1);
                widths[s] = width;
                scales[s] = bits.Read(5);
                var row = new int[slots];
                for (int j = 0; j < slots; j++)
                {
                    int magnitude = bits.Read(width - 1);
                    if (magnitude != 0 && bits.Read(1) == 1)
                    {
                        magnitude = -magnitude;
                    }

                    row[j] = magnitude;
                }

                values[s] = row;
                if (bits.Overrun)
                {
                    return false;
                }
            }

            channel.Block.Add(new SbrBlockComponent(first, sub, range, fades) { Widths = widths, Scales = scales, Values = values });
        }

        return !bits.Overrun;
    }

    private static bool ReadExtended(ref SbrBits bits, SbrChannel channel)
    {
        if (bits.Read(1) == 0)
        {
            channel.ExtendedBytes = 0;
            return !bits.Overrun;
        }

        int count = bits.Read(4);
        if (count == 15)
        {
            count += bits.Read(8);
        }

        channel.ExtendedBytes = count;
        for (int i = 0; i < count; i++)
        {
            bits.Read(8);
            if (bits.Overrun)
            {
                return false;
            }
        }

        return !bits.Overrun;
    }

    // The channel data of a mono or stereo element under the tables, from segment bit position on; the element ends at the segment's end. Null with the fault set where the data cannot be read.
    public static SbrData? ReadChannelData(ReadOnlySpan<byte> segment, int position, bool isMono, Mp3ProBands tables, SbrHeader header, out SbrFault fault, SbrTrace? trace = null)
    {
        fault = SbrFault.None;
        var bits = new SbrBits(segment, position);
        var data = new SbrData { Continuity = bits.Read(1) == 1 };
        trace?.Add("Continuity Bit", 0, position, bits.Position);
        int channels = isMono ? 1 : 2;
        int amplitude = header.AmplitudeResolution;
        var directionsE = new int[channels][];
        var directionsN = new int[channels][];
        var grids = new SbrGrid[channels];
        if (isMono)
        {
            data.PseudoStereo = bits.Read(1) == 1;
            trace?.Add("HasPseudoStereo", 0, bits.Position - 1, bits.Position);
            int gridStart = bits.Position;
            grids[0] = ReadGrid(ref bits)!;
            trace?.Add("SBR Grid", 0, gridStart, bits.Position);
            if (grids[0] is null)
            {
                fault = bits.Overrun ? SbrFault.Overrun : SbrFault.Grid;
                return null;
            }
        }
        else
        {
            data.Coupled = bits.Read(1) == 1;
            trace?.Add("IsCoupled", 0, bits.Position - 1, bits.Position);
            int gridStart = bits.Position;
            grids[0] = ReadGrid(ref bits)!;
            trace?.Add("SBR Grid", 0, gridStart, bits.Position);
            if (grids[0] is null)
            {
                fault = bits.Overrun ? SbrFault.Overrun : SbrFault.Grid;
                return null;
            }

            if (data.Coupled)
            {
                grids[1] = grids[0];
            }
            else
            {
                gridStart = bits.Position;
                grids[1] = ReadGrid(ref bits)!;
                trace?.Add("SBR Grid", 1, gridStart, bits.Position);
                if (grids[1] is null)
                {
                    fault = bits.Overrun ? SbrFault.Overrun : SbrFault.Grid;
                    return null;
                }
            }
        }

        int directionsStart = bits.Position;
        for (int c = 0; c < channels; c++)
        {
            directionsE[c] = new int[grids[c].Envelopes];
            for (int e = 0; e < directionsE[c].Length; e++)
            {
                directionsE[c][e] = bits.Read(1);
            }

            directionsN[c] = new int[grids[c].NoiseEnvelopes];
            for (int q = 0; q < directionsN[c].Length; q++)
            {
                directionsN[c][q] = bits.Read(1);
            }
        }

        trace?.Add("Delta Coding Directions", 0, directionsStart, bits.Position);
        var channelData = new SbrChannel[channels];
        for (int c = 0; c < channels; c++)
        {
            channelData[c] = new SbrChannel { Grid = grids[c], EnvelopeDirections = directionsE[c], NoiseDirections = directionsN[c] };
        }

        data.Channels = channelData;
        if (data.Coupled)
        {
            int mode = bits.Read(2);
            trace?.Add("Inverse Filtering", 0, bits.Position - 2, bits.Position);
            int field = bits.Read(2);
            trace?.Add("Frame Field", 0, bits.Position - 2, bits.Position);
            channelData[0].InverseFiltering = channelData[1].InverseFiltering = mode;
            channelData[0].FrameField = channelData[1].FrameField = field;
        }
        else
        {
            for (int c = 0; c < channels; c++)
            {
                channelData[c].InverseFiltering = bits.Read(2);
                trace?.Add("Inverse Filtering", c, bits.Position - 2, bits.Position);
            }

            for (int c = 0; c < channels; c++)
            {
                channelData[c].FrameField = bits.Read(2);
                trace?.Add("Frame Field", c, bits.Position - 2, bits.Position);
            }
        }

        if (header.HasPatchField)
        {
            int first = bits.Read(3);
            trace?.Add("Patch Field", 0, bits.Position - 3, bits.Position);
            data.PatchFields[0] = first;
            if (channels > 1)
            {
                data.PatchFields[1] = data.Coupled ? first : bits.Read(3);
                if (!data.Coupled)
                {
                    trace?.Add("Patch Field", 1, bits.Position - 3, bits.Position);
                }
            }
        }

        int values = 0;
        if (data.Coupled)
        {
            if (!TracedEnvelopes(ref bits, channelData[0], 0, tables, amplitude, false, ref values, trace) || !TracedNoise(ref bits, channelData[0], 0, tables, false, trace)
                || !TracedEnvelopes(ref bits, channelData[1], 1, tables, amplitude, true, ref values, trace) || !TracedNoise(ref bits, channelData[1], 1, tables, true, trace))
            {
                fault = bits.Overrun ? SbrFault.Overrun : SbrFault.Huffman;
                return null;
            }
        }
        else
        {
            bool ok = true;
            for (int c = 0; c < channels && ok; c++)
            {
                ok = TracedEnvelopes(ref bits, channelData[c], c, tables, amplitude, false, ref values, trace);
            }

            for (int c = 0; c < channels && ok; c++)
            {
                ok = TracedNoise(ref bits, channelData[c], c, tables, false, trace);
            }

            if (!ok)
            {
                fault = bits.Overrun ? SbrFault.Overrun : SbrFault.Huffman;
                return null;
            }
        }

        if (values > 192 * channels)
        {
            fault = SbrFault.TooManyValues;
            return null;
        }

        for (int c = 0; c < channels; c++)
        {
            int blockStart = bits.Position;
            bool blockRead = ReadBlock(ref bits, channelData[c]);
            trace?.Add("Slot-Coded Block", c, blockStart, bits.Position);
            if (!blockRead)
            {
                fault = bits.Overrun ? SbrFault.Overrun : SbrFault.BlockRange;
                return null;
            }
        }

        for (int c = 0; c < (data.Coupled ? 1 : channels); c++)
        {
            int extendedStart = bits.Position;
            bool extendedRead = ReadExtended(ref bits, channelData[c]);
            trace?.Add("Extended Data", c, extendedStart, bits.Position);
            if (!extendedRead)
            {
                fault = SbrFault.ExtendedData;
                return null;
            }
        }

        data.BitsRead = bits.Position - position;
        return data;
    }
}
