using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// What turns an AAC LC stream into HE-AAC (SBR data after a channel element in the first block read to its end of an intact frame), and the bound on
// the graph of bitrate over time.
public class AacEvidenceTests
{
    public static TheoryData<int> Seeds => new(Enumerable.Range(0, 300));

    // ffmpeg's AAC LC stream with forty frames of random bytes under the stream's own header after its twentieth: about one random block
    // in fifty reads to its END element with a fill element of SBR data, and a few of those follow a channel element. The stream's first
    // block holds none, which decides it (the fixtures sbr-in-one-block and sbr-in-first-block-only cover the rule with exact counts).
    [Theory]
    [MemberData(nameof(Seeds))]
    public void RandomFramesInsideAnLcStreamLeaveItLc(int seed)
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "ffmpeg-adts.aac"));
        List<byte[]> frames = Frames(source);
        var random = new Random(seed);
        var stream = new MemoryStream();
        int count = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            if (i == 20)
            {
                for (int j = 0; j < 40; j++)
                {
                    byte[] frame = new byte[random.Next(60, 400)];
                    random.NextBytes(frame.AsSpan(7));
                    frames[0].AsSpan(0, 7).CopyTo(frame);
                    frame[3] = (byte)((frame[3] & 0xFC) | (frame.Length >> 11));
                    frame[4] = (byte)(frame.Length >> 3);
                    frame[5] = (byte)(((frame.Length & 7) << 5) | (frame[5] & 0x1F));
                    stream.Write(frame);
                    count++;
                }
            }

            stream.Write(frames[i]);
            count++;
        }

        Report report = Analyzer.CreateDefault().Analyze("garbage.aac", new MemoryStream(stream.ToArray()));

        StreamInfo info = Assert.Single(report.Streams);
        Assert.Equal("AAC LC", info.Codec);
        Assert.Equal(44100, info.SampleRate);
        Assert.Equal(count * 1024L, info.Samples);
    }

    // FAAC and fdkaac streams cut before their first SBR header stay HE-AAC, as ffmpeg, faad2 and fdk-aac decode them, and the finding does not
    // claim that ffmpeg plays the core alone: it takes SBR from the first payload, readable or not.
    [Theory]
    [InlineData("faac-2.2-he-adts.aac", 44100)]
    [InlineData("faac-2.2-he-mono-adts.aac", 48000)]
    [InlineData("fdkaac-he-adts.aac", 44100)]
    public void StreamsCutBeforeTheirFirstSbrHeaderStayHeAac(string name, int rate)
    {
        List<byte[]> frames = Frames(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name)));
        byte[] cut = [.. frames.Skip(1).SelectMany(f => f)];

        Report report = Analyzer.CreateDefault().Analyze("cut.aac", new MemoryStream(cut));

        StreamInfo info = Assert.Single(report.Streams);
        Assert.StartsWith("HE-AAC", info.Codec);
        Assert.Equal(rate, info.SampleRate);
        Finding implicitSbr = Assert.Single(report.Findings, f => f.Code == "aac.implicit-sbr");
        Assert.DoesNotContain("plays the core alone", implicitSbr.Message, StringComparison.Ordinal);
    }

    // The splitting of a long run of counted frames into records that fit a node's length, at frame boundaries.
    [Fact]
    public void RunsAreSplitIntoRecordsThatFit()
    {
        var splitter = new RunSplitter(100);
        var records = new List<(long Offset, long Length, long Frames)>();
        long at = 1000;
        foreach (int length in new[] { 40, 40, 40, 90, 10, 10, 100, 1 })
        {
            if (splitter.Add(at, length) is { } closed)
            {
                records.Add(closed);
            }

            at += length;
        }

        records.Add(splitter.Flush()!.Value);

        Assert.Equal([(1000L, 80L, 2L), (1080L, 40L, 1L), (1120L, 100L, 2L), (1220L, 10L, 1L), (1230L, 100L, 1L), (1330L, 1L, 1L)], records);
        Assert.Null(splitter.Flush());
        Assert.Equal([(5L, 4), (9L, 4), (13L, 2)], RunSplitter.Pieces(5, 10, 4).ToArray());
        Assert.Empty(RunSplitter.Pieces(5, 0));
    }

    // SBR data in one block of ten, not the first, does not make the stream HE-AAC: the first block decides.
    [Theory]
    [InlineData("sbr-in-one-block.aac")]
    [InlineData("sbr-in-three-blocks.aac")]
    public void SbrDataAfterAFirstBlockWithoutItIsReported(string name)
    {
        Report report = Fixtures.AnalyzeMpeg("aac/adts/" + name);

        Assert.Equal("AAC LC", Assert.Single(report.Streams).Codec);
        Assert.Contains(report.Findings, f => f.Code == "aac.sbr-data-sparse");
        Assert.DoesNotContain(report.Findings, f => f.Code == "aac.implicit-sbr");
        Assert.DoesNotContain(report.Findings, f => f.Code == "aac.sbr-inconsistent");
    }

    // SBR data in the first block makes it HE-AAC, however few later blocks hold it; most blocks disagreeing is a warning.
    [Theory]
    [InlineData("sbr-in-first-block-only.aac")]
    [InlineData("sbr-in-first-three-blocks.aac")]
    public void SbrDataInTheFirstBlockDecidesTheStream(string name)
    {
        Report report = Fixtures.AnalyzeMpeg("aac/adts/" + name);

        Assert.Equal("HE-AAC", Assert.Single(report.Streams).Codec);
        Assert.Contains(report.Findings, f => f.Code == "aac.implicit-sbr");
        Assert.Contains(report.Findings, f => f.Code == "aac.sbr-inconsistent" && f.Severity == Severity.Warning);
    }

    // The graph of bitrate over time keeps at most MaxSeconds entries whatever the sample rate; neighbors merge, and what they hold is
    // kept: the bits and the samples of the whole stream.
    [Theory]
    [InlineData(1, 100_000)]
    [InlineData(8000, 1_200_000)]
    public void BitrateGraphIsBoundedWhateverTheSampleRate(int sampleRate, int units)
    {
        var figures = new StreamFigures(sampleRate);
        for (int i = 0; i < units; i++)
        {
            figures.Add(i * 100L, 100, 1024);
        }

        List<Series> series = figures.Series(null, CancellationToken.None);
        Series overTime = series.Single(s => s.Name == "Bitrate Over Time");

        Assert.True(overTime.X.Length <= StreamFigures.MaxSeconds, $"{overTime.X.Length} entries");
        // Every unit has 100 bytes over 1024 samples: each entry that holds a unit has the stream's bitrate.
        double expected = Math.Round(100 * 8.0 * sampleRate / 1024 / 1000, MidpointRounding.ToEven);
        Assert.All(overTime.Values.ToArray().Where(v => v > 0), v => Assert.Equal(expected, v));
        double[] starts = overTime.X.ToArray();
        Assert.Equal(starts.Order(), starts);
    }

    private static List<byte[]> Frames(byte[] data)
    {
        var frames = new List<byte[]>();
        for (int at = 0; at + 7 <= data.Length;)
        {
            int length = ((data[at + 3] & 3) << 11) | (data[at + 4] << 3) | (data[at + 5] >> 5);
            frames.Add(data[at..(at + length)]);
            at += length;
        }

        return frames;
    }
}

