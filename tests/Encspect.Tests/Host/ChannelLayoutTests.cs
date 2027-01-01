using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Formats.Dts;
using Encspect.Formats.DtsHd;
using Encspect.Formats.Mp4;
using Encspect.Host;

using Ac3Program = Encspect.Formats.Ac3.Program;
using TrueHdTables = Encspect.Formats.TrueHd.Tables;

namespace Encspect.Tests.Host;

// The speakers each format's streams report (StreamInfo.ChannelLayout), their common names, and how
// the summary and the CSV show them.
public class ChannelLayoutTests
{
    private const Speaker C = Speaker.FrontCenter;
    private const Speaker L = Speaker.FrontLeft;
    private const Speaker R = Speaker.FrontRight;
    private const Speaker Lfe = Speaker.LowFrequency;
    private const Speaker Bl = Speaker.BackLeft;
    private const Speaker Br = Speaker.BackRight;
    private const Speaker Sl = Speaker.SideLeft;
    private const Speaker Sr = Speaker.SideRight;
    private const Speaker Bc = Speaker.BackCenter;
    private const Speaker X = Speaker.Discrete;

    [Fact]
    public void NamesFollowTheSpeakersNotTheirOrder()
    {
        Assert.Equal("mono", ChannelLayouts.CommonName([C]));
        Assert.Equal("stereo", ChannelLayouts.CommonName([R, L]));
        Assert.Equal("5.1", ChannelLayouts.CommonName([C, L, R, Bl, Br, Lfe]));
        Assert.Equal("5.1", ChannelLayouts.CommonName([L, R, C, Lfe, Sl, Sr]));
        Assert.Equal("quadraphonic", ChannelLayouts.CommonName([L, R, Bl, Br]));
        Assert.Equal("7.1", ChannelLayouts.CommonName([C, L, R, Sl, Sr, Bl, Br, Lfe]));
        Assert.Equal("7.1 (wide)", ChannelLayouts.CommonName([C, Speaker.FrontLeftOfCenter, Speaker.FrontRightOfCenter, L, R, Bl, Br, Lfe]));
        Assert.Equal("22.2", ChannelLayouts.CommonName(AacTables.Layout(13)!));

        // MPEG-2's 2/1, dual channel and a speaker named twice have no common name.
        Assert.Null(ChannelLayouts.CommonName([L, R, Bc]));
        Assert.Null(ChannelLayouts.CommonName([X, X]));
        Assert.Null(ChannelLayouts.CommonName([L, L]));
    }

    [Fact]
    public void DescriptionsWriteEverySpeakerOut()
    {
        Assert.Equal("5.1 (front center, front left, front right, back left, back right, LFE)", ChannelLayouts.Describe([C, L, R, Bl, Br, Lfe]));
        Assert.Equal("front left, front right, back center", ChannelLayouts.Describe([L, R, Bc]));
        Assert.Equal("discrete, discrete", ChannelLayouts.Describe(ChannelLayouts.Discrete(2)));
        Assert.All(Enum.GetValues<Speaker>(), s => Assert.DoesNotMatch("^[A-Z]{1,2}$|LS|RS|FL|FR", ChannelLayouts.Name(s)));
        Assert.True(ChannelLayouts.HaveSameSpeakers([C, L, R, Bl, Br, Lfe], [L, R, C, Lfe, Bl, Br]));
        Assert.False(ChannelLayouts.HaveSameSpeakers([C, L, R, Bl, Br, Lfe], [L, R, C, Lfe, Sl, Sr]));
    }

    // ISO/IEC 14496-3 Table 1.23, in the order of the elements.
    [Theory]
    [InlineData(1, new[] { C })]
    [InlineData(2, new[] { L, R })]
    [InlineData(3, new[] { C, L, R })]
    [InlineData(4, new[] { C, L, R, Bc })]
    [InlineData(5, new[] { C, L, R, Bl, Br })]
    [InlineData(6, new[] { C, L, R, Bl, Br, Lfe })]
    [InlineData(7, new[] { C, Speaker.FrontLeftOfCenter, Speaker.FrontRightOfCenter, L, R, Bl, Br, Lfe })]
    [InlineData(11, new[] { C, L, R, Sl, Sr, Bc, Lfe })]
    [InlineData(12, new[] { C, L, R, Sl, Sr, Bl, Br, Lfe })]
    [InlineData(14, new[] { C, L, R, Bl, Br, Lfe, Speaker.TopFrontLeft, Speaker.TopFrontRight })]
    public void AacChannelConfigurations(int configuration, Speaker[] expected)
    {
        Assert.Equal(expected, AacTables.Layout(configuration));
        Assert.Equal(AacTables.Channels(configuration), expected.Length);
    }

