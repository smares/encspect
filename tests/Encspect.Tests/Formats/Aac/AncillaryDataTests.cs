using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// MPEG4_ancillary_data (ISO/IEC 14496-3:2019 Table 4.12, 4.5.2.14) on hand-built bytes.
public class AncillaryDataTests
{
    private sealed class Bits
    {
        private readonly List<bool> _bits = [];

        public Bits Put(int width, long value)
        {
            for (int i = width - 1; i >= 0; i--)
            {
                _bits.Add(((value >> i) & 1) != 0);
            }

            return this;
        }

        public byte[] ToBytes()
        {
            var bytes = new byte[(_bits.Count + 7) / 8];
            for (int i = 0; i < _bits.Count; i++)
            {
                if (_bits[i])
                {
                    bytes[i / 8] |= (byte)(0x80 >> (i % 8));
                }
            }

            return bytes;
        }
    }

    // The sync, bs_info and the five status bits: levels, extension, compression, coarse and fine.
    private static Bits Header(int type = 3, int dolby = 0, int presentation = 0, int stereo = 0, params int[] status)
    {
        Bits b = new Bits().Put(8, 0xBC).Put(2, type).Put(2, dolby).Put(2, presentation).Put(1, stereo).Put(1, 0).Put(3, 0);
        for (int i = 0; i < 5; i++)
        {
            b.Put(1, i < status.Length ? status[i] : 0);
        }

        return b;
    }

    [Fact]
    public void ThreeBytesOfStatusBitsAloneAreTheStructure()
    {
        AncillaryData? a = AncillaryData.TryRead(Header().ToBytes());

        Assert.NotNull(a);
        Assert.Equal(24, a.Bits);
        Assert.Equal(-1, a.CenterMixLevel);
        Assert.False(a.HasCompression);
        Assert.Equal(-1, a.SecondSync);
    }

    [Fact]
    public void EveryFieldOfTheCompleteStructureIsRead()
    {
        byte[] data = Header(3, 2, 1, 1, 1, 1, 1, 1, 1)
            .Put(1, 1).Put(3, 2).Put(1, 1).Put(3, 6)
            .Put(7, 0).Put(1, 1).Put(8, 0x4B)
            .Put(16, (2 << 14) | (5 << 9) | (30 << 3) | 7)
            .Put(16, (2 << 14) | (7 << 11) | (24 << 6) | 63)
            .Put(1, 0).Put(1, 1).Put(1, 1).Put(1, 1).Put(4, 0)
            .Put(3, 4).Put(3, 5).Put(2, 0)
            .Put(1, 1).Put(6, 63).Put(1, 0).Put(1, 0).Put(6, 1).Put(1, 0)
            .Put(4, 10).Put(4, 0)
            .Put(8, 0xBD).Put(1, 1).Put(3, 1).Put(3, 2).Put(3, 3).Put(3, 4).Put(3, 5).Put(4, 14).Put(4, 0)
            .ToBytes();

        AncillaryData? a = AncillaryData.TryRead(data);

        Assert.NotNull(a);
        Assert.Equal(data.Length * 8, a.Bits);
        Assert.Equal(2, a.DolbySurroundMode);
        Assert.Equal(1, a.DrcPresentationMode);
        Assert.Equal(1, a.StereoDownmixMode);
        Assert.True(a.IsCenterMixLevelOn);
        Assert.Equal(2, a.CenterMixLevel);
        Assert.Equal(6, a.SurroundMixLevel);
        Assert.True(a.IsCompressionOn);
        Assert.Equal(0x4B, a.CompressionValue);
        Assert.Equal(0xBD, a.SecondSync);
        Assert.Equal(-1575, a.Fields.Single(f => f.Name == "Downmix Gain To 5 Channels").Value);
        Assert.Equal(25, a.Fields.Single(f => f.Name == "Downmix Gain To 2 Channels").Value);
        Assert.Equal(14, a.Fields.Single(f => f.Name == "22.2 LFE Mix Level").Value);
        foreach (string name in new[] { "Downmix C Level", "Downmix D Level", "Downmix E Level", "Downmix F Level", "Downmix G Level" })
        {
            Assert.Contains(a.Fields, f => f.Name == name);
        }
    }

    // 4.5.2.14.2.5: 48.164 - 6.0206 X - 0.4014 Y dB with X the four most significant bits and Y the four least significant.
    [Theory]
    [InlineData(0x00, 481640)]
    [InlineData(0x01, 477626)]
    [InlineData(0x10, 421434)]
    [InlineData(0x4B, 196662)]
    [InlineData(0x80, -8)]
    [InlineData(0xFF, -481660)]
    public void TheCompressionValueIsAGainInTenThousandthsOfADecibel(int value, int expected) =>
        Assert.Equal(expected, AncillaryData.CompressionTenThousandths(value));