// The decision about implicit SBR is taken from the first DecodeFeed.MaxUndecided blocks the decoder is offered; the tally counts the same blocks, the ones a frame declares and does not hold
// (BlockLog.Skip, which the parser calls where it hands the decoder such a block as lost) among them.
public class AacEvidenceBoundTests
{
    [Fact]
    public void ARefusalOfAnotherObjectTypeNamesWhatIsDecoded()
    {
        var config = new AacConfig { ObjectType = 3, CoreSampleRate = 44100, ChannelConfiguration = 2, CoreFrameLength = 1024 };

        Assert.Equal("Only AAC Main, LC and LTP, ER AAC LC, LTP, LD and ELD, and Extended HE-AAC are decoded", BlockLog.Refusal(config));
    }

    private static BlockLog Log() => new(new StreamSetup(new AacConfig { ObjectType = 2, CoreSampleRate = 44100, ChannelConfiguration = 2, CoreFrameLength = 1024 }), new FindingCollector());

    private static readonly BlockResult Block = new(true, 8, 0, true, false, null, true);

    [Theory]
    [InlineData(0, 31, true)]
    [InlineData(0, 32, false)]
    [InlineData(24, 7, true)]
    [InlineData(24, 8, false)]
    [InlineData(31, 0, true)]
    public void BlocksSkippedBeforeABlockCountTowardTheBoundOfTheDecision(int skipped, int index, bool counts)
    {
        BlockLog log = Log();
        for (int i = 0; i < skipped; i++)
        {
            log.Skip();
        }

        log.AddEvidence(Block, index);

        Assert.Equal(counts ? 1 : 0, log.Tally.EvidenceBlocks);
        Assert.Equal(counts, log.Tally.IsSbrEvident);
    }