    // The 110-degree pair is the side pair beside the rear center, as in configuration 12.
    [Fact]
    public void UsacPositionsNameTheSurroundPairBesideTheRearCenterSide()
    {
        Assert.Equal(AacTables.Layout(11), AacTables.UsacPositions([2, 0, 1, 4, 5, 10, 3]));
        Assert.Equal(AacTables.Layout(5), AacTables.UsacPositions([2, 0, 1, 4, 5]));
        // Side direct speakers (11 to 14) already hold the side names: the surround pair stays at the back, so no speaker is named twice.
        Assert.Equal([C, L, R, Bl, Br, Bc, Sl, Sr], AacTables.UsacPositions([2, 0, 1, 4, 5, 10, 11, 12]));
        Assert.Equal([C, L, R, Bl, Br, Bc, Sl, Sr], Mp4Parser.FromPositions([2, 0, 1, 4, 5, 10, 11, 12]));
    }

    [Fact]
    public void AacReservedConfigurationsHaveNoLayout()
    {
        Assert.Equal(24, AacTables.Layout(13)!.Count);
        Assert.All(new[] { 0, 8, 9, 10, 15 }, c => Assert.Null(AacTables.Layout(c)));
        Assert.Equal([X, X], AacTables.UsacLayout(8));
        Assert.Equal([L, R, Bc], AacTables.UsacLayout(9));
        Assert.Equal([L, R, Sl, Sr, Bl, Br], AacTables.UsacPositions([0, 1, 4, 5, 8, 9]));
        Assert.Equal([L, R, Bl, Br, X], AacTables.UsacPositions([0, 1, 4, 5, 31]));
    }

    [Fact]
    public void ParametricStereoGivesStereoFromAMonoCore()
    {
        var mono = new AacConfig { ObjectType = 2, CoreSampleRate = 22050, ChannelConfiguration = 1, Channels = 1, CoreFrameLength = 1024, Sbr = true };
        Assert.Equal([C], mono.OutputLayout);
        Assert.Equal([L, R], (mono with { Ps = true }).OutputLayout);
    }

    // The program config element's lists: front from the center outward, side from front to back,
    // back from the sides to the center, then the LFE elements.
    [Theory]
    [InlineData(new[] { false, true }, new bool[0], new[] { true, false }, 1, new[] { C, L, R, Bl, Br, Bc, Lfe })]
    [InlineData(new[] { false, true }, new bool[0], new[] { true, false }, 0, new[] { C, L, R, Bl, Br, Bc })]
    [InlineData(new[] { false, true }, new[] { true }, new[] { false }, 0, new[] { C, L, R, Sl, Sr, Bc })]
    [InlineData(new[] { false, true }, new bool[0], new[] { true, true, false }, 0, new[] { C, L, R, Sl, Sr, Bl, Br, Bc })]
    [InlineData(new[] { false, true }, new[] { true }, new bool[0], 1, new[] { C, L, R, Sl, Sr, Lfe })]
    [InlineData(new[] { false, true }, new[] { true }, new[] { true, false }, 1, new[] { C, L, R, Sl, Sr, Bl, Br, Bc, Lfe })]
    [InlineData(new[] { true, true }, new bool[0], new bool[0], 0, new[] { Speaker.FrontLeftOfCenter, Speaker.FrontRightOfCenter, L, R })]
    [InlineData(new[] { false, true }, new bool[0], new[] { true, true }, 1, new[] { C, L, R, Sl, Sr, Bl, Br, Lfe })]
    [InlineData(new[] { false, true }, new[] { true }, new[] { true }, 2, new[] { C, L, R, Sl, Sr, Bl, Br, Lfe, Speaker.LowFrequency2 })]
    [InlineData(new[] { true, false }, new[] { false }, new bool[0], 0, new[] { L, R, X, X })]
    // Single channel elements pair up (13818-7 8.5.3.2); true is a channel pair element.
    [InlineData(new[] { false, false }, new bool[0], new bool[0], 0, new[] { L, R })]
    [InlineData(new[] { false, false, false }, new bool[0], new bool[0], 0, new[] { C, L, R })]
    [InlineData(new[] { false, true }, new bool[0], new[] { false, false }, 0, new[] { C, L, R, Bl, Br })]
    [InlineData(new[] { false, true }, new[] { false, false }, new bool[0], 0, new[] { C, L, R, Sl, Sr })]
    [InlineData(new[] { false, true }, new bool[0], new[] { true, false, false }, 0, new[] { C, L, R, Sl, Sr, Bl, Br })]
    [InlineData(new[] { false, true }, new bool[0], new[] { false, false, false }, 0, new[] { C, L, R, Bl, Br, Bc })]
    [InlineData(new[] { false, true }, new[] { false }, new[] { false, true }, 0, new[] { C, L, R, X, X, Bl, Br })]
    public void ProgramConfigElements(bool[] front, bool[] side, bool[] back, int lfe, Speaker[] expected)
    {
        var bits = new List<int>();
        void Put(long value, int width)
        {
            for (int i = width - 1; i >= 0; i--)
            {
                bits.Add((int)(value >> i) & 1);
            }
        }

        Put(0, 4);
        Put(1, 2);
        Put(3, 4);
        Put(front.Length, 4);
        Put(side.Length, 4);
        Put(back.Length, 4);
        Put(lfe, 2);
        Put(0, 3);
        Put(0, 4);
        Put(0, 3);
        foreach (bool isPair in front.Concat(side).Concat(back))
        {
            Put(isPair ? 1 : 0, 1);
            Put(0, 4);
        }

        Put(0, 4 * lfe);
        while (bits.Count % 8 != 0)
        {
            bits.Add(0);
        }

        Put(0, 8);
        byte[] bytes = [.. bits.Chunk(8).Select(b => (byte)b.Aggregate(0, (v, bit) => (v << 1) | bit))];
        int channels = ProgramConfigElement.Read(new BitFields(new MappedBytes(bytes, 0)), new Node("PCE", 0, bytes.Length), 0, (_, _, _, _) => { },
            out PceChannels channelMap);

        Assert.Equal(expected, channelMap.Speakers);
        Assert.Equal(expected.Length, channels);
    }

