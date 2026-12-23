using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// Bitrate Mode of AAC without a stated mode: constant where the access units' sizes fit a constant rate within the decoder's bit reservoir (ISO/IEC 14496-3 4.5.3).
public class AacConstantRateTests
{
    // The access unit sizes in bytes of three encodes outside the fixtures. The first: a constant-bitrate encode of the Windows AAC encoder (mfAACEnc.dll
    // 6.2.26100.7309, AAC LC, stereo), 394 access units.
    private static readonly int[] WindowsCbr =
    [
        596, 590, 549, 532, 483, 481, 464, 445, 445, 417, 414, 393, 396, 386, 428, 400, 389, 399, 383, 389, 385, 407, 388, 409, 410, 420, 416, 421, 425, 403, 422, 411, 419, 426,
        417, 418, 421, 423, 417, 441, 436, 420, 420, 414, 413, 429, 424, 433, 429, 442, 425, 444, 414, 434, 425, 434, 417, 425, 420, 434, 429, 420, 426, 424, 430, 416, 430, 414,
        422, 426, 431, 440, 417, 421, 443, 443, 423, 415, 423, 431, 422, 427, 428, 439, 415, 435, 423, 424, 431, 430, 413, 440, 413, 443, 430, 441, 417, 416, 423, 409, 408, 448,
        401, 435, 454, 431, 442, 428, 423, 386, 434, 404, 448, 452, 423, 460, 404, 591, 407, 409, 380, 419, 443, 430, 420, 410, 476, 405, 438, 424, 405, 433, 424, 404, 386, 657,
        423, 398, 404, 388, 395, 433, 400, 407, 413, 448, 410, 433, 461, 410, 451, 420, 433, 383, 438, 418, 457, 448, 448, 419, 383, 629, 381, 430, 413, 412, 416, 510, 530, 395,
        390, 398, 399, 352, 395, 390, 389, 410, 395, 416, 419, 450, 430, 451, 412, 407, 408, 423, 416, 420, 429, 428, 438, 453, 426, 440, 429, 433, 397, 463, 409, 422, 435, 530,
        408, 394, 408, 445, 434, 389, 404, 431, 412, 442, 423, 528, 417, 393, 386, 411, 511, 422, 428, 524, 389, 406, 386, 388, 405, 428, 427, 409, 415, 410, 477, 429, 416, 438,
        406, 412, 410, 415, 420, 485, 118, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426,
        427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 427, 427, 426, 645, 571, 540, 519, 496, 482, 474,
        461, 445, 450, 427, 429, 410, 407, 408, 428, 413, 402, 404, 387, 388, 380, 397, 384, 378, 397, 419, 406, 401, 402, 399, 416, 412, 416, 419, 413, 414, 414, 420, 409, 438,
        431, 419, 418, 414, 412, 427, 423, 439, 439, 426, 423, 435, 421, 414, 426, 426, 425, 425, 425, 424, 423, 426, 418, 431, 424, 434, 431, 425, 421, 420, 428, 435, 427, 424,
        440, 421, 422, 438, 421, 425, 433, 425, 430, 430, 429, 423, 415, 418, 423, 435, 437, 421, 416, 469,
    ];

    // Windows' AAC encoder with its variable bitrate switch, stereo 44.1 kHz.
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

    // FFmpeg 9.1's native encoder at a constant 96 kbit/s on a signal that starts with digital silence, which it does not fill to the rate.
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
    public void AStreamOf199AccessUnitsIsTooShortAndOneOf200IsJudged()
    {
        Assert.False(Fits(Config(2, 2), Flat(199, 300)));
        Assert.True(Fits(Config(2, 2), Flat(200, 300)));
    }

    // Two units of the first need a buffer of 6,143.2 bits and two of the second one of 6,144.8, so a mono stream's 6,144 bits are told from 6,143 and 6,145.
    [Fact]
    public void AMonoStreamsBufferIs6144Bits()
    {
        Assert.True(Fits(Config(1, 1), TwoLarge(427, 478, at: 86, apart: 6)));
        Assert.False(Fits(Config(1, 1), TwoLarge(513, 401, at: 60, apart: 9)));
    }

