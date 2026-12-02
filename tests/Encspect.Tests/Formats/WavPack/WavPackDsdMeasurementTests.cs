using Encspect.Core;
using Encspect.Host;
using Encspect.Tests.Measurement;

namespace Encspect.Tests.Formats.WavPack;

// WavPack's DSD streams measured through the host's DSD to PCM converter (docs/design/dsd-to-pcm.md): the opt-in output, the record of the conversion, the
// figures that stop at the passband's edge, the withheld outputs at the ends and around a failed set, and a golden of what measuring adds to each fixture.
public class WavPackDsdMeasurementTests
{
    public static TheoryData<string> Names => new()
    {
        "wavpack/external-dsd-64.wv",
        "wavpack/external-dsd-64-high.wv",
        "wavpack/external-dsd-64-mono.wv",
        "wavpack/external-dsd-128.wv",
        "wavpack/external-dsd-64-md5.wv",
        "wavpack/external-dsd-64-high-md5.wv",
        "wavpack/external-dsd-64-mono-md5.wv",
        "wavpack/built-dsd-stored-mode.wv",
        "wavpack/built-dsd-fast-history-only.wv",
        "wavpack/built-dsd-high-rate-step.wv",
        "wavpack/built-dsd-high-short.wv",
        "wavpack/built-dsd-invalid.wv",
        "wavpack/built-dsd-md5-changed.wv",
        "wavpack/built-dsd-rate-overflow.wv",
        "wavpack/built-dsd-stored-size.wv",
        "wavpack/external-dsd-64-modulator-2s.wv",
        "wavpack/external-dsd-128-modulator-2s.wv",
        "wavpack/damaged-units/dsd-modulator-block-crc-changed.wv",
    };