    // Core Audio's layout tags, bitmap and labels: the surround pair is the back pair, and the side
    // pair where the layout has rear surrounds too.
    [Fact]
    public void CoreAudioLayouts()
    {
        Assert.Equal([L, R, C, Lfe, Bl, Br], Mp4Parser.FromAbbreviations(["L", "R", "C", "LFE", "Ls", "Rs"]));
        Assert.Equal([L, R, C, Lfe, Sl, Sr, Bl, Br], Mp4Parser.FromAbbreviations(["L", "R", "C", "LFE", "Ls", "Rs", "Rls", "Rrs"]));
        Assert.Equal([X, X], Mp4Parser.FromAbbreviations(["-", "-"]));
        Assert.Equal([L, R, C, Lfe, Bl, Br], Mp4Parser.FromBitmap(0x3F));
        Assert.Equal([L, R, C, Lfe, Sl, Sr], Mp4Parser.FromBitmap(0x60F));
        Assert.Equal([Speaker.TopSideLeft, Speaker.TopSideRight], Mp4Parser.FromBitmap((1U << 21) | (1U << 23)));
        Assert.Equal([L, R, C, Lfe, Bl, Br], Mp4Parser.FromLabels([1, 2, 3, 4, 5, 6]));
        Assert.Equal([L, R, Sl, Sr, Bl, Br], Mp4Parser.FromLabels([1, 2, 5, 6, 33, 34]));
        Assert.Equal([C, X, X], Mp4Parser.FromLabels([42, 0x10000, 0xFFFFFFFF]));
    }