    private static int[] TwoLarge(int first, int second, int at, int apart)
    {
        int[] sizes = Flat(200, 100);
        sizes[at] = first;
        sizes[at + apart] = second;
        return sizes;
    }

    [Fact]
    public void ParametricStereoCountsItsMonoCore() =>
        Assert.Equal(1, AacCodecParser.BufferChannels(Config(1, 1) with { Sbr = true, Ps = true }));

    // Scalable, BSAC, CELP and USAC: their buffers are not the one of 4.5.3.1.
    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(22)]
    [InlineData(42)]
    public void AnObjectTypeWithoutThatBufferIsNotJudged(int objectType) =>
        Assert.False(Fits(Config(2, 2) with { ObjectType = objectType }, Flat(200, 300)));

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
        int[] sizes = Flat(200, 100);
        sizes[100] = 1000;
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
        // Both are shorter than the rule needs, so the arithmetic is asked directly.
        Assert.False(ConstantRate.Fits(WindowsVbr.Length, i => 8L * WindowsVbr[i], 12288, default));
        Assert.False(ConstantRate.Fits(FfmpegSilentStart.Length, i => 8L * FfmpegSilentStart[i], 12288, default));
    }

    // Sizes that differ and fit a constant rate, and sizes that fit none.
    private static readonly int[] Fitting = [.. Enumerable.Range(0, 200).Select(i => i % 2 == 0 ? 196 : 204)];
    private static readonly int[] NotFitting = [.. Flat(100, 200), .. Flat(100, 600)];

    // A silent AAC LC stereo access unit of the given size: the elements of Mp4Builder.AacUnit and zeros.
    private static byte[] Unit(int size) => [.. Mp4Builder.AacUnit().Take(6), .. new byte[Math.Max(0, size - 6)]];

    private static byte[] Entry(string format = "mp4a", params byte[][] children)
    {
        // As Mp4Builder.AacEntry, with an avgBitrate of 128,000, which states no mode.
        byte[] esds = Mp4Builder.FullBox("esds", [0x03, 25, 0, 1, 0, 0x04, 17, 0x40, 0x15, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0xF4, 0, 0x05, 2, 0x12, 0x10, 0x06, 1, 2]);
        return Mp4Builder.Box(format, [new byte[6], [0, 1], new byte[8], [0, 2, 0, 16, 0, 0, 0, 0, 0xAC, 0x44, 0, 0], esds, .. children]);
    }

    // An MP4 of one track of these access units in one chunk. A missing unit is one in a chunk of its own past the end of the file, in front of the others; a cut one is a
    // last sample that the media data ends inside.
    private static byte[] Movie(int[] sizes, byte[]? entry = null, int entries = 1, byte[]? userData = null, bool isFirstUnitMissing = false, bool isLastUnitCut = false)
    {
        byte[] mdat = [.. sizes.SelectMany(Unit)];
        int[] listed = [.. isFirstUnitMissing ? [200] : Array.Empty<int>(), .. sizes];
        if (isLastUnitCut)
        {
            listed[^1] += 50;
        }

        return Mp4Builder.FileWithMoov(payload =>
        {
            byte[] chunks = isFirstUnitMissing
                ? Mp4Builder.FullBox("stsc", Mp4Builder.U32(2), Mp4Builder.U32(1), Mp4Builder.U32(1), Mp4Builder.U32(1), Mp4Builder.U32(2), Mp4Builder.U32(sizes.Length), Mp4Builder.U32(1))
                : Mp4Builder.Stsc(sizes.Length);
            byte[] trak = Mp4Builder.Trak(1, entry ?? Entry(), Mp4Builder.Stts(listed.Length, 1024), chunks, Mp4Builder.Sizes(listed),
                Mp4Builder.ChunkOffsets(isFirstUnitMissing ? [100_000_000, payload] : [payload]));
            trak[trak.AsSpan().IndexOf("stsd"u8) + 11] = (byte)entries;
            return Mp4Builder.Join(trak, userData ?? []);
        }, mdat);
    }

    private static (bool IsVbr, Report Report) Analyze(byte[] file)
    {
        using var stream = new MemoryStream(file);
        Report report = Analyzer.CreateDefault().Analyze("probe.m4a", stream);
        return (Assert.Single(report.Streams).IsVbr, report);
    }

    [Fact]
    public void AnMp4WhoseSizesFitReadsConstantAndOneWhoseSizesDoNotReadsVariable()
    {
        Assert.False(Analyze(Movie(Fitting)).IsVbr);
        (bool isVbr, Report report) = Analyze(Movie(NotFitting));
        Assert.True(isVbr);
        Assert.Contains("fit no constant rate", Mode(report.Root)!.Description, StringComparison.Ordinal);
        Assert.Contains("too few", Mode(Analyze(Movie(Fitting[..199])).Report.Root)!.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a gap")]
    [InlineData("an empty packet")]
    [InlineData("a cut packet")]
    [InlineData("encryption")]
    public void NoDecisionIsMadeOver(string what)
    {
        byte[] protection = Mp4Builder.Box("sinf", Mp4Builder.Box("frma", "mp4a"u8.ToArray()), Mp4Builder.FullBox("schm", "cenc"u8.ToArray(), Mp4Builder.U32(0x10000)),
            Mp4Builder.Box("schi", Mp4Builder.FullBox("tenc", [0, 0, 1, 8], new byte[16])));
        byte[] file = what switch
        {
            "a gap" => Movie(Fitting, isFirstUnitMissing: true),
            "an empty packet" => Movie([.. Fitting[..100], 0, .. Fitting[100..]]),
            "a cut packet" => Movie(Fitting, isLastUnitCut: true),
            _ => Movie(Fitting, Entry("enca", protection)),
        };
        (bool isVbr, Report report) = Analyze(file);
        if (what == "encryption")
        {
            // No access unit of an encrypted track is read, so there is no statistic at all.
            Assert.Null(Mode(report.Root));
        }
        else
        {
            Assert.True(isVbr);
        }
    }

    // The units are read with the first description's configuration, and the decision follows it.
    [Fact]
    public void ATrackOfTwoSampleDescriptionsIsJudgedByItsUnits() =>
        Assert.False(Analyze(Movie(Fitting, Mp4Builder.Join(Entry(), Entry()), entries: 2)).IsVbr);

    // Apple's Encoding Params state the mode, constant for acbf 0, whatever the sizes say.
    [Fact]
    public void EncodingParamsThatStateAConstantRateWinOverTheSizes()
    {
        byte[] parameters = [.. "vers"u8, 0, 0, 0, 1, .. "acbf"u8, 0, 0, 0, 0];
        byte[] item = Mp4Builder.Box("----", Mp4Builder.FullBox("mean", "com.apple.iTunes"u8.ToArray()), Mp4Builder.FullBox("name", "Encoding Params"u8.ToArray()),
            Mp4Builder.Box("data", Mp4Builder.U32(0), Mp4Builder.U32(0), parameters));
        byte[] userData = Mp4Builder.Box("udta", Mp4Builder.FullBox("meta", Mp4Builder.FullBox("hdlr", new byte[4], "mdir"u8.ToArray(), new byte[13]), Mp4Builder.Box("ilst", item)));
        Assert.False(Analyze(Movie(NotFitting, userData: userData)).IsVbr);
    }

    // Containers give ADTS frames no configuration today; a container that states a constant rate over frames that all signal a variable one does not hide them.
    [Theory]
    [InlineData(StreamFigures.Variable, true)]
    [InlineData(100, false)]
    public void AdtsFramesThatAllSignalAVariableRateWinOverAStatedConstantOne(int fullness, bool isVbr)
    {
        var figures = new StreamFigures(44100) { StatedVariable = false };
        for (int i = 0; i < 3; i++)
        {
            figures.Add(i * 200, 200, 1024);
            figures.SetFullness(fullness);
        }

        Assert.Equal(isVbr, figures.IsVariable);
    }

    [Fact]
    public void TheTextReportShowsTheMode()
    {
        (_, Report report) = Analyze(Movie(Fitting));
        using var text = new StringWriter();
        ReportTextWriter.Write(report, text, showOffsets: false);
        Assert.Contains("Bitrate Mode: constant", text.ToString(), StringComparison.Ordinal);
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
