using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;
using Encspect.Tests.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The upmix of low-delay MPEG Surround (ISO/IEC 23003-2 Annex B): what is withheld after a loss, in slots and by the smoothing's memory, and the configurations its filter bank
// cannot work with, none of which may throw.
public class LdMpsWithheldTests
{
    private const int Bands = 15;

    // FramingInfo with one set, an independent frame or not, level differences and correlations in data mode 0 (default) or 1 (keep), and bsSmoothMode with its time.
    private static int[] Record(int slots, bool independent, string dataMode = "00", string smoothing = "00")
    {
        string bits = "00" + (independent ? "1" : "0") + dataMode + dataMode + smoothing;
        byte[] data = new byte[16];
        for (int i = 0; i < bits.Length; i++)
        {
            if (bits[i] == '1')
            {
                data[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        var reader = new AacBits(data, 0, bits.Length);
        int[] record = new int[MpsRecord.End];
        var config = new UsacMps.Config(Bands, 0, false, false, 0, slots, IsLowDelay: true);
        Assert.Null(UsacMps.Read(ref reader, config, false, new int[UsacMps.Figures], record));
        record[MpsRecord.Valid] = 1;
        return record;
    }

    // Units withheld after a loss, where unit n holds frames(n): the run from the first unit on, as FrameDecoder.Upmix does it.
    private static int Withheld(int slots, Func<int, int[]> frames, int units = 400, int shaping = 0, int settling = 0)
    {
        var config = new LdMpsConfig(48000, slots, 2, LdMpsConfig.Tree212, 0, false, 0, shaping, 0, 0, IsCut: false);
        var mps = new UsacMpsDecoder(config, slots, 64);
        float[] re = new float[slots * 64];
        float[] im = new float[slots * 64];
        MpsTrust trust = default;
        trust.Lose(mps);
        for (int n = 0; n < units; n++)
        {
            int[] record = frames(n);
            trust.Read(record, mps);
            mps.Process(record, re, im, 64, [], [], 0);
            if (!trust.Step(slots, mps, n < settling))
            {
                return n;
            }
        }

        return units;
    }

    // 384 slots for low delay, counted in slots and not in units: 48 units of 8 slots, 24 of 16.
    [Theory]
    [InlineData(8, 48)]
    [InlineData(16, 24)]
    public void TheSpanAfterALossIsCountedInSlots(int slots, int units) =>
        Assert.Equal(units, Withheld(slots, _ => Record(slots, true)));

    // While SBR behind the core settles, the decorrelator is fed a wrong high band: the slots count from its end.
    [Theory]
    [InlineData(8, 48)]
    [InlineData(16, 24)]
    public void TheSlotsCountFromTheEndOfSbrsSettling(int slots, int units) =>
        Assert.Equal(10 + units, Withheld(slots, _ => Record(slots, true), settling: 10));

    // The span also waits for a frame that codes its parameters across frequency, and the unit after it; with none it lasts.
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void TheSpanLastsUntilAnIndependentFrame(int slots)
    {
        Assert.Equal(40 + (384 / slots), Withheld(slots, n => Record(slots, n == 40, n == 40 ? "00" : "01")));
        Assert.Equal(400, Withheld(slots, _ => Record(slots, false, "01")));
    }

    // Subband-domain temporal processing holds energies that come from the matrices: the span lasts 160 slots from the frame that states the parameters, and low delay 384 from it for the decorrelator.
    [Fact]
    public void WithSubbandTemporalProcessingTheSpanLastsFromTheIndependentFrame() =>
        Assert.Equal(64, Withheld(16, n => Record(16, n == 40, n == 40 ? "00" : "01"), shaping: 1));

    // Smoothing keeps a part of the lost matrices: the span lasts until less than 1/8,192 is left of it, (1 - slots / time)^units, time 64 (bsSmoothTime 0) here.
    [Theory]
    [InlineData(8, 67)]
    [InlineData(16, 31)]
    public void WithSmoothingTheSpanLastsUntilItsStateIsRebuilt(int slots, int units) =>
        Assert.Equal(units, Withheld(slots, _ => Record(slots, true, smoothing: "1000")));

    // Mode 1 keeps the smoothing before it, which the loss took: nothing is known until a frame states its own.
    [Fact]
    public void SmoothingThatIsKeptFromALostFrameWaitsForAFrameThatStatesItsOwn()
    {
        Assert.Equal(400, Withheld(16, _ => Record(16, true, smoothing: "01")));
        Assert.Equal(24, Withheld(16, n => Record(16, true, smoothing: n < 20 ? "01" : "00")));
    }

    // ER AAC ELD of one channel at the rate of the index (Table 1.18), with low-delay SBR (dual-rate or downsampled, with the header of eld-sbr-mono-fixfix) or without, and
    // low-delay MPEG Surround at rateIndex with the slots.
    private static byte[] Config(int rateIndex, int frame, bool? isDualRate, int slots, int explicitRate = 0, int resolution = 2, int shaping = 0, int decorrelation = 0)
    {
        string bits = "11111" + "000111" + "0110" + "0001" + (frame == 480 ? "1" : "0") + "000";
        bits += isDualRate is { } dual ? "1" + (dual ? "1" : "0") + "0" + "1010101100100000" : "0";
        bits += "0010" + (rateIndex == 15 ? "0111" : "0100") + Binary(rateIndex, 4) + (rateIndex == 15 ? Binary(explicitRate, 24) : "") + Binary(slots - 1, 5) + Binary(resolution, 3) + "0111" + "00" + "0" + "000" + Binary(shaping, 2) + Binary(decorrelation, 2) + "000000";
        bits += "0000" + "00";
        byte[] data = new byte[(bits.Length + 7) / 8];
        for (int i = 0; i < bits.Length; i++)
        {
            if (bits[i] == '1')
            {
                data[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return data;

        static string Binary(int value, int width) => Convert.ToString(value, 2).PadLeft(width, '0');
    }

    private static List<byte[]> Units(string fixture, string folder)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, folder, fixture));
        return DecoderWorkTests.AacCases.Mp4Units(file).Units.Take(3).ToList();
    }

    private static byte[] Mp4(byte[] config, List<byte[]> units, int frame)
    {
        byte[] specific = [0x05, (byte)config.Length, .. config];
        byte[] decoder = [0x04, (byte)(13 + specific.Length), 0x40, 0x15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. specific];
        byte[] esds = Mp4Builder.FullBox("esds", [0x03, (byte)(3 + decoder.Length + 3), 0, 1, 0, .. decoder, 0x06, 1, 2]);
        return MovieOf(Mp4Builder.Box("mp4a", new byte[6], [0, 1], new byte[8], [0, 1, 0, 16, 0, 0, 0, 0, 0x5D, 0xC0, 0, 0], esds), units, frame);
    }

    // The file of the units under a sample entry.
    internal static byte[] MovieOf(byte[] entry, List<byte[]> units, int frame)
    {
        return Mp4Builder.FileWithMoov(
            offset => Mp4Builder.Trak(1, entry, Mp4Builder.Stts(units.Count, frame), Mp4Builder.Stsc(units.Count), Mp4Builder.Sizes(units.Select(u => u.Length)), Mp4Builder.ChunkOffsets([offset])),
            Unpooled.Join([.. units]));
    }

    private static Report Analyze(byte[] file)
    {
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        return Analyzer.CreateDefault().Analyze("eld.m4a", new MemoryStream(file), options);
    }

    // 32 time slots of 32 bands over a core of 512 (30 over one of 480) with dual-rate SBR fill a unit, but SBR's synthesis has 64 bands: the upmix is not applied.
    [Theory]
    [InlineData(512, 32, "eld-sbr-mono-fixfix.m4a")]
    [InlineData(480, 30, "eld-sbr-mono-480.m4a")]
    public void DualRateSbrWith32BandsIsDecodedToItsMonoCore(int frame, int slots, string fixture)
    {
        Report report = Analyze(Mp4(Config(6, frame, true, slots), Units(fixture, "mp4"), 2 * frame));

        Assert.Contains(report.Findings, f => f.Code == "aac.ld-mps-frame-length" && f.Message.Contains("dual-rate SBR with 32 filter bank bands", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.Equal(1, report.Streams.Single().Channels);
    }

    // A stream cut so that its first frame codes against frames before it is written whole, and left out of the measurements until the upmix has what it needs; a whole stream is not.
    [Fact]
    public void AStreamThatBeginsWithADependentFrameIsNotMeasuredAtItsStart()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-eld-v2-48-512.m4a"));
        (byte[] entry, List<byte[]> units) = DecoderWorkTests.AacCases.Mp4Units(file);

        Report whole = Analyze(MovieOf(entry, units, 1024));
        Report cut = Analyze(MovieOf(entry, [.. units.Skip(1)], 1024));

        Assert.Equal(0, whole.Streams.Single().Measurements!.WithheldByReason.StartUpFilter);
        var measured = cut.Streams.Single().Measurements!;
        Assert.True(measured.WithheldByReason.StartUpFilter > 0);
        Assert.Equal(measured.WithheldByReason.StartUpFilter, measured.WithheldByReason.Total);
        Assert.Equal((units.Count - 1) * 1024, cut.Streams.Single().Verification!.DecodedSamples);
    }

    // Every combination that the configuration can state of the upmix's rate, the core's length, SBR and the slots, on real access units.
    [Theory]
    [InlineData(512, null, "eld-mps-temporal-shaping-512.m4a", "aac")]
    [InlineData(480, null, "eld-mps-smoothing-480.m4a", "aac")]
    [InlineData(512, true, "eld-sbr-mono-fixfix.m4a", "mp4")]
    [InlineData(512, false, "eld-sbr-mono-fixfix.m4a", "mp4")]
    [InlineData(480, true, "eld-sbr-mono-480.m4a", "mp4")]
    [InlineData(480, false, "eld-sbr-mono-480.m4a", "mp4")]
    public void NoConfigurationMakesTheAnalysisFail(int frame, bool? isDualRate, string fixture, string folder)
    {
        List<byte[]> units = Units(fixture, folder);
        foreach (int rateIndex in new[] { 0, 3, 4, 5, 6, 7, 9, 12 })
        {
            for (int slots = 1; slots <= 32; slots++)
            {
                Report report = Analyze(Mp4(Config(rateIndex, frame, isDualRate, slots), units, isDualRate == true ? 2 * frame : frame));

                Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
            }
        }

        // Explicit rates on both sides of the limits of the classes of bands, and each parameter resolution, decorrelator configuration and temporal shaping at the slots that fill a unit.
        int fill = frame / 32;
        foreach (int slots in new[] { fill, fill / 2 })
        {
            foreach (int rate in new[] { 27712, 27713, 55425, 55426 })
            {
                Clean(Config(15, frame, isDualRate, slots, rate));
            }

            for (int resolution = 1; resolution <= 7; resolution++)
            {
                for (int decorrelation = 0; decorrelation <= 2; decorrelation++)
                {
                    Clean(Config(6, frame, isDualRate, slots, resolution: resolution, decorrelation: decorrelation));
                    Clean(Config(6, frame, isDualRate, slots, resolution: resolution, shaping: 1, decorrelation: decorrelation));
                }
            }
        }

        void Clean(byte[] config) =>
            Assert.DoesNotContain(Analyze(Mp4(config, units, isDualRate == true ? 2 * frame : frame)).Findings, f => f.Code is "decode.failed" or "parse.failed");
    }
}
