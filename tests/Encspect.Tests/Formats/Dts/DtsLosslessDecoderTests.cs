using System.Security.Cryptography;
using System.Text.Json;
using Encspect.Core;
using Encspect.Formats.Dts.Decoding.Lossless;
using Encspect.Host;

namespace Encspect.Tests.Formats.Dts;

// Decodes the coded XLL fixtures and compares the PCM with the manifest's MD5, which is of the source signal (the script's model) in the WAVE channel order and which FFmpeg's
// decoder was found to agree with (crosscheck_dts_fixtures.py).
public class DtsLosslessDecoderTests
{
    private static readonly Speaker[] WaveOrder =
    [
        Speaker.FrontLeft, Speaker.FrontRight, Speaker.FrontCenter, Speaker.LowFrequency, Speaker.BackLeft, Speaker.BackRight,
        Speaker.FrontLeftOfCenter, Speaker.FrontRightOfCenter, Speaker.BackCenter, Speaker.SideLeft, Speaker.SideRight,
    ];

    public static TheoryData<string> Names
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (string path in Directory.EnumerateFiles(Path.Combine(Fixtures.FixtureDirectory, "dts", "xll-coded"), "*.expected.json").Order(StringComparer.Ordinal))
            {
                using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(path));
                if (manifest.RootElement.GetProperty("crosscheck").TryGetProperty("pcm_md5", out _))
                {
                    string name = Path.GetFileName(path).Replace(".expected.json", string.Empty, StringComparison.Ordinal);
                    string file = Directory.EnumerateFiles(Path.GetDirectoryName(path)!, name + ".*").Single(f => Path.GetExtension(f) is ".dts" or ".mp4");
                    names.Add("dts/xll-coded/" + Path.GetFileName(file));
                }
            }

            return names;
        }
    }

    // The samples of every block in the WAVE channel order, hashed as little-endian 32-bit integers (pcm_md5 of the manifests).
    private sealed class WaveOrderSink(long from = 0) : IPcmSink
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        private int[] _order = [];

        // The channels of each session that declared itself, in order.
        public List<int> Channels { get; } = [];

        public int Sessions => Channels.Count;

        public IPcmSink Declare(DecodedStream stream)
        {
            Channels.Add(stream.Format.Channels);
            IReadOnlyList<Speaker>? layout = stream.Format.ChannelLayout;
            _order = [.. Enumerable.Range(0, stream.Format.Channels).OrderBy(c => layout is null ? c : Array.IndexOf(WaveOrder, layout[c]))];
            return this;
        }

        public void Write(PcmBlock block)
        {
            // The core's decoder, which a stream that is not decoded losslessly gets, writes floats.
            if (block.Format != SampleFormat.Integer || block.Position < from)
            {
                return;
            }

            var bytes = new byte[block.Length * block.Channels * 4];
            int at = 0;
            for (int i = 0; i < block.Length; i++)
            {
                foreach (int c in _order)
                {
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), block.IntegerChannel(c)[i]);
                    at += 4;
                }
            }

            _hash.AppendData(bytes);
        }

        public void End(long samples)
        {
        }

        public string Hash() => Convert.ToHexStringLower(_hash.GetHashAndReset());
    }

    private static (Report Report, WaveOrderSink Sink) Decode(string name, byte[]? data = null, long from = 0)
    {
        var sink = new WaveOrderSink(from);
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions(), Output = sink.Declare } };
        data ??= File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        return (Analyzer.CreateDefault().Analyze(Path.GetFileName(name), new MemoryStream(data), options), sink);
    }

    private static string Md5(string name)
    {
        string manifest = Path.Combine(Fixtures.FixtureDirectory, Path.ChangeExtension(name, ".expected.json"));
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest));
        return document.RootElement.GetProperty("crosscheck").GetProperty("pcm_md5").GetString()!;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheDecodedSamplesAreTheSources(string name)
    {
        (Report report, WaveOrderSink sink) = Decode(name);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.frame-invalid" or "dts.lossless-not-decoded");
        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(DecodeStatus.Decoded, stream.Verification!.Decoding);
        Assert.False(stream.Verification.IsLossy);
        Assert.Equal(stream.Samples, stream.Verification.DecodedSamples);
        Assert.Equal(Md5(name), sink.Hash());
    }

    // The fixtures whose sets the decoder does not decode (XllSupport): a stream of extension substreams only says why it is not decoded.
    [Theory]
    [InlineData("dts/xll-coded/residual-coded.dts", "coded against a core the stream does not have")]
    [InlineData("dts/xll-coded/sets-differ.dts", "differ in sampling frequency, resolution or storage width")]
    [InlineData("dts/xll-coded/nine-channels.dts", "more than three channel sets or more than eight channels")]
    [InlineData("dts/xll-coded/no-channel-mask.dts", "a channel set has no channel mask")]
    [InlineData("dts/xll-coded/two-bands-upper-lsb.dts", "its upper frequency band has a least significant part or a bit width adjustment")]
    [InlineData("dts/xll-coded/two-bands-upper-adjusted.dts", "its upper frequency band has a least significant part or a bit width adjustment")]
    [InlineData("dts/xll-coded/two-bands-fixed-width-refused.dts", "its two frequency bands have a fixed width of the least significant part")]
    [InlineData("dts/xll-coded/four-bands.dts", "a channel set has four frequency bands")]
    [InlineData("dts/xll-coded/two-bands-downmix-mixed.dts", "its upper frequency band reverses the second set's downmix and not the third's")]
    public void AStreamTheDecoderRefusesSaysWhy(string name, string reason)
    {
        (Report report, _) = Decode(name);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(DecodeStatus.NotPossible, stream.Verification!.Decoding);
        Assert.Contains(reason, Assert.Single(report.Findings, f => f.Code == "decode.not-possible").Message, StringComparison.Ordinal);
    }

    // A first common header that fails its CRC-16 does not choose the decoder: the next frame does, and the first one's samples are lost.
    [Theory]
    [InlineData("dts/xll-coded/first-header-damaged.dts")]
    [InlineData("dts/xll-coded/first-header-damaged-beside-core.dts")]
    public void ADamagedFirstHeaderDoesNotChooseTheDecoder(string name)
    {
        (Report report, _) = Decode(name);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.not-possible" or "decode.failed");
        // The unit passed by is counted with its reason, as one the running decoder cannot take is.
        Finding passed = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.Contains("A lossless frame is not decoded (the lossless headers cannot be read", passed.Message, StringComparison.Ordinal);
        StreamInfo stream = Assert.Single(report.Streams);
        Assert.False(stream.Verification!.IsLossy);
        Assert.Equal(2560, stream.Verification.DecodedSamples);
        Assert.Equal(512, stream.Measurements!.LostSamples);
    }

    // A stream with a core waits at most four units for lossless headers it can read. What it passes by goes to the decoder it then takes: the core's session gets the
    // core frames, the lossless session counts them lost, at its own sampling frequency.
    [Theory]
    [InlineData("headers-damaged-all-beside-core", true, 1536, 0)]
    [InlineData("headers-damaged-five-beside-core", true, 4096, 0)]
    [InlineData("first-header-damaged-residual-beside-core", false, 2560, 512)]
    [InlineData("headers-damaged-two-beside-core", false, 2048, 1024)]
    [InlineData("first-header-damaged-96k-beside-core", false, 5120, 1024)]
    [InlineData("first-set-header-damaged", false, 2560, 512)]
    public void TheUnitsPassedByGoToTheDecoderThatIsChosen(string name, bool isLossy, long decoded, long lost)
    {
        (Report report, _) = Decode($"dts/xll-coded/{name}.dts");

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(isLossy, stream.Verification!.IsLossy);
        Assert.Equal(decoded, stream.Verification.DecodedSamples);
        Assert.Equal(lost, stream.Measurements!.LostSamples);
        Finding[] findings = [.. report.Findings.Where(f => f.Code == "dts.lossless-not-decoded")];
        Assert.Equal(isLossy || lost > 0 ? 1 : 0, findings.Length);
        if (lost > 0)
        {
            Assert.Contains("lossless headers cannot be read", findings[0].Message, StringComparison.Ordinal);
        }
    }

    // The core frames of the units passed by carry the core's state into the lossless session: what follows them is what an undamaged file gives.
    [Theory]
    [InlineData("core-residual", 1)]
    [InlineData("core-residual", 3)]
    [InlineData("core-residual-5-1", 2)]
    public void TheCoreOfTheUnitsPassedByCarriesItsStateOn(string name, int damaged)
    {
        string file = $"dts/xll-coded/{name}.dts";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, file));
        int[] headers = [.. Enumerable.Range(0, data.Length - 3).Where(i => data.AsSpan(i, 4).SequenceEqual(new byte[] { 0x41, 0xA2, 0x95, 0x47 }))];
        foreach (int header in headers.Take(damaged))
        {
            data[header + 4] ^= 0x80;
        }

        (Report report, WaveOrderSink sink) = Decode(file, data);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.False(stream.Verification!.IsLossy);
        Assert.Equal(damaged * 512, stream.Measurements!.LostSamples);
        Assert.Equal(0, stream.Measurements.WithheldSamples);
        (_, WaveOrderSink whole) = Decode(file, from: damaged * 512);
        Assert.Equal(whole.Hash(), sink.Hash());
    }

    public static TheoryData<string, int> DcadecSamples
    {
        get
        {
            var samples = new TheoryData<string, int>();
            foreach (string path in Directory.EnumerateFiles(Path.Combine(Fixtures.FixtureDirectory, "dts", "dcadec"), "*.expected.json").Order(StringComparer.Ordinal))
            {
                using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(path));
                if (manifest.RootElement.GetProperty("crosscheck").TryGetProperty("source_skip", out JsonElement skip))
                {
                    samples.Add("dts/dcadec/" + Path.GetFileName(path).Replace(".expected.json", ".dtshd", StringComparison.Ordinal), skip.GetInt32());
                }
            }

            return samples;
        }
    }

    // The files of the dcadec project's test suite come with the signals they were encoded from, which every channel must give back bit for bit after the encoder's delay
    // (import_dcadec_dts_fixtures.py).
    [Theory]
    [MemberData(nameof(DcadecSamples))]
    public void ADcadecSampleDecodesToItsSourceSignals(string name, int skip)
    {
        (Report report, WaveOrderSink sink) = Decode(name, from: skip);
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures.FixtureDirectory, Path.ChangeExtension(name, ".expected.json"))));

        Assert.Equal(manifest.RootElement.GetProperty("crosscheck").GetProperty("source_pcm_md5").GetString(), sink.Hash());
        Assert.False(Assert.Single(report.Streams).Verification!.IsLossy);
    }

    // A core with X96 is not one the lossless decoder can work over: the stream is decoded as the lossy stream it contains, X96 included (docs/design/dts-extension-decoders.md,
    // "Beside the lossless extension"). The units are the frames of x96-tones, each with the extension substream of a stream whose lossless channels are coded against the core.
    [Fact]
    public void ALosslessStreamBesideACoreWithX96IsDecodedAsItsCoreAndX96()
    {
        byte[] core = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts/x96-tones.dts"));
        byte[] lossless = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts/xll-coded/residual-coded-beside-core.dts"));
        static int[] Starts(byte[] data, byte[] sync) => [.. Enumerable.Range(0, data.Length - 3).Where(i => data.AsSpan(i, 4).SequenceEqual(sync))];
        int[] frames = Starts(core, [0x7F, 0xFE, 0x80, 0x01]);
        int[] substreams = Units(lossless);
        int[] cores = Starts(lossless, [0x7F, 0xFE, 0x80, 0x01]);
        var data = new MemoryStream();
        for (int i = 0; i < substreams.Length; i++)
        {
            data.Write(core.AsSpan(frames[i], frames[i + 1] - frames[i]));
            int end = i + 1 < cores.Length ? cores[i + 1] : lossless.Length;
            data.Write(lossless.AsSpan(substreams[i], end - substreams[i]));
        }

        data.Position = 0;
        var sink = new VorbisStreams.RecordingSink();
        Report report = Analyzer.CreateDefault().Analyze("x96-xll.dts", data, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(96000, stream.SampleRate);
        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.Contains("the core has an extension (X96)", finding.Message);
        Assert.Equal(substreams.Length * 2048, sink.Blocks.Sum(b => b.Channels[0].Length));
    }

    // A frame that says X96 and whose X96 cannot be read is not a plain core: the sets coded against it are refused, and the stream states the rate that is decoded.
    [Theory]
    [InlineData("first-x96-unreadable", 96000, 6144)]
    [InlineData("first-five-x96-unreadable", 48000, 4096)]
    [InlineData("all-x96-unreadable", 48000, 3072)]
    public void SetsCodedAgainstACoreWhoseX96CannotBeReadAreNotDecoded(string name, int rate, long samples)
    {
        (Report report, WaveOrderSink sink) = Decode($"dts/xll-coded/{name}.dts");

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(rate, stream.SampleRate);
        Assert.Equal(samples, stream.Samples);
        Assert.Equal(samples, stream.Verification!.DecodedSamples);
        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.Contains("the core has an extension (X96)", finding.Message);
    }

    // A change from the fourth of six units on that the running decoder cannot take: those units are lost, and one finding counts them and says why.
    [Theory]
    [InlineData("mid-residual", "against a core the stream does not have")]
    [InlineData("mid-storage", "differ from those the stream started with")]
    [InlineData("mid-sample-count", "does not hold the samples the unit has")]
    public void UnitsTheRunningDecoderCannotTakeAreLostWithAReason(string name, string reason)
    {
        (Report report, _) = Decode($"dts/xll-coded/{name}.dts");

        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.StartsWith("3 lossless frames are not decoded", finding.Message);
        Assert.Contains(reason, finding.Message);
        StreamVerification verification = Assert.Single(report.Streams).Verification!;
        Assert.Equal(1536, verification.DecodedSamples);
        Assert.NotEqual(true, verification.IsVerified);
    }

    // "Matches" only where compared checksums cover every unit and nothing was lost.
    [Fact]
    public void TheVerdictNeedsEveryUnitCoveredAndNothingLost()
    {
        byte[] covered = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts/xll-coded/long-band-crc.dts"));
        (Report whole, _) = Decode("whole.dts", covered);
        Assert.True(Assert.Single(whole.Streams).Verification!.IsVerified);

        (Report without, _) = Decode("dts/xll-coded/band-crc-not-in-all.dts");
        Assert.Null(Assert.Single(without.Streams).Verification!.IsVerified);

        // Bytes that are no audio between the eighth and the ninth unit: a loss, after which the measurements have a gap though no position is missing.
        int middle = Units(covered)[8];
        byte[] junk = [.. covered[..middle], .. Enumerable.Repeat((byte)0xAA, 100), .. covered[middle..]];
        (Report lossy, _) = Decode("junk.dts", junk);
        StreamInfo stream = Assert.Single(lossy.Streams);
        Assert.Null(stream.Verification!.IsVerified);
        Assert.Equal(1, stream.Measurements!.Gaps);
    }

    // A Matroska block whose cluster fails its CRC-32 is decoded, and the measurements leave its samples out.
    [Fact]
    public void AContainersFailingCheckReachesTheDecoder()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts/xll-coded/rice.dts"));
        int[] units = [.. Units(data), data.Length];
        byte[] tracks = MatroskaBuilder.Element(0x1654AE6B, MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1),
            MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_DTS")));
        byte[][] blocks = [.. Enumerable.Range(0, units.Length - 1).Select(i => MatroskaBuilder.SimpleBlock(1, i * 11, data[units[i]..units[i + 1]]))];
        byte[] damaged = MatroskaBuilder.Element(0x1F43B675, MatroskaBuilder.Element(0xBF, [1, 2, 3, 4]), MatroskaBuilder.Unsigned(0xE7, 0), blocks[0]);
        byte[] file = MatroskaBuilder.File(tracks, damaged, MatroskaBuilder.Cluster(0, blocks[1..]));

        (Report report, _) = Decode("failing.mka", file);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(1536, stream.Verification!.DecodedSamples);
        Assert.Equal(512, stream.Measurements!.WithheldSamples);
    }

    // A unit that waits at the start keeps its container's failed check: the first Matroska cluster fails its CRC-32, and its frame is decoded once the choice is made.
    [Fact]
    public void AWaitingUnitKeepsItsContainersFailedCheck()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts/xch-unreadable.dts"));
        int[] units = [.. Enumerable.Range(0, data.Length - 3).Where(i => data.AsSpan(i, 4).SequenceEqual(new byte[] { 0x7F, 0xFE, 0x80, 0x01 })), data.Length];
        byte[] tracks = MatroskaBuilder.Element(0x1654AE6B, MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1),
            MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_DTS")));
        byte[][] blocks = [.. Enumerable.Range(0, units.Length - 1).Select(i => MatroskaBuilder.SimpleBlock(1, i * 11, data[units[i]..units[i + 1]]))];
        byte[] damaged = MatroskaBuilder.Element(0x1F43B675, MatroskaBuilder.Element(0xBF, [1, 2, 3, 4]), MatroskaBuilder.Unsigned(0xE7, 0), blocks[0]);
        byte[] file = MatroskaBuilder.File(tracks, damaged, MatroskaBuilder.Cluster(0, blocks[1..]));

        (Report report, _) = Decode("failing.mka", file);

        // The frame, and the output that still depends on its state.
        Assert.Equal(1024 + 480, Assert.Single(report.Streams).Measurements!.WithheldSamples);
    }

    // The sampling frequency of a stream is not taken from a substream header whose CRC-16 fails, and in MP4 the ddts box is not held against one taken from it: every bit of one
    // header's first 12 bytes after the sync word, flipped alone.
    [Theory]
    [InlineData("dts/xll-coded/core-residual-long.dts")]
    [InlineData("dts/xll-coded/core-residual-long-in-mp4.mp4")]
    public void ASubstreamHeaderThatFailsItsCrcStatesNoSamplingFrequency(string name)
    {
        byte[] intact = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        int header = Units(intact)[3];
        List<int> wrong = [];
        for (int bit = 32; bit < 128; bit++)
        {
            byte[] data = [.. intact];
            data[header + (bit / 8)] ^= (byte)(0x80 >> (bit % 8));

            (Report report, _) = Decode(name, data);

            if (report.Streams.Any(s => s.SampleRate != 48000) || report.Findings.Any(f => f.Code == "dts.config-differs" && (f.Message.Contains("highest rate", StringComparison.Ordinal) || f.Message.Contains("FrameDuration", StringComparison.Ordinal))))
            {
                wrong.Add(bit);
            }
        }

        Assert.Empty(wrong);
    }

    // No checksum covers the core that channels are built on, so a verdict of such a stream says that it is not about all of the audio.
    [Fact]
    public void AStreamBuiltOnTheCoreSaysSoInItsVerdict()
    {
        (Report report, _) = Decode("dts/xll-coded/core-residual-band-crc.dts");

        ChecksumTally[] partial = [.. Assert.Single(report.Streams).Verification!.Checksums.Where(c => c.PartialReason is not null)];
        Assert.NotEmpty(partial);
        Assert.All(partial, c => Assert.Contains("built on the DTS core", c.PartialReason, StringComparison.Ordinal));
        Assert.Null(Assert.Single(report.Streams).Verification!.IsVerified);
    }

    // A stream whose first bytes are no audio starts a session after a loss: every sample is written, and those the core's history reaches into are left out of the
    // measurements as following a gap.
    [Fact]
    public void ASessionThatStartsAfterALossWritesEverySample()
    {
        const string name = "dts/xll-coded/core-residual-long.dts";
        byte[] data = [.. Enumerable.Repeat((byte)0x55, 100), .. File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name))];

        (Report report, _) = Decode(name, data);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(stream.Samples, stream.Verification!.DecodedSamples);
        StreamMeasurements m = stream.Measurements!;
        Assert.Equal((m.WithheldSamples, m.WithheldSamples), (m.WithheldByReason.AfterGap, m.LeadingWithheldSamples));
        Assert.True(m.WithheldSamples > 0);
    }

    // A unit that needs no core is decoded although its XCh is lost, in a session over an XCh core: it is written, the decoder raises nothing, and of the next unit, which
    // takes the center surround, the 480 samples that its filter's history reaches into are not written. The first unit of this fixture needs no core: the session takes
    // XCh's channel from the header's statement all the same.
    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void ACorelessUnitWithALostXchIsDecoded(int unit)
    {
        (Report report, _) = DecodeWithoutXch("core-residual-6-1-mixed", unit, unit);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(((20L * 512) - 480, 0L), (stream.Verification!.DecodedSamples, stream.Measurements!.LostSamples));
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.frame-invalid" or "dts.lossless-not-decoded");
    }

    // A unit whose sets take the center surround is lost with its XCh, and the units at the start that wait for it are too; each is counted once under that reason.
    [Theory]
    [InlineData(0, 2)]
    [InlineData(5, 5)]
    public void AUnitThatNeedsTheCenterSurroundIsLostWithItsXch(int first, int last)
    {
        (Report report, _) = DecodeWithoutXch("core-residual-6-1-long", first, last);

        StreamInfo stream = Assert.Single(report.Streams);
        int lost = last - first + 1;
        Assert.False(stream.Verification!.IsLossy);
        // What follows a loss at the start is written; elsewhere the first 480 samples after it are not.
        Assert.Equal((512L * lost, (512L * (20 - lost)) - (first == 0 ? 0 : 480)), (stream.Measurements!.LostSamples, stream.Verification.DecodedSamples));
        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.Contains("the core's XCh extension is missing or cannot be read", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Findings, f => f.Code == "decode.frame-invalid");
    }

    // With no XCh that can be read among the first five units, the core's decoder takes the stream and decodes all of it.
    [Fact]
    public void AStreamWhoseXchIsNeverThereIsDecodedAsItsCore()
    {
        (Report report, _) = DecodeWithoutXch("core-residual-6-1-long", 0, 19);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.True(stream.Verification!.IsLossy);
        Assert.Equal(20L * 512, stream.Verification.DecodedSamples);
        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.Contains("the core's XCh extension is missing or cannot be read", finding.Message, StringComparison.Ordinal);
    }

    // Sets that code the center surround without the core need no XCh: the stream is lossless without any.
    [Theory]
    [InlineData(0, 19)]
    [InlineData(5, 5)]
    public void ACenterSurroundCodedAsItIsNeedsNoXch(int first, int last)
    {
        (Report report, WaveOrderSink sink) = DecodeWithoutXch("core-residual-6-1-center-alone", first, last);
        (_, WaveOrderSink whole) = Decode("dts/xll-coded/core-residual-6-1-center-alone.dts");

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.False(stream.Verification!.IsLossy);
        Assert.Equal((20L * 512, 0L), (stream.Verification.DecodedSamples, stream.Measurements!.LostSamples));
        Assert.Equal(whole.Hash(), sink.Hash());
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.frame-invalid" or "dts.lossless-not-decoded");
    }

    // XCh's channel belongs to a surround pair (6.4.1): over another arrangement it is not taken in, and the core's extension keeps the stream from being decoded losslessly.
    [Fact]
    public void XchOverAnArrangementWithoutASurroundPairIsNotTakenIn()
    {
        const string name = "dts/xll-coded/core-residual-6-1.dts";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        for (int unit = 0; unit < 6; unit++)
        {
            // AMODE, the 6 bits that follow the synchronization word's 32 and 28 more (5.3.1): 9 (3/2) becomes 7 (3/1).
            int at = CoreStart(data, unit) + 7;
            int bits = (data[at] << 8) | data[at + 1];
            bits = (bits & ~(0x3F << 6)) | (7 << 6);
            (data[at], data[at + 1]) = ((byte)(bits >> 8), (byte)bits);
        }

        (Report report, _) = Decode(name, data);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.Contains("the core has an extension (XCh)", finding.Message, StringComparison.Ordinal);
    }

    // A unit whose core cannot be read is not said to lack XCh.
    [Fact]
    public void ADamagedCoreIsNotReportedAsALostXch()
    {
        const string name = "dts/xll-coded/core-residual-6-1-long.dts";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        data.AsSpan(CoreStart(data, 5) + 24, 16).Fill(0xFF);

        (Report report, _) = Decode(name, data);

        Assert.Contains(report.Findings, f => f.Code.StartsWith("dts.subframe", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Findings, f => f.Message.Contains("XCh extension is missing", StringComparison.Ordinal));
    }

    // Nor while the choice of the decoder waits for XCh: of the two units without a session, only the one whose core was read is said to lack it.
    [Fact]
    public void ADamagedCoreIsNotCountedAsALostXchWhileTheChoiceWaits()
    {
        const string name = "dts/xll-coded/core-residual-6-1-long.dts";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        data.AsSpan(CoreStart(data, 0) + 24, 16).Fill(0xFF);
        int core = CoreStart(data, 1);
        data[core + data.AsSpan(core).IndexOf(new byte[] { 0x5A, 0x5A, 0x5A, 0x5A })] = 0;

        (Report report, _) = Decode(name, data);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.StartsWith("A lossless frame is", finding.Message, StringComparison.Ordinal);
    }

    private static int CoreStart(byte[] data, int unit) =>
        Enumerable.Range(0, data.Length - 3).Where(i => data.AsSpan(i, 4).SequenceEqual(new byte[] { 0x7F, 0xFE, 0x80, 0x01 })).ElementAt(unit);

    // The fixture with XCh's synchronization word of the units first to last broken.
    private static (Report Report, WaveOrderSink Sink) DecodeWithoutXch(string fixture, int first, int last)
    {
        string name = $"dts/xll-coded/{fixture}.dts";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        for (int unit = first; unit <= last; unit++)
        {
            int core = CoreStart(data, unit);
            data[core + data.AsSpan(core).IndexOf(new byte[] { 0x5A, 0x5A, 0x5A, 0x5A })] = 0;
        }

        return Decode(name, data);
    }

    // Where the extension substreams of a stream of these start.
    private static int[] Units(byte[] data) => [.. Enumerable.Range(0, data.Length - 3).Where(i => data.AsSpan(i, 4).SequenceEqual(new byte[] { 0x64, 0x58, 0x20, 0x25 }))];

    // A stream with a core whose sets are not decoded keeps the core's session and says that the audio is the core's.
    [Theory]
    [InlineData("dts/xll-coded/decoding-delay.dts", "decoding delay")]
    public void AStreamWithACoreThatIsNotDecodedLosslesslySaysSo(string name, string reason)
    {
        (Report report, _) = Decode(name);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.Contains(reason, finding.Message, StringComparison.Ordinal);
        Assert.Equal(DecodeStatus.Decoded, Assert.Single(report.Streams).Verification!.Decoding);
    }

    // A core with XCh changes nothing for sets that need no core: they are decoded losslessly, and the units that waited for headers count as lost.
    [Theory]
    [InlineData("beside-xch-core", 6 * 1024, 0)]
    [InlineData("beside-xch-core-headers-late", 4 * 1024, 2 * 1024)]
    [InlineData("beside-xch-core-both-late", 2 * 1024, 4 * 1024)]
    [InlineData("beside-xch-core-unreadable", 8 * 1024, 0)]
    public void ALosslessStreamOverAnXchCoreIsDecodedLosslessly(string name, long measured, long lost)
    {
        (Report report, WaveOrderSink sink) = Decode($"dts/xll-coded/{name}.dts");

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.False(stream.Verification!.IsLossy);
        StreamMeasurements m = stream.Measurements!;
        Assert.Equal((7, measured, lost), (m.Channels, m.Samples, m.LostSamples));
        Assert.Equal(1, sink.Sessions);
        // Only the units lost before the headers could be read are counted.
        Assert.Equal(lost > 0, report.Findings.Any(f => f.Code == "dts.lossless-not-decoded"));
        Assert.DoesNotContain(report.Findings, f => f.Message.Contains("of the DTS core", StringComparison.Ordinal));
    }

    // Sets coded against an XCh core are decoded over the 6.1 core. The units that wait at the start for lossless headers count as lost, once each. The sets of this
    // fixture were not made with the core, so their samples are compared with nothing.
    [Fact]
    public void AStreamOverAnXchCoreWhoseSetsNeedTheCoreIsDecodedOverIt()
    {
        (Report report, WaveOrderSink sink) = Decode("dts/xll-coded/beside-xch-core-residual-late.dts");

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(7, stream.Channels);
        Assert.False(stream.Verification!.IsLossy);
        StreamMeasurements m = stream.Measurements!;
        Assert.Equal((7, 4 * 1024L, 2 * 1024L), (m.Channels, m.Samples, m.LostSamples));
        Assert.Equal(1, sink.Sessions);
        Assert.All(report.Findings.Where(f => f.Code == "dts.lossless-not-decoded"), f => Assert.Contains("the lossless headers cannot be read", f.Message, StringComparison.Ordinal));
    }

    // Where no frame among the first five holds XCh that can be read, the core's decoder takes a stream whose sets need the center surround, and says why.
    [Fact]
    public void AStreamWhoseSetsNeedAnXchThatNeverComesInTimeIsDecodedAsItsCore()
    {
        (Report report, WaveOrderSink sink) = Decode("dts/xll-coded/beside-xch-core-residual-unreadable.dts");

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.True(stream.Verification!.IsLossy);
        Assert.Equal(8 * 1024L, stream.Verification.DecodedSamples);
        Assert.Equal(1, sink.Sessions);
        Finding finding = Assert.Single(report.Findings, f => f.Code == "dts.lossless-not-decoded");
        Assert.Contains("the core's XCh extension is missing or cannot be read", finding.Message, StringComparison.Ordinal);
    }

    // A stream with a core takes one session, the lossless one or the core's, never both.
    [Theory]
    [InlineData("beside-xch-core")]
    [InlineData("first-header-damaged-beside-core")]
    [InlineData("residual-coded-beside-core")]
    public void NoCoreSessionRunsBesideALosslessOne(string name)
    {
        (_, WaveOrderSink sink) = Decode($"dts/xll-coded/{name}.dts");

        Assert.Equal(1, sink.Sessions);
    }

    // A stream that is still waiting for its headers when another one starts gets its session first: the sinks are in the order of the streams.
    [Fact]
    public void AStreamThatEndsWhileItWaitsIsDecodedBeforeTheNextOne()
    {
        byte[] waiting = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts/xll-coded/headers-damaged-all-beside-core.dts"));
        byte[] next = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts/xch-tones.dts"));

        (Report report, WaveOrderSink sink) = Decode("two.dts", [.. waiting, .. next]);

        Assert.Equal(2, report.Streams.Count);
        Assert.Equal([2, 7], sink.Channels);
    }

    // Samples beyond the storage width are confined to it, counted and left out of the measurements.
    [Fact]
    public void ASampleBeyondTheStorageWidthIsConfinedAndReported()
    {
        (Report report, _) = Decode("dts/xll-coded/out-of-range.dts");

        Assert.Single(report.Findings, f => f.Code == "dts.sample-out-of-range");
        StreamMeasurements m = Assert.Single(report.Streams).Measurements!;
        Assert.True(m.WithheldSamples > 0);
    }

    // A frame with an invalid segment is lost as a whole: the samples of the other frames stay, and its samples are counted as lost.
    [Fact]
    public void AFrameWithAnInvalidSegmentIsLostAsAWhole()
    {
        (Report report, _) = Decode("dts/xll-coded/segment-overrun.dts");

        Assert.Contains(report.Findings, f => f.Code == "dts.lossless-data-invalid");
        StreamInfo stream = Assert.Single(report.Streams);
        StreamMeasurements m = stream.Measurements!;
        Assert.True(m.LostSamples > 0);
        Assert.Equal(stream.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
    }

    // A band data CRC-16 that fails keeps the frame's samples in the output and withholds them from the measurements.
    [Fact]
    public void AFrameWhoseBandCrcFailsIsDecodedAndWithheld()
    {
        (Report report, _) = Decode("dts/xll-coded/band-crc-mismatch.dts");

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(DecodeStatus.Decoded, stream.Verification!.Decoding);
        Assert.Equal(stream.Samples, stream.Verification.DecodedSamples);
        StreamMeasurements m = stream.Measurements!;
        Assert.True(m.WithheldSamples > 0);
        Assert.Equal(0, m.LostSamples);
    }

    // The lattice holds a sample of a band back by up to 7 (XllBandJoin), so what is left out of one band's samples is that and 7 more, twice in the joined ones.
    [Theory]
    [InlineData(0, 2048, 2, 0)]
    [InlineData(100, 2048, 2, 214)]
    [InlineData(2000, 2048, 2, 2048)]
    [InlineData(100, 1024, 1, 100)]
    public void WhatIsLeftOutOfABandReachesSevenSamplesFurtherInTheJoinedOnes(int count, int samples, int bands, int expected) =>
        Assert.Equal(expected, XllFrameDecoder.Spread(count, samples, bands));

    // The joined samples of loud bands leave 24 bits: they are counted, limited and left out of the measurements.
    [Fact]
    public void JoinedSamplesOutsideTheResolutionAreReported()
    {
        (Report report, _) = Decode("dts/xll-coded/two-bands-loud-24.dts");

        Assert.Contains(report.Findings, f => f.Code == "dts.sample-out-of-range");
        Assert.True(Assert.Single(report.Streams).Measurements!.WithheldSamples > 0);
    }
}
