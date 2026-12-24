using Encspect.Formats.MpegAudio.PlusV;

namespace Encspect.Tests.Formats.MpegAudio;

// The blocks and the bit-code tables of PlusV Specification revision 1.1 (docs/design/mp3v.md, "The bit stream"), against code words and blocks written here
// from the design's tables, not from the reader.
public class PlusVSyntaxTests
{
    // The values of each row of the three tables in the order of its codes: a prefix of zeros ended by a 1 (the last row the zeros alone), then small non-negative
    // values first and then the negative ones.
    private static readonly (int Bits, (int From, int To)[] Values)[][] Tables =
    [
        [(1, [(0, 0), (-1, -1)]), (1, [(1, 1), (-2, -2)]), (2, [(2, 3), (-4, -3)]), (3, [(4, 7), (-8, -5)]), (5, [(8, 23), (-24, -9)])],
        [(2, [(0, 1), (-2, -1)]), (2, [(2, 3), (-4, -3)]), (3, [(4, 7), (-8, -5)]), (4, [(8, 15), (-16, -9)]), (6, [(16, 47), (-48, -17)])],
        [(3, [(0, 3), (-4, -1)]), (3, [(4, 7), (-8, -5)]), (4, [(8, 15), (-16, -9)]), (5, [(16, 31), (-32, -17)]), (7, [(32, 95), (-96, -33)])],
    ];

    private static IEnumerable<(List<int> Code, int Value)> CodeWords(int table)
    {
        for (int row = 0; row < 5; row++)
        {
            (int bits, (int From, int To)[] ranges) = Tables[table][row];
            int code = 0;
            foreach ((int from, int to) in ranges)
            {
                for (int value = from; value <= to; value++, code++)
                {
                    var word = new List<int>(Enumerable.Repeat(0, row));
                    if (row < 4)
                    {
                        word.Add(1);
                    }

                    Append(word, code, bits);
                    yield return (word, value);
                }
            }

            Assert.Equal(1 << bits, code);
        }
    }

    private static void Append(List<int> bits, int value, int count)
    {
        for (int k = count - 1; k >= 0; k--)
        {
            bits.Add((value >> k) & 1);
        }
    }

    private static byte[] Pack(List<int> bits, int bytes)
    {
        var data = new byte[bytes];
        for (int i = 0; i < bits.Count; i++)
        {
            data[i >> 3] |= (byte)(bits[i] << (7 - (i & 7)));
        }

        return data;
    }

