using Encspect.Core;
using Encspect.Host;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;

namespace Encspect.Tests.Formats.Aac;

// The QMF banks and parametric stereo of the HE-AAC decoder, on signals whose result is known without a reference decoder (the PCM cross-checks against libxaac and FFmpeg are in
// docs/development.md, "AAC decoding").
public class AacSbrDecoderTests
{
    // A sinusoid through the 32-band analysis, then the 64-band synthesis with the upper half empty, comes out at twice the rate with the same amplitude (SbrElement.OutputScale).
    [Fact]
    public void AnalysisAndSynthesisKeepTheAmplitudeOfASinusoid()
    {
        var qmf = new SbrQmf();
        var synthesis = new SbrQmf();
        const int Slots = 64;
        float[] input = new float[Slots * 32];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = 0.5f * 32768f * (float)Math.Sin(2 * Math.PI * 1000 * i / 22050);
        }

        var output = new List<float>();
        float[] re = new float[64];
        float[] im = new float[64];
        float[] block = new float[64];
        for (int slot = 0; slot < Slots; slot++)
        {
            Array.Clear(re);
            Array.Clear(im);
            qmf.Analyze(input.AsSpan(slot * 32, 32), re.AsSpan(0, 32), im.AsSpan(0, 32));
            synthesis.Synthesize(re, im, block, 64);
            output.AddRange(block.Select(v => v * SbrElement.OutputScale));
        }