    // Table 4.136 and Table 4.137.
    [Fact]
    public void TheLevelsFollowTheirTables()
    {
        Assert.Equal([0, -15, -30, -45, -60, -75, -90, int.MinValue], Enumerable.Range(0, 8).Select(AncillaryData.MixLevelTenths).ToArray());
        Assert.Equal([100, 60, 45, 30, 15, 0, -15, -30, -45, -60, -100, -150, -200, -300, -400, int.MinValue], Enumerable.Range(0, 16).Select(AncillaryData.LfeLevelTenths).ToArray());
        Assert.Equal(1575, AncillaryData.GainHundredths(0, 63));
        Assert.Equal(-25, AncillaryData.GainHundredths(1, 1));
    }

    [Fact]
    public void BytesThatAreNotTheStructureAreNotRead()
    {
        Assert.Null(AncillaryData.TryRead([0xBC, 0xC0]));
        Assert.Null(AncillaryData.TryRead(Header(type: 0).ToBytes()));
        Assert.Null(AncillaryData.TryRead(Header(type: 2).ToBytes()));
        byte[] wrongSync = Header().ToBytes();
        wrongSync[0] = 0xBB;
        Assert.Null(AncillaryData.TryRead(wrongSync));
        Assert.Null(AncillaryData.TryRead(new byte[AncillaryData.MaximumBytes + 1]));
    }

    [Fact]
    public void StatusBitsThatAnnounceMoreThanTheDataHoldsAreNotTheStructure()
    {
        Assert.Null(AncillaryData.TryRead(Header(status: [1]).ToBytes()));
        Assert.Null(AncillaryData.TryRead(Header(status: [0, 0, 1]).Put(8, 0).ToBytes()));
        Assert.Null(AncillaryData.TryRead(Header(status: [0, 0, 0, 1, 1]).Put(16, 0).Put(8, 0).ToBytes()));
        // An extension whose own status bits announce a gain pair that the data lacks.
        Assert.Null(AncillaryData.TryRead(Header(status: [0, 1]).Put(8, 0x20).Put(8, 0).ToBytes()));
    }

    // Decision 7 of docs/design/drc-loudness.md: the second sync and what follows it are read only where the data holds all of it.
    [Fact]
    public void ThePartAfterTheExtensionIsReadOnlyWhereTheDataHoldsIt()
    {
        Assert.Equal(-1, AncillaryData.TryRead(Header().Put(8, 0xBD).ToBytes())!.SecondSync);
        Assert.Equal(0xBD, AncillaryData.TryRead(Header().Put(8, 0xBD).Put(8, 0).ToBytes())!.SecondSync);
        AncillaryData wrong = AncillaryData.TryRead(Header().Put(8, 0xAA).Put(8, 0).ToBytes())!;
        Assert.Equal(0xAA, wrong.SecondSync);
        Assert.DoesNotContain(wrong.Fields, f => f.Name == "HasExtendedDownmixLevels2");
        // The levels of the 22.2 downmix need the whole 32 bits.
        Assert.Equal(-1, AncillaryData.TryRead(Header().Put(8, 0xBD).Put(1, 1).Put(7, 0).ToBytes())!.SecondSync);
    }
}

// The four fixtures of the AAC DRC carriers damaged: whatever bytes change, the analysis ends without an unhandled exception and each finding points to a node of the tree.
public class AacDrcCarrierDamagedInputTests
{
    public static TheoryData<string> Names => new() { "drc-dynamic-range-info", "drc-ancillary-data", "drc-ancillary-data-invalid", "drc-uni-drc", "drc-uni-drc-info", "drc-uni-drc-sbr" };

    private static Report Analyze(byte[] file) => Analyzer.CreateDefault().Analyze("damaged.aac", new MemoryStream(file));

    private static bool Contains(Node tree, Node target) => ReferenceEquals(tree, target) || tree.Children.Any(c => Contains(c, target));

    [Theory]
    [MemberData(nameof(Names))]
    public void EveryByteChangedLeavesFindingsAtNodesOfTheTree(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", name + ".aac"));
        foreach (byte value in new byte[] { 0x00, 0xFF, 0x5A })
        {
            for (int i = 0; i < file.Length; i++)
            {
                byte[] damaged = (byte[])file.Clone();
                damaged[i] = value;
                Report report = Analyze(damaged);

                Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
                foreach (Finding finding in report.Findings)
                {
                    Assert.True(finding.Path is not null, $"The node of {finding.Code} is not in the tree (byte {i} set to {value:X2}).");
                }
            }
        }
    }
}