    // The two layout tags whose speakers Apple's Core Audio Format specification describes differently from their abbreviations: Octagonal ends in the
    // side pair (not the wide pair), and WAVE_6_1 follows the WAVE channel mask, whose pair after the back center is the side pair.
    [Fact]
    public void CoreAudioLayoutTagsFollowApplesDescriptions()
    {
        Assert.Equal([L, R, Bl, Br, C, Bc, Sl, Sr], Encspect.Core.CoreAudioLayouts.Of((111U << 16) | 8, 0, null));
        Assert.Equal([L, R, C, Lfe, Bc, Sl, Sr], Encspect.Core.CoreAudioLayouts.Of((188U << 16) | 7, 0, null));
        // A pair beside a back center is the side pair (the lead, 2026-12-19): Ls and Rs beside Cs in Hexagonal, MPEG_6_1_A, the AAC, E-AC-3 and DTS tags.
        foreach (uint tag in new[] { 110U, 125U, 139U, 141U, 142U, 155U, 157U, 165U, 179U, 182U })
        {
            Assert.True(Encspect.Core.CoreAudioLayouts.TryGetTag(tag << 16, out (string Name, string Channels) known));
            IReadOnlyList<Speaker> speakers = Encspect.Core.CoreAudioLayouts.Of((tag << 16) | (uint)known.Channels.Split(' ').Length, 0, null)!;
            Assert.Contains(Sl, speakers);
            Assert.DoesNotContain(Bl, speakers);
        }

        Assert.Equal([L, R, Sl, Sr, C, Bc], Encspect.Core.CoreAudioLayouts.Of((110U << 16) | 6, 0, null));
        Assert.Equal([C, L, R, Sl, Sr, Bc, Lfe], Encspect.Core.CoreAudioLayouts.Of((142U << 16) | 7, 0, null));
        Assert.Equal(AacTables.Layout(11), Encspect.Core.CoreAudioLayouts.Of((142U << 16) | 7, 0, null));

        // A rear pair the tag names stays at the back, and so do the channels of a bitmap.
        Assert.Equal([C, Bc, L, R, Bl, Br], Encspect.Core.CoreAudioLayouts.Of((172U << 16) | 6, 0, null));
        Assert.Equal([L, R, C, Lfe, Bl, Br, Bc], Encspect.Core.CoreAudioLayouts.Of(1U << 16, 0x13F, null));
    }

    // Labels 5 and 6 beside a back center (9 or 44) are the side pair, unless the surround direct pair (10 and 11) takes the sides.
    [Fact]
    public void CoreAudioLabelsBesideABackCenter()
    {
        Assert.Equal([L, R, Sl, Sr, Bc], Mp4Parser.FromLabels([1, 2, 5, 6, 9]));
        Assert.Equal([L, R, Sl, Sr, Bc], Mp4Parser.FromLabels([1, 2, 5, 6, 44]));
        Assert.Equal([L, R, Bl, Br, Sl, Sr, Bc], Mp4Parser.FromLabels([1, 2, 5, 6, 10, 11, 9]));
    }

    // The surround pair beside a back center is the side pair in DTS, DTS-HD, AC-3 and E-AC-3, and TrueHD too; a rear pair stays at the back.
    [Fact]
    public void TheSurroundPairBesideABackCenterIsTheSidePairInEveryFormat()
    {
        Assert.Equal([C, L, R, Sl, Sr, Bc], Layouts.Speakers(Layouts.SpeakerMask(0x5F)));
        Assert.Equal([C, Bc, L, R, Bl, Br], Layouts.Speakers(Layouts.Arrangement(12)));
        Assert.Equal([Speaker.FrontLeftOfCenter, C, Speaker.FrontRightOfCenter, L, R, Sl, Bc, Sr], Layouts.Speakers(Layouts.Arrangement(15)));
        Assert.Equal([L, C, R, Sl, Sr, Bc], Ac3Program.SpeakersOf([Ac3Program.Token.L, Ac3Program.Token.C, Ac3Program.Token.R, Ac3Program.Token.Ls, Ac3Program.Token.Rs, Ac3Program.Token.Cs]));
        Assert.Equal([C, Sl, Sr, Bc], TrueHdTables.SpeakersOf((1 << 1) | (1 << 3) | (1 << 7)));
        Assert.Equal([C, Bl, Br, Bc, X, X], TrueHdTables.SpeakersOf((1 << 1) | (1 << 3) | (1 << 7) | (1 << 9)));
        Assert.Equal([C, L, R, Sl, Sr, Bc], ChunkReader.SpeakersOf(0x17));
        // LssRss (bit 11) takes the sides, so the surround pair stays at the back.
        Assert.Equal([Bl, Br, Bc, Sl, Sr], ChunkReader.SpeakersOf(0x814));
    }

    // ISO/IEC 23091-3 speaker positions, as the chnl box lists them.
    [Fact]
    public void IsoPositions()
    {
        Assert.Equal([C, L, R, Bl, Br, Lfe], Mp4Parser.FromPositions([2, 0, 1, 4, 5, 3]));
        Assert.Equal([C, L, R, Sl, Sr, Bl, Br, Lfe], Mp4Parser.FromPositions([2, 0, 1, 4, 5, 8, 9, 3]));
        Assert.Equal([X, X, X], Mp4Parser.FromPositions([126, 127, 40]));
    }

