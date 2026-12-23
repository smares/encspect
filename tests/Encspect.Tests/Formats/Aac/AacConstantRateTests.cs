using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// Bitrate Mode of AAC without a stated mode: constant where the access units' sizes fit a constant rate within the decoder's bit reservoir (ISO/IEC 14496-3 4.5.3).
public class AacConstantRateTests
{
    // The access unit sizes in bytes of two encodes outside the fixtures: Windows' AAC encoder (mfAACEnc.dll 6.2.26100) with its variable bitrate switch, stereo 44.1 kHz,
    // and FFmpeg 9.1's native encoder at a constant 96 kbit/s on a signal that starts with digital silence, which it does not fill to the rate.
    // The access units of a constant-bitrate encode of the Windows AAC encoder (mfAACEnc.dll 6.2.26100.7309, AAC LC, 32000 Hz stereo).
    private static readonly int[] WindowsCbr =
    [
        674, 630, 568, 549, 526, 509, 492, 507, 498, 466, 490, 490, 511, 502, 500, 499, 508, 510, 510, 515, 495, 520, 514, 503, 506, 507, 511, 517, 518, 529, 526, 519, 516, 506,
        506, 504, 481, 674, 499, 577, 489, 495, 482, 496, 486, 444, 644, 498, 514, 517, 491, 493, 491, 488, 503, 513, 494, 509, 534, 528, 476, 480, 525, 538, 592, 497, 497, 483,
        555, 492, 515, 565, 513, 471, 485, 493, 545, 509, 487, 501, 525, 484, 277, 512, 512, 512, 512, 512, 512, 512, 512, 512, 512, 512, 512, 512, 512, 512, 512, 744, 698, 656,
        600, 556, 545, 523, 517, 524, 520, 505, 507, 482, 509, 500, 489, 470, 457, 463, 469, 467, 476, 466, 477, 485, 472, 486, 519, 500, 512, 521, 538, 474,
    ];

    private static readonly int[] WindowsVbr =
    [
        550, 540, 534, 537, 552, 533, 543, 542, 555, 538, 526, 539, 534, 542, 543, 538, 531, 527, 536, 531, 531, 525, 541, 546,
        527, 540, 545, 535, 547, 551, 529, 540, 533, 534, 533, 545, 529, 543, 548, 542, 546, 549, 536, 413, 225, 251, 238, 228,
        248, 445, 231, 392, 274, 223, 241, 242, 236, 248, 417, 240, 394, 274, 237, 246, 243, 222, 240, 402, 342, 324, 231, 219,
        230, 237, 228, 283, 411, 439, 383, 447, 448, 407, 388, 383, 393, 448, 462, 386, 394, 451, 407, 380, 467, 456, 383, 389,
        384, 455, 433, 456, 400, 374, 465, 420, 460, 438, 452, 435, 457, 451, 386, 307, 6, 6, 6, 6, 6, 6, 6, 6,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 705, 536, 534, 547, 544, 554, 533,
        542, 534, 546, 556, 543, 541, 546, 527, 538, 534, 539, 539, 534, 546, 532, 455, 403, 396, 396, 402, 391, 389, 408, 411,
        393, 394, 400, 393, 403, 401, 382, 420, 387, 390, 394, 396, 271,
    ];

    private static readonly int[] FfmpegSilentStart =
    [
        23, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 864, 423, 298, 287, 235, 281, 271, 269, 280, 270, 276,
        281, 283, 276, 269, 278, 266, 322, 277, 278, 282, 263, 277, 261, 277, 268, 280, 291, 283, 276, 273, 271, 291, 267, 280,
        285, 278, 272, 281, 278, 280, 283, 275, 282, 275, 268, 276, 272, 276, 276, 279, 276, 279, 273, 271, 283, 291, 272, 278,
        276, 278, 285, 294, 268, 272, 264, 274, 267, 270, 262, 273, 257, 262, 265, 221, 231, 248, 259, 259, 270, 268, 284, 283,
        287, 287, 277, 283, 283, 278, 291, 276, 263, 280, 279, 281, 281, 272, 286, 277, 287, 279, 287, 270, 281, 282, 272, 280,
        277, 281, 278, 281, 282, 284, 271, 283, 273, 274, 184,
    ];

    private static Node? Mode(Node node) => node.Name == "Bitrate Mode" ? node : node.Children.Select(Mode).FirstOrDefault(found => found is not null);

    private static AacConfig Config(int channelConfiguration, int channels) =>
        new() { ObjectType = 2, CoreSampleRate = 44100, ChannelConfiguration = channelConfiguration, Channels = channels, CoreFrameLength = 1024 };