    private static Report Analyze(string name, DecodeOptions? options = null, IPcmSink? sink = null)
    {
        using Stream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        DecodeOptions decoding = options ?? new DecodeOptions { Measure = new MeasureOptions() };
        return Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, new AnalysisOptions { Decoding = decoding });
    }

    [Fact]
    public void ADsdStreamIsMeasuredAsPcmAt176400HzWithTheConversionOnTheRecord()
    {
        StreamMeasurements m = Analyze("wavpack/external-dsd-64.wv").Streams.Single().Measurements!;

        Assert.Equal(MeasurementStatus.Complete, m.Status);
        Assert.Equal(176_400, m.SampleRate);
        Assert.Equal(new DsdConversion { SourceBitRate = 2_822_400, OutputRate = 176_400, Decimation = 16, PassbandHertz = 80_000, StopbandTenths = m.Conversion!.StopbandTenths, FilterVersion = "dsd-pcm 1" }, m.Conversion);
        Assert.InRange(m.Conversion.StopbandTenths, 1400, 1500);
        Assert.Contains("converted from DSD64 to 176.4 kHz, passband to 80 kHz", MeasurementText.Lines(m, isLossy: false)[0].Text);
    }

    [Fact]
    public void TheFirstAndLastOutputsOfTheStreamAreWithheldAsFilterEdge()
    {
        StreamMeasurements m = Analyze("wavpack/external-dsd-64.wv").Streams.Single().Measurements!;

        // 55 outputs (110 bytes of support at 2 bytes an output) on each side, and every other position measured.
        Assert.Equal(110, m.WithheldSamples);
        Assert.Equal(110, m.WithheldByReason[WithholdReason.FilterEdge]);
        Assert.Equal((55, 55), (m.LeadingWithheldSamples, m.TrailingWithheldSamples));
        Assert.Equal(0, m.LostSamples);
        Assert.Equal(0, m.Gaps);
        Assert.Equal(65536 / 2 - 110, m.Samples);
    }

    [Fact]
    public void TheSearchedFiguresStopAtThePassbandsEdge()
    {
        foreach (string name in new[] { "wavpack/external-dsd-64.wv", "wavpack/external-dsd-128.wv", "wavpack/external-dsd-64-modulator-2s.wv" })
        {
            StreamMeasurements m = Analyze(name).Streams.Single().Measurements!;
            SpectrumFigures spectrum = m.Spectrum!;
            int edge = m.Conversion!.PassbandHertz;
            var frequencies = new List<int> { spectrum.Cutoff.StepFrequency, spectrum.Cutoff.TransitionStart, spectrum.Cutoff.Frequency, spectrum.Bandwidth.Frequency, spectrum.Slope.ToFrequency, spectrum.PartialCutoff.Frequency, spectrum.Holes.ToFrequency };
            frequencies.AddRange(spectrum.ChannelCutoffs.Select(c => c.Frequency));
            frequencies.AddRange(spectrum.NyquistEdges.Select(e => e.StepFrequency));
            if (spectrum.Coherence is { } coherence)
            {
                frequencies.Add(coherence.ToFrequency);
            }

            if (spectrum.ReplicatedBands is { } replicated)
            {
                frequencies.Add(replicated.RangeFrequency);
                frequencies.Add(replicated.ToFrequency);
            }

            if (spectrum.MidSide is { } midSide)
            {
                frequencies.Add(midSide.MidCutoff.StepFrequency);
                frequencies.Add(midSide.SideCutoff.StepFrequency);
            }

            Assert.All(frequencies, f => Assert.InRange(f, 0, edge));
            Assert.NotNull(spectrum.UltrasonicBandPower);
            Assert.Equal([20_000, 40_000], spectrum.UltrasonicBandPower!.Bands.Select(b => b.LowHertz));
            Assert.Equal([40_000, 80_000], spectrum.UltrasonicBandPower.Bands.Select(b => b.HighHertz));
        }
    }

    [Fact]
    public void BitDepthUsageAndClippingRunsAreLeftOutAndDigitalSilenceIsMeasured()
    {
        StreamMeasurements m = Analyze("wavpack/external-dsd-64-modulator-2s.wv").Streams.Single().Measurements!;
        LevelFigures levels = m.Levels!;

        Assert.False(levels.HasBitDepthAndClipping);
        Assert.Equal((0, 0, null), (levels.Stream.ClippingRuns, levels.Stream.ClippedSamples, levels.Stream.LowBitsUnused));
        Assert.True(levels.Stream.SilentStretches > 0, "the stretch of 0x55 converts to exact zeros");
        Assert.True(levels.Stream.SilentSamples >= 0.3 * 176_400 - 200);
        Assert.NotNull(m.Loudness);
        Assert.Equal(2, m.TruePeak!.Oversampling);
    }

    [Fact]
    public void ASinkThatDoesNotAskIsNeverGivenDsdAndOneThatDoesGetsTheBytes()
    {
        int declared = 0;
        var without = new DecodeOptions { Measure = new MeasureOptions(), Output = _ => { declared++; return null; } };
        Analyze("wavpack/external-dsd-64.wv", without);
        Assert.Equal(0, declared);

        var sink = new PcmHashingSink();
        var with = new DecodeOptions { WriteDsd = true, Output = sink.Declare };
        Report report = Analyze("wavpack/external-dsd-64.wv", with);
        Assert.Equal(SampleFormat.Dsd, sink.Format);
        Assert.Equal((352_800, 2, 8), (sink.SampleRate, sink.Channels, sink.Bits));
        Assert.Equal(report.Streams.Single().Verification!.DecodedSamples, sink.Samples);
        Assert.Equal(65536, sink.Samples);
    }

    [Fact]
    public void TheMeasuredFiguresDoNotChangeTheVerificationOrAFinding()
    {
        foreach (string name in new[] { "wavpack/external-dsd-64.wv", "wavpack/external-dsd-64-high-md5.wv", "wavpack/built-dsd-md5-changed.wv" })
        {
            Report plain = Analyze(name, new DecodeOptions());
            Report measured = Analyze(name);
            Assert.True(plain.Streams[0].Verification!.Checksums.SequenceEqual(measured.Streams[0].Verification!.Checksums), name);
            Assert.Equal(plain.Findings.Select(f => f.Code).Order(), measured.Findings.Where(f => !f.Code.StartsWith("measure.", StringComparison.Ordinal)).Select(f => f.Code).Order());
        }
    }

    [Fact]
    public void AFailedSetWithholdsItsOutputsAndTheOnesNextToItAsChecksumFailed()
    {
        Report report = Analyze("wavpack/damaged-units/dsd-modulator-block-crc-changed.wv");
        StreamMeasurements m = report.Streams.Single().Measurements!;

        Assert.Equal(1, report.Streams.Single().Verification!.Checksums.Sum(c => c.Failed) > 0 ? 1 : 0);
        // The set's 8,192 bytes are 4,096 outputs, with 55 more on each side; the ends are filter edges.
        Assert.InRange(m.WithheldByReason[WithholdReason.ChecksumFailed], 4096 + 108, 4096 + 112);
        Assert.Equal(110, m.WithheldByReason[WithholdReason.FilterEdge]);
        Assert.Equal(0, m.WithheldByReason[WithholdReason.AfterGap]);
        Assert.Equal(0, m.LostSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed");
    }

    [Fact]
    public void ABudgetThatRunsOutStopsTheConversionAndSaysSo()
    {
        Report report = Analyze("wavpack/external-dsd-64-modulator-2s.wv", new DecodeOptions { Measure = new MeasureOptions { MaxWork = 1 << 20 } });
        StreamMeasurements m = report.Streams.Single().Measurements!;

        Assert.Equal(MeasurementStatus.Stopped, m.Status);
        Assert.Contains(report.Findings, f => f.Code == "measure.limit");
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void MeasuringTheDsdAddsWhatTheMeasureGoldenHolds(string name)
    {
        string actual = MeasurementFixtureTests.Golden(Analyze(name), Path.GetFileNameWithoutExtension(name));
        string path = Fixtures.MpegCompanion(name, ".measure.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }
}
