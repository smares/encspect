using Encspect.Core;
using Encspect.Formats.Aac;

namespace Encspect.Tests.Formats.Aac;

// The uniDrcConfig and loudnessInfoSet readers on hand-built bits (ISO/IEC 23003-4:2025 Tables 57 to 59).
public class MpegDrcReaderTests
{
    private sealed class BitWriter
    {
        private readonly List<bool> _bits = [];

        public BitWriter Put(int width, long value)
        {
            for (int i = width - 1; i >= 0; i--)
            {
                _bits.Add(((value >> i) & 1) != 0);
            }

            return this;
        }

        public BitWriter Append(BitWriter other)
        {
            _bits.AddRange(other._bits);
            return this;
        }

        public int Count => _bits.Count;

        public byte[] ToBytes()
        {
            var bytes = new byte[(_bits.Count + 7) / 8 + 1];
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

    // Two base channels, no downmixes, one basic DRC set with the given effect and no target loudness.
    private static BitWriter Config(int effect, int baseChannels = 2, int extensionType = 0)
    {
        BitWriter w = new BitWriter().Put(1, 0).Put(7, 0).Put(1, 1).Put(3, 0).Put(4, 1).Put(3, 0).Put(6, 0)
            .Put(7, baseChannels).Put(1, 0)
            .Put(6, 1).Put(4, 1).Put(7, 0).Put(1, 0).Put(16, effect);
        if ((effect & 0xC00) == 0)
        {
            w.Put(1, 0);
        }

        w.Put(1, 0);
        if (extensionType == 0)
        {
            return w.Put(1, 0);
        }

        // An extension that declares 8 bits of body (a leveling extension, type 4, has none to read), then the terminator.
        return w.Put(1, 1).Put(4, extensionType).Put(4, 0).Put(4, 7).Put(8, 0).Put(4, 0);
    }

    private static BitWriter Loudness(int method, int system = 1) =>
        new BitWriter().Put(6, 0).Put(6, 1).Put(6, 0).Put(7, 0).Put(1, 0).Put(1, 0).Put(4, 1).Put(4, method).Put(method == 8 ? 2 : method == 7 ? 5 : 8, 100).Put(4, system).Put(2, 1).Put(1, 0);

    private static (MpegDrcConfig Config, Node Parent, List<(Severity, string)> Findings) ReadConfig(byte[] data, int end)
    {
        var f = new BitFields(new MappedBytes(data.AsMemory(), 0));
        var parent = new Node("Root", 0, 0);
        var findings = new List<(Severity, string)>();
        MpegDrcConfig config = MpegDrcReader.ReadConfig(f, end, parent, (s, c, _, _) => findings.Add((s, c)));
        return (config, parent, findings);
    }

    private static (LoudnessInfoSet Set, Node Parent, List<(Severity, string)> Findings) ReadLoudness(byte[] data, int end)
    {
        var f = new BitFields(new MappedBytes(data.AsMemory(), 0));
        var parent = new Node("Root", 0, 0);
        var findings = new List<(Severity, string)>();
        LoudnessInfoSet set = MpegDrcReader.ReadLoudness(f, end, parent, (s, c, _, _) => findings.Add((s, c)));
        return (set, parent, findings);
    }

    [Fact]
    public void AConfigWithOneBasicSetIsReadInFull()
    {
        BitWriter w = Config(0x0001);
        var (config, parent, findings) = ReadConfig(w.ToBytes(), w.Count);

        Assert.True(config.IsComplete);
        Assert.Equal(2, config.BaseChannelCount);
        Assert.Single(config.Instructions);
        Assert.Equal(1, config.Instructions[0].SetId);
        Assert.Empty(findings);
        Assert.Equal("UniDrcConfig", parent.Children[0].Name);
        Assert.All(parent.Children[0].Children, c => Assert.False(string.IsNullOrEmpty(c.Description)));
    }

    [Fact]
    public void ReservedEffectBitsAreReportedAsInfo()
    {
        BitWriter w = Config(0x8000);
        var (config, _, findings) = ReadConfig(w.ToBytes(), w.Count);

        Assert.True(config.IsComplete);
        Assert.Contains((Severity.Info, "aac.drc-reserved-effect"), findings);
    }

    [Fact]
    public void ADuckingEffectCombinedWithOthersIsReported()
    {
        BitWriter w = Config(0x0401);
        var (_, _, findings) = ReadConfig(w.ToBytes(), w.Count);

        Assert.Contains((Severity.Info, "aac.drc-reserved-effect"), findings);
    }

    [Fact]
    public void AnExtensionThatEndsElsewhereThanItsSizeIsInfo()
    {
        BitWriter w = Config(0x0001, extensionType: 4);
        var (config, _, findings) = ReadConfig(w.ToBytes(), w.Count);

        Assert.True(config.IsComplete);
        Assert.Contains((Severity.Info, "aac.drc-config-extension-size"), findings);
    }

    // Two base channels on different gain sets in a version 1 set that does not apply to a downmix (downmixId 0x7F): Table 15 makes two channel groups of them, each with gain modifiers.
    [Fact]
    public void ChannelsOnDifferentGainSetsAreTwoGroupsWhateverTheDownmixId()
    {
        BitWriter body = new BitWriter().Put(1, 0).Put(1, 1).Put(3, 1)
            .Put(4, 1).Put(1, 0).Put(1, 0).Put(1, 0).Put(1, 0).Put(6, 2).Put(6, 2);
        for (int i = 0; i < 2; i++)
        {
            body.Put(2, 0).Put(1, 0).Put(1, 0).Put(1, 0).Put(1, 0).Put(4, 1).Put(1, 0).Put(1, 0);
        }

        body.Put(6, 1)
            .Put(6, 1).Put(4, 0).Put(4, 1).Put(1, 1).Put(7, 127).Put(1, 0).Put(1, 0).Put(16, 1)
            .Put(1, 0).Put(1, 0).Put(1, 0).Put(1, 1).Put(1, 0)
            .Put(6, 1).Put(1, 0).Put(6, 2).Put(1, 0)
            .Put(5, 0).Put(5, 0)
            .Put(1, 0).Put(1, 0);
        BitWriter w = new BitWriter().Put(1, 0).Put(7, 0).Put(1, 0).Put(3, 0).Put(6, 0).Put(7, 2).Put(1, 0).Put(1, 1)
            .Put(4, 2).Put(4, 6).Put(10, body.Count - 1).Append(body).Put(4, 0);
        var f = new BitFields(new MappedBytes(w.ToBytes().AsMemory(), 0));
        var findings = new List<(Severity, string)>();

        MpegDrcConfig config = MpegDrcReader.ReadConfig(f, w.Count, new Node("Root", 0, 0), (s, c, _, _) => findings.Add((s, c)));

        Assert.Empty(findings);
        Assert.True(config.IsComplete);
        Assert.Equal(w.Count, f.Position);
        DrcInstructions set = Assert.Single(config.Instructions);
        Assert.True(set.IsV1);
        Assert.Equal(2, set.ChannelGroups);
    }

    [Fact]
    public void ADuckingEffectWithBothDuckingBitsIsReported()
    {
        BitWriter w = Config(0x0C00);
        var (_, _, findings) = ReadConfig(w.ToBytes(), w.Count);

        Assert.Contains((Severity.Info, "aac.drc-reserved-effect"), findings);
    }

    [Fact]
    public void AVersion2ExtensionIsShownAsASkippedBodyAndReadOn()
    {
        BitWriter w = Config(0x0001, extensionType: 3);
        var (config, parent, findings) = ReadConfig(w.ToBytes(), w.Count);

        Assert.True(config.IsComplete);
        Assert.Empty(findings);
        Node skipped = parent.Children[0].Children.Single(c => c.Name == "UniDrcConfigExtension").Children.Single(c => c.Name == "Skipped Extension");
        Assert.False(string.IsNullOrEmpty(skipped.Description));
    }

    [Fact]
    public void NoBaseChannelsMakeTheConfigUnreadable()
    {
        BitWriter w = Config(0x0001, baseChannels: 0);
        var (config, _, findings) = ReadConfig(w.ToBytes(), w.Count);

        Assert.False(config.IsComplete);
        Assert.Contains((Severity.Warning, "aac.drc-config-unreadable"), findings);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    [InlineData(40)]
    public void ATruncatedConfigIsReportedNotThrown(int bits)
    {
        BitWriter w = Config(0x0001);
        var (config, _, findings) = ReadConfig(w.ToBytes(), bits);

        Assert.False(config.IsComplete);
        Assert.Contains((Severity.Warning, "aac.drc-config-unreadable"), findings);
    }

    [Fact]
    public void ALoudnessMeasurementIsReadWithItsSystemAndReliability()
    {
        BitWriter w = Loudness(1);
        var (set, parent, findings) = ReadLoudness(w.ToBytes(), w.Count);

        Assert.Empty(findings);
        LoudnessInfo info = Assert.Single(set.Infos);
        LoudnessMeasurement m = Assert.Single(info.Measurements);
        Assert.Equal(1, m.Method);
        Assert.Equal(-57.75 + 100 / 4.0, m.Value);
        Assert.Equal(1, m.System);
        Assert.Equal(1, m.Reliability);
        Assert.Equal("LoudnessInfoSet", parent.Children[0].Name);
    }

    [Fact]
    public void AReservedMeasurementMethodStopsTheSet()
    {
        BitWriter w = Loudness(12);
        var (_, _, findings) = ReadLoudness(w.ToBytes(), w.Count);

        Assert.Contains((Severity.Warning, "aac.loudness-reserved-method"), findings);
        Assert.Contains((Severity.Warning, "aac.loudness-unreadable"), findings);
    }

    [Fact]
    public void AReservedMeasurementSystemIsReportedAndReadOn()
    {
        BitWriter w = Loudness(1, system: 9);
        var (set, _, findings) = ReadLoudness(w.ToBytes(), w.Count);

        Assert.Contains((Severity.Warning, "aac.loudness-reserved-system"), findings);
        Assert.DoesNotContain(findings, f => f.Item2 == "aac.loudness-unreadable");
        Assert.Single(set.Infos);
    }

    [Fact]
    public void AVersionOneEntryKeepsItsEqSetAndItsTruePeaksReservedSystemIsReported()
    {
        // No entries of version 0, then extension type 1 of 55 bits: one track entry of DRC set 0, EQ set 5 and downmix 0 with a true peak of system 9 and no measurement.
        BitWriter w = new BitWriter().Put(6, 0).Put(6, 0).Put(1, 1).Put(4, 1).Put(4, 4).Put(8, 54)
            .Put(6, 0).Put(6, 1).Put(6, 0).Put(6, 5).Put(7, 0).Put(1, 0).Put(1, 1).Put(12, 640).Put(4, 9).Put(2, 1).Put(4, 0).Put(4, 0);
        var (set, _, findings) = ReadLoudness(w.ToBytes(), w.Count);

        LoudnessInfo info = Assert.Single(set.Infos);
        Assert.Equal((5, 9, 0.0), (info.EqSetId, info.TruePeakSystem, info.TruePeak));
        Assert.Equal([(Severity.Warning, "aac.loudness-reserved-system")], findings);
    }

    [Fact]
    public void ATruncatedLoudnessSetIsReportedNotThrown()
    {
        BitWriter w = Loudness(1);
        var (_, _, findings) = ReadLoudness(w.ToBytes(), 30);

        Assert.Contains((Severity.Warning, "aac.loudness-unreadable"), findings);
    }
}