    [Fact]
    public void BlocksSkippedAfterABlockInItsFrameDoNotMoveIt()
    {
        BlockLog log = Log();
        log.Skip();
        int skippedBefore = log.Skipped;
        for (int i = 0; i < 3; i++)
        {
            log.Skip();
        }

        log.AddEvidence(Block, 27, skippedBefore);

        Assert.Equal(1, log.Tally.EvidenceBlocks);
    }

    // ISO/IEC 14496-3 1.6.6.3: a single channel with SBR is decoded to two channels unless PS is signaled absent, with PS applied from whatever block its data starts in.
    [Fact]
    public void ASingleChannelWithSbrCarriesTwoChannelsOnlyWhereParametricStereoDataIsSignaledOrFound()
    {
        var mono = new AacConfig { ObjectType = 2, CoreSampleRate = 22050, ChannelConfiguration = 1, Channels = 1, CoreFrameLength = 1024, Sbr = true, PsFound = false };

        // The stream's channels are the coded ones; the decoder's two output channels are DecodeFeed's.
        Assert.Equal(1, mono.OutputChannels);
        Assert.Equal("HE-AAC", mono.Codec);
        Assert.Equal(2, (mono with { Ps = true }).OutputChannels);
        Assert.Equal("HE-AAC v2", (mono with { PsFound = true }).Codec);
        Assert.Equal("Parametric stereo", (mono with { PsFound = true }).ChannelMode);
        Assert.Equal(1, (mono with { Ps = false }).OutputChannels);
        Assert.Equal(3, (mono with { Channels = 3, ChannelConfiguration = 4 }).OutputChannels);
        Assert.Equal(3, (mono with { Channels = 3, ChannelConfiguration = 4, PsFound = true }).OutputChannels);
    }

    // The configuration, not the access units, says that the second channel comes from low delay MPEG Surround parameters alone.
    [Fact]
    public void LowDelayMpegSurroundReadsParametricStereoWhereNoAccessUnitIsRead()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac/xaac-eld-v2-44-512.m4a"));
        int mdat = data.AsSpan().IndexOf("mdat"u8);
        data.AsSpan(mdat + 4, BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(mdat - 4)) - 8).Clear();

        StreamInfo stream = Analyzer.CreateDefault().Analyze("zeroed.m4a", new MemoryStream(data)).Streams.Single();

        Assert.Equal("Parametric stereo", stream.ChannelMode);
    }

    // A program config element of one channel pair element reads as the same raw data blocks do in ADTS with channel configuration 2.
    [Theory]
    [InlineData("aac/adts/stereo-coding.aac", "Joint stereo")]
    [InlineData("aac/adts/cbr.aac", "Stereo")]
    public void AChannelPairOfAProgramConfigElementReadsAsInAdts(string blocks, string expected)
    {
        // The ADIF header of aac/adts/adif.aac, up to its first raw data block, then the blocks without their ADTS headers.
        byte[] adif = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac/adts/adif.aac"));
        var data = new List<byte>(adif.AsSpan(0, Fixtures.LoadMpegManifest("aac/adts/adif.aac").GetProperty("units")[0][0].GetInt32()).ToArray());
        byte[] adts = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, blocks));
        for (int at = 0; at < adts.Length;)
        {
            int length = ((adts[at + 3] & 3) << 11) | (adts[at + 4] << 3) | (adts[at + 5] >> 5);
            int header = (adts[at + 1] & 1) != 0 ? 7 : 9;
            data.AddRange(adts.AsSpan(at + header, length - header));
            at += length;
        }

        Assert.Equal(expected, Fixtures.AnalyzeMpeg(blocks).Streams.Single().ChannelMode);
        Assert.Equal(expected, Analyzer.CreateDefault().Analyze("blocks.aac", new MemoryStream([.. data])).Streams.Single().ChannelMode);
    }

    [Fact]
    public void ParametricStereoThatStartsInTheSecondHalfOfAStreamMakesItHeAacV2()
    {
        var tally = new CodingTally { EvidenceBlocks = 106, PsEvidenceBlocks = 53, FirstBlockHasSbr = true };

        Assert.True(tally.IsPsEvident);
    }
}