    [Theory]
    [InlineData("mpeg-audio/layer3/mpeg1-layer3-dual.mp3", 2, null, "discrete, discrete")]
    [InlineData("mpeg-audio/layer2/mc-3-2-lfe.mp2", 6, "5.1", "5.1 (front left, front right, front center, back left, back right, LFE)")]
    [InlineData("mpeg-audio/layer2/mc-2-1.mp2", 3, null, "front left, front right, back center")]
    [InlineData("mpeg-audio/layer2/mc-second-stereo.mp2", 5, null, "front left, front right, front center, discrete, discrete")]
    [InlineData("mpeg-audio/layer2/mc-configuration-change.mp2", 2, "stereo", "stereo (front left, front right)")]
    [InlineData("mp4/pce-5-1.m4a", 6, "5.1", "5.1 (front center, front left, front right, back left, back right, LFE)")]
    [InlineData("mp4/he-aac-v2-backward.m4a", 2, "stereo", "stereo (front left, front right)")]
    [InlineData("mp4/chan-completes-reserved.m4a", 2, "stereo", "stereo (front left, front right)")]
    [InlineData("ogg/external-speexenc-wb-stereo.spx", 2, "stereo", "stereo (front left, front right)")]
    public void StreamsSummaryAndCsvShowTheLayout(string name, int channels, string? layoutName, string text)
    {
        Report report = Fixtures.AnalyzeMpeg(name);
        StreamInfo stream = report.Streams[0];
        Assert.Equal(channels, stream.Channels);
        Assert.Equal(channels, stream.ChannelLayout!.Count);
        Assert.Equal(layoutName, stream.ChannelLayoutName);

        ReportSummary summary = ReportSummary.From(report);
        Assert.Equal(layoutName, summary.ChannelLayoutName);
        Assert.Equal(text, summary.ChannelLayoutText);

        var writer = new StringWriter();
        ReportCsvWriter.Write([report], writer);
        string[] lines = writer.ToString().Split("\r\n");
        Assert.Contains("Channel Mode,Channel Layout,Encoder", lines[0], StringComparison.Ordinal);
        Assert.Contains(text.Contains(',', StringComparison.Ordinal) ? $",\"{text}\"," : $",{text},", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void MultilingualChannelsAreCountedApart()
    {
        var stream = new StreamInfo { Nodes = [], Codec = "MPEG-1 Layer II", Channels = 5, ChannelLayout = [L, R, C, Bl, Br], MultilingualChannels = 7 };
        var report = new Report("x", new Node("File", 0, 1), [], [stream]);
        string json = Fixtures.ToJson(report);
        Assert.Contains("\"channelLayout\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"channelLayoutName\": \"5.0\"", json, StringComparison.Ordinal);
        Assert.Contains("\"multilingualChannels\": 7", json, StringComparison.Ordinal);
    }

    [Fact]
    public void WaveMaskAssignsTheChannelsInTheOrderOfItsBits()
    {
        Assert.Equal([L, R, C, Lfe, Bl, Br], ChannelLayouts.FromWaveMask(0x3F, 6));
        Assert.Equal([L, R, C, Lfe, Sl, Sr], ChannelLayouts.FromWaveMask(0x60F, 6));

        // Extra high bits are ignored, extra channels have no position, and bits from 18 up stand for channels without one.
        Assert.Equal([L, R, C], ChannelLayouts.FromWaveMask(0x3F, 3));
        Assert.Equal([L, R, X, X], ChannelLayouts.FromWaveMask(0x3, 4));
        Assert.Equal([L, X], ChannelLayouts.FromWaveMask(0x40001, 2));
        Assert.Equal([X, X], ChannelLayouts.FromWaveMask(0, 2));
        Assert.Empty(ChannelLayouts.FromWaveMask(0x3F, 0));
        Assert.Equal([L, R, X], ChannelLayouts.WaveMaskSpeakers(0x80003));

        // Bit 17 is the last position of the WAVE channel mask (top back right); bit 18 is the first without one. With one bit more than the channels the extra bit goes.
        Assert.Equal([Speaker.TopBackRight], ChannelLayouts.FromWaveMask(1u << 17, 1));
        Assert.Equal([Speaker.TopBackRight], ChannelLayouts.WaveMaskSpeakers(1u << 17));
        Assert.Equal([X], ChannelLayouts.WaveMaskSpeakers(1u << 18));
        Assert.Equal([L, R], ChannelLayouts.FromWaveMask(0x7, 2));
        Assert.Equal([L, R, C, Lfe, Bl], ChannelLayouts.FromWaveMask(0x3F, 5));
    }
}
