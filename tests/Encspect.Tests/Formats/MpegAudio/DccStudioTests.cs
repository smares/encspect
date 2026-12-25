using System.Text.Json;
using Encspect.Core;
using Encspect.Formats.MpegAudio;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// DCC-Studio's .mpp files (docs/formats/dcc-studio.md): the fixtures of tests/fixtures/dcc-studio against their manifests (make_dcc_studio_fixtures.py reads the
// records itself) and goldens, what is and is not taken for such a file, and damaged ones.
public class DccStudioTests
{
    private const string Folder = "dcc-studio";

    private static string Directory => Path.Combine(Fixtures.FixtureDirectory, Folder);

    private static string External44 => Path.Combine(Directory, "external-cro2-44k.mpp");

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (string path in System.IO.Directory.EnumerateFiles(Directory, "*.mpp").Order(StringComparer.Ordinal))
        {
            data.Add($"{Folder}/{Path.GetFileName(path)}");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void ReportMatchesManifest(string name)
    {
        Report report = Fixtures.AnalyzeMpeg(name);
        JsonElement manifest = Fixtures.LoadMpegManifest(name);

        Assert.Equal("DCC-Studio", report.Root.Value?.ToString());
        Node field = report.Root.Children.Single(c => c.Name == "Sample Rate Field");
        Assert.Equal(manifest.GetProperty("rate_field").GetInt32(), field.Value!.AsInteger());
        Assert.Equal(2, field.Length);

        Node[] frames = report.Root.Children.Where(c => c.Name == "MPEG Audio").SelectMany(r => r.Children.Where(c => c.Name == "Frame")).ToArray();
        Assert.Equal(
            manifest.GetProperty("frames").EnumerateArray().Select(f => $"{f[0].GetInt64()}+{f[1].GetInt64()}"),
            frames.Select(f => $"{f.Offset}+{f.Length}"));
        Assert.Equal(
            manifest.GetProperty("findings").EnumerateArray().Select(f => f.GetString()!).Order(StringComparer.Ordinal),
            report.Findings.Where(f => !f.Code.StartsWith("id3", StringComparison.Ordinal)).Select(f => f.Code).Order(StringComparer.Ordinal));
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal("MPEG-1 Layer I", stream.Codec);
        Assert.Equal(manifest.GetProperty("sample_rate").GetInt32(), stream.SampleRate);
        Assert.Equal(2, stream.Channels);
        Assert.Equal(384, stream.AverageBitrate);
        Assert.False(stream.IsVbr);
    }

    [Fact]
    public void ARecordOf420BytesHoldsItsFrameAndFourFillingBytes()
    {
        Node region = Fixtures.AnalyzeMpeg($"{Folder}/external-cro2-44k.mpp").Root.Children.Single(c => c.Name == "MPEG Audio");

        Node[] filling = region.Children.Where(c => c.Name == "Record Filling").ToArray();
        Node[] frames = region.Children.Where(c => c.Name == "Frame").ToArray();
        Assert.Equal(frames.Length, filling.Length);
        Assert.All(frames.Zip(filling), pair => Assert.Equal((416L, pair.First.End, 4L), (pair.First.Length, pair.Second.Offset, pair.Second.Length)));
        Assert.All(frames.Zip(frames.Skip(1)), pair => Assert.Equal(420, pair.Second.Offset - pair.First.Offset));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void ReportMatchesGoldenFile(string name)
    {
        string actual = Fixtures.ToGoldenJson(name, Fixtures.AnalyzeMpeg(name));
        string path = Fixtures.MpegCompanion(name, ".report.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    // The decoder reads the frames where the records have them: the PCM is that of the same frames as a Layer I stream, and the decode golden pins it.
    [Theory]
    [MemberData(nameof(Names))]
    public void DecodedAudioIsThatOfTheUnpackedFrames(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        (Report report, PcmHashSink mpp) = Decode("file.mpp", file);
        (Report plain, PcmHashSink unpacked) = Decode("file.mp1", Unpacked(name));

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.Equal(DecodeStatus.Decoded, report.Streams[0].Verification!.Decoding);
        // A lost record is a gap in the .mpp, after which the samples that depend on the lost frame are withheld; the unpacked stream has no gap.
        if (name.Contains("sync-lost", StringComparison.Ordinal))
        {
            Assert.InRange(report.Streams[0].Verification!.DecodedSamples, 1, plain.Streams[0].Verification!.DecodedSamples - 1);
        }
        else
        {
            Assert.Equal(plain.Streams[0].Verification!.DecodedSamples, report.Streams[0].Verification!.DecodedSamples);
            Assert.Equal(unpacked.Hash(), mpp.Hash());
        }

        string actual = $"{{\n  \"decodedSamples\": {report.Streams[0].Verification!.DecodedSamples},\n  \"pcmSha256\": \"{mpp.Hash()}\"\n}}\n";
        string path = Fixtures.MpegCompanion(name, ".decode.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    [Fact]
    public void NoOtherFixtureIsTakenForADccStudioFile()
    {
        Analyzer analyzer = Analyzer.CreateDefault();
        string[] others = [.. System.IO.Directory.EnumerateFiles(Fixtures.FixtureDirectory, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p) is not (".json" or ".md" or ".mpp"))];

        Assert.True(others.Length > 1000);
        Assert.All(others, path => Assert.NotEqual("DCC-Studio", analyzer.DetectFormat(path)));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheFramesAloneAreMpegAudio(string name)
    {
        using var stream = new MemoryStream(Unpacked(name));
        Assert.Equal("MPEG Audio", Analyzer.CreateDefault().DetectFormat("file.mp1", stream));
    }

    // Recognized by its bytes, whatever the extension says (.mpp is also Musepack's old one).
    [Theory]
    [InlineData("file.mpp")]
    [InlineData("file.mp1")]
    [InlineData("file.mpc")]
    [InlineData("file")]
    public void TheExtensionDoesNotMatter(string source)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(External44));
        Assert.Equal("DCC-Studio", Analyzer.CreateDefault().DetectFormat(source, stream));
    }

    // A file cut after a few records is still found; one that holds no whole frame is not. length counts from the rate field.
    [Theory]
    [InlineData(2 + 416, true)]
    [InlineData(2 + 418, true)]
    [InlineData(2 + 420, true)]
    [InlineData(2 + 420 + 100, true)]
    [InlineData(2 + 840, true)]
    [InlineData(2 + 1260 + 3, true)]
    [InlineData(2 + 415, false)]
    [InlineData(2, false)]
    public void ACutFileIsFoundWhileItHoldsAWholeFrame(int length, bool isFound)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(External44)[..length]);
        Assert.Equal(isFound, Analyzer.CreateDefault().DetectFormat("file", stream) == "DCC-Studio");
    }

    // A rate field that disagrees needs three records; one that is no rate is never a DCC-Studio file.
    [Theory]
    [InlineData(48, 2, false)]
    [InlineData(48, 3, true)]
    [InlineData(32, 3, true)]
    [InlineData(22, 8, false)]
    [InlineData(0x2C00, 8, false)]
    public void TheRateFieldIsOneOfThree(int field, int records, bool isFound)
    {
        byte[] data = File.ReadAllBytes(External44)[..(2 + (records * 420))];
        (data[0], data[1]) = ((byte)field, (byte)(field >> 8));
        using var stream = new MemoryStream(data);
        Assert.Equal(isFound, Analyzer.CreateDefault().DetectFormat("file", stream) == "DCC-Studio");
    }

    // At 48 kHz a record has no room for a padding slot: the bit is reported, and the frame keeps the record's bytes and is decoded.
    [Fact]
    public void APaddingBitWhereTheRecordHasNoSlotIsReportedAndTheFrameIsRead()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Directory, "external-cro2-48k.mpp"));
        data[2 + 384 + 2] |= 2;
        (Report report, _) = Decode("file.mpp", data);

