using System.Buffers.Binary;
using System.Text;
using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Formats.Dts;
using Encspect.Host;

namespace Encspect.Tests.Host;

// The carriers and cases of docs/design/stated-gain.md that no committed file holds, made by patching a fixture or by giving the parser's own types the values.
public class StatedCarrierTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));

    private static StreamInfo Stream(byte[] file, string name) => Assert.Single(Analyzer.CreateDefault().Analyze(name, new MemoryStream(file)).Streams);

    private static string Text(Report report)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        ReportTextWriter.Write(report, writer, showOffsets: false);
        return writer.ToString();
    }

    private static (StatedQuantity, StatedScope?, int, int) Figure(StatedLevel level) => (level.Quantity, level.Scope, level.Lowest, level.Highest);

    [Fact]
    public void AMusepackSv7HeaderStatesItsGainsAndPeaks()
    {
        byte[] file = Fixture("musepack/sv7-header-fields.mpc");
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(12), 16384);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(14), -650);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), 32768);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(18), -300);

        Assert.Equal(
            [
                (StatedQuantity.Peak, StatedScope.Track, -602, -602),
                (StatedQuantity.Gain, StatedScope.Track, -650, -650),
                (StatedQuantity.Peak, StatedScope.Album, 0, 0),
                (StatedQuantity.Gain, StatedScope.Album, -300, -300),
            ],
            Stream(file, "a.mpc").StatedLevels.Select(l => (l.Quantity, l.Scope!.Value, l.Lowest, l.Highest)));
    }

    // Two files of one format in a row are one stream, whose dialogue normalization changes.
    [Fact]
    public void AnAc3DialogueNormalizationThatChangesIsStatedAsItsLowestAndHighest()
    {
        byte[] file = [.. Fixture("ac3/external-ffmpeg-stereo-192k.ac3"), .. Fixture("ac3/external-aften-stereo-192k-dynrng-film-light.ac3")];

        StatedLevel level = Assert.Single(Stream(file, "a.ac3").StatedLevels);

        Assert.Equal((StatedQuantity.DialogueLevel, null, -3100, -2400), Figure(level));
    }

    // The second frame's dialnorm (bits 54 to 58 of a 2/0 frame, 768 bytes at 192 kbps) set to 4, which its CRCs then do not fit.
    [Fact]
    public void AFrameWhoseChecksumFailsAddsNothingToTheClaimAndStaysInTheStatistic()
    {
        byte[] file = Fixture("ac3/external-ffmpeg-stereo-192k.ac3");
        file[768 + 6] &= 0xFC;
        file[768 + 7] = (byte)((file[768 + 7] & 0x1F) | 0x80);

        Report report = Analyzer.CreateDefault().Analyze("a.ac3", new MemoryStream(file));

        StatedLevel level = Assert.Single(Assert.Single(report.Streams).StatedLevels);
        Assert.Equal((StatedQuantity.DialogueLevel, null, -3100, -3100), Figure(level));
        Assert.Contains("-4 dB", Text(report), StringComparison.Ordinal);
    }

    [Fact]
    public void ABextShortTermLoudnessIsStated()
    {
        byte[] file = Fixture("wav/built-bext-v2-loudness.wav");
        long at = Fixtures.Resolve(Fixtures.AnalyzeMpeg("wav/built-bext-v2-loudness.wav").Root, "RIFF/Broadcast Extension Chunk/Maximum Short-Term Loudness").Single().Offset;
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan((int)at), -2000);

        Assert.Contains(Stream(file, "a.wav").StatedLevels, l => (l.Quantity, l.Lowest) == (StatedQuantity.MaximumShortTermLoudness, -2000));
    }

    [Fact]
    public void TwoDtsAssetsAreToldApartAndAHeaderWhoseCrcFailsStatesNothing()
    {
        var stream = new DtsStream(new StreamKey(false, 48000, -1, false, default, default, 1), 0);
        void Unit(bool isCrcValid, int first, int second)
        {
            var facts = new UnitFacts();
            var substream = new SubstreamFacts { Index = 0, IsCrcValid = isCrcValid };
            substream.Assets.Add(new AssetFacts { Index = 0, DialogNormalization = first });
            substream.Assets.Add(new AssetFacts { Index = 1, DialogNormalization = second });
            facts.Substreams.Add(substream);
            stream.Add(0, 100, 512, facts, new UnitLayout());
        }

        Unit(true, -3, -7);
        Unit(false, -20, -20);
        Node statistics = stream.Statistics((name, value, _, _, _) => new Node(name, 0, 1, value) { Description = "d" }, out _);
        var levels = new StatedLevelList();
        stream.AddStatedLevels(levels);

        Assert.Equal(
            [("DTS extension substream 0, asset 1", -300, -300), ("DTS extension substream 0, asset 2", -700, -700)],
            levels.Items.Select(l => (l.Carrier, l.Lowest, l.Highest)));
        Assert.Equal(["Asset Dialogue Normalization (substream 0, asset 1)", "Asset Dialogue Normalization (substream 0, asset 2)"],
            statistics.Children.Select(c => c.Name).Where(n => n.StartsWith("Asset Dialogue", StringComparison.Ordinal)));
    }

    // Three extension substreams as scripts/fixtures/dts_model.py writes them: exss([asset(index 0, dialnorm 3), asset(index 1, dialnorm 7)]), two LBR assets without a core.
    [Fact]
    public void TheDialogueNormalizationOfAnAssetDescriptorIsReadFromItsBits()
    {
        byte[] unit = Convert.FromHexString(
            "645820250004600c7801808007c007c1005f0070823801f801045f0070827801f8009a1d0a801921020c030000011b0000fa00fa000000000000000000000000000000000a801921020c030000011b0000fa00fa00000000000000000000000000000000");

        StreamInfo stream = Stream([.. unit, .. unit, .. unit], "a.dts");

        Assert.Equal(
            [("DTS extension substream 0, asset 1", -300, -300), ("DTS extension substream 0, asset 2", -700, -700)],
            stream.StatedLevels.Select(l => (l.Carrier, l.Lowest, l.Highest)));
    }

    // In ADTS with a CRC, the loudnessInfoSet stated is the first of a frame whose CRC holds, whatever failed frames held before or after it.
    [Theory]
    [InlineData("F P", 1)]
    [InlineData("F F P", 2)]
    [InlineData("F P F P", 1)]
    [InlineData("F F", -1)]
    public void ALoudnessInfoSetOfAFailedFrameIsNeverStated(string frames, int stated)
    {
        var tally = new CodingTally();
        LoudnessInfoSet[] sets = [.. frames.Split(' ').Select(_ => new LoudnessInfoSet([], []))];
        string[] verdicts = frames.Split(' ');
        for (int i = 0; i < verdicts.Length; i++)
        {
            tally.BeginCheckedFrame();
            tally.UniDrcLoudness = sets[i];
            tally.CountProgramReferenceLevel(i);
            tally.EndCheckedFrame(verdicts[i] == "F");
        }

        Assert.Equal(stated < 0, tally.IsUniDrcLoudnessFailed);
        Assert.Same(sets[stated < 0 ? sets.Length - 1 : stated], tally.UniDrcLoudness);
        Assert.Equal(verdicts.Select(v => v == "P"), verdicts.Select((_, i) => tally.IsProgramReferenceLevelStated(i)));
    }

    // Two audio streams in one WAV: E-AC-3 and AC-3 data whose configuration changes, under one bext chunk.
    [Theory]
    [InlineData("ac3/stream-changes.ac3", true)]
    [InlineData("ac3/external-ffmpeg-stereo-192k.ac3", false)]
    public void ABextValueIsFileLevelWhereTheFileHoldsSeveralAudioStreams(string data, bool isFileLevel)
    {
        byte[] wav = Fixture("wav/built-bext-v2-loudness.wav");
        byte[] payload = Fixture(data);
        int at = wav.AsSpan().IndexOf("bext"u8);
        int length = 8 + BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(at + 4));
        // WAVEFORMATEX with format tag 0x2000, AC-3: 2 channels, 48,000 Hz, 24,000 bytes per second, block align 1.
        byte[] format = [.. "fmt "u8, 18, 0, 0, 0, 0, 0x20, 2, 0, 0x80, 0xBB, 0, 0, 0xC0, 0x5D, 0, 0, 1, 0, 0, 0, 0, 0];
        var chunks = new List<byte>([.. "WAVE"u8, .. wav.AsSpan(at, length), .. format, .. "data"u8]);
        var size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, payload.Length);
        chunks.AddRange([.. size, .. payload]);
        BinaryPrimitives.WriteInt32LittleEndian(size, chunks.Count);
        byte[] file = [.. "RIFF"u8, .. size, .. chunks];

        Report report = Analyzer.CreateDefault().Analyze("a.wav", new MemoryStream(file));

        List<StreamInfo> audio = [.. report.Streams.Where(s => s.Kind == StreamKind.Audio)];
        Assert.Equal(isFileLevel, audio.Count > 1);
        Assert.All(audio, s => Assert.All(s.StatedLevels.Where(l => l.Carrier == "bext"), l => Assert.Equal(isFileLevel, l.IsFileLevel)));
        Assert.All(audio, s => Assert.Contains(s.StatedLevels, l => l.Carrier == "bext"));
    }

    [Fact]
    public void ALoudnessInfoSetStatesEveryMethodWithItsScope()
    {
        static LoudnessMeasurement Measured(int method, double value) => new(method, value, 2, 3);
        var album = new LoudnessInfo(true, false, 0, 0, null, null, [Measured(1, -14), Measured(2, -20)]);
        var track = new LoudnessInfo(false, false, 0, 0, -1, -0.5, [Measured(1, -18), Measured(3, -10), Measured(4, -9), Measured(5, -11), Measured(6, 7.5)]) { TruePeakSystem = 2 };
        var version1 = new LoudnessInfo(false, true, 0, 0, null, null, [Measured(1, -23)]) { EqSetId = 5 };
        var levels = new StatedLevelList();

        CodingStatistics.AddDrcSets(new Node("Statistics", 0, 1), null, new LoudnessInfoSet([album, track, version1], []), (name, value, _, _) => new Node(name, 0, 1, value) { Description = "d" }, levels);

        Assert.Equal(
            [
                (StatedQuantity.IntegratedLoudness, StatedScope.Album, -1400, -1400),
                (StatedQuantity.AnchorLoudness, StatedScope.Album, -2000, -2000),
                (StatedQuantity.IntegratedLoudness, StatedScope.Track, -1800, -1800),
                (StatedQuantity.MaximumLoudnessRange, StatedScope.Track, -1000, -1000),
                (StatedQuantity.MaximumMomentaryLoudness, StatedScope.Track, -900, -900),
                (StatedQuantity.MaximumShortTermLoudness, StatedScope.Track, -1100, -1100),
                (StatedQuantity.LoudnessRange, StatedScope.Track, 750, 750),
                (StatedQuantity.SamplePeak, StatedScope.Track, -100, -100),
                (StatedQuantity.TruePeak, StatedScope.Track, -50, -50),
                (StatedQuantity.IntegratedLoudness, StatedScope.Track, -2300, -2300),
            ],
            levels.Items.Select(l => (l.Quantity, l.Scope!.Value, l.Lowest, l.Highest)));
        Assert.Equal(5, levels.Items[^1].Context!.EqSetId);
    }

    [Fact]
    public void TheStreamsOwnEntriesComeBeforeTheFilesEachInFileOrderAndTheRestIsCounted()
    {
        var root = new Node("File", offset: 0, length: 1000);
        StatedLevel Level(int offset, bool isFileLevel) =>
            StatedLevel.Single(StatedQuantity.Gain, offset, "dB", null, null, "Field", "tag", root.Add(new Node("Field", offset, 1)), "d") with { IsFileLevel = isFileLevel };
        List<StatedLevel> levels = [Level(0, true), Level(20, false), Level(10, false)];
        var stream = new StreamInfo { Nodes = [], Codec = "Test", StatedLevels = levels };

        StreamInfo attached = StatedLevels.Attach(stream, new TreePaths(root), null);

        Assert.Equal([10, 20, 0], attached.StatedLevels.Select(l => l.Lowest));
        Assert.All(attached.StatedLevels, l => Assert.NotNull(l.Path));

        StreamInfo many = StatedLevels.Attach(stream with { StatedLevels = [.. Enumerable.Range(0, StatedLevel.MaxPerStream + 2).Select(i => Level(i, false))] }, new TreePaths(root), null);
        Assert.Equal((StatedLevel.MaxPerStream, 2), (many.StatedLevels.Count, many.StatedLevelsOmitted));
    }

    [Fact]
    public void TheReportsSayHowManyEntriesTheLimitLeftOut()
    {
        var root = new Node("File", offset: 0, length: 1);
        Node frame = root.Add(new Node("Stream", 0, 1));
        var level = StatedLevel.Single(StatedQuantity.Gain, -100, "dB", null, null, "Field", "tag", frame, "d");
        var report = new Report("a.bin", root, [], [new StreamInfo { Nodes = [frame], Codec = "Test", StatedLevels = [level], StatedLevelsOmitted = 2 }]);

        Assert.Contains("Left Out: 2 more entries", Text(report), StringComparison.Ordinal);
        Assert.Contains("\"statedLevelsOmitted\": 2", Fixtures.ToJson(report), StringComparison.Ordinal);
    }
}
