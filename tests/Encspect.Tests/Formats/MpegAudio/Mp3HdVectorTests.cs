using System.Buffers.Binary;
using System.Security.Cryptography;
using Encspect.Core;
using Encspect.Formats.MpegAudio;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Tests.Formats.MpegAudio;

// The stages of mp3HD's lossless layer against scripts/fixtures/mp3hd_model.py, a second reading of the clean-room description, which writes the constants
// here (and compares them with --check). The granules are random: no encode brings every block type, mixed blocks and intensity stereo in each.
public class Mp3HdVectorTests
{
    // Blocks of silence, of ones, of small values, of sparse large ones and of loud ones; the last two have stuffed bits.
    [Theory]
    [InlineData(
        "fAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABw==",
        "cfc335996cfae29fdf14fd2db7ea853366d350a5d387aa3c322616e81dacd56b")]
    [InlineData(
        "dqzDEARsNhYhYMbAAGFAIwCxYpFYMWgJltgZMMBjYyjMCA2xZhgMWABhtkamIQIzGGDDJkyCGBRSYDKZkTGkAhCMGmm0zCwDGEzADDYk0oYDbATG2AkqAY2iAAMJkGygEM2wwBrNmRCVoUg2Egk=",
        "0310d019a0e67887e5c8e2e9ad890bfad350c55b71ff6b321f9782fa1087e9a6")]
    [InlineData(
        "f/+i+W+5D9Zu7LInaOPsUgd6uYfEDkTae3JY7NsEQ+VRhyNOMGT0YOdYfDxYic+Dmv2XjblczHq6+rbhJtJGv2KQNQBDXX24L+xTZGxBe1wSnM1X3Vob9A9qQPNsxKb9zZBJgH0LZID+p3frxU785yGtHW1YQzdy" +
        "lvxzK8DaswINwbBkCBLc+k8QxeUP2zcLOqm0k31J24HW3xJIYe4/WiQ1+LfffSsV60nvgf0Uc1tZdyrc04vQwYplihPG3FYiKlwDc9ee/ZiJV9rYvGO6sChdbTex/uHL09cJ8XB13702kCnNV0WXvS80EA/6KaKr" +
        "QXvfFL9YUEnfrwdECMHqlELTit9YodRRIb+l3nHfsGLza03mJ8b4xOObkgIK24OVugC3989+GtPPyi8lLRe1EI090A+rBfXTPxRSJZcQbVuTz91N/dshKD1YGRdV1HtTaYpVAM0dK2/SrsEbIzeq6/Xfn6+xvQIR" +
        "oPOvmH7cBJb1hD7r4AVHBvOnoovfmZkXGTc6+RlQK+pAP1IUdWEQM4C+/Lt1gBV3Xhbz4F/WfjWQj+ae9LMhPnry7LsMh70oVBL7H9fspvTxwY+5HhAoaHafZr726+tGl7MyNHTo6sWfuAWy5L9DevHvga117oSz" +
        "yLH/",
        "6d976ed8389950f5e9da909880d9a25d88ffa271991398691d486704eb4beb04")]
    [InlineData(
        "fAAAAf/v/+QM3J//7f/v3//t/+/f/+3/79//7f/v3//t/+/AAAAAAAAAB//v/7E41P/v/G5aP//r/++//+v/77//75QMp//vf//n/+7/79//6//vf//f/+v/73//wAAAAAAAAB//7/4ja0P/77//6//vv//r/++/" +
        "/++BhzP/77//6//vv//n/+7/79//6//vf//f/+gAAAAAAAAAAAAP/+/+GmBX/+7/79//6//vf//f/+v/73//3//r/+9//+/kBpz/77//3//n/+3/7/9jGHf/7v/v3//r/+9//7//3//n/+3/73//g//v/9NVbfVV" +
        "AP/v7//u/+/v/+7/7+//7v/v7//u/+/v/+//7/+qC+L/79//6//vf//f/+v/73//3//r/+9//8B//+/Rvwv/7f/u/+9//3//f/9//3//f/9//wAAAAAf/+/+t3iz/+9//9//6//vf//f/+v/73//3//r/+8B/+/+" +
        "sTs//v/t/+v/5//f/3/9/+v/5//AA//v/9Sk2H//3//r/+9//9//6//vf//f/+v/73//wAAAAA//7/908HH/77//5//u/+/f/+v/73//3//r/+9//8AP/+//O6sZ/+/f/+3/79//7f/vwi39/+/f/+3/79//7f/t" +
        "/+3/7f/t/+3/7AAAAAAAAf/v/+GGy1//7f/v3//t/+/f/+3/79//7f/v3//t/+/AAQ==",
        "42fc90bb08e313091ee0b7ad97233cb8061f0facb62970ed6d8f7183d3240c50")]
    [InlineData(
        "7/02X4ce2FIg5l7WFQKn7JG/eRoNiSBhuT1sTMTG5JjxKjt+mjog6b2KTcmP0aJSir5GuRCNoMFEwunvoMCLKgu0Zf20DqVzOOjW8OJVQTZHaC2ljaUMktSknIu4g6pE8vW8qNRxfhCdTZzifbT2bpkeC7b37A7r" +
        "UnGxYMEuLaQWnMJWouqhFcgaU7ibd2Ru+lFWQEY5J1eKK5GFNAZATLmYi2n849IUbgF0+jXKVYjNxYyo96DniercuS96rMZmexsjuNtY7PfhwUPgJepAQjnkkP7yePBGDeC2gEsqRgfuhC+xxpG+AinNiWE2BNQQ" +
        "gdT9mPracH2c9Fp+nOIfWxj5koSA3ZXYV98oPUMG104n6Ft79rap0aJawBzu94jjQf/QxBNjwOW3UPAWtiVm4LQr9gGDYvsIWnbdMXoBH0jDIBlZNIxph0Uz6N2TrJfMDymMLSBo34AMdcqGRjp9NACvNrJrhBzd" +
        "Il3/MHg0U9IphA+UWw0h0rSt7dFxwBmEY7NM4aoLGftE6uz1R5YEbHlATCDU0hlYD281LBVgY6TrrruI6D9ooTFFG02zY45gTKmSXQT8CCvK/4xiFNBIiWiZzG3dwdF4B2TFres+BGMoMyaoj+BYs1mt0z8Lqcid" +
        "91V7l6NevU+l0OxGZsTSQ5Ulspf5S+KqJSOCCy01yBpJUKXBNrUvolucsjjRH0BfmxcpPQJRoEskyFxATqeBzHsbVZMCbd78jAqiUAYsuYW3HqGCzBCZOoCNTKEgcPsz13LwxkbaKjfDMpcegw+kFLROAIt3C5kk" +
        "OFA4P1AzQdns6kSTJLnA35pNCAwu/AQ711F7dR0LatoVEcWwCc3/FUhm9u2h75fCjXb90p/3xxDdhfUizjlYAu7uyNihLln3C3mHsodmlLIh9xJeLepBa59ppcagA7Q2yzDps+JQ6AhxgD2MrC5eUnCSASQYLcEf" +
        "VLrTgESPK+nQzZKBwZBzODEZMK7++qyjCWGg203Ews5ARsgxqz+WqrT0e01a1zIu2EuGYv4ZDS/ulDiHPCZLG5NJ26xIKcglXAul1Z/NtNDUGSRBkqNhlEQBipplFYgce90/xrJ0ai0vRiuu5TNRG0CDGGOJyg3d" +
        "TIkLAeoVr55g8+Wvhfn2kBPsk3YszwQ9fNJiHou5C3U06GSo6Dk2dm9q1HYja2sawqXNqIS2Wr36pn+i2kyoj5KKQiYO4a9idxAhKYskb7Z7btn64gQ75LOLMvZJnwbrmopbFFmonheikz8YKcnRa1h8y2y2X6wo" +
        "RvVof5cEWtkH1oGHQqOh0dX42qFZvgG4JRdaQtSMYp4ijqBXsgM0SEuUF9Cp3mfvgUIAqb9Jj+UO4imSwGteJdSiVbS3BM+UfjGjFp5QhupavjWoJVeTvN8+TW/kKGtv022GMoO+Qq7ZRPwc7jqgYJexzTvuhk2q" +
        "hMUFLSBUpYUSlhSyiZAteexNxRbzSng4AQCr7sN+vv7e3u9IwXkVziOLSVlnqtaHX3iCXz8QOZ4fcKzJHfTMVPfeAZBmRBPCJMUQJiGxT4oElOgmGXtvsbNolMoQAqLU",
        "76a3588227612f2ae50ea14953a7190245920519185e18c50e7f3ac85027fe6f")]
    public void A_residual_block_is_read_as_it_was_written(string data, string sha256)
    {
        byte[] bytes = Convert.FromBase64String(data);
        var payload = new TagPayload("XHD3", new Node("Data", 0, bytes.Length), new ByteReader(new MemoryStream(bytes)), 0, bytes.Length, bytes.Length, false, 0, bytes.Length);
        var reader = new Mp3HdBitReader(payload, bytes.Length, true);
        reader.Start(0);
        var values = new int[Mp3HdResidual.Lines];

        Assert.True(Mp3HdResidual.TryRead(reader, values));

        Assert.Equal(sha256, Hash(values));
    }

