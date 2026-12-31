using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// Low-delay MPEG Surround in ER AAC ELD (ELD v2): the frame syntax of ISO/IEC 23003-2 Tables B.2 to B.5, the header of an LDSacDataFrame (Table B.18), the findings and the figures, on the
// files of libxaac's and Apple's encoders (make_eld_mps_fixtures.py, scripts/fixtures/macos/eld_encode.c) and frames written here from the syntax.
public class LdMpsTests
{
    private const string Base = "aac/xaac-eld-v2-48-512.m4a";

    private static UsacMps.Config LowDelay(int slots = 16, int bands = 5) => new(bands, 0, false, false, 0, slots, IsLowDelay: true);

    private static (string? Error, int[] Record, int Bits) Run(string bits, UsacMps.Config config)
    {
        byte[] data = new byte[(bits.Length + 7) / 8 + 16];
        for (int i = 0; i < bits.Length; i++)
        {
            if (bits[i] == '1')
            {
                data[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        var reader = new AacBits(data, 0, bits.Length);
        int[] record = new int[MpsRecord.End];
        int[] figures = new int[UsacMps.Figures];
        string? error = UsacMps.Read(ref reader, config, false, figures, record);
        return (error, record, reader.Position);
    }

    // FramingInfo with one set and no framing, independency 1, CLD mode 0, ICC mode 0, smoothing mode 0: every value is the default.
    // A configuration that its length cuts has no tree to speak of: the fields after the cut read as 0.
    [Fact]
    public void ACutConfigurationIsNotReportedAsAnotherTree()
    {
        var cut = new LdMpsConfig(0, 0, 0, 0, 0, false, 0, 0, 0, 0, IsCut: true);

        Assert.Equal("a length that cuts its fields short", cut.NotApplied(1, 512, false, false));
    }

    [Fact]
    public void A_frame_of_default_values_ends_after_its_smoothing_mode()
    {
        (string? error, _, int bits) = Run("00" + "1" + "00" + "00" + "00", LowDelay());

        Assert.Null(error);
        Assert.Equal(9, bits);
    }

    // Table B.3: bsParamSlot is ceil(log2(numSlots)) bits wide, so 9 time slots take 4 bits.
    [Fact]
    public void A_parameter_slot_has_the_width_of_the_slot_count()
    {
        (string? error, int[] record, int bits) = Run("11" + "0001" + "0111" + "1" + "0000" + "0000" + "0000", LowDelay(slots: 9));

        Assert.Null(error);
        Assert.Equal(1, record[MpsRecord.ParameterSlots]);
        Assert.Equal(7, record[MpsRecord.ParameterSlots + 1]);
        Assert.Equal(2 + 8 + 1 + 4 + 4 + 4, bits);
    }

    // Table B.5 has no bit for the direction of a time difference: the pair below codes its first set across time and its second across frequency, and reads no direction (a set of an independent
    // frame's first pair cannot differ from the frame before, so bsDiffType[1] is not read either).
    [Fact]
    public void A_pair_across_time_and_frequency_reads_no_direction()
    {
        // 2 sets, independent, CLD modes 3 3: pair, fine, stride 0, not PCM, diff0 time, one-dimensional codes; zero bits decode to the first values of the codebooks.
        (string? error, int[] record, _) = Run("01" + "1" + "1111" + "1" + "0" + "00" + "0" + "1" + "0" + new string('0', 200), LowDelay());

        Assert.Null(error);
        Assert.Equal(0, record[MpsRecord.SetAt(MpsRecord.Cld, 0) + MpsRecord.Direction]);
    }

    // The two places where libxaac reads otherwise (docs/design/eld-mps.md). A dependent frame's pair with the first set across time and the second across frequency reads no direction bit
    // (Table B.5); libxaac reads one.
    [Fact]
    public void A_dependent_pair_across_time_and_frequency_reads_no_direction_bit()
    {
        (string? error, _, int bits) = Run("01" + "0" + "1111" + "1" + "0" + "00" + "0" + "1" + "0" + new string('0', 200), LowDelay());

        Assert.Null(error);
        Assert.Equal(36, bits);
    }

    // An independent frame whose first coded data set is at the second parameter set reads no bsDiffType for it (Table B.4 counts coded data sets); libxaac counts parameter sets and reads one.
    [Fact]
    public void The_first_coded_data_set_of_an_independent_frame_has_no_difference_across_time()
    {
        (string? error, _, int bits) = Run("01" + "1" + "0011" + "0" + "00" + "0" + new string('0', 200), LowDelay());

        Assert.Null(error);
        Assert.Equal(29, bits);
    }

    // bsSmoothMode 2 and 3 (Table B.2 refers to ISO/IEC 23003-1 Table 19): a smoothing time, and with mode 3 a stride and a flag for each group of bands.
    [Theory]
    [InlineData("10" + "01", 11)]
    [InlineData("11" + "01" + "00" + "11111", 18)]
    public void Smoothing_modes_2_and_3_are_read(string smoothing, int expected)
    {
        (string? error, _, int bits) = Run("00" + "1" + "00" + "00" + smoothing, LowDelay());

        Assert.Null(error);
        Assert.Equal(expected, bits);
    }

    // bsTempShapeConfig 1 (subband temporal processing) and 2 (guided envelope shaping): an enable bit, then a flag per channel.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Temporal_shaping_in_low_delay_mode_has_an_enable_bit_and_a_flag_per_channel(int shaping)
    {
        UsacMps.Config config = LowDelay() with { TemporalShaping = shaping };
        (string? error, _, int bits) = Run("00" + "1" + "00" + "00" + "00" + "1" + "00", config);

        Assert.Null(error);
        Assert.Equal(12, bits);
    }

    [Fact]
    public void Arbitrary_downmix_gains_are_read_after_the_shaping_data()
    {
        (string? error, _, int bits) = Run("00" + "1" + "00" + "00" + "00" + "00", LowDelay() with { HasArbitraryDownmix = true });

        Assert.Null(error);
        Assert.Equal(11, bits);
    }

    [Fact]
    public void Smoothing_data_is_read_for_every_set_without_a_high_rate_mode()
    {
        (string? error, _, int bits) = Run("01" + "0" + "0000" + "0000" + "00" + "00", LowDelay());

        Assert.Null(error);
        Assert.Equal(2 + 1 + 4 + 4 + 4, bits);
    }

    // A frame may end where its smoothing data would start (Apple's AudioToolbox): that is no smoothing, not data past the payload.
    [Fact]
    public void A_frame_with_no_room_for_smoothing_data_is_not_smoothed()
    {
        (string? error, _, int bits) = Run("00" + "1" + "00" + "00" + "0", LowDelay());

        Assert.Null(error);
        Assert.Equal(7, bits);
    }

    [Theory]
    [InlineData("aac/apple-aacg-m4a-default-b24-st44.m4a")]
    [InlineData("aac/apple-aacg-m4a-default-b64-st44.m4a")]
    [InlineData("aac/apple-aacg-m4a-dual-b32-st44.m4a")]
    public void Apples_frames_without_smoothing_data_are_named(string name)
    {
        Finding finding = Assert.Single(Fixtures.AnalyzeMpeg(name).Findings, f => f.Code == "aac.ld-mps-smoothing-missing");

        Assert.Equal(Severity.Info, finding.Severity);
    }

    [Theory]
    [InlineData("aac/xaac-eld-v2-48-512.m4a", 15)]
    [InlineData("aac/xaac-eld-v2-48-480.m4a", 15)]
    [InlineData("aac/xaac-eld-v2-44-512.m4a", 15)]
    [InlineData("aac/xaac-eld-v2-32-480.m4a", 15)]
    [InlineData("aac/apple-aacg-m4a-default-b24-st44.m4a", 15)]
    [InlineData("aac/apple-aacg-m4a-default-b64-st44.m4a", 23)]
    [InlineData("aac/apple-aacg-m4a-dual-b32-st44.m4a", 15)]
    public void The_frames_of_the_encoders_files_are_all_read(string name, int bands)
    {
        Report report = Fixtures.AnalyzeMpeg(name);

        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("aac.ld-mps", StringComparison.Ordinal) && f.Code != "aac.ld-mps-smoothing-missing");
        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Contains("with SBR and MPEG Surround", stream.Codec, StringComparison.Ordinal);
        Assert.Contains($"{bands} parameter bands", Fixtures.ToGoldenJson(name, report), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("aac/xaac-eld-v2-decorr-1.m4a")]
    [InlineData("aac/xaac-eld-v2-decorr-2.m4a")]
    public void The_other_decorrelator_configurations_are_read(string name) =>
        Assert.DoesNotContain(Fixtures.AnalyzeMpeg(name).Findings, f => f.Code.StartsWith("aac.ld-mps", StringComparison.Ordinal));

    [Theory]
    [InlineData("aac/xaac-eld-v2-reserved-resolution.m4a", "aac.ld-mps-config-invalid")]
    [InlineData("aac/xaac-eld-v2-no-configuration.m4a", "aac.ld-mps-missing")]
    [InlineData("aac/xaac-eld-v2-payload-cut.m4a", "aac.ld-mps-data-invalid")]
    [InlineData("aac/xaac-eld-v2-split-frame.m4a", "aac.ld-mps-data-not-read")]
    [InlineData("aac/xaac-eld-v2-header-differs.m4a", "aac.ld-mps-header-differs")]
    [InlineData("aac/xaac-eld-v2-frame-length.m4a", "aac.ld-mps-frame-length")]
    public void Damaged_and_reserved_values_are_reported(string name, string code) => Assert.Contains(Fixtures.AnalyzeMpeg(name).Findings, f => f.Code == code);

    // Payloads that start between the bytes of their access unit: what follows each is read at its end, and the wrapped MPEG Surround data (EXT_DATA_LENGTH) as the frame it is.
    [Fact]
    public void Extension_payloads_that_do_not_start_on_a_byte_follow_each_other()
    {
        Report report = Fixtures.AnalyzeMpeg("aac/xaac-eld-v2-payloads.m4a");

        Assert.Equal("aac.ld-mps-data-not-read", Assert.Single(report.Findings).Code);
        string golden = Fixtures.ToGoldenJson("aac/xaac-eld-v2-payloads.m4a", report);
        Assert.Contains("Data Element Length", golden, StringComparison.Ordinal);
        Assert.Contains("EXT_FILL_DATA", golden, StringComparison.Ordinal);
        Assert.Contains("EXT_DYNAMIC_RANGE", golden, StringComparison.Ordinal);
    }

    // A header with a time alignment and an escaped length, and one whose configuration differs.
    [Fact]
    public void Headers_are_shown_and_the_frame_after_them_is_read()
    {
        Report report = Fixtures.AnalyzeMpeg("aac/xaac-eld-v2-header-differs.m4a");

        Assert.Equal("aac.ld-mps-header-differs", Assert.Single(report.Findings).Code);
        string golden = Fixtures.ToGoldenJson("aac/xaac-eld-v2-header-differs.m4a", report);
        Assert.Contains("Time Alignment", golden, StringComparison.Ordinal);
        Assert.Contains("\"value\": -3", golden, StringComparison.Ordinal);
        Assert.Contains("\"value\": 127", golden, StringComparison.Ordinal);
    }

    [Fact]
    public void Another_tree_is_named_and_its_frames_are_not_read()
    {
        Report report = Fixtures.AnalyzeDecoding("aac/xaac-eld-v2-tree-5151.m4a");

        Assert.DoesNotContain(report.Findings, f => f.Code is "aac.ld-mps-data-invalid" or "aac.ld-mps-config-invalid");
        Finding finding = Assert.Single(report.Findings, f => f.Code == "decode.mps-not-applied");
        Assert.Contains("tree configuration 0", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_decoder_applies_the_upmix_and_the_delay_is_that_of_its_filter_bank()
    {
        Report report = Fixtures.AnalyzeDecoding(Base);

        Assert.DoesNotContain(report.Findings, f => f.Code == "decode.mps-not-applied");
        Assert.Equal(2, Assert.Single(report.Streams).Channels);
        string golden = Fixtures.ToGoldenJson(Base, report);
        Assert.Contains("256.5", golden, StringComparison.Ordinal);
        Assert.DoesNotContain("64.5", golden, StringComparison.Ordinal);
    }

    // Without SBR the delay is the filter bank's alone, 256 samples with 64 bands and 128 with 32 (ISO/IEC 23003-2 5.4.3.1), and none is stated where the upmix is not applied.
    [Theory]
    [InlineData(48000, 8, 1, 256)]
    [InlineData(24000, 16, 1, 128)]
    [InlineData(48000, 8, 2, null)]
    public void Without_SBR_the_delay_of_the_upmix_is_stated(int rate, int slots, int coreChannels, int? delay)
    {
        var config = new AacConfig
        {
            ObjectType = 39,
            CoreSampleRate = rate,
            ChannelConfiguration = coreChannels,
            Channels = coreChannels,
            CoreFrameLength = 512,
            Sbr = false,
            LdMps = new LdMpsConfig(rate, slots, 1, LdMpsConfig.Tree212, 0, false, 0, 0, 0, 0, IsCut: false),
        };

        Assert.Equal(delay is null, BlockLog.LdMpsDelay(config) is null);
        if (delay is { } samples)
        {
            Assert.Equal(NodeValue.Integer(samples, "samples"), BlockLog.LdMpsDelay(config)!.Value.Value);
        }
    }

    // Truncations and single flipped bits of an ELD v2 file end in findings, never in a parser or decoder failure.
    [Fact]
    public void Damaged_copies_never_fail_the_parser()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-eld-v2-48-512.m4a"));
        int data = file.AsSpan().IndexOf("mdat"u8) + 4;
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => new NullSink() } };
        Analyzer analyzer = Analyzer.CreateDefault();
        var random = new Random(23);
        for (int i = 0; i < 200; i++)
        {
            byte[] copy = (byte[])file.Clone();
            if (i % 2 == 0)
            {
                copy[random.Next(data, copy.Length)] ^= (byte)(1 << random.Next(8));
                copy[random.Next(data - 200, data)] ^= (byte)(1 << random.Next(8));
            }
            else
            {
                Array.Resize(ref copy, random.Next(data - 40, copy.Length));
            }

            Report report = analyzer.Analyze("damaged.m4a", new MemoryStream(copy, writable: false), options);
            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        }
    }

    private sealed class NullSink : IPcmSink
    {
        public void Write(PcmBlock block)
        {
        }

        public void End(long samples)
        {
        }
    }
}
