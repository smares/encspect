using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Formats.MpegAudio.PlusV;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// What the MP3+V decoder writes and withholds (docs/design/mp3v.md, "Decoder"). The expected values are the generators' settings and the specification's formulas.
public class PlusVDecoderTests
{
    private const string Folder = "mpeg-audio/mp3v/";

    private const int Frame = 1152;

    private static (Report Report, VorbisStreams.RecordingSink Sink) Decode(string name) =>
        VorbisStreams.Decode(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3")), name + ".mp3");

    private static StreamMeasurements Measure(string name)
    {
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3"));
        Report report = Analyzer.CreateDefault().Analyze(name + ".mp3", file, new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = new MeasureOptions { Include = MeasurementKinds.Levels }, Output = _ => new VorbisStreams.RecordingSink() },
        });
        return report.Streams[0].Measurements!;
    }

    // The samples of a channel by position, 0 where nothing was written.
    private static double[] Channel(VorbisStreams.RecordingSink sink, int channel, int length)
    {
        var samples = new double[length];
        foreach ((long position, float[][] channels) in sink.Blocks)
        {
            for (int i = 0; i < channels[channel].Length && position + i < length; i++)
            {
                samples[position + i] = channels[channel][i];
            }
        }

        return samples;
    }

    // The amplitude of the sine of a frequency in cycles per sample, over a Hann window.
    private static double Amplitude(ReadOnlySpan<double> samples, double frequency)
    {
        double real = 0;
        double imaginary = 0;
        double weight = 0;
        for (int n = 0; n < samples.Length; n++)
        {
            double window = 0.5 - (0.5 * Math.Cos(2 * Math.PI * n / samples.Length));
            real += samples[n] * window * Math.Cos(2 * Math.PI * frequency * n);
            imaginary += samples[n] * window * Math.Sin(2 * Math.PI * frequency * n);
            weight += window;
        }

        return 2 * Math.Sqrt((real * real) + (imaginary * imaginary)) / weight;
    }

    [Theory]
    [InlineData("external-plusv-44k-stereo-cbr64", 44100, 2, 77)]
    [InlineData("external-plusv-44k-mono-cbr48", 44100, 1, 77)]
    [InlineData("external-plusv-32k-stereo-cbr56", 32000, 2, 56)]
    [InlineData("external-plusv-44k-full-rate", 44100, 2, 38)]
    public void A_stream_is_written_at_the_output_rate_with_1152_samples_a_frame(string name, int rate, int channels, int frames)
    {
        (Report report, VorbisStreams.RecordingSink sink) = Decode(name);

        Assert.Equal(rate, report.Streams[0].SampleRate);
        Assert.Equal(channels, sink.Blocks[0].Channels.Length);
        Assert.Equal(frames * Frame, sink.Samples);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    // 6.2: a sine of level L dB below a full-scale sine has the amplitude 10^(L/20), at (128 + f) / 512 of the output rate.
    [Fact]
    public void A_sine_has_the_frequency_and_the_level_its_block_states()
    {
        (_, VorbisStreams.RecordingSink sink) = Decode("handbuilt-plusv-sines-alone");
        double[] samples = Channel(sink, 0, 4 * Frame);

        // Channel 0's levels 40, 38 and 36 of 4 dB steps: -26.1, -30.1 and -34.1 dB; the frequency values 100, 64 and 32.
        foreach ((int value, double level) in new[] { (100, -26.09), (64, -30.10), (32, -34.12) })
        {
            double amplitude = Amplitude(samples.AsSpan(2 * Frame, 2048), (128 + value) / 512.0);
            Assert.Equal(level, 20 * Math.Log10(amplitude), 0.1);
        }
    }

    // 6.3: a noise band has the power of a sine of its level; at level 1 of the kernel, a sine of amplitude one quarter. Band 0 lies at the upsampler's cutoff.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(6)]
    public void A_noise_band_has_the_power_of_a_sine_of_its_level(int band)
    {
        const int count = 1 << 17;
        var white = new double[count + (2 * PlusVKernels.NoiseReach)];
        for (int n = 0; n < white.Length; n++)
        {
            white[n] = PlusVKernels.Noise(n);
        }

        var bands = new double[PlusVKernels.NoiseBands][];
        for (int b = 0; b < bands.Length; b++)
        {
            bands[b] = new double[count];
        }

        PlusVKernels.FilterNoise(white, count, bands);
        var high = new double[PlusVKernels.Delay + count];
        bands[band].CopyTo(high, PlusVKernels.Delay);
        var output = new float[2 * count];
        PlusVKernels.Upsample(new double[PlusVKernels.Delay + count], high, count, output);

        double power = 0;
        foreach (float v in output)
        {
            power += (double)v * v;
        }

        Assert.Equal(1.0, power / output.Length / (0.25 * 0.25 / 2), 0.03);
    }

    // The fat-block-late file states the levels 20 to 25 in 4 dB steps in all six of its bands. Neighboring bands overlap and share their noise, as the program's do, so their
    // sum has somewhat more than the sum of the stated powers (docs/design/mp3v.md, "Noise").
    [Fact]
    public void The_noise_of_a_decoded_stream_has_the_power_its_levels_state()
    {
        (_, VorbisStreams.RecordingSink sink) = Decode("handbuilt-plusv-fat-block-late");
        double[] samples = Channel(sink, 0, 38 * Frame);
        double measured = 0;
        for (int i = 2 * Frame; i < 34 * Frame; i++)
        {
            measured += samples[i] * samples[i];
        }

        double stated = Enumerable.Range(20, 6).Sum(v => Math.Pow(Math.Pow(2, ((4 * v) - 188) / 12.0) / 4, 2) / 2);

        Assert.InRange(measured / (32 * Frame) / stated, 1.0, 1.2);
    }

    // 6.1: the upsampler passes what lies below 0.45 of the core's rate within 0.1 dB and keeps its image 60 dB down.
    [Theory]
    [InlineData(0.05)]
    [InlineData(0.2)]
    [InlineData(0.4)]
    public void The_upsampler_passes_the_core_and_removes_its_image(double frequency)
    {
        const int count = 4096;
        var low = new double[PlusVKernels.Delay + count];
        for (int n = 0; n < count; n++)
        {
            low[PlusVKernels.Delay + n] = Math.Sin(2 * Math.PI * frequency * n);
        }

        var output = new float[2 * count];
        PlusVKernels.Upsample(low, new double[PlusVKernels.Delay + count], count, output);
        double[] written = Array.ConvertAll(output, v => (double)v);

        Assert.Equal(0.0, 20 * Math.Log10(Amplitude(written.AsSpan(1024, 4096), frequency / 2)), 0.1);
        Assert.True(Amplitude(written.AsSpan(1024, 4096), 0.5 - (frequency / 2)) < 0.001);
    }

    [Theory]
    [InlineData("handbuilt-plusv-lost-frame-576")]
    [InlineData("handbuilt-plusv-lost-frame-384")]
    public void After_a_lost_mp3_frame_the_dependent_output_is_left_out_and_the_next_fat_block_takes_up(string name)
    {
        StreamMeasurements m = Measure(name);

        // Nine frames, the fifth lost: the two after it depend on the core's state and are not written, the frame with the next fat block rises from silence and is left
        // out with the one after it, whose levels start from its own. The frame before the lost one, whose end no header follows, is written and left out, so three are measured.
        Assert.Equal(2 * Frame, m.WithheldByReason[WithholdReason.AfterGap]);
        Assert.Equal(2 * Frame, m.WithheldByReason[WithholdReason.NoFatBlock]);
        Assert.Equal(Frame, m.WithheldByReason[WithholdReason.DamagedData]);
        Assert.Equal(3 * Frame, m.Samples);
    }

    [Fact]
    public void A_cut_frame_leaves_out_what_depends_on_it()
    {
        StreamMeasurements m = Measure("handbuilt-plusv-cut-frame-384");

        Assert.True(m.WithheldByReason[WithholdReason.NoFatBlock] >= Frame);
        Assert.Equal(3 * Frame, m.Samples);
    }

    [Fact]
    public void A_failed_crc_leaves_its_frame_and_the_two_after_it_out()
    {
        Assert.Equal(3 * Frame, Measure("handbuilt-plusv-crc-failed").WithheldByReason[WithholdReason.ChecksumFailed]);
    }

    [Fact]
    public void Frames_that_wait_for_a_fat_block_are_written_and_left_out()
    {
        StreamMeasurements m = Measure("handbuilt-plusv-starts-with-lean-frames");

        // Two waiting frames, then the fat block's frame, which rises from silence.
        Assert.Equal(3 * Frame, m.WithheldByReason[WithholdReason.NoFatBlock]);
        Assert.Equal(Frame, m.Samples);
    }

    // The hand-built stream states a sine and a noise band in mono and then the same levels in the right channel alone, over silent frames: the one output channel
    // takes the mean of the two, as it takes the core's.
    [Fact]
    public void Two_channel_data_of_a_stream_that_turns_stereo_are_averaged_as_the_core_is()
    {
        (_, VorbisStreams.RecordingSink sink) = Decode("handbuilt-plusv-mono-to-stereo");

        double[] samples = Channel(sink, 0, 12 * Frame);
        double[] mono = samples[(2 * Frame)..(5 * Frame)];
        double[] stereo = samples[(8 * Frame)..(11 * Frame)];
        static double Rms(double[] x) => Math.Sqrt(x.Sum(v => v * v) / x.Length);

        Assert.True(Rms(mono) > 0.01);
        Assert.Equal(0.5, Rms(stereo) / Rms(mono), 0.05);
    }

    // A half-rate stream's output has twice the core's samples, so a LAME tag's delay and padding, which count the core's, are shown doubled: an Info frame with
    // 576 and 1,000 is put before the program's file.
    [Fact]
    public void A_half_rate_stream_shows_the_gapless_figures_in_its_own_samples()
    {
        byte[] stream = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + "external-plusv-44k-stereo-cbr64.mp3"));
        var info = new byte[261];
        stream.AsSpan(0, 4).CopyTo(info);
        info[2] &= 0xFD;
        "Info"u8.CopyTo(info.AsSpan(21));
        info[28] = 0x0F;
        const int Lame = 21 + 4 + 4 + 4 + 4 + 100 + 4;
        "LAME3.90 "u8.CopyTo(info.AsSpan(Lame));
        (info[Lame + 21], info[Lame + 22], info[Lame + 23]) = (576 >> 4, (576 & 0x0F) << 4 | 1000 >> 8, 1000 & 0xFF);

        Report report = Analyzer.CreateDefault().Analyze("info.mp3", new MemoryStream([.. info, .. stream]));

        Node region = report.Root.Children.Single(c => c.Name == "MPEG Audio");
        Node gapless = region.Children.Single(c => c.Name == "Statistics").Children.Single(c => c.Name == "Gapless");
        Assert.Equal("1152 samples", Fixtures.Plain(gapless.Children.Single(c => c.Name == "Encoder Delay").Value?.ToString()));
        Assert.Equal("2000 samples", Fixtures.Plain(gapless.Children.Single(c => c.Name == "Encoder Padding").Value?.ToString()));
        Assert.Contains("twice", gapless.Children.Single(c => c.Name == "Encoder Delay").Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Data_of_another_channel_count_leave_the_core_alone()
    {
        (Report report, VorbisStreams.RecordingSink sink) = Decode("external-plusv-44k-stereo-input-mono-core");

        Assert.Equal(22050, report.Streams[0].SampleRate);
        Assert.Single(sink.Blocks[0].Channels);
    }

    [Fact]
    public void Damage_anywhere_gives_no_decoder_failure()
    {
        Analyzer analyzer = Analyzer.CreateDefault();
        foreach (string name in new[] { "handbuilt-plusv-broken-blocks", "external-plusv-32k-stereo-cbr56", "external-plusv-44k-full-rate" })
        {
            byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3"));
            var random = new Random(20261224);
            for (int i = 0; i < 100; i++)
            {
                byte[] mutant = i % 3 == 0 ? data[..random.Next(1, data.Length)] : [.. data];
                for (int k = 0; k < 1 + (i % 7); k++)
                {
                    mutant[random.Next(mutant.Length)] ^= (byte)(1 << random.Next(8));
                }

                (Report report, _) = VorbisStreams.Decode(mutant, "mutant.mp3");

                Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "measure.failed");
            }
        }
    }
}