    private static bool Fits(AacConfig config, int[] sizes) => AacCodecParser.FitsConstantRate(config, sizes.Length, i => sizes[i], default);

    private static int[] Flat(int units, int bytes) => Enumerable.Repeat(bytes, units).ToArray();

    [Fact]
    public void NinetyNineAccessUnitsAreTooFewAndAHundredAreJudged()
    {
        Assert.False(Fits(Config(2, 2), Flat(99, 300)));
        Assert.True(Fits(Config(2, 2), Flat(100, 300)));
    }

    // The smallest buffer that holds the sizes fits them, and one bit less does not.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void TheDecisionTurnsAtOneBit(int seed)
    {
        var random = new Random(seed);
        long[] bits = Enumerable.Range(0, 120).Select(_ => (long)random.Next(100, 4000)).ToArray();
        long low = 0;
        long high = 1L << 30;
        while (low + 1 < high)
        {
            long middle = (low + high) / 2;
            (low, high) = ConstantRate.Fits(bits.Length, i => bits[i], middle, default) ? (low, middle) : (middle, high);
        }

        Assert.True(BruteForce(bits, high));
        Assert.False(BruteForce(bits, high - 1));
        Assert.False(ConstantRate.Fits(bits.Length, i => bits[i], high - 1, default));
    }

    // Every pair of positions bounds the rate from one side; a rate exists where the bounds leave one.
    private static bool BruteForce(long[] bits, long buffer)
    {
        var sums = new long[bits.Length + 1];
        for (int i = 0; i < bits.Length; i++)
        {
            sums[i + 1] = sums[i] + bits[i];
        }

        (long Num, long Den) from = (0, 1);
        (long Num, long Den) to = (buffer, 1);
        for (int i = 0; i < sums.Length; i++)
        {
            for (int j = 0; j < sums.Length; j++)
            {
                long a = sums[i] - sums[j] - buffer;
                long k = i - j - 1;
                if (k == 0)
                {
                    if (a > 0)
                    {
                        return false;
                    }
                }
                else if (k > 0 && (Int128)a * from.Den > (Int128)from.Num * k)
                {
                    from = (a, k);
                }
                else if (k < 0 && (Int128)(-a) * to.Den < (Int128)to.Num * -k)
                {
                    to = (-a, -k);
                }
            }
        }

        return (Int128)from.Num * to.Den <= (Int128)to.Num * from.Den;
    }

    // One unit of 1,000 bytes in a stream of 100-byte units: within the 12,288 bits of a channel pair and the 30,720 of 5.1's five channels, past the 6,144 of a mono stream.
    [Fact]
    public void TheBufferHoldsTheBitsOfEveryChannelButTheLfe()
    {
        int[] sizes = Flat(100, 100);
        sizes[50] = 1000;
        Assert.Equal(1, AacCodecParser.BufferChannels(Config(1, 1)));
        Assert.Equal(2, AacCodecParser.BufferChannels(Config(2, 2)));
        Assert.Equal(5, AacCodecParser.BufferChannels(Config(6, 6)));
        Assert.Equal(7, AacCodecParser.BufferChannels(Config(7, 8)));
        Assert.False(Fits(Config(1, 1), sizes));
        Assert.True(Fits(Config(2, 2), sizes));
        Assert.True(Fits(Config(6, 6), sizes));
    }

    [Fact]
    public void AWindowsConstantBitrateEncodeFits() => Assert.True(Fits(Config(2, 2), WindowsCbr));

    [Fact]
    public void WindowsVariableBitrateAndFfmpegsSilentStartDoNotFit()
    {
        Assert.False(Fits(Config(2, 2), WindowsVbr));
        Assert.False(Fits(Config(2, 2), FfmpegSilentStart));
    }

    [Theory]
    [InlineData("aac/sample-kit/external-nero-rom-aac-cbr128.mp4", false, "constant")]
    // Spends less than the rate asked for, the known miss of the Windows encoder's files.
    [InlineData("aac/sample-kit/external-ms-aac-mono-96k-sinkwriter.m4a", true, "variable")]
    [InlineData("aac/sample-kit/external-nero-rom-aac-22k-vbr-q050.mp4", true, "variable")]
    public void AStreamWithoutAStatedModeSaysWhetherItFits(string name, bool isVbr, string mode)
    {
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), file);
        Assert.Equal(isVbr, report.Streams[0].IsVbr);
        Assert.Equal(mode, Mode(report.Root)!.Value!.ToString());
    }
}
