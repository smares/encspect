using System.Buffers.Binary;
using System.Security.Cryptography;
using Encspect.Core;
using Encspect.Formats.MpegAudio;
using Encspect.Formats.MpegAudio.Decoding.Lossless;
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

    [Fact]
    public void The_mapping_of_random_granules_is_that_of_the_model()
    {
        var random = new Xorshift(14);
        var mapping = new Mp3HdMapping();
        var output = new int[Mp3HdResidual.Lines];
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int call = 0; call < 60; call++)
        {
            int type = random.Next(4);
            (int[] lines, int count) = GranuleLines(random);
            mapping.Map(lines, type, count, output);
            Append(hash, output);
        }

        Assert.Equal("c597834edbf035df518e166adc213814a343de3a03d4ed20823e50050989427f", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    [Fact]
    public void The_inverse_transform_of_random_lines_is_that_of_the_model()
    {
        var random = new Xorshift(15);
        var transform = new Mp3HdTransform();
        var output = new int[Mp3HdResidual.Lines];
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int call = 0; call < 60; call++)
        {
            int flags = random.Next(8);
            (int[] lines, _) = GranuleLines(random);
            transform.Inverse(lines, (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, output);
            Append(hash, output);
        }

        Assert.Equal("30c07a2fc621165a4e86608809c1182cea0d13866ef90c947872ab6941dce60b", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static (int[] Lines, int Count) GranuleLines(Xorshift random)
    {
        int amplitude = new[] { 0, 3, 200, 30000, 1 << 20 }[random.Next(5)];
        int count = random.Next(577);
        var lines = new int[Mp3HdResidual.Lines];
        for (int i = 0; i < count; i++)
        {
            lines[i] = random.Next((2 * amplitude) + 1) - amplitude;
        }

        return (lines, count);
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

        Assert.Equal("b440c9b9bf6c580683cee60c7c5e9d639620f81fe47301d4a0f119cc57b240f2", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    // The description's examples of the check field: one byte; one stuffed byte; the first or the second of two bytes stuffed; all stored bits zero, which means not
    // checked; and all ones after a bit lost to stuffing, which is checked. line is the only nonzero MP3 line.
    [Theory]
    [InlineData(
        "fnbd2wkhBXxV3PWXdGUZrLDZakR3ea2LQ8mbdltvbsAaru95rpEa3ptNGlhG51Xsl7b2mwTRd5PHc8q7zLXpH0AgaQkpu62U3Zu7NmSzNrG2Je7dNt1rW7daaDqzwXSu7m2yzYQa3ZResqu5vN3hLb" +
        "XdsmzJNmaigKnZrVbe9t2EQaOt7ebrtWu7V55zu8yvWLOltlNlRjuPe2soNt4qHvap1NfBIbZZqSXdm10rrou7222Vk01kmydarrvS88S7HYGsYJTvb3LYpv/v+cs+OFgNCg==",
        18170, 53, 6, true)]
    [InlineData(
        "e1rL0bc7ldrLaO18zbGyxdlBdL3mO9CyAMoV253RCkpvJZGUZ62T3rF8hG3Srb0jsJUkEvWku2E27Wtmu1Xtk1bdJGu3WTbK7CpN1LU27ANpF14JvUjoOlL7WAaF3XSakgUhhPc17ZYye9tdLEkm66" +
        "0S3WrudH11LSNkjbuw0LBfO7RV720bWlm7k27pGyRZuiRl953tZJSSSTayTtdtgSm7aaSaJFiu457vW7okJbJIrLdjtjIEdjJbptbITd2NtpbN3ZYJlA01P//uP3Gs1f/l",
        2210, 10, 4, true)]
    [InlineData(
        "d2iHam12Slt1JsjV0kpV2MkpdlkasmkNW3YaErLu0I7umzTNskALu2jtjKvD6514l2woMZ7V6UNsbAsdlGsPG01Nu0ul023dZdA21q3XtbVorLnerW1hqawrp0XdutoBeGt56PbsgW6Or01K0bJD6V" +
        "1rtgBeSPXpsu0SZNWUe2ur4lr62TSyErrLrTVxq92uxupsu2MkgSa7stV2CtK7su67dK2AXZE1rup60Xb6aQ0bYGlfL3tLqXXWkKbqCaXbe11rXZt2Qsls3dG0gv/v/tj5/0yg/+k4",
        26975, 711, 10, true)]
    [InlineData(
        "e7ZCWTda0u1taWoembe0ulZqKvePaVjutadHbpptlSybZsVabe9PBrGQklbV8J27Y8StjpNutqD696TR02JJdIlhG4toX23XUksZtWOvqZ7Za7Jo0jdLds0Ldu6aBbXdddtBuOm67KWxmtkghNrQ55" +
        "612rq+202slspEruOz5du7uskiRUm23WwZs2sWRVnZnbca7KRR9pp1Zsgx27WWa7SbNk2wTaEbbutozbTSJZthqkmyysk3Saxaaw620llhY6NDtpGaAK9e8Ug3dj//7jf1Ll//4w==",
        52958, 12, 9, true)]
    [InlineData(
        "f7zrrt01d02Nhuu7SDuo3VZ49tlcvbRe83zzaRe8ds1l2u7ZELCBm4vaFtrY66x8CvSrrc9Yes7e0mlVXu729E0QQeNeavUju1ko1J2O228Td0UUVK7ssbtla6N69N2VYmms6FKzb3StYuzdg7AdTe" +
        "eHufGimt7U6DNNkrpNbLCWTdrpLYuwpCals3aNSmvuhtlXZdbV27oV13ZTZoohqyhusXULz0dxYPtNFu6hTjk9qN104R7bWeuu62s3dbaV27WNhtNmlbah7y3f+3/+oHUA",
        428, 63, 6, false)]
    [InlineData(
        "dV7y3h6ak3U2u667u21CSDNIRCOrrvN2lu0NYaNS8nt3mOljN20m7tSbpDrHXbuhNAsX1g3g9t1m3XdkAuxl2m0u0u7CstS+fEqVV7eZnG07RYbWPrtNm0JNBlupWO2T3tS02mhNbNmgupp15pJuy2" +
        "SZKSl100tqLe63XMljprKQ3brC7syGxtKry9nobrdze0m7rok1jNS9G663bXSOkV3SA7wy7dWO2sZ6s9ta+3XYNinFeTvVc7D3PIrXLr1DQsgbq7dmpUhYW9pLf//tRIftgP/g",
        -4886, 15, 4, true)]
    public void A_check_field_is_read_across_stuffed_bytes(string data, int line, int value, int bits, bool isChecked)
    {
        var lines = new Mp3HdFrameLines();
        lines.Lines[0][0] = line;
        lines.Summarize();

        Mp3HdGranule granule = ReadGranule(data, 1, 0, lines);

        Assert.Equal((value, bits, isChecked ? Mp3HdCheck.Holds : Mp3HdCheck.Unchecked), ((int)granule.CheckValue, (int)granule.CheckBits, granule.Check));
    }

    // Residuals coded left/side (2) and side/right (3), the mode in two inverted bits.
    [Theory]
    [InlineData(
        "YVU3Zhra0hafXCThkZGBmUhUUm3JHrWSNHZpwVwS0ac2Hq3912ZvIsnNMM1O1ePzay68+ay5Hn6+0TdV3rZMiMj5GOQARdqxLAViasafQ3w8iMwhIbRi7lCRKoQMtQcBTNYtOU27VNUBGT6UUgKlBI" +
        "WRJBDgsytOXBgpIQBD2zhp1QyBTg6sJMPMipCy0IlAYm1THmLJX4dK+vIqaWnaCkCRYxHdikbadSdHpIEBaB2hv3m9LeKCplIZHT7jUmVaszR9WxckNJujo5Qouo7BQ0A9abRuym1jKgkOgDuatB6I" +
        "IqNXgFAujg7TIzKgh7yusauXjT3Y2awJs0ULUIHavFZMGROSHo19tqjCAdm5dZavs1QOStjxkNPcuRIKcQJBEaZcW9FiyttZffnXiFUnOFJzRq+vWvXN1MeQbIrgNWkxeRuj60S9CRO6EpgJZEzZjR" +
        "okNvhopmivbq7T9BvW3rtmfTioqjPUow+89KU5ycHAUNugCD1ZG0WE33p6ZlvVFgQlkeSHeQhQYabHUsxtKFDK0WYGKVm25hUWtWm25K4SNEVbcjEUiEPUmV1JloS6ujPzTEq+9DlqMJL3ZyeoSCcX" +
        "JH1NEqHtwjoUmckJNKYxhOuhAEDMdI2Y4qYpRvRvc0l9KPHBwMtFDHhAGYzdmA5cWoOlQ6pssG9YUzJ42ztJPwSqR2+VWBx7sGWOpM7UCCSFjHzG9aGKTziBtZMMJNGnV6gABlhYwnZsyV6XIvKRgp" +
        "d2ztmWat1WoYjsQUdOMDqkEQMW6qce1eYm3QpUa5WuX98Per044bJKrkPSt2xKmgINd665CPWM4PSjTwqW9IbJh0xps2YeC5GVGGlW6GfoG2qZiNE8Ka6Gy5e72DQZcuNYiAyyKQl05HQ1s6uDg42j" +
        "FA6ZAlKpXd4JNtK67c4SbN2Ipdt6TAQV4+Hu2t2gFDgQJAe+vS1QqxMfXq1lLyQFUPedrMCFmMM7env1LAKalvARzcSxAw7ezdC7V8DbflhjxZiAQp+bsEzSYV+OJLYAsTc2zIq5lC7Wqz51m8DJMQ" +
        "KkHKhhQlOIpyRKOjhDl2lFlgEpdtIjQ0mjuQ0aNbdgl0YETtQtZqjTkUnHQ+8SVAatdCQFnxlQYJWLW0b9gpKDpXaFZXYiRMdTvLiqqUhcX39+Xcci5MkWUBxqVRIuFAyX4hpUG9KIkku2bM3aqz1I" +
        "FKHOpim5ckpiXbMqZqxASFZO107M3yc6WPvtTBlWOigxKDHFI8XFzQgQwQQGbz9yGGmnRA9YJIR1ioLeNtVUJlxEksHQoakK3cR2g9cssebSltLZeoJMAQZaRe6Dsf0=",
        2, 673, 39008, 2, 9)]
    [InlineData(
        "CQ+xeD1zdaiemfSDQdrdGirSzJyRW2mTo73qNuLUpbQeKrzGnRoSaEtngh4doZIeYzg044WSiBvVo1+ZE3oxkkmLF3t+yxRtWoaSpBEIwygHDgaTN+cVq7gAC7usGwV1dmVsyqk+PI3oe22VlWohGR" +
        "RZqV95KbRN3t4XDyYSSrDa4xaQJz5GYTp0ApVYLcia0azv2kScOhGoSpULRhJJHMOJQxKTLtqXqxXNTKjpbQCHDyw9srTullo3b1attlbIl4kIq5ojSttvfoCJL7diFFW34OOFcar5cWAnzCGt8TJT" +
        "MpWLRKdwnLokoWyxaTFT048+REIgSREVOl2o8RPAQY6sJF2nd8mHqg7JlluDAsp0JbFHT1rSBbLdPIHj1d25AmQYwhfKxYSiHSjFtytC2BlGBlCJojKFR01GoXEj7ztIaZEiI1WGmlUE4i0knXIA0t" +
        "BIjV2YNe2ZIjAD2+P3Ll4fNCtQln6lmPaLuzdqnOPCrtlS4KVefqjTdm9F246LfAzEsEWOStAgxKEtKAH6VKHGMB0a9XenlP7U3cfiw6zW+pPbYAOp5pkhOEFY1SZoEyFmgJVRkC7uXZsEG3bs0OOF" +
        "xF6Yu0IuUB2J0zQE3K8paFEn47Ondu7xNMPYWoDoYIH2odKZPTmTQoOHAhI+KffKZ3X6d+HShZk4ZpAkF92CCjrS5G9MkLEkVjKthibUsDTaQODMpyDK26aGB7sUTMdvVQi8ydAMb7VwuoXDcPWPHq" +
        "z7dIvPjQZ8NGTwQYaie7pX5MasTA7EiWHyF+nXakpiXIxh2uCfpQsdXAINArEd4eZjbO7MkDkwZfjo6bMGWt2raEkRDqm6m3mzJmBn34ewGkaJIAqyIICNvy8uXdvKRYOFX2g9GVTDkSTFhFCbuz9W" +
        "1rhiZUODOlIm1IBaUiSLiYiam6qLrblc/Zox8ZsWXqzgSVKxYHm0HWNQSzv0o6Auww06EDoTLqWjHMPGUzGnzN2piQcXZIr79msYFxBcZDEJaa/THOCBxYKQ3RXNnxnEV9eHZgvVadsrTvNwtW1EAp" +
        "T46FXmtNgR4MssFsZHQo79IZesToUUzNoAJO3CbqG1SHrgpEey7OkHx9WJKhaD5kw6i1lI1rdcrVjJ7NYjbHmvXATYgM2g6yi7rMo6sAEuMADQM4BUCvw9Zadc3ZpMNHhnZ116YEiVqzAQTVvXXRAJ" +
        "cqkU8OR0Lm9ym9AIOTq514DunSVYBQ2Cq2agMWSomFG0ZlcOHsnUXoggPX0HIBRRk3Rjg9GUsMVrjYpm/AtIzX5pt0nHhHhICCVMwGLmqzqjC1YWVApit5VtrWXGnqEDB0A=",
        3, 96306, 33470, 191, 9)]
    public void The_residual_stereo_modes_two_and_three_are_undone(string data, int mode, int left, int right, int value, int bits)
    {
        var lines = new Mp3HdFrameLines();
        (lines.Lines[0][0], lines.Lines[1][0]) = (left, right);
        lines.Summarize();

        Mp3HdGranule granule = ReadGranule(data, 2, 2, lines);

        Assert.Equal((mode, value, bits, Mp3HdCheck.Holds), ((int)granule.StereoMode, (int)granule.CheckValue, (int)granule.CheckBits, granule.Check));
    }

    private static Mp3HdGranule ReadGranule(string data, int channels, int stereoModeWidth, Mp3HdFrameLines lines)
    {
        byte[] bytes = Convert.FromBase64String(data);
        var payload = new TagPayload("XHD3", new Node("Data", 0, bytes.Length), new ByteReader(new MemoryStream(bytes)), 0, bytes.Length, bytes.Length, false, 0, bytes.Length);
        var reader = new Mp3HdFrameReader(new Mp3HdBitReader(payload, bytes.Length, true), channels, stereoModeWidth, bytes.Length);
        long compared = 0;
        long held = 0;
        Assert.True(reader.TryRead(0, lines, out Mp3HdFrame frame, ref compared, ref held));
        Assert.Equal((1, bytes.Length), (frame.Granules, frame.Length));
        return frame.First;
    }

    [Fact]
    public void Intensity_position_seven_in_short_band_twelve_is_that_of_the_model()
    {
        var factors = new int[40];
        for (int i = 0; i < 36; i++)
        {
            factors[i] = i == 33 ? 7 : 1;
        }

        var granule = new GranuleSyntax { BandRow = 5, Bands = BandKind.Short, BlockType = 2, GlobalGain = 200 };
        var leftValues = new int[576];
        var rightValues = new int[576];
        (leftValues[420], rightValues[380]) = (1, 1);
        var leftLines = new int[Mp3HdResidual.Lines];
        var rightLines = new int[Mp3HdResidual.Lines];
        var l = new Mp3HdLines.Channel(granule, Mp3HdLines.Dequantize(granule, leftValues, factors, 422, leftLines));
        var r = new Mp3HdLines.Channel(granule, Mp3HdLines.Dequantize(granule, rightValues, factors, 382, rightLines));
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        Assert.True(new Mp3HdLines().JointStereo(false, true, l, r, rightValues, factors, leftLines, rightLines));
        Append(hash, leftLines);
        Append(hash, rightLines);

        Assert.Equal("3081250b605b3ccf17387074061000a3035ca9346fe07a1a5675188a65d2dd59", Convert.ToHexStringLower(hash.GetHashAndReset()));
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