// The "DRC Gain" and "Compression Gain" series of the hand-built fixtures: a point for each unit that states a gain, at its lowest value, exact to the specification's step.
public class AacDrcSeriesTests
{
    private static Series SeriesOf(string name, string seriesName, out Report report)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", name + ".aac"));
        report = Analyzer.CreateDefault().Analyze(name + ".aac", new MemoryStream(file));
        return report.Streams.Single().Series.Single(s => s.Name == seriesName);
    }

    [Fact]
    public void DynamicRangeInfoGivesItsLowestBandGainOfEachBlockThatCarriesIt()
    {
        Series series = SeriesOf("drc-dynamic-range-info", "DRC Gain", out Report report);

        Assert.Equal("dB", series.Unit);
        Assert.Equal([-10, -2, 0, -6, -4, -1.5, -31.75], series.Values.ToArray());
        Assert.Equal(7, series.X.Length);
        Assert.Equal("Frames With Dynamic Range Gain", series.Anchor!.Name);
        Assert.Contains(report.Findings, f => f.Code == "aac.drc-interpolation-reserved" && f.Path is not null && f.Severity == Severity.Info);
    }

    [Theory]
    [InlineData(1024, 24000, 48000, 2048)]
    [InlineData(1024, 48000, null, 1024)]
    [InlineData(1024, 44100, 44100, 1024)]
    [InlineData(960, 32000, 64000, 1920)]
    [InlineData(1024, 44100, 48000, 1024)]
    [InlineData(1024, 24000, 24000, 1024)]
    public void TheDrcFrameIsTheCoreFrameAtTheRateTheConfigurationStates(int frame, int core, int? rate, int expected) =>
        Assert.Equal(expected, BlockReader.DrcFrameSize(frame, core, rate));

    [Fact]
    public void GainsOfAStreamWithSbrAreReadForTheFrameAtTheRateTheConfigurationStates()
    {
        Series series = SeriesOf("drc-uni-drc-sbr", "DRC Gain", out Report report);

        Assert.Equal(Enumerable.Repeat(-13.25, 12), series.Values.ToArray());
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("aac.drc-", StringComparison.Ordinal));
    }

    [Fact]
    public void TheReadersInformationalFindingsKeepTheirSeverityInAac()
    {
        Report report = Analyzer.CreateDefault().Analyze("drc-uni-drc-info.aac", File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "drc-uni-drc-info.aac")));

        Assert.Equal(Severity.Info, report.Findings.Single(f => f.Code == "aac.drc-reserved-effect").Severity);
        Assert.Equal(Severity.Info, report.Findings.Single(f => f.Code == "aac.drc-config-extension-size").Severity);
        Assert.Equal(Severity.Warning, report.Findings.Single(f => f.Code == "aac.drc-gain-without-config").Severity);
    }

    [Fact]
    public void TheCompressionValueGivesItsGainWhereCompressionIsOn()
    {
        Series series = SeriesOf("drc-ancillary-data", "Compression Gain", out _);

        Assert.Equal("dB", series.Unit);
        Assert.Equal([19.6662, -0.0008, -6.0218, 48.164], series.Values.ToArray());
        Assert.Equal("Compression Gain", series.Anchor!.Name);
    }

    [Fact]
    public void UniDrcGainsAreReadWithTheConfigurationOfTheBlockBefore()
    {
        Series series = SeriesOf("drc-uni-drc", "DRC Gain", out Report report);

        Assert.Equal([-13.25, -13.125, -13.25], series.Values.ToArray());
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("aac.drc-gain-without-config", finding.Code);
        Assert.NotNull(finding.Path);
    }

    // The reserved method definition of the first block's loudnessInfoSet (byte 0x12E of the fixture) ends the set; the gain after it is not at a known position, so it is shown as unread bits.
    [Fact]
    public void AnUnreadableLoudnessInfoSetLeavesNoGainPointForItsBlock()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "drc-uni-drc.aac"));
        file[0x12E] = 0x72;
        Report report = Analyzer.CreateDefault().Analyze("a.aac", new MemoryStream(file));

        Assert.Contains(report.Findings, f => f.Code == "aac.loudness-unreadable");
        Assert.DoesNotContain(report.Findings, f => f.Code == "aac.drc-gain-trailing");
        Series series = report.Streams.Single().Series.Single(s => s.Name == "DRC Gain");
        Assert.DoesNotContain(-15.0, series.Values.ToArray());
        Assert.Equal([-13.25, -13.125, -13.25], series.Values.ToArray());
    }

    // A block that follows no other keeps the stated figures without a series.
    [Fact]
    public void TheDynamicRangeFixtureHasNoCompressionSeries()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "drc-dynamic-range-info.aac"));
        Report report = Analyzer.CreateDefault().Analyze("a.aac", new MemoryStream(file));

        Assert.DoesNotContain(report.Streams.Single().Series, s => s.Name == "Compression Gain");
    }
}
