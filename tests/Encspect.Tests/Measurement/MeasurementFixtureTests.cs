using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Measurement;

// Every measured fixture of tests/fixtures/measurement (the synthetic ones from make_measurement_fixtures.py and the lossy-derived ones from
// make_external_measurement_fixtures.py) against its manifest, whose figures measurement_model.py works out from the file with its own FFT, and
// against what the signal was built to have; measuring changes nothing else in the report; and a small golden of what measuring adds
// (<name>.measure.json, the grids replaced by their SHA-256, rewritten with ENCSPECT_UPDATE_GOLDEN=1).
public class MeasurementFixtureTests
{
    private static readonly string Directory_ = Path.Combine(Fixtures.FixtureDirectory, "measurement");

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles(Directory_, "*.flac").Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileNameWithoutExtension(path));
        }

        return data;
    }

    internal static Report Analyze(string name, MeasureOptions? measure, long? maxWork = null)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Directory_, name + ".flac"));
        return Analyzer.CreateDefault().Analyze(name + ".flac", stream, new AnalysisOptions { Decoding = new DecodeOptions { Measure = measure, MaxWork = maxWork } });
    }

    // Many blocks sit in the one 0.01 LU bin of the relative gate: a histogram that takes the bin whole reads about -17.1 (all 105 blocks) or -10.8 (the
    // loud tone's 20); BS.1770-5 equation 7 keeps the 56 blocks above the gate: -15.1 LUFS.
    [Fact]
    public void ManyBlocksInTheBinOfTheRelativeGateAreGatedOneByOne()
    {
        LoudnessFigures l = Analyze("synthetic-loudness-gate-straddle-8000", new MeasureOptions()).Streams.Single().Measurements!.Loudness!;

        Assert.True(l.IsGatedExactly);
        Assert.Equal(105, l.BlocksAboveAbsoluteGate);
        Assert.Equal(56, l.BlocksAboveRelativeGate);
        Assert.Equal(-151, l.IntegratedTenths);
    }

    private static JsonElement Manifest(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Directory_, name + ".expected.json"))).RootElement;

    [Theory]
    [MemberData(nameof(Names))]
    public void TheMeasurementsAgreeWithTheModelOfTheFile(string name)
    {
        JsonElement manifest = Manifest(name);
        JsonElement model = manifest.GetProperty("model");
        StreamMeasurements m = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!;

        Assert.Equal(MeasurementStatus.Complete, m.Status);
        Assert.Equal(model.GetProperty("samples").GetInt64(), m.Samples);
        Assert.Equal(model.GetProperty("first_position").GetInt64(), m.FirstPosition);
        Assert.Equal(model.GetProperty("lost_samples").GetInt64(), m.LostSamples);
        Assert.Equal(model.TryGetProperty("withheld_samples", out JsonElement withheld) ? withheld.GetInt64() : 0, m.WithheldSamples);
        Assert.Equal(model.GetProperty("gaps").GetInt32(), m.Gaps);
        Assert.Equal(model.GetProperty("sample_rate").GetInt32(), m.SampleRate);
        Assert.Equal(model.GetProperty("channels_measured").GetInt32(), m.ChannelsMeasured);
        Assert.Equal(model.GetProperty("fft_size").GetInt32(), m.Spectrum!.FftSize);
        Assert.Equal(model.GetProperty("frames").GetInt32(), m.Spectrum.Frames);

        // The rows agree to a tenth of a dB where they are above the rounding noise of the arithmetic, which a coherent signal has far below.
        AssertRows(model.GetProperty("combined"), m.Spectrum.Combined.Span, name);
        int channels = 0;
        foreach (JsonElement row in model.GetProperty("per_channel").EnumerateArray())
        {
            AssertRows(row, m.Spectrum.PerChannel[channels++].Span, name);
        }

        bool reliable = !(manifest.TryGetProperty("construction", out JsonElement built) && built.TryGetProperty("unspecified", out JsonElement unspecified) && unspecified.GetBoolean());
        if (reliable)
        {
            AssertCutoff(model.GetProperty("cutoff"), m.Spectrum.Cutoff, m.SampleRate, m.Spectrum.FftSize);
            int channel = 0;
            foreach (JsonElement cutoff in model.GetProperty("channel_cutoffs").EnumerateArray().Take(m.ChannelsMeasured))
            {
                AssertCutoff(cutoff, m.Spectrum.ChannelCutoffs[channel++], m.SampleRate, m.Spectrum.FftSize);
            }

            AssertBandwidth(model.GetProperty("bandwidth"), m.Spectrum.Bandwidth, m.SampleRate, m.Spectrum.FftSize);
            channel = 0;
            foreach (JsonElement bandwidth in model.GetProperty("channel_bandwidths").EnumerateArray().Take(m.ChannelsMeasured))
            {
                AssertBandwidth(bandwidth, m.Spectrum.ChannelBandwidths[channel++], m.SampleRate, m.Spectrum.FftSize);
            }

            AssertSlope(model.GetProperty("slope"), m.Spectrum.Slope);
            channel = 0;
            foreach (JsonElement slope in model.GetProperty("channel_slopes").EnumerateArray().Take(m.ChannelsMeasured))
            {
                AssertSlope(slope, m.Spectrum.ChannelSlopes[channel++]);
            }

            AssertPartial(model.GetProperty("partial_cutoff"), m.Spectrum.PartialCutoff, m.SampleRate, m.Spectrum.FftSize);
            AssertNyquistEdges(model.GetProperty("nyquist_edges"), m.Spectrum);
        }

        // The holes of the combined spectrum and the mid and side spectra of the pair, as the model's own FFT and its own reading of the rules give them.
        AssertHoles(model.GetProperty("holes"), m.Spectrum.Holes, name, reliable);
        JsonElement midSide = model.GetProperty("mid_side");
        if (midSide.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(m.Spectrum.MidSide);
        }
        else
        {
            MidSideFigures pair = m.Spectrum.MidSide!;
            Assert.Equal(midSide.GetProperty("left_channel").GetInt32(), pair.LeftChannel);
            Assert.Equal(midSide.GetProperty("right_channel").GetInt32(), pair.RightChannel);
            AssertRows(midSide.GetProperty("mid"), pair.Mid.Span, name + " (mid)");
            AssertRows(midSide.GetProperty("side"), pair.Side.Span, name + " (side)");
            AssertHoles(midSide.GetProperty("mid_holes"), pair.MidHoles, name + " (mid)", reliable);
            AssertHoles(midSide.GetProperty("side_holes"), pair.SideHoles, name + " (side)", reliable);
            if (reliable)
            {
                AssertCutoff(midSide.GetProperty("mid_cutoff"), pair.MidCutoff, m.SampleRate, m.Spectrum.FftSize);
                AssertCutoff(midSide.GetProperty("side_cutoff"), pair.SideCutoff, m.SampleRate, m.Spectrum.FftSize);
            }
        }

        // The inter-channel coherence of the pair: the frequencies and the frames exact, the rows and the shares within a tenth of a percent.
        JsonElement coherence = model.GetProperty("coherence");
        if (coherence.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(m.Spectrum.Coherence);
        }
        else
        {
            AssertCoherence(coherence, m.Spectrum.Coherence!, model, name);
        }

        // The replicated bands (Step 9) from the model's own counters: the reason, the frames and the stretches exact, the shares of the bands within a few tenths of a percent.
        AssertReplicated(model.GetProperty("replicated_bands"), m, name, reliable);

        // The levels: every count and the DC offset exact, the tenths of a dB exactly (the model works them out in 60 decimal digits).
        JsonElement levels = model.GetProperty("levels");
        Assert.Equal(levels.GetProperty("bits").GetInt32(), m.Levels!.BitsPerSample);
        Assert.Equal(SampleFormat.Integer, m.Levels.Format);
        Assert.Equal(levels.GetProperty("bits_in_use").GetInt32(), m.Levels.ClippingBitsInUse);
        Assert.Equal(levels.GetProperty("minimum_silent_stretch").GetInt32(), m.Levels.MinimumSilentStretch);
        AssertLevels(levels.GetProperty("stream"), m.Levels.Stream, $"{name} stream");
        int channelIndex = 0;
        foreach (JsonElement channel in levels.GetProperty("channels").EnumerateArray())
        {
            AssertLevels(channel, m.Levels.Channels[channelIndex], $"{name} channel {channelIndex}");
            channelIndex++;
        }

        Assert.Equal(m.ChannelsMeasured, m.Levels.Channels.Count);

        AssertLoudness(model.GetProperty("loudness"), m.Loudness!, name);
        AssertTruePeak(model.GetProperty("true_peak"), m.TruePeak!, name);

        // The grids' time axis and the waveform's extremes, which are exact.
        Assert.Equal(model.GetProperty("spectrogram_columns").GetInt32(), m.Spectrogram!.Columns);
        Assert.Equal(model.GetProperty("hops_per_column").GetInt32(), m.Spectrogram.HopsPerColumn);
        Assert.Equal(m.Spectrogram.Columns * 512, m.Spectrogram.Power.Length);
        int index = 0;
        foreach (JsonElement wave in model.GetProperty("waveform").EnumerateArray())
        {
            short[] minimum = [.. wave.GetProperty("minimum").EnumerateArray().Select(v => (short)v.GetInt32())];
            short[] maximum = [.. wave.GetProperty("maximum").EnumerateArray().Select(v => (short)v.GetInt32())];
            Assert.True(minimum.AsSpan().SequenceEqual(m.Waveform!.Minimum.Span.Slice(index * m.Waveform.Columns, m.Waveform.Columns)), $"{name}: waveform minimum of channel {index}");
            Assert.True(maximum.AsSpan().SequenceEqual(m.Waveform.Maximum.Span.Slice(index * m.Waveform.Columns, m.Waveform.Columns)), $"{name}: waveform maximum of channel {index}");
            index++;
        }
    }

    // The model works the loudness out from the definitions on the whole lists of blocks in doubles; the analyzer gates every block and value on its own as well
    // (histograms only beyond 131,072 values), so a figure may differ by a tenth where the model's value lies at a rounding boundary.
    private static void AssertFigure(JsonElement expected, int tenths, LoudnessAbsence absence, string what)
    {
        JsonElement value = expected.GetProperty("tenths");
        if (value.ValueKind == JsonValueKind.Null)
        {
            string kind = expected.GetProperty("absence").GetString()!;
            if (kind == "none")
            {
                Assert.True(absence == LoudnessAbsence.None && tenths == MeasurementLimits.NoLevel, $"{what}: reads {tenths} ({absence}), the model has minus infinity");
            }
            else
            {
                Assert.True(absence == (kind == "too_short" ? LoudnessAbsence.TooShort : LoudnessAbsence.BelowGate), $"{what}: {absence}, the model {kind}");
            }
        }
        else
        {
            Assert.True(absence == LoudnessAbsence.None && Math.Abs(tenths - value.GetInt32()) <= 1, $"{what}: reads {tenths} ({absence}), the model {value.GetInt32()}");
        }
    }

    private static void AssertLoudness(JsonElement model, LoudnessFigures actual, string name)
    {
        if (model.TryGetProperty("not_measured", out JsonElement reason))
        {
            Assert.Equal(reason.GetString(), actual.NotMeasured);
            return;
        }

        Assert.Null(actual.NotMeasured);
        Assert.Equal(model.GetProperty("weights").EnumerateArray().Select(w => w.GetInt32()), actual.ChannelWeights);
        Assert.Equal(model.GetProperty("blocks").GetInt64(), actual.Blocks);
        Assert.Equal(model.GetProperty("blocks_above_absolute_gate").GetInt64(), actual.BlocksAboveAbsoluteGate);
        AssertFigure(model.GetProperty("integrated"), actual.IntegratedTenths, actual.IntegratedAbsence, $"{name} integrated loudness");
        AssertFigure(model.GetProperty("momentary"), actual.MaximumMomentaryTenths, actual.MomentaryAbsence, $"{name} maximum momentary loudness");
        AssertFigure(model.GetProperty("short_term"), actual.MaximumShortTermTenths, actual.ShortTermAbsence, $"{name} maximum short-term loudness");
        JsonElement range = model.GetProperty("range");
        if (range.GetProperty("tenths").ValueKind == JsonValueKind.Null)
        {
            AssertFigure(range, actual.RangeTenths, actual.RangeAbsence, $"{name} loudness range");
        }
        else
        {
            Assert.Equal(LoudnessAbsence.None, actual.RangeAbsence);
            Assert.True(Math.Abs(actual.RangeTenths - range.GetProperty("tenths").GetInt32()) <= 1, $"{name}: loudness range {actual.RangeTenths}, the model {range.GetProperty("tenths").GetInt32()}");
            Assert.True(Math.Abs(actual.RangeLowTenths - model.GetProperty("range_low_tenths").GetInt32()) <= 1, $"{name}: range low");
            Assert.True(Math.Abs(actual.RangeHighTenths - model.GetProperty("range_high_tenths").GetInt32()) <= 1, $"{name}: range high");
        }

        Assert.Equal(model.GetProperty("short_term_values").GetInt32() > 0, actual.ShortTerm is not null);
        if (actual.ShortTerm is not null && actual.StepsPerPoint == 1)
        {
            Assert.Equal(model.GetProperty("short_term_values").GetInt32(), actual.ShortTerm.Values.Length);
            JsonElement first = model.GetProperty("short_term_first_tenths");
            double expected = first.ValueKind == JsonValueKind.Null ? -700 : first.GetInt32();
            Assert.True(Math.Abs((actual.ShortTerm.Values.Span[0] * 10) - expected) <= 1.01, $"{name}: first short-term value");
        }
    }

    public static TheoryData<string> LoudnessNames()
    {
        var data = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles(Directory_, "synthetic-loudness-*.flac").Concat(Directory.EnumerateFiles(Directory_, "synthetic-truepeak-*.flac")).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileNameWithoutExtension(path));
        }

        return data;
    }

    // What the loudness fixtures were built to read (construction.loudness), whatever the model says: the document's figures with its tolerance.
    [Theory]
    [MemberData(nameof(LoudnessNames))]
    public void TheLoudnessIsWhatTheSignalWasBuiltToHave(string name)
    {
        JsonElement built = Manifest(name).GetProperty("construction").GetProperty("loudness");
        StreamMeasurements m = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!;
        LoudnessFigures l = m.Loudness!;
        double tolerance = built.TryGetProperty("tolerance", out JsonElement t) ? t.GetDouble() : 0.1;
        if (built.TryGetProperty("integrated", out JsonElement integrated))
        {
            LoudnessSignals.AssertNear(l.IntegratedTenths, integrated.GetDouble(), tolerance, name + " I");
        }

        if (built.TryGetProperty("momentary", out JsonElement momentary))
        {
            LoudnessSignals.AssertNear(l.MaximumMomentaryTenths, momentary.GetDouble(), tolerance, name + " M");
        }

        if (built.TryGetProperty("short_term", out JsonElement shortTerm))
        {
            LoudnessSignals.AssertNear(l.MaximumShortTermTenths, shortTerm.GetDouble(), tolerance, name + " S");
        }

        if (built.TryGetProperty("range", out JsonElement range))
        {
            LoudnessSignals.AssertNear(l.RangeTenths, range.GetDouble(), built.GetProperty("range_tolerance").GetDouble(), name + " LRA");
        }

        if (built.TryGetProperty("short_term_values_at_least", out JsonElement values))
        {
            // The loudness range is compared with the other tools from this many short-term values on (the cross-check's LRA_VALUES).
            Assert.Equal(LoudnessAbsence.None, l.RangeAbsence);
            Assert.True(l.ShortTerm!.Values.Length * l.StepsPerPoint >= values.GetInt32());
        }

        if (built.TryGetProperty("weights", out JsonElement weights))
        {
            Assert.Equal(weights.EnumerateArray().Select(w => w.GetInt32()), l.ChannelWeights);
        }

        if (built.TryGetProperty("below_gate", out _))
        {
            Assert.Equal(LoudnessAbsence.BelowGate, l.IntegratedAbsence);
        }

        if (built.TryGetProperty("gated_out", out _))
        {
            // The loud tone's 17 blocks and those that overlap its end pass both gates; the quiet tone's pass only the absolute one.
            Assert.InRange(l.BlocksAboveRelativeGate, 17, 20);
            Assert.True(l.BlocksAboveAbsoluteGate > l.BlocksAboveRelativeGate + 10);
        }

        if (built.TryGetProperty("gap", out _))
        {
            // Runs of 8,192 and 11,712 samples, and no block of 3,200 samples spans the gap: 7 + 11 blocks, not the 23 of the unbroken signal.
            Assert.Equal(1, m.Gaps);
            Assert.Equal(18, l.Blocks);
        }

        if (built.TryGetProperty("true_peak_left", out JsonElement peak))
        {
            LoudnessSignals.AssertNear(m.TruePeak!.ChannelTenths[0], peak.GetDouble(), built.GetProperty("true_peak_tolerance").GetDouble(), name + " true peak");
            Assert.True(m.TruePeak.ChannelTenths[0] > m.Levels!.Channels[0].SamplePeakTenths + 20, "the true peak is above the sample peak");
        }

        if (built.TryGetProperty("true_peak_equals_sample_peak", out _))
        {
            Assert.Equal(1, m.TruePeak!.Oversampling);
            Assert.Equal(m.Levels!.Stream.SamplePeakTenths, m.TruePeak.StreamTenths);
        }
    }

    [Fact]
    public void TheSamePairIsOneAndAHalfDecibelsLouderAsASurroundPairThanAsARearPair()
    {
        int rear = Analyze("synthetic-loudness-7-1-rear-pair-8000", new MeasureOptions()).Streams.Single().Measurements!.Loudness!.IntegratedTenths;
        int surround = Analyze("synthetic-loudness-5-1-surround-pair-8000", new MeasureOptions()).Streams.Single().Measurements!.Loudness!.IntegratedTenths;
        Assert.InRange(surround - rear, 14, 16);
    }

    private static void AssertTruePeak(JsonElement model, TruePeakFigures actual, string name)
    {
        if (model.TryGetProperty("not_measured", out JsonElement reason))
        {
            Assert.Equal(reason.GetString(), actual.NotMeasured);
            return;
        }

        Assert.Equal(model.GetProperty("oversampling").GetInt32(), actual.Oversampling);
        int channel = 0;
        foreach (JsonElement expected in model.GetProperty("channels").EnumerateArray())
        {
            int tenths = actual.ChannelTenths[channel++];
            if (expected.ValueKind == JsonValueKind.Null)
            {
                Assert.Equal(MeasurementLimits.NoLevel, tenths);
            }
            else
            {
                Assert.True(tenths != MeasurementLimits.NoLevel && Math.Abs(tenths - expected.GetInt32()) <= 1, $"{name} channel {channel}: true peak {tenths}, the model {expected.GetInt32()}");
            }
        }
    }

    private static void AssertLevels(JsonElement expected, ChannelLevels actual, string where)
    {
        void Tenths(string key, int value)
        {
            JsonElement e = expected.GetProperty(key);
            if (e.ValueKind == JsonValueKind.Null)
            {
                Assert.True(value == MeasurementLimits.NoLevel, $"{where}: {key} reads {value}, the model has none");
            }
            else
            {
                Assert.True(value != MeasurementLimits.NoLevel && value == e.GetInt32(), $"{where}: {key} reads {value}, the model {e.GetInt32()}");
            }
        }

        void Exact(string key, long value) => Assert.True(expected.GetProperty(key).GetInt64() == value, $"{where}: {key} reads {value}, the model {expected.GetProperty(key).GetInt64()}");

        Tenths("sample_peak_tenths", actual.SamplePeakTenths);
        Tenths("rms_tenths", actual.RmsTenths);
        Tenths("dc_tenths", actual.DcOffsetTenths);
        Exact("dc_micropercent", actual.DcOffsetMicropercent);
        Exact("clipping_runs", actual.ClippingRuns);
        Exact("clipped_samples", actual.ClippedSamples);
        Exact("longest_clipping_run", actual.LongestClippingRun);
        Exact("silent_stretches", actual.SilentStretches);
        Exact("silent_samples", actual.SilentSamples);
        Exact("longest_silent_stretch", actual.LongestSilentStretch);
        Exact("silent_at_start", actual.SilentAtStart);
        Exact("silent_at_end", actual.SilentAtEnd);
        Exact("zero_samples", actual.ZeroSamples);
        Exact("highest_magnitude", actual.HighestMagnitude);
        JsonElement bits = expected.GetProperty("low_bits_unused");
        Assert.Equal(bits.ValueKind == JsonValueKind.Null ? null : bits.GetInt32(), actual.LowBitsUnused);
    }

    // What the levels fixtures were built to have (construction.levels, exact where the construction fixes a figure), whatever the model says.
    [Theory]
    [MemberData(nameof(Names))]
    public void TheLevelsAreWhatTheSignalWasBuiltToHave(string name)
    {
        if (!Manifest(name).TryGetProperty("construction", out JsonElement construction) || !construction.TryGetProperty("levels", out JsonElement built))
        {
            return;
        }

        LevelFigures levels = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!.Levels!;
        AssertBuilt(built.GetProperty("stream"), levels.Stream, name + " stream");
        if (built.TryGetProperty("spans", out JsonElement spans))
        {
            AssertSpans(spans, levels.Spans!, name);
        }

        if (built.TryGetProperty("channels", out JsonElement channels))
        {
            int index = 0;
            foreach (JsonElement channel in channels.EnumerateArray())
            {
                AssertBuilt(channel, levels.Channels[index], $"{name} channel {index++}");
            }
        }
    }

    // The low bits unused per span the fixture was built to have, worked out by the prototype scripts/fixtures/lossywav_figures.py (another implementation).
    private static void AssertSpans(JsonElement built, LowBitsSpanFigures actual, string name)
    {
        long[] distribution = [.. built.GetProperty("distribution").EnumerateArray().Select(e => e.GetInt64())];
        Assert.True(distribution.AsSpan().SequenceEqual(actual.Distribution.ToArray()), $"{name}: distribution {string.Join(' ', actual.Distribution)}, built {string.Join(' ', distribution)}");
        Assert.Equal(
            [built.GetProperty("spans").GetInt64(), built.GetProperty("silent_spans").GetInt64(), built.GetProperty("thin_spans").GetInt64(), built.GetProperty("short_spans").GetInt64(), built.GetProperty("spans_above_low_bits_unused").GetInt64()],
            [actual.Spans, actual.SilentSpans, actual.ThinSpans, actual.ShortSpans, actual.SpansAboveLowBitsUnused]);
        Assert.Equal(
            [built.GetProperty("changes").GetInt64(), built.GetProperty("change_moments").GetInt64(), built.GetProperty("grid").GetInt64(), built.GetProperty("moments_on_grid").GetInt64()],
            [actual.Changes, actual.ChangeMoments, actual.Grid, actual.MomentsOnGrid]);
        Assert.Equal(
            [built.GetProperty("times").GetInt64(), built.GetProperty("times_with_equal_counts").GetInt64()],
            [actual.Times, actual.TimesWithEqualCounts]);
    }

    private static void AssertBuilt(JsonElement built, ChannelLevels actual, string where)
    {
        foreach (JsonProperty property in built.EnumerateObject())
        {
            object? got = property.Name switch
            {
                "sample_peak_tenths" => (object?)(actual.SamplePeakTenths == MeasurementLimits.NoLevel ? null : actual.SamplePeakTenths),
                "rms_tenths" => actual.RmsTenths == MeasurementLimits.NoLevel ? null : actual.RmsTenths,
                "dc_micropercent" => actual.DcOffsetMicropercent,
                "clipping_runs" => actual.ClippingRuns,
                "clipped_samples" => actual.ClippedSamples,
                "longest_clipping_run" => actual.LongestClippingRun,
                "silent_stretches" => actual.SilentStretches,
                "silent_samples" => actual.SilentSamples,
                "longest_silent_stretch" => actual.LongestSilentStretch,
                "silent_at_start" => actual.SilentAtStart,
                "silent_at_end" => actual.SilentAtEnd,
                "zero_samples" => actual.ZeroSamples,
                "low_bits_unused" => actual.LowBitsUnused,
                "highest_magnitude" => actual.HighestMagnitude,
                _ => throw new InvalidOperationException(property.Name),
            };
            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                Assert.True(got is null, $"{where}: {property.Name} reads {got}, built to have none");
            }
            else
            {
                Assert.True(got is not null && Convert.ToInt64(got, System.Globalization.CultureInfo.InvariantCulture) == property.Value.GetInt64(), $"{where}: {property.Name} reads {got}, built to have {property.Value.GetInt64()}");
            }
        }
    }

    private static void AssertRows(JsonElement expected, ReadOnlySpan<short> actual, string name)
    {
        int row = 0;
        foreach (JsonElement value in expected.EnumerateArray())
        {
            short got = actual[row];
            if (value.ValueKind != JsonValueKind.Null && got != MeasurementLimits.NoPower && value.GetInt32() > -1700 && got > -1700)
            {
                Assert.True(Math.Abs(value.GetInt32() - got) <= 1, $"{name}: row {row} reads {got}, the model {value.GetInt32()}");
            }

            row++;
        }
    }

    private static void AssertCutoff(JsonElement model, SpectralCutoff actual, int rate, int size)
    {
        if (!model.GetProperty("is_searched").GetBoolean())
        {
            Assert.False(actual.IsSearched);
            return;
        }

        int rowHertz = (int)Math.Ceiling((double)rate * (size / 1024) / size);
        Assert.Equal(model.GetProperty("is_found").GetBoolean(), actual.IsFound);
        Assert.InRange(actual.StepTenthsOfDb, model.GetProperty("step_tenths").GetInt32() - 2, model.GetProperty("step_tenths").GetInt32() + 2);
        Assert.InRange(actual.StepFrequency, model.GetProperty("step_frequency").GetInt32() - rowHertz, model.GetProperty("step_frequency").GetInt32() + rowHertz);
        Assert.InRange(actual.FramesWithSignal, model.GetProperty("frames_with_signal").GetInt32() - 1, model.GetProperty("frames_with_signal").GetInt32() + 1);
        Assert.InRange(actual.FramesShowing, model.GetProperty("frames_showing").GetInt32() - 1, model.GetProperty("frames_showing").GetInt32() + 1);
        if (actual.IsFound)
        {
            Assert.InRange(actual.Frequency, model.GetProperty("frequency").GetInt32() - rowHertz, model.GetProperty("frequency").GetInt32() + rowHertz);
            Assert.InRange(actual.TransitionStart, model.GetProperty("transition_start").GetInt32() - rowHertz, model.GetProperty("transition_start").GetInt32() + rowHertz);
        }

    }

    // The Nyquist edges of the combined spectrum: the rates, the frequencies and the frames exact, the levels within a tenth of a dB (the model's rows differ by a tenth of a dB at most).
    private static void AssertNyquistEdges(JsonElement model, SpectrumFigures actual)
    {
        Assert.Equal(model.GetProperty("is_searched").GetBoolean(), actual.IsNyquistEdgeSearched);
        JsonElement[] expected = [.. model.GetProperty("edges").EnumerateArray()];
        Assert.Equal(expected.Select(e => e.GetProperty("lower_rate").GetInt32()), actual.NyquistEdges.Select(e => e.LowerRate));
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].GetProperty("step_frequency").GetInt32(), actual.NyquistEdges[i].StepFrequency);
            Assert.InRange(actual.NyquistEdges[i].StepTenthsOfDb, expected[i].GetProperty("step_tenths").GetInt32() - 1, expected[i].GetProperty("step_tenths").GetInt32() + 1);
            Assert.InRange(actual.NyquistEdges[i].AboveTenthsOfDb, expected[i].GetProperty("above_tenths").GetInt32() - 1, expected[i].GetProperty("above_tenths").GetInt32() + 1);
            Assert.InRange(actual.NyquistEdges[i].FramesWithSignal, expected[i].GetProperty("frames_with_signal").GetInt32() - 1, expected[i].GetProperty("frames_with_signal").GetInt32() + 1);
            Assert.InRange(actual.NyquistEdges[i].FramesShowing, expected[i].GetProperty("frames_showing").GetInt32() - 1, expected[i].GetProperty("frames_showing").GetInt32() + 1);
        }
    }

    // The model's slope from its own rows, in integers as the analyzer's: the rows differ by a tenth of a dB at most, so a figure may differ by a few tenths.
    private static void AssertSlope(JsonElement model, SpectralSlope actual)
    {
        if (!model.GetProperty("is_searched").GetBoolean())
        {
            Assert.False(actual.IsSearched);
            return;
        }

        Assert.Equal(model.GetProperty("is_found").GetBoolean(), actual.IsFound);
        Assert.InRange(actual.TopStepTenthsOfDb, model.GetProperty("top_step_tenths").GetInt32() - 2, model.GetProperty("top_step_tenths").GetInt32() + 2);
        if (actual.IsFound)
        {
            Assert.Equal(model.GetProperty("from_frequency").GetInt32(), actual.FromFrequency);
            Assert.Equal(model.GetProperty("to_frequency").GetInt32(), actual.ToFrequency);
            Assert.InRange(actual.FallTenthsOfDb, model.GetProperty("fall_tenths").GetInt32() - 2, model.GetProperty("fall_tenths").GetInt32() + 2);
            Assert.InRange(actual.TenthsOfDbPerKilohertz, model.GetProperty("tenths_per_kilohertz").GetInt32() - 2, model.GetProperty("tenths_per_kilohertz").GetInt32() + 2);
        }
    }

    // The model's bandwidth from its own FFT: the rows differ by a tenth of a dB, so the run may end a row away and the floor differ by a tenth.
    private static void AssertBandwidth(JsonElement model, SpectralBandwidth actual, int rate, int size)
    {
        if (!model.GetProperty("is_searched").GetBoolean())
        {
            Assert.False(actual.IsSearched);
            return;
        }

        int rowHertz = (int)Math.Ceiling((double)rate * (size / 1024) / size);
        Assert.Equal(model.GetProperty("is_found").GetBoolean(), actual.IsFound);
        if (actual.IsFound)
        {
            Assert.InRange(actual.Frequency, model.GetProperty("frequency").GetInt32() - rowHertz, model.GetProperty("frequency").GetInt32() + rowHertz);
            Assert.InRange(actual.FloorTenthsOfDb, model.GetProperty("floor_tenths").GetInt32() - 2, model.GetProperty("floor_tenths").GetInt32() + 2);
        }
        else
        {
            Assert.Equal(model.GetProperty("reason").GetString() == "reaches_top" ? SpectralBandwidthReason.ReachesTop : SpectralBandwidthReason.Slope, actual.Reason);
        }
    }

    // The cells are counts of tests of the model's rows against the analyzer's, which differ by about 1e-12 relative: a cell at the edge of a level of the
    // counters (a coherent signal's power can sit on a power of two) or of a threshold can fall on the other side, so a few percent of the cells may differ (3 %, 6 % for a pure tone)
    // (a pure tone at 8,000 Hz with 3.2 %); the range is exact where the cutoff and the bandwidth it comes from are (a signal that is not unspecified).
    // The coherence fixtures are built to have a start (or none): found exactly where the construction says, and within one band of 1 kHz of it.
    [Theory]
    [InlineData("synthetic-coherence-side-12-db")]
    [InlineData("synthetic-coherence-above-4000")]
    [InlineData("synthetic-coherence-factor-384")]
    [InlineData("synthetic-coherence-factor-1152")]
    [InlineData("synthetic-coherence-sign-960")]
    [InlineData("synthetic-coherence-delay-1-ms")]
    public void TheCoherenceIsWhereTheSignalWasBuiltToHaveIt(string name)
    {
        JsonElement from = Manifest(name).GetProperty("construction").GetProperty("coherence_from_hz");
        StreamMeasurements m = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!;
        CoherenceFigures coherence = m.Spectrum!.Coherence!;

        Assert.Equal(from.ValueKind == JsonValueKind.Number, coherence.IsFound);
        if (coherence.IsFound)
        {
            var geometry = new CutoffGeometry(m.SampleRate, m.Spectrum.FftSize);
            int bandHertz = geometry.Hertz(geometry.BandRows);
            Assert.InRange(coherence.FromFrequency, from.GetInt32() - bandHertz, from.GetInt32() + bandHertz);
        }
    }

    // The E-AC-3 case is found by construction too: one spectral extension layout throughout (bins 73 up copied from bin 37), so a stretch from about 6.8 kHz with offsets of 3,375 and 5,625 Hz.
    [Fact]
    public void TheSpectralExtensionFileReadsTheOffsetsItsLayoutGives()
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "ac3", "eac3-signal-spx-long.eac3"));
        Report report = Analyzer.CreateDefault().Analyze("eac3-signal-spx-long.eac3", stream, new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } });
        ReplicatedBandsFigures figures = report.Streams.Single().Measurements!.Spectrum!.ReplicatedBands!;

        Assert.True(figures.IsFound);
        Assert.InRange(figures.FromFrequency, 6000, 7700);
        int[] offsets = [.. figures.Stretches[^1].Offsets.Select(o => o.Offset).Distinct()];
        Assert.Contains(3375, offsets);
        Assert.Contains(5625, offsets);
    }

    // The replicated-bands fixtures are built to have a start (or none): found within one band of 1 kHz of where the construction says, none where it says none.
    [Theory]
    [InlineData("synthetic-replicated-copy-5000")]
    [InlineData("synthetic-replicated-two-patches")]
    [InlineData("synthetic-replicated-narrow-patch")]
    [InlineData("synthetic-replicated-offset-changes")]
    [InlineData("synthetic-replicated-white-noise")]
    [InlineData("synthetic-replicated-sawtooth-220")]
    [InlineData("synthetic-replicated-glide")]
    public void TheReplicatedBandsAreWhereTheSignalWasBuiltToHaveThem(string name)
    {
        JsonElement from = Manifest(name).GetProperty("construction").GetProperty("replicated_from_hz");
        StreamMeasurements m = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!;
        ReplicatedBandsFigures figures = m.Spectrum!.ReplicatedBands!;

        Assert.Equal(from.ValueKind == JsonValueKind.Number, figures.IsFound);
        if (figures.IsFound)
        {
            var geometry = new CutoffGeometry(m.SampleRate, m.Spectrum.FftSize);
            int bandHertz = geometry.Hertz(geometry.BandRows);
            Assert.InRange(figures.FromFrequency, from.GetInt32() - bandHertz, from.GetInt32() + bandHertz);
        }

        // The glide's bands are periodic: the check of S29 on its own (its frames differ, so the gate leaves them).
        if (name == "synthetic-replicated-glide")
        {
            Assert.Contains(figures.Bands, b => b.IsPeriodic);
        }
    }

    // Where the cutoff the range comes from is not reliable (an unspecified signal) the frequencies are compared within a band of 1 kHz; the impulse files' rows are flat and their fine
    // structure is the rounding noise of the two FFTs, which the model and the analyzer do not share, so only their reasons are compared.
    private static void AssertReplicated(JsonElement model, StreamMeasurements m, string name, bool reliable)
    {
        ReplicatedBandsFigures? actual = m.Spectrum!.ReplicatedBands;
        Assert.NotNull(actual);
        Assert.Equal(model.GetProperty("is_searched").GetBoolean(), actual.IsSearched);
        if (!actual.IsSearched)
        {
            return;
        }

        Assert.Equal(model.GetProperty("frames_used").GetInt32(), actual.FramesUsed);
        string reason = model.GetProperty("reason").GetString()!;
        Assert.Equal(reason, actual.Reason switch
        {
            ReplicatedBandsReason.None => string.Empty,
            ReplicatedBandsReason.NotMatching => "notMatching",
            ReplicatedBandsReason.NotAtTop => "notAtTop",
            ReplicatedBandsReason.TooFewFrames => "tooFewFrames",
            ReplicatedBandsReason.TooShort => "tooShort",
            ReplicatedBandsReason.NoSignal => "noSignal",
            ReplicatedBandsReason.Steady => "steady",
            _ => "?",
        });
        Assert.Equal(model.GetProperty("is_found").GetBoolean(), actual.IsFound);
        if (name.StartsWith("synthetic-impulse-silence", StringComparison.Ordinal))
        {
            return;
        }

        var geometry = new CutoffGeometry(m.SampleRate, m.Spectrum.FftSize);
        int slack = reliable ? 0 : geometry.Hertz(geometry.BandRows);
        Assert.InRange(actual.FromFrequency, model.GetProperty("from_frequency").GetInt32() - slack, model.GetProperty("from_frequency").GetInt32() + slack);
        Assert.InRange(actual.ToFrequency, model.GetProperty("to_frequency").GetInt32() - slack, model.GetProperty("to_frequency").GetInt32() + slack);
        Assert.InRange(actual.RangeFrequency, model.GetProperty("range_frequency").GetInt32() - slack, model.GetProperty("range_frequency").GetInt32() + slack);
        JsonElement[] stretches = [.. model.GetProperty("stretches").EnumerateArray()];
        Assert.Equal(stretches.Length, actual.Stretches.Count);
        for (int i = 0; i < stretches.Length; i++)
        {
            Assert.Equal(stretches[i].GetProperty("from_frequency").GetInt32(), actual.Stretches[i].FromFrequency);
            Assert.Equal(stretches[i].GetProperty("to_frequency").GetInt32(), actual.Stretches[i].ToFrequency);
            Assert.InRange(actual.Stretches[i].LowestShareTenths, stretches[i].GetProperty("lowest_share").GetInt32() - 1, stretches[i].GetProperty("lowest_share").GetInt32() + 1);
            Assert.InRange(actual.Stretches[i].HighestShareTenths, stretches[i].GetProperty("highest_share").GetInt32() - 1, stretches[i].GetProperty("highest_share").GetInt32() + 1);
            JsonElement[] offsets = [.. stretches[i].GetProperty("offsets").EnumerateArray()];
            Assert.Equal(offsets.Length, actual.Stretches[i].Offsets.Count);
            for (int k = 0; k < offsets.Length; k++)
            {
                Assert.Equal(offsets[k].GetProperty("offset").GetInt32(), actual.Stretches[i].Offsets[k].Offset);
                Assert.Equal(offsets[k].GetProperty("from_frequency").GetInt32(), actual.Stretches[i].Offsets[k].FromFrequency);
                Assert.Equal(offsets[k].GetProperty("to_frequency").GetInt32(), actual.Stretches[i].Offsets[k].ToFrequency);
            }
        }

        JsonElement[] bands = [.. model.GetProperty("bands").EnumerateArray()];
        Assert.Equal(bands.Length, actual.Bands.Count);
        int differing = 0;
        for (int i = 0; i < bands.Length; i++)
        {
            ReplicatedBand band = actual.Bands[i];
            Assert.Equal(bands[i].GetProperty("start_row").GetInt32(), band.StartRow);
            JsonElement share = bands[i].GetProperty("share");
            int modelShare = share.ValueKind == JsonValueKind.Null ? MeasurementLimits.NoPower : share.GetInt32();
            if (Math.Abs(modelShare - band.ShareTenths) > 1 || bands[i].GetProperty("frames_with_signal").GetInt32() != band.FramesWithSignal
                || bands[i].GetProperty("passes").GetBoolean() != band.Passes || bands[i].GetProperty("offset").GetInt32() != band.Offset)
            {
                differing++;
            }
        }

        Assert.True(differing == 0, $"{name}: {differing} of {bands.Length} replicated bands differ from the model");
    }

    private static void AssertCoherence(JsonElement model, CoherenceFigures actual, JsonElement spectrum, string name)
    {
        Assert.Equal(model.GetProperty("left_channel").GetInt32(), actual.LeftChannel);
        Assert.Equal(model.GetProperty("right_channel").GetInt32(), actual.RightChannel);
        if (!model.GetProperty("is_searched").GetBoolean())
        {
            Assert.False(actual.IsSearched);
            return;
        }

        Assert.Equal(model.GetProperty("frames").GetInt32(), actual.Frames);

        // A row where either channel is under the rounding noise of the arithmetic (as the levels' comparison leaves out) is not compared.
        JsonElement left = spectrum.GetProperty("per_channel")[model.GetProperty("left_channel").GetInt32()];
        JsonElement right = spectrum.GetProperty("per_channel")[model.GetProperty("right_channel").GetInt32()];
        bool[] loud = [.. Enumerable.Range(0, 512).Select(r => left[r].ValueKind != JsonValueKind.Null && right[r].ValueKind != JsonValueKind.Null && left[r].GetInt32() > -1700 && right[r].GetInt32() > -1700)];
        AssertTenths(model.GetProperty("rows"), actual.Rows.Span, loud, name + " (coherence rows)");
        AssertTenths(model.GetProperty("shares"), actual.Shares.Span, loud, name + " (coherence shares)");
        Assert.Equal(model.GetProperty("is_found").GetBoolean(), actual.IsFound);
        string reason = model.GetProperty("reason").GetString()!;
        Assert.Equal(reason, actual.Reason switch { CoherenceReason.NotCoherent => "notCoherent", CoherenceReason.ReachesStart => "reachesStart", CoherenceReason.TooShort => "tooShort", CoherenceReason.TooFewFrames => "tooFewFrames", _ => string.Empty });
        Assert.Equal(model.GetProperty("from_frequency").GetInt32(), actual.FromFrequency);
        Assert.Equal(model.GetProperty("to_frequency").GetInt32(), actual.ToFrequency);
        Assert.InRange(actual.TopBandTenths, model.GetProperty("top_band_tenths").GetInt32() - 1, model.GetProperty("top_band_tenths").GetInt32() + 1);
        Assert.Equal(model.GetProperty("frames_with_signal").GetInt32(), actual.FramesWithSignal);
        Assert.Equal(model.GetProperty("frames_showing").GetInt32(), actual.FramesShowing);
    }

    // Rows in tenths of a percent: a row without power is null in the model and NoPower here, and the others agree within a tenth.
    private static void AssertTenths(JsonElement expected, ReadOnlySpan<short> actual, bool[] loud, string name)
    {
        int row = 0;
        foreach (JsonElement value in expected.EnumerateArray())
        {
            if (!loud[row])
            {
                row++;
                continue;
            }

            if (value.ValueKind == JsonValueKind.Null)
            {
                Assert.True(actual[row] == MeasurementLimits.NoPower, $"{name}: row {row} reads {actual[row]}, the model has none");
            }
            else
            {
                Assert.True(actual[row] != MeasurementLimits.NoPower && Math.Abs(value.GetInt32() - actual[row]) <= 1, $"{name}: row {row} reads {actual[row]}, the model {value.GetInt32()}");
            }

            row++;
        }
    }

    private static void AssertHoles(JsonElement model, SpectralHoles actual, string name, bool isReliable)
    {
        if (!model.GetProperty("is_searched").GetBoolean())
        {
            Assert.False(actual.IsSearched);
            return;
        }

        long cells = model.GetProperty("cells_with_signal").GetInt64();
        long allowed = 1 + (cells * (isReliable ? 3 : 6) / 100);
        Assert.True(Math.Abs(actual.CellsWithSignal - cells) <= allowed, $"{name}: {actual.CellsWithSignal} cells with signal, the model {cells}");
        long holes = model.GetProperty("hole_cells").GetInt64();
        Assert.True(Math.Abs(actual.HoleCells - holes) <= allowed, $"{name}: {actual.HoleCells} hole cells, the model {holes}");
        if (isReliable)
        {
            Assert.Equal(model.GetProperty("from_frequency").GetInt32(), actual.FromFrequency);
            Assert.Equal(model.GetProperty("to_frequency").GetInt32(), actual.ToFrequency);
        }
    }

    private static void AssertPartial(JsonElement model, PartialCutoff actual, int rate, int size)
    {
        if (!model.GetProperty("is_searched").GetBoolean())
        {
            Assert.False(actual.IsSearched);
            return;
        }

        int rowHertz = (int)Math.Ceiling((double)rate * (size / 1024) / size);
        Assert.Equal(model.GetProperty("is_found").GetBoolean(), actual.IsFound);
        Assert.InRange(actual.FramesWithSignal, model.GetProperty("frames_with_signal").GetInt32() - 1, model.GetProperty("frames_with_signal").GetInt32() + 1);
        Assert.InRange(actual.FramesShowing, model.GetProperty("frames_showing").GetInt32() - 1, model.GetProperty("frames_showing").GetInt32() + 1);
        Assert.InRange(actual.Frequency, model.GetProperty("frequency").GetInt32() - (2 * rowHertz), model.GetProperty("frequency").GetInt32() + (2 * rowHertz));
    }

    // The spectral bandwidth of the signals built to have a flat floor from a known frequency: lines (an exact brickwall, one row of the analyzer's
    // spectrum either side) and noise upsampled by a windowed-sinc filter, whose edge lies in the filter's transition band; and none for white noise,
    // whose spectrum reaches the top, and for pink noise through a lowpass, which has no floor in a spectrum that falls without a flat run.
    // docs/design/spectral-analysis.md, "As built: step 7, first change".
    [Theory]
    [InlineData("synthetic-lines-11000-44100", 11000, 11000)]
    [InlineData("synthetic-lines-16000-44100", 16000, 16000)]
    [InlineData("synthetic-lines-19000-44100", 19000, 19000)]
    [InlineData("synthetic-lines-20500-44100", 20500, 20500)]
    [InlineData("synthetic-lines-16000-48000", 16000, 16000)]
    [InlineData("synthetic-lines-8000-22050", 8000, 8000)]
    [InlineData("synthetic-lines-20000-192000", 20000, 20000)]
    [InlineData("synthetic-upsampled-44100-to-48000", 20000, 22050)]
    [InlineData("synthetic-upsampled-44100-to-96000", 20000, 22050)]
    [InlineData("synthetic-upsampled-22050-to-44100", 9500, 11025)]
    [InlineData("synthetic-upsampled-44100-to-48000-24-bit", 20000, 22050)]
    public void TheBandwidthIsWhereTheContentMeetsTheFloor(string name, int lowest, int highest)
    {
        StreamMeasurements m = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!;
        SpectralBandwidth bandwidth = m.Spectrum!.Bandwidth;
        int rowHertz = (int)Math.Ceiling((double)m.SampleRate * (m.Spectrum.FftSize / 1024) / m.Spectrum.FftSize);

        Assert.True(bandwidth.IsFound, name);
        Assert.InRange(bandwidth.Frequency, lowest - rowHertz, highest + (2 * rowHertz));
        Assert.True(bandwidth.FloorTenthsOfDb < -1000, $"{name}: a floor of {bandwidth.FloorTenthsOfDb} tenths");
        Assert.All(m.Spectrum.ChannelBandwidths, c => Assert.True(c.IsFound));
    }

    // Step 7b: the spectra built to fall to the top of the search (the lines that fall linearly in dB to the top, FFmpeg's resampler, the natural rolloffs and a full-scale
    // square wave), with the figures of the model (the design's text); none of them has a cutoff.
    [Theory]
    [InlineData("synthetic-lines-slope-21000-23900-48000", 20953, 23766, 156, 67)]
    [InlineData("synthetic-lines-slope-18000-22000-44100", 17829, 21835, 334, 95)]
    [InlineData("synthetic-lines-slope-20000-22000-44100", 20026, 21835, 79, 60)]
    [InlineData("resampled-ffmpeg-44100-to-48000", 21328, 23766, 133, 68)]
    public void AFallToTheTopOfTheSearchHasASlope(string name, int from, int to, int fall, int perKilohertz)
    {
        SpectrumFigures spectrum = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!.Spectrum!;

        Assert.False(spectrum.Cutoff.IsFound, name);
        Assert.True(spectrum.Slope.IsFound, name);
        Assert.InRange(spectrum.Slope.FromFrequency, from - 50, from + 50);
        Assert.Equal(to, spectrum.Slope.ToFrequency);
        Assert.InRange(spectrum.Slope.FallTenthsOfDb, fall - 2, fall + 2);
        Assert.InRange(spectrum.Slope.TenthsOfDbPerKilohertz, perKilohertz - 2, perKilohertz + 2);
    }

    // A fall under 5 dB at the top, an incidental one, a skirt above an edge and an edge or a floor in the search find none.
    [Theory]
    [InlineData("synthetic-lines-slope-19000-22000-44100")]
    [InlineData("lossy-aac-48k")]
    [InlineData("lossy-aac-64k")]
    [InlineData("lossy-stereo-equal-aac-64k")]
    [InlineData("synthetic-lines-16000-then-silence")]
    [InlineData("synthetic-truepeak-fs4-192000")]
    [InlineData("synthetic-levels-dc-offset")]
    [InlineData("resampled-ffmpeg-48000-to-44100")]
    [InlineData("resampled-ffmpeg-soxr-44100-to-48000")]
    [InlineData("resampled-ffmpeg-44100-to-96000")]
    public void ASpectrumWithoutAFallAtTheTopHasNoSlope(string name)
    {
        SpectralSlope slope = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!.Spectrum!.Slope;

        Assert.False(slope.IsFound, name);
        Assert.Equal(0, slope.TenthsOfDbPerKilohertz);
    }

    [Theory]
    [InlineData("synthetic-white-44100", SpectralBandwidthReason.ReachesTop)]
    [InlineData("synthetic-rolloff-1", SpectralBandwidthReason.Slope)]
    [InlineData("lossy-lame-v0", SpectralBandwidthReason.Slope)]
    [InlineData("lossy-oggenc-q8", SpectralBandwidthReason.Slope)]
    public void ASpectrumWithoutAFlatFloorHasNoBandwidth(string name, SpectralBandwidthReason reason)
    {
        SpectralBandwidth bandwidth = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!.Spectrum!.Bandwidth;

        Assert.False(bandwidth.IsFound);
        Assert.Equal(reason, bandwidth.Reason);
    }

    // Every lossy-derived file with a cutoff has the floor of the 16-bit decoder's output above it, except the two AAC files at the lowest bitrates
    // (FFmpeg's aac encoder, whose output has no flat floor above its edge); where found, the bandwidth lies within two rows and 250 Hz of the cutoff.
    [Theory]
    [MemberData(nameof(LossyNames))]
    public void TheBandwidthOfALossyDerivedFileLiesAtItsCutoff(string name)
    {
        SpectrumFigures spectrum = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!.Spectrum!;
        if (!spectrum.Cutoff.IsFound || !spectrum.Bandwidth.IsFound)
        {
            Assert.True(!spectrum.Cutoff.IsFound || name is "lossy-aac-48k" or "lossy-aac-64k" or "lossy-stereo-equal-aac-64k" or "lossy-stereo-aac-64k-nopns" or "lossy-stereo-equal-aac-64k-nopns", name);
            return;
        }

        // TwoLAME's stereo mode at 128 kbps leaves its content between 14 and 16 kHz sparse, so the floor starts above the cutoff.
        if (name != "lossy-stereo-twolame-s-b128")
        {
            Assert.InRange(spectrum.Bandwidth.Frequency, spectrum.Cutoff.Frequency - 250, spectrum.Cutoff.Frequency + 750);
        }
    }

    // The partial cutoff on content that is band-limited in part of the stream: frames of lines (the first 20, 50 and 80 % of one second, at a hop of
    // 2,048 samples, so a frame that reaches the white noise does not count) next to white noise at the same level. A tenth of the frames with signal is
    // the threshold: 3 of 20 (the 20 % file) is above it.
    [Theory]
    [InlineData("synthetic-mixed-lines-20-percent", 3, true)]
    [InlineData("synthetic-mixed-half-and-half", 10, true)]
    [InlineData("synthetic-mixed-lines-80-percent", 16, true)]
    [InlineData("synthetic-lines-16000-44100", 20, true)]
    public void ThePartialCutoffCountsTheFramesThatHaveTheEdge(string name, int showing, bool isFound)
    {
        SpectrumFigures spectrum = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!.Spectrum!;
        PartialCutoff partial = spectrum.PartialCutoff;

        Assert.Equal(showing, partial.FramesShowing);
        Assert.Equal(20, partial.FramesWithSignal);
        Assert.Equal(isFound, partial.IsFound);
        Assert.InRange(partial.Frequency, 15900, 16100);
        Assert.False(spectrum.Cutoff.IsFound && name.Contains("mixed", StringComparison.Ordinal));
    }

    // Where the cutoff is found the partial cutoff lies between the start of its transition and the cutoff (a brickwall: the same row, in the same
    // frames; LAME's gentler lowpass: the ceiling shows where the transition starts, 16,408 Hz for -b 64 against a cutoff of 16,796 Hz).
    [Theory]
    [InlineData("synthetic-lines-16000-44100")]
    [InlineData("synthetic-lines-19000-44100")]
    [InlineData("synthetic-lines-16000-then-silence")]
    [InlineData("lossy-lame-b64")]
    [InlineData("lossy-oggenc-q2")]
    public void ThePartialCutoffLiesAtTheCutoffWhereBothAreFound(string name)
    {
        StreamMeasurements m = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!;
        SpectrumFigures spectrum = m.Spectrum!;
        int rowHertz = (int)Math.Ceiling((double)m.SampleRate * (spectrum.FftSize / 1024) / spectrum.FftSize);

        Assert.True(spectrum.Cutoff.IsFound, name);
        Assert.True(spectrum.PartialCutoff.IsFound, name);
        Assert.InRange(spectrum.PartialCutoff.Frequency, spectrum.Cutoff.TransitionStart - (2 * rowHertz) - 150, spectrum.Cutoff.Frequency + (2 * rowHertz));
        Assert.True(spectrum.PartialCutoff.FramesShowing >= spectrum.Cutoff.FramesShowing - 1, name);
    }

    // Noise without an edge shows no ceiling; a rate under 8,000 Hz is not searched.
    [Theory]
    [InlineData("synthetic-white-44100")]
    [InlineData("synthetic-rolloff-1")]
    [InlineData("synthetic-rolloff-2")]
    [InlineData("synthetic-rolloff-4")]
    [InlineData("lossy-lame-v0")]
    [InlineData("lossy-oggenc-q8")]
    [InlineData("synthetic-impulse-silence-44100")]
    public void NoiseWithoutAnEdgeShowsNoCeiling(string name)
    {
        PartialCutoff partial = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!.Spectrum!.PartialCutoff;

        Assert.False(partial.IsFound);
        Assert.Equal(0, partial.FramesShowing);
    }

    [Fact]
    public void AStreamUnder8000HertzSearchesNeitherFigure()
    {
        SpectrumFigures spectrum = Analyze("synthetic-white-2000", new MeasureOptions()).Streams.Single().Measurements!.Spectrum!;

        Assert.False(spectrum.Bandwidth.IsSearched);
        Assert.False(spectrum.PartialCutoff.IsSearched);
        Assert.All(spectrum.ChannelBandwidths, c => Assert.False(c.IsSearched));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheCutoffIsWhereTheSignalWasBuiltToHaveIt(string name)
    {
        if (!Manifest(name).TryGetProperty("construction", out JsonElement construction))
        {
            return;
        }

        StreamMeasurements m = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!;
        SpectralCutoff cutoff = m.Spectrum!.Cutoff;
        int rowHertz = (int)Math.Ceiling((double)m.SampleRate * (m.Spectrum.FftSize / 1024) / m.Spectrum.FftSize);
        bool Has(string key) => construction.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.True;

        if (Has("hidden_by_dither") || Has("no_cutoff"))
        {
            Assert.False(cutoff.IsFound, name);
        }
        else if (construction.TryGetProperty("pass_hz", out JsonElement pass))
        {
            // A sloped lowpass: the cutoff lies between where the pass band ends and where the stop band starts.
            Assert.True(cutoff.IsFound, name);
            Assert.InRange(cutoff.Frequency, pass.GetInt32() - rowHertz, construction.GetProperty("stop_hz").GetInt32() + rowHertz);
        }
        else if (construction.TryGetProperty("cutoff_hz", out JsonElement hertz) && hertz.ValueKind == JsonValueKind.Number)
        {
            Assert.True(cutoff.IsFound, name);
            int tolerance = construction.TryGetProperty("tolerance_hz", out JsonElement wide) ? wide.GetInt32() : 2 * rowHertz;
            Assert.InRange(cutoff.Frequency, hertz.GetInt32() - rowHertz, hertz.GetInt32() + tolerance);
            Assert.InRange(cutoff.TransitionStart, 1, cutoff.Frequency);
        }

        if (cutoff.IsFound)
        {
            Assert.True(cutoff.Frequency >= cutoff.StepFrequency, $"{name}: the cutoff is never below the step");
        }

        Assert.Equal(m.SampleRate >= 8000, cutoff.IsSearched);
    }

    public static TheoryData<string> LossyNames()
    {
        var data = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles(Directory_, "lossy-*.flac").Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileNameWithoutExtension(path));
        }

        return data;
    }

    // In Encspect's test files: where the encoder applies a lowpass the spectral cutoff is found, and for LAME it lies inside the transition
    // band that lame --verbose prints, within two rows of the analyzer's spectrum; LAME -V 0 and oggenc -q 8 leave none. The analyzer does not
    // name an encoder from a cutoff.
    [Theory]
    [MemberData(nameof(LossyNames))]
    public void ALossyDerivedFileGivesTheCutoffItsEncoderLeaves(string name)
    {
        JsonElement manifest = Manifest(name);
        StreamMeasurements m = Analyze(name, new MeasureOptions()).Streams.Single().Measurements!;
        SpectralCutoff cutoff = m.Spectrum!.Cutoff;
        int rowHertz = (int)Math.Ceiling((double)m.SampleRate * (m.Spectrum.FftSize / 1024) / m.Spectrum.FftSize);

        // "any" is the stereo files', whose cutoffs are found as well (the checks of MeasurementMidSideFixtureTests); the others say found or none.
        string expect = manifest.GetProperty("expect_cutoff").GetString()!;
        Assert.Equal(expect != "none", cutoff.IsFound);
        if (cutoff.IsFound)
        {
            Assert.True(cutoff.StepTenthsOfDb >= 330, $"{name}: a step of {cutoff.StepTenthsOfDb} tenths");
            Assert.Equal(cutoff.FramesWithSignal, cutoff.FramesShowing);

            // TwoLAME writes nothing in some frames at its high bands, so fewer frames have signal there.
            Assert.True(cutoff.FramesWithSignal >= (name.Contains("twolame", StringComparison.Ordinal) ? 8 : 20));
        }

        // The band is checked at the rates of the encoder's usual range; at 22,050 Hz the band reaches Nyquist and the cutoff lies 500 Hz below it.
        if (m.SampleRate >= 44100 && manifest.GetProperty("stated").ValueKind == JsonValueKind.Object && manifest.GetProperty("stated").GetProperty("transition_band_hz") is { ValueKind: JsonValueKind.Array } band)
        {
            Assert.InRange(cutoff.Frequency, band[0].GetInt32() - rowHertz, band[1].GetInt32() + rowHertz);
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void MeasuringChangesNothingElseInTheReport(string name)
    {
        Report plain = Analyze(name, null);
        Report measured = Analyze(name, new MeasureOptions());
        Report starved = Analyze(name, new MeasureOptions { MaxWork = 1000 });

        Assert.Null(plain.Streams.Single().Measurements);
        Assert.Equal(Json(plain), Json(measured));
        foreach (Report other in new[] { measured, starved })
        {
            Assert.True(plain.Streams.Single().Verification!.Checksums.SequenceEqual(other.Streams.Single().Verification!.Checksums));
            Assert.Equal(plain.Streams.Single().Verification!.IsVerified, other.Streams.Single().Verification!.IsVerified);
        }

        // The starved run stopped its measuring and said so, and only so.
        Assert.Contains(starved.Findings, f => f.Code == "measure.limit");
        Assert.Equal(plain.Findings.Select(f => f.Code), starved.Findings.Where(f => !f.Code.StartsWith("measure.", StringComparison.Ordinal)).Select(f => f.Code));
    }

    // The report as JSON without its measurements.
    private static string Json(Report report)
    {
        using var stream = new MemoryStream();
        ReportJsonWriter.Write([report], stream, new ReportFilter(ReportSections.Measurements | ReportSections.Frames | ReportSections.Statistics));
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheMeasureGoldenMatches(string name)
    {
        string actual = Golden(Analyze(name, new MeasureOptions()), name);
        string path = Path.Combine(Directory_, name + ".measure.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    // The fixtures whose goldens keep their rows and grids whole; every other golden holds the SHA-256 of them (the rows are held to the model's within
    // 0.1 dB by TheMeasurementsAgreeWithTheModelOfTheFile, so a golden needs only to notice a change).
    private static readonly string[] WholeGoldens = ["external-dsd-64-modulator-2s", "synthetic-sine-bin-center", "synthetic-lines-16000-44100", "synthetic-surround-5-1-wideband-lfe", "lossy-lame-b64"];

    // What measuring adds: the measurements as the JSON writer gives them, with the rows and grids replaced by their SHA-256 (but for four
    // fixtures), and the measure findings.
    internal static string Golden(Report report, string name)
    {
        using var stream = new MemoryStream();
        ReportJsonWriter.Write([report], stream, new ReportFilter(ReportSections.Frames | ReportSections.Tags | ReportSections.Statistics | ReportSections.SideInfo) { WritesGrids = true });
        JsonNode measurements = JsonNode.Parse(stream.ToArray())![0]!["streams"]![0]!["measurements"]!.DeepClone();
        if (!WholeGoldens.Contains(name))
        {
            if (measurements["spectrum"]?["rows"] is JsonObject rows)
            {
                rows["combined"] = HashRow(rows["combined"]!.AsArray());
                rows["perChannel"] = new JsonArray([.. rows["perChannel"]!.AsArray().Select(r => (JsonNode)HashRow(r!.AsArray()))]);
            }

            // The mid and side rows and the shares of the holes of each spectrum are 512 values as well.
            if (measurements["spectrum"]?["midSide"] is JsonObject midSide)
            {
                midSide["rows"]!["mid"] = HashRow(midSide["rows"]!["mid"]!.AsArray());
                midSide["rows"]!["side"] = HashRow(midSide["rows"]!["side"]!.AsArray());
            }

            foreach (string key in new[] { "rows", "shares" })
            {
                if (measurements["spectrum"]?["coherence"]?[key] is JsonObject coherence && coherence["values"] is JsonArray values)
                {
                    coherence["values"] = HashRow(values);
                }
            }

            foreach (JsonObject? holes in new[] { measurements["spectrum"]?["holes"], measurements["spectrum"]?["midSide"]?["midHoles"], measurements["spectrum"]?["midSide"]?["sideHoles"] }.OfType<JsonObject>())
            {
                if (holes["rowShares"] is JsonObject shares)
                {
                    shares["values"] = HashRow(shares["values"]!.AsArray());
                }
            }

            if (measurements["spectrogram"] is JsonObject grid)
            {
                grid["power"] = Hash(grid["power"]!.GetValue<string>());
            }

            if (measurements["waveform"] is JsonObject wave)
            {
                wave["minimum"] = Hash(wave["minimum"]!.GetValue<string>());
                wave["maximum"] = Hash(wave["maximum"]!.GetValue<string>());
            }
        }

        var result = new JsonObject
        {
            ["measurements"] = measurements,
            ["findings"] = new JsonArray([.. report.Findings.Where(f => f.Code.StartsWith("measure.", StringComparison.Ordinal)).Select(f => (JsonNode)new JsonObject { ["code"] = f.Code, ["message"] = f.Message })]),
        };
        return Write(result, 0) + "\n";
    }

    // Indented by two spaces, with every array of plain values on one line.
    private static string Write(JsonNode? node, int depth)
    {
        string pad = new(' ', (depth + 1) * 2);
        switch (node)
        {
            case JsonObject obj:
                return obj.Count == 0 ? "{}" : "{\n" + string.Join(",\n", obj.Select(p => $"{pad}{JsonSerializer.Serialize(p.Key)}: {Write(p.Value, depth + 1)}")) + "\n" + new string(' ', depth * 2) + "}";
            case JsonArray array when array.All(e => e is not JsonObject and not JsonArray):
                return "[" + string.Join(", ", array.Select(e => e is null ? "null" : e.ToJsonString())) + "]";
            case JsonArray array:
                return "[\n" + string.Join(",\n", array.Select(e => pad + Write(e, depth + 1))) + "\n" + new string(' ', depth * 2) + "]";
            default:
                return node is null ? "null" : node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
    }

    // A row of tenths as 16-bit little-endian values, null as the value of no power.
    private static string HashRow(JsonArray row)
    {
        byte[] bytes = new byte[row.Count * 2];
        for (int i = 0; i < row.Count; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), row[i] is null ? MeasurementLimits.NoPower : row[i]!.GetValue<short>());
        }

        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static string Hash(string base64) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(base64)));

    [Fact]
    public void ABurstShowsInTheColumnsOfTheLongStream()
    {
        StreamMeasurements m = Analyze("synthetic-long-bursts-48-seconds", new MeasureOptions()).Streams.Single().Measurements!;

        Assert.Equal(2, m.Spectrogram!.HopsPerColumn);
        Assert.InRange(m.Spectrogram.Columns, 512, 1024);
        foreach (int second in new[] { 10, 25, 40 })
        {
            int column = second * 44100 / (m.Spectrogram.HopSamples * m.Spectrogram.HopsPerColumn);
            int loudest = Enumerable.Range(column - 2, 5).MaxBy(c => m.Spectrogram.Power.Span[(c * 512) + 100]);
            Assert.True(m.Spectrogram.Power.Span[(loudest * 512) + 100] > m.Spectrogram.Power.Span[(Math.Max(column - 12, 0) * 512) + 100] + 20);
        }
    }

    [Fact]
    public void ASineKeepsItsLevelAtEveryBitDepth()
    {
        foreach ((string name, int slack) in new[] { ("sine-bin-center", 1), ("sine-24-bits", 1), ("sine-32-bits", 1), ("sine-8-bits", 6) })
        {
            StreamMeasurements m = Analyze("synthetic-" + name, new MeasureOptions()).Streams.Single().Measurements!;

            // A sine of amplitude 0.5 on bin 400 and a Hann window: bin 400 reads -6.02 dB and its neighbors -12.04 dB, in row 100 with three empty bins and row 99.
            Assert.InRange(m.Spectrum!.Combined.Span[100], -111 - slack, -111 + slack);
            Assert.InRange(m.Spectrum.Combined.Span[99], -181 - slack, -181 + slack);
        }
    }

    [Fact]
    public void TheSweepMovesUpTheRowsOverTime()
    {
        StreamMeasurements m = Analyze("synthetic-sweep", new MeasureOptions()).Streams.Single().Measurements!;
        SpectrogramGrid grid = m.Spectrogram!;

        int previous = -1;
        for (int column = 2; column < grid.Columns - 2; column += 4)
        {
            int loudest = Enumerable.Range(0, 512).MaxBy(r => grid.Power.Span[(column * 512) + r]);
            Assert.True(loudest >= previous, $"column {column} peaks at row {loudest} after {previous}");
            previous = loudest;
        }

        // The sweep is logarithmic: 100 Hz to 20 kHz in 2 s, so at half the time it is near 1.4 kHz (row 32 of 43 Hz).
        int middle = grid.Columns / 2;
        int row = Enumerable.Range(0, 512).MaxBy(r => grid.Power.Span[(middle * 512) + r]);
        Assert.InRange(row, 25, 40);
    }
}