        double power = output.Skip(1500).Sum(v => (double)v * v) / (output.Count - 1500);
        Assert.InRange(Math.Sqrt(power), 0.5 / Math.Sqrt(2) * 0.97, 0.5 / Math.Sqrt(2) * 1.03);
    }

    // The analysis banks of 24 and 16 bands (the ratios 8:3 and 4:1) with the 64-band synthesis give the amplitude back, as the bank of 32 does: their windows and the gain of 32 / N (shapes measured on libxaac's banks).
    [Theory]
    [InlineData(24)]
    [InlineData(16)]
    public void TheNarrowerAnalysisBanksKeepTheAmplitudeOfASinusoid(int bands)
    {
        var qmf = new SbrQmf(false, bands);
        var synthesis = new SbrQmf();
        const int Slots = 160;
        float[] input = new float[Slots * bands];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = 0.5f * 32768f * (float)Math.Sin(2 * Math.PI * 1000 * i / (bands * 700.0));
        }

        var output = new List<float>();
        float[] re = new float[64];
        float[] im = new float[64];
        float[] block = new float[64];
        for (int slot = 0; slot < Slots; slot++)
        {
            Array.Clear(re);
            Array.Clear(im);
            qmf.Analyze(input.AsSpan(slot * bands, bands), re.AsSpan(0, bands), im.AsSpan(0, bands));
            synthesis.Synthesize(re, im, block, 64);
            output.AddRange(block.Select(v => v * SbrElement.OutputScale));
        }

        double power = output.Skip(2000).Sum(v => (double)v * v) / (output.Count - 2000);
        Assert.InRange(Math.Sqrt(power), 0.5 / Math.Sqrt(2) * 0.97, 0.5 / Math.Sqrt(2) * 1.03);
    }

    // An element without an SBR payload (an LFE element of Extended HE-AAC with eSBR) only upsamples, and with the stream's harmonicSBR flag its low band is delayed by the 32 slots of ESBR_HBE_DELAY_OFFSET
    // (2,048 output samples) like the other elements' (libxaac's flag is stream-wide): an impulse of the first frame comes out in the second frame, where without the flag it comes out in the first.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void AnElementWithoutPayloadUpsamplesWithTheHarmonicDelayOfTheStream(bool harmonic, int frameOfTheImpulse)
    {
        var element = new SbrElement(48000, 1024, false, false, true, harmonic);
        double[] energy = new double[2];
        float[] core = new float[1024];
        float[] output = new float[2048];
        for (int frame = 0; frame < 2; frame++)
        {
            Array.Clear(core);
            if (frame == 0)
            {
                core[100] = 0.5f;
            }

            element.Process(core, 0, 1024, ReadOnlySpan<int>.Empty);
            element.Synthesize(0, element.Real(0), element.Imaginary(0), output);
            energy[frame] = output.Sum(v => (double)v * v);
        }

        Assert.True(energy[frameOfTheImpulse] > 1e-3);
        Assert.True(energy[1 - frameOfTheImpulse] < energy[frameOfTheImpulse] * 0.01);
    }

    // Without parametric stereo data the channels are the mono channel's, in the same slots (the hybrid analysis looks 6 slots ahead, into the slots the SBR buffer holds).
    [Fact]
    public void WithoutParametersBothChannelsAreTheMonoChannel()
    {
        var ps = new PsDecoder();
        var random = new Random(7);
        float[] ahead = new float[6 * 64];
        for (int frame = 0; frame < 4; frame++)
        {
            float[] re = new float[32 * 64];
            float[] im = new float[32 * 64];
            for (int i = 0; i < re.Length; i++)
            {
                re[i] = (float)random.NextDouble() - 0.5f;
                im[i] = (float)random.NextDouble() - 0.5f;
            }

            ps.Process(re, im, ahead, ahead, default, 64);
            for (int l = 0; l < 32; l++)
            {
                for (int band = 10; band < 64; band++)
                {
                    Assert.Equal(re[(l * 64) + band], ps.LeftRe[(l * 64) + band], 1e-6f);
                    Assert.Equal(re[(l * 64) + band], ps.RightRe[(l * 64) + band], 1e-6f);
                }
            }
        }
    }

    // An intensity difference of 7 steps (coarse, 20 bands) with full coherence gives the left channel the gain of the first scale factor and the right the last, as the tables define,
    // once the matrices have interpolated to it (the second frame).
    [Fact]
    public void AnIntensityDifferenceSetsTheChannelGains()
    {
        var ps = new PsDecoder();
        int[] data = new int[SbrRecord.PsIcc + (5 * SbrRecord.PsStride)];
        data[SbrRecord.PsHasHeader] = 1;
        data[SbrRecord.PsEnableIid] = 1;
        data[SbrRecord.PsIidMode] = 1;
        data[SbrRecord.PsEnableIcc] = 1;
        data[SbrRecord.PsIccMode] = 1;
        data[SbrRecord.PsFrameClass] = 0;
        data[SbrRecord.PsEnvelopes] = 1;
        data[SbrRecord.PsIid] = 7;
        float[] re = new float[32 * 64];
        float[] im = new float[32 * 64];
        for (int i = 0; i < re.Length; i++)
        {
            re[i] = (i % 3) - 1f;
            im[i] = (i % 5) - 2f;
        }

        float[] ahead = new float[6 * 64];
        ps.Process(re, im, ahead, ahead, data, 64);
        ps.Process(re, im, ahead, ahead, data, 64);

        // Alpha for a coherence of 1 is 0, so the matrices are diagonal: left = 1.4119827747 and right = 0.0794016272 times the input.
        for (int band = 12; band < 60; band++)
        {
            float input = re[(20 * 64) + band];
            Assert.Equal(1.4119827747f * input, ps.LeftRe[(20 * 64) + band], 1e-4f);
            Assert.Equal(0.0794016272f * input, ps.RightRe[(20 * 64) + band], 1e-4f);
        }
    }

    // The loudest input the core can hand the QMF analysis from scalefactors: every global gain of a hand-built HE-AAC stream (with escape values up to 8191) set to the largest.
    [Theory]
    [InlineData("implicit-sbr.aac")]
    [InlineData("ps-phase.aac")]
    public void TheLargestGlobalGainDecodesToFiniteSamples(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", name));
        var gains = new List<Node>();
        void Collect(Node node)
        {
            if (node.Name == "Global Gain")
            {
                gains.Add(node);
            }

            foreach (Node child in node.Children)
            {
                Collect(child);
            }
        }

        Collect(Analyzer.CreateDefault().Analyze(name, new MemoryStream(file, writable: false), new AnalysisOptions()).Root);
        Assert.NotEmpty(gains);
        foreach (Node gain in gains)
        {
            long first = (gain.Offset * 8) + (gain.BitOffset ?? 0);
            for (long bit = first; bit < first + 8; bit++)
            {
                file[bit / 8] |= (byte)(0x80 >> (int)(bit % 8));
            }
        }

        AssertLoudAndFinite(file, name);
    }

    // The largest the core can give: six mono ADTS frames at 22050 Hz with SBR, written with the bitstream model (scripts/fixtures/aac_model.py): global gain and scalefactors 255 and
    // quantized values 8191 in the lowest eight bands; in the second stream a TNS filter of order 12 with coefficients of 0.998 as well, which drives the spectrum far up (FrameDecoder.SpectrumLimit holds it to 1e30): the one stream here that gave NaN without the bound on the analysis input.
    // Mono HE-AAC goes through parametric stereo, whose band powers are squares of the analysis output.
    private const string LargestValues =
        "//FcQA9//AH+JC0AAIf7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7//XusgAQBQAAAAAoAH//FcQA9//AH+JC0A" +
        "AIf7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7//XusgAQBQAAAAAoAH//FcQA9//AH+JC0AAIf7///f/kP9///v" +
        "/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7//XusgAQBQAAAAAoAH//FcQA9//AH+JC0AAIf7///f/kP9///v/yH+///3/5D/f//7" +
        "/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7//XusgAQBQAAAAAoAH//FcQA9//AH+JC0AAIf7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+" +
        "//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7//XusgAQBQAAAAAoAH//FcQA9//AH+JC0AAIf7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///" +
        "v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7//XusgAQBQAAAAAoAH";

    private const string SaturatedSpectrum =
        "//FcQBB//AH+JC0AC72Dw8PDw8PAh/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/9e6yABAFAAAAACgAf/8VxA" +
        "EH/8Af4kLQALvYPDw8PDw8CH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//17rIAEAUAAAAAKAB//xXEAQf/wB" +
        "/iQtAAu9g8PDw8PDwIf7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7//XusgAQBQAAAAAoAH//FcQBB//AH+JC0A" +
        "C72Dw8PDw8PAh/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/9e6yABAFAAAAACgAf/8VxAEH/8Af4kLQALvYPD" +
        "w8PDw8CH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//17rIAEAUAAAAAKAB//xXEAQf/wB/iQtAAu9g8PDw8PD" +
        "wIf7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7/8h/v//9/+Q/3//+//If7///f/kP9///v/yH+///3/5D/f//7//XusgAQBQAAAAAoAH";

    [Theory]
    [InlineData(LargestValues)]
    [InlineData(SaturatedSpectrum)]
    public void TheLargestSpectrumDecodesToFiniteSamples(string stream) => AssertLoudAndFinite(Convert.FromBase64String(stream), "largest.aac");

    private static void AssertLoudAndFinite(byte[] file, string name)
    {
        var sink = new VorbisStreams.RecordingSink();
        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(file, writable: false), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.frame-invalid");
        Assert.Equal("HE-AAC", report.Streams.Single().Codec[..6]);
        float[] samples = [.. sink.Blocks.SelectMany(b => b.Channels).SelectMany(c => c)];
        Assert.All(samples, x => Assert.True(float.IsFinite(x)));
        Assert.True(samples.Max(Math.Abs) > 1e3f, $"The gain did not reach the output (peak {samples.Max(Math.Abs):G3}).");
    }
}
