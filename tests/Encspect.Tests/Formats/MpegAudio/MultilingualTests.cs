using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The multilingual channels of the MPEG-2 multichannel extension (docs/formats/mpeg-audio.md, "Multilingual channels") where the frames or the files are damaged or
// incomplete. The fixtures' own reports are in ExtensionBitstreamTests.
public class MultilingualTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "extension", name));

    private static Report Analyze(byte[] main, byte[]? extension = null, VorbisStreams.RecordingSink? sink = null) =>
        Analyzer.CreateDefault().Analyze("test.mp2", new MemoryStream(main), new AnalysisOptions
        {
            Companions = extension is null ? CompanionSource.None : CompanionSource.From(_ => new MemoryStream(extension)),
            Decoding = new DecodeOptions { Output = stream => stream.CodecId == "mpeg-multilingual" ? sink : null },
        });

    private static StreamInfo MultilingualStream(Report report) => report.Streams.Single(s => s.Codec == "MPEG-2 multilingual Layer II");

    // Without the extension bitstream the data that continue in it are absent, not too long: the extension's own finding says so.
    [Fact]
    public void FramesWhoseExtensionIsMissingAreLostWithoutBeingCalledTooLong()
    {
        Report report = Analyze(Fixture("philips-ml-7.mp2"));

        StreamInfo stream = MultilingualStream(report);
        Assert.Equal(stream.Samples, stream.LostSamples);
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.extension-unchecked");
        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.multilingual-too-long");
    }

    [Fact]
    public void AStreamWhoseEveryFrameWasLostSaysSo()
    {
        Report report = Analyzer.CreateDefault().Analyze("test.mp2", new MemoryStream(Fixture("philips-ml-7.mp2")),
            new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } });

        StreamInfo stream = MultilingualStream(report);
        StreamMeasurements measurements = stream.Measurements!;
        Assert.Equal(MeasurementStatus.NotPossible, measurements.Status);
        Assert.Equal("every frame's data were lost", measurements.Reason);
        Assert.Equal((stream.Samples, 7), (measurements.LostSamples, measurements.Channels));
    }

    // Damage in the base allocation moves the multichannel header, which then states anything: a frame whose CRC fails must not change the configuration or the
    // multilingual channels that the other frames state.
    [Fact]
    public void ADamagedAllocationCostsItsFrameAndNotTheStreams()
    {
        byte[] intact = Fixture("philips-ml-1.mp2");
        int frameBytes = intact.Length / 16;
        var random = new Random(1);
        var changed = new List<int>();
        for (int k = 0; k < 2000; k++)
        {
            byte[] damaged = [.. intact];
            int frame = 1 + random.Next(15);
            for (int flips = 1 + random.Next(30); flips > 0; flips--)
            {
                damaged[(frame * frameBytes) + 6 + random.Next(24)] ^= (byte)(1 << random.Next(8));
            }

            Report report = Analyzer.CreateDefault().Analyze("test.mp2", new MemoryStream(damaged));
            if (report.Findings.Any(f => f.Code is "mpeg-audio.multilingual-not-decoded" or "mpeg-audio.multichannel-configuration-changes"))
            {
                changed.Add(k);
            }
        }

        Assert.Empty(changed);
    }

    // The span after a lost first frame is withheld as after any other.
    [Fact]
    public void WhatFollowsALostFirstFrameIsWithheld()
    {
        byte[] intact = Fixture("philips-ml-1.mp2");
        Node crc = Fixtures.Resolve(Analyzer.CreateDefault().Analyze("test.mp2", new MemoryStream(intact)).Root, "MPEG Audio/Frame[0]/Multichannel/CRC").Single();
        byte[] damaged = [.. intact];
        damaged[crc.Offset + 1] ^= 0x08;
        var sink = new VorbisStreams.RecordingSink();

        Report report = Analyze(damaged, sink: sink);

        Assert.Equal(1152, MultilingualStream(report).LostSamples);
        Assert.Equal(1152 + 480, sink.Blocks[0].Position);
    }

    // The frame nodes of the fixtures whose goldens leave the frames out: the multilingual data of every frame, each part with an entry per channel that has one, in
    // the tree its bytes lie in, the main file's or the extension bitstream's.
    [Theory]
    [InlineData("philips-ml-1", 1)]
    [InlineData("philips-ml-7", 7)]
    [InlineData("philips-ml-2-441", 2)]
    [InlineData("philips-ml-2-16", 2)]
    public void EveryFrameShowsItsMultilingualData(string name, int channels)
    {
        string companion = Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "extension", $"{name}-ext.ext");

        Report report = Analyze(Fixture($"{name}.mp2"), File.Exists(companion) ? File.ReadAllBytes(companion) : null);

        List<Node> data = [.. report.Companions.Select(c => c.Report.Root).Prepend(report.Root).SelectMany(Walk).Where(n => n.Name == "Multilingual Data")];
        Assert.True(data.Count >= 16, $"{data.Count} nodes");
        Assert.All(data, n => Assert.False(string.IsNullOrEmpty(n.Description)));
        Assert.Contains(data, n => n.Children.Any(c => c.Name == "Bit Allocation"));
        Assert.All(data.SelectMany(n => n.Children).Where(c => c.Name == "Bit Allocation").SelectMany(c => c.Children), subband => Assert.InRange(subband.Children.Count, 1, channels));
    }

    private static IEnumerable<Node> Walk(Node node) => node.Children.SelectMany(Walk).Prepend(node);
}