        Assert.Equal("dcc-studio.padding-bit-set", Assert.Single(report.Findings).Code);
        Node region = report.Root.Children.Single(c => c.Name == "MPEG Audio");
        Assert.All(region.Children.Where(c => c.Name == "Frame"), f => Assert.Equal(384, f.Length));
        Assert.Equal(report.Streams[0].Samples, report.Streams[0].Verification!.DecodedSamples);
    }

    // Forced on bytes that are no such file: findings at most, never an exception or a hang.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(5000)]
    public void ForcedOnOtherBytesItOnlyReports(int length)
    {
        var data = new byte[length];
        new Random(7).NextBytes(data);
        using var stream = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze("file", stream, new AnalysisOptions { ForcedFormat = "DCC-Studio" });

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    private static byte[] Unpacked(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        return Fixtures.LoadMpegManifest(name).GetProperty("frames").EnumerateArray()
            .SelectMany(f => file.AsSpan(f[0].GetInt32(), f[1].GetInt32()).ToArray()).ToArray();
    }

    private static (Report Report, PcmHashSink Sink) Decode(string source, byte[] data)
    {
        var sink = new PcmHashSink();
        using var stream = new MemoryStream(data);
        Report report = Analyzer.CreateDefault().Analyze(source, stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = decoded => { sink.Format(decoded.Format); return sink; } } });
        return (report, sink);
    }
}