    // A lean block of the counter with no transition: the length in bytes is that of the fields.
    private static byte[] Lean(int counter, int sines, IEnumerable<int> fields)
    {
        var body = new List<int> { 0 };
        Append(body, sines, 4);
        body.AddRange(fields);
        // A block has at least 3 bytes; zeros fill them.
        int length = Math.Max(3, (8 + body.Count + 7) / 8);
        var bits = new List<int>();
        Append(bits, counter, 2);
        Append(bits, length, 6);
        bits.AddRange(body);
        return Pack(bits, length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Every_code_word_of_a_level_table_adds_its_value_to_the_level(int step)
    {
        int count = 0;
        foreach ((List<int> code, int value) in CodeWords(step))
        {
            var state = new PlusVState { Step = (byte)step, Channels = 1, Bands = 1, Counter = 1 };
            int modulus = 48 << step;
            int before = modulus - 3;
            state.Noise[0] = (byte)before;
            byte[] data = Lean(1, 0, code);

            PlusVFault fault = PlusVSyntax.Read(data, data.Length, 0, ref state, false, out _);

            Assert.Equal(PlusVFault.None, fault);
            Assert.Equal(((before + value) % modulus + modulus) % modulus, state.Noise[0]);
            count++;
        }

        Assert.Equal(48 << step, count);
    }

    [Fact]
    public void Every_code_word_of_table_3_adds_its_value_to_a_frequency_modulo_128()
    {
        foreach ((List<int> code, int value) in CodeWords(2))
        {
            var state = new PlusVState { Channels = 1, Bands = 0, Counter = 1 };
            state.Frequency[0] = 60;
            var fields = new List<int>(code) { 1, 0 };
            byte[] data = Lean(1, 1, fields);

            PlusVFault fault = PlusVSyntax.Read(data, data.Length, 0, ref state, false, out _);

            Assert.Equal(PlusVFault.None, fault);
            Assert.Equal((60 + value + 128) % 128, state.Frequency[0]);
        }
    }

    // A fat block of two channels, six bands, 2 dB, three blocks a frame, a transition in quarter 2 and sines 3 and 0.
    private static byte[] Fat(out int length, int version = 0, int step = 1, int channels = 2, int reserved = 0, int level = 90)
    {
        var bits = new List<int>();
        foreach (byte b in PlusVSyntax.Sync)
        {
            Append(bits, b, 8);
        }

        Append(bits, version, 2);
        var body = new List<int>();
        Append(body, 6, 3);
        Append(body, step, 2);
        Append(body, channels, 3);
        Append(body, reserved, 1);
        Append(body, 1, 1);
        Append(body, 1, 1);
        Append(body, 2, 2);
        Append(body, 0b1001, 4);
        Append(body, 127, 7);
        Append(body, 3, 7);
        for (int c = 0; c < 2; c++)
        {
            Append(body, 10 + c, 7);
            Append(body, 20 + c, 7);
            for (int band = 0; band < 6; band++)
            {
                Append(body, level - band - c, 7);
            }
        }

        length = (32 + 2 + 6 + body.Count + 7) / 8;
        Append(bits, length, 6);
        bits.AddRange(body);
        return Pack(bits, length);
    }

    [Fact]
    public void A_fat_block_reads_every_field_into_the_state()
    {
        byte[] data = Fat(out int length);
        var state = default(PlusVState);

        PlusVFault fault = PlusVSyntax.Read(data, data.Length, 0, ref state, true, out PlusVBlock block);

        Assert.Equal(PlusVFault.None, fault);
        Assert.Equal((length, true, 2, 0b1001), (block.Length, block.IsTransition, block.TransitionQuarter, block.Sines));
        Assert.Equal((1, 6, 2, 1, 1), (state.Step, state.Bands, state.Channels, state.IsShort, state.Counter));
        Assert.Equal((127, 3, 3, 384), (state.Frequency[3], state.Frequency[0], state.Blocks, state.BlockSamples));
        Assert.Equal((10, 20, 11, 21), (state.Sine[3], state.Sine[0], state.Sine[7], state.Sine[4]));
        Assert.Equal((90, 85, 89, 84, 0), (state.Noise[0], state.Noise[5], state.Noise[7], state.Noise[12], state.Noise[6]));
    }

    [Theory]
    [InlineData(1, 1, 2, 0, 90, nameof(PlusVFault.Version))]
    [InlineData(0, 3, 2, 0, 90, nameof(PlusVFault.Step))]
    [InlineData(0, 1, 0, 0, 90, nameof(PlusVFault.Channels))]
    [InlineData(0, 1, 3, 0, 90, nameof(PlusVFault.Channels))]
    [InlineData(0, 1, 2, 1, 90, nameof(PlusVFault.PrivateBit))]
    [InlineData(0, 1, 2, 0, 96, nameof(PlusVFault.Level))]
    public void A_value_the_specification_does_not_allow_is_a_fault(int version, int step, int channels, int reserved, int level, string expected)
    {
        byte[] data = Fat(out _, version, step, channels, reserved, level);
        var state = default(PlusVState);

        PlusVFault fault = PlusVSyntax.Read(data, data.Length, 0, ref state, true, out _);

        Assert.Equal(expected, fault.ToString());
        Assert.Equal(default, state.Channels);
    }

    [Fact]
    public void A_block_cut_at_any_length_or_with_any_bit_flipped_is_read_or_refused()
    {
        byte[] data = Fat(out _);
        for (int length = 0; length <= data.Length; length++)
        {
            var state = default(PlusVState);
            PlusVFault fault = PlusVSyntax.Read(data.AsSpan(0, length), length, 0, ref state, true, out _);
            Assert.Equal(length == data.Length, fault == PlusVFault.None);
        }

        for (int bit = 0; bit < data.Length * 8; bit++)
        {
            byte[] flipped = [.. data];
            flipped[bit >> 3] ^= (byte)(0x80 >> (bit & 7));
            var state = default(PlusVState);
            PlusVSyntax.Read(flipped, flipped.Length, 0, ref state, true, out _);
            PlusVSyntax.ReadLeanHeader(flipped, flipped.Length, 0, out _);
        }
    }
}