    [Fact]
    public void The_lines_of_random_granules_are_those_of_the_model()
    {
        var random = new Xorshift(11);
        var lines = new int[Mp3HdResidual.Lines];
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int round = 0; round < 400; round++)
        {
            (GranuleSyntax granule, int[] values, int[] factors, int count) = random.Channel();
            Append(hash, [Mp3HdLines.Dequantize(granule, values, factors, count, lines)]);
            Append(hash, lines);
        }

        Assert.Equal("bbde7156812b666a1bd018e52715c5aeb0c8867648f14777b22c66305a2f7013", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    [Fact]
    public void Joint_stereo_of_random_granules_is_that_of_the_model()
    {
        var random = new Xorshift(12);
        var stereo = new Mp3HdLines();
        var leftLines = new int[Mp3HdResidual.Lines];
        var rightLines = new int[Mp3HdResidual.Lines];
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int round = 0; round < 400; round++)
        {
            int mode = random.Next(4);
            (GranuleSyntax left, int[] leftValues, int[] leftFactors, int leftCoded) = random.Channel();
            (GranuleSyntax right, int[] rightValues, int[] rightFactors, int rightCoded) = random.Channel();
            var l = new Mp3HdLines.Channel(left, Mp3HdLines.Dequantize(left, leftValues, leftFactors, leftCoded, leftLines));
            var r = new Mp3HdLines.Channel(right, Mp3HdLines.Dequantize(right, rightValues, rightFactors, rightCoded, rightLines));
            bool isRead = stereo.JointStereo((mode & 2) != 0, (mode & 1) != 0, l, r, rightValues, rightFactors, leftLines, rightLines);
            Append(hash, [isRead ? 1 : 0]);
            if (isRead)
            {
                Append(hash, leftLines);
                Append(hash, rightLines);
            }
        }

        Assert.Equal("cc93ff390c5863674c852765774385dc204cd05705643e3bf66e979d87ddff3a", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    // Header modes 0 (plain stereo) and 2 (dual channel) change no line, but their scalefactors are positions for the joint stereo granules after them.
    [Fact]
    public void Positions_come_from_the_granules_of_every_two_channel_mode()
    {
        var random = new Xorshift(13);
        var stereo = new Mp3HdLines();
        var leftLines = new int[Mp3HdResidual.Lines];
        var rightLines = new int[Mp3HdResidual.Lines];
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int round = 0; round < 600; round++)
        {
            int channelMode = random.Next(3) switch { 0 => 1, 1 => 0, _ => 2 };
            int extension = random.Next(4);
            (GranuleSyntax left, int[] leftValues, int[] leftFactors, int leftCoded) = random.Channel();
            (GranuleSyntax right, int[] rightValues, int[] rightFactors, int rightCoded) = random.Channel();
            var l = new Mp3HdLines.Channel(left, Mp3HdLines.Dequantize(left, leftValues, leftFactors, leftCoded, leftLines));
            var r = new Mp3HdLines.Channel(right, Mp3HdLines.Dequantize(right, rightValues, rightFactors, rightCoded, rightLines));
            bool isRead = stereo.ApplyStereo(channelMode, extension, l, r, rightValues, rightFactors, leftLines, rightLines);
            if (channelMode != 1)
            {
                continue;
            }

            Append(hash, [isRead ? 1 : 0]);
            if (isRead)
            {
                Append(hash, leftLines);
                Append(hash, rightLines);
            }
        }

        Assert.Equal("60a8554f2bf48f794948cb820c4b65f2ffca9391e00647fb27d45be5c39824a4", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static void Append(IncrementalHash hash, ReadOnlySpan<int> values)
    {
        var bytes = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
        }

        hash.AppendData(bytes);
    }

    private static string Hash(int[] values)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, values);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    // The generator and the granules of the model, drawn in the same order.
    private sealed class Xorshift(uint state)
    {
        public int Next(int bound)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (int)(state % (uint)bound);
        }

        public (GranuleSyntax Granule, int[] Values, int[] Factors, int Count) Channel()
        {
            int kind = Next(3);
            bool isShort = kind != 0;
            bool isMixed = kind == 2;
            // Row 5 of the parser's band tables is MPEG-1 at 44.1 kHz.
            var granule = new GranuleSyntax
            {
                BandRow = 5,
                Bands = isMixed ? BandKind.Mixed : isShort ? BandKind.Short : BandKind.Long,
                MixedBlock = isMixed ? 1 : 0,
                LongBandCount = isMixed ? 8 : isShort ? 0 : 22,
                BlockType = isShort ? 2 : Next(3) switch { 0 => 0, 1 => 1, _ => 3 },
            };
            granule.GlobalGain = 150 + Next(101);
            granule.ScalefacScale = Next(2);
            granule.Preflag = !isShort || isMixed ? Next(2) : 0;
            granule.SubblockGain0 = Next(8);
            granule.SubblockGain1 = Next(8);
            granule.SubblockGain2 = Next(8);
            int count = Next(577);
            int limit = Next(4) switch { 0 => 1, 1 => 15, 2 => 255, _ => 8206 };
            var values = new int[576];
            for (int i = 0; i < count; i++)
            {
                if (Next(10) < 7)
                {
                    values[i] = Next((2 * limit) + 1) - limit;
                }
            }

            var factors = new int[40];
            for (int i = 0; i < factors.Length; i++)
            {
                factors[i] = Next(8);
            }

            return (granule, values, factors, count);
        }
    }
}
