using System.Numerics;
using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// The full parametric stereo decoder's additions to the baseline (ISO/IEC 14496-3 8.4.2, 8.6.4.6.2.2 and 8.6.4.6.3.2): the IPD and OPD codebooks, the phases the matrices take and mixing procedure Rb,
// on signals whose result follows from the formulas.
public class AacPsPhaseTests
{
    // Tables 8.B.20 and 8.B.21: each index's codeword, in the standard's order of columns df, dt.
    private static readonly string[][] Codewords =
    [
        ["1", "000", "0110", "0100", "0010", "0011", "0101", "0111"],
        ["1", "010", "0010", "00011", "00010", "0000", "0011", "011"],
        ["1", "001", "0110", "0100", "01111", "01110", "0101", "000"],
        ["1", "010", "0001", "00111", "00110", "0000", "0010", "011"],
    ];

    [Fact]
    public void TheCodebooksOfPhaseDifferencesDecodeTheStandardsCodewords()
    {
        for (int table = 0; table < 4; table++)
        {
            for (int symbol = 0; symbol < 8; symbol++)
            {
                // The codeword, then a run of ones that no codeword of these tables is a prefix of: the decoder consumes exactly the codeword.
                string word = Codewords[table][symbol];
                byte[] bytes = new byte[4];
                string padded = (word + "10101010101010101010101010101010")[..32];
                for (int i = 0; i < 32; i++)
                {
                    if (padded[i] == '1')
                    {
                        bytes[i / 8] |= (byte)(0x80 >> (i % 8));
                    }
                }

                var bits = new AacBits(bytes, 0, 32);
                int decoded = table switch
                {
                    0 => PsHuffman.DecodeIpdFrequency(ref bits),
                    1 => PsHuffman.DecodeIpdTime(ref bits),
                    2 => PsHuffman.DecodeOpdFrequency(ref bits),
                    _ => PsHuffman.DecodeOpdTime(ref bits),
                };
                Assert.Equal(symbol, decoded);
                Assert.Equal(word.Length, bits.Original);
            }
        }
    }

    [Fact]
    public void TheCodebooksAreCompletePrefixCodes()
    {
        foreach (string[] words in Codewords)
        {
            Assert.Equal(1.0, words.Sum(w => Math.Pow(2, -w.Length)));
            Assert.All(words, a => Assert.DoesNotContain(words, b => !ReferenceEquals(a, b) && b.StartsWith(a, StringComparison.Ordinal)));
        }
    }

    // Procedure Rb of an intensity difference of 0 dB (c = 1: alpha is a quarter of pi) and the coherence index k: mu = rho squared, so h11 = h12 = cos(gamma) and h22 = -h21 = sin(gamma) with
    // gamma = arctan(sqrt((1 - rho) / (1 + rho))), rho floored at 0.05.
    [Fact]
    public void MixingProcedureRbOfEqualChannelsFollowsTheFormulas()
    {
        float[] rhos = [1.0f, 0.937f, 0.84118f, 0.60092f, 0.36764f, 0.0f, -0.589f, -1.0f];
        for (int k = 0; k < 8; k++)
        {
            double rho = Math.Max(rhos[k], 0.05);
            double gamma = Math.Atan(Math.Sqrt((1 - rho) / (1 + rho)));
            float[] row = PsDecoder.CoarseMixB.AsSpan(((7 * 8) + k) * 4, 4).ToArray();
            Assert.Equal(Math.Cos(gamma), row[0], 1e-6);
            Assert.Equal(Math.Cos(gamma), row[1], 1e-6);
            Assert.Equal(-Math.Sin(gamma), row[2], 1e-6);
            Assert.Equal(Math.Sin(gamma), row[3], 1e-6);
        }
    }

    // The columns of Rb are orthogonal and of the same length, whatever the difference: the pair's powers add up to twice the mono signal's (the matrices of Ra do the same).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixingProcedureRbKeepsThePowerOfTheSumOfBothChannels(bool fine)
    {
        float[] table = fine ? PsDecoder.FineMixB : PsDecoder.CoarseMixB;
        for (int at = 0; at < table.Length; at += 4)
        {
            double h11 = table[at];
            double h12 = table[at + 1];
            double h21 = table[at + 2];
            double h22 = table[at + 3];
            Assert.Equal(2.0, (h11 * h11) + (h12 * h12) + (h21 * h21) + (h22 * h22), 1e-5);
            Assert.Equal(0.0, (h11 * h21) + (h12 * h22), 1e-5);
        }
    }

    // An intensity difference of 0, coherence 1 and the phases settled (a frame's smoothing counts the two envelopes before it, so three frames of the same phases make them whole): the left channel
    // takes the overall phase, the right the overall phase less the inter-channel phase, as rotations of the mono signal.
    [Theory]
    [InlineData(4, 0, 1, 0, -1, 0)]
    [InlineData(0, 2, 0, 1, 0, 1)]
    [InlineData(2, 0, 1, 0, 0, -1)]
    [InlineData(2, 2, 0, 1, 1, 0)]
    public void TheMatricesTakeThePhasesOfTheIpdAndOpd(int ipd, int opd, int leftReFromRe, int leftReFromIm, int rightReFromRe, int rightReFromIm)
    {
        // The expectations name the real part of each channel as a combination of the input's real and imaginary parts; the imaginary part follows from the rotation by a multiple of a quarter turn
        // (a turn of j maps (re, im) to (-im, re), so the left channel's imaginary part takes re from the rotation's imaginary column).
        (float[] re, float[] im) = Run(iidMode: 1, ipd, opd, mixB: false, frames: 5, out PsDecoder ps);
        int row = 20 * 64;
        for (int band = 3; band <= 5; band++)
        {
            float inRe = re[row + band];
            float inIm = im[row + band];
            Assert.Equal((leftReFromRe * inRe) + (leftReFromIm * inIm * -1), ps.LeftRe[row + band], 1e-4f);
            Assert.Equal((leftReFromRe * inIm) + (leftReFromIm * inRe), ps.LeftIm[row + band], 1e-4f);
            Assert.Equal((rightReFromRe * inRe) + (rightReFromIm * inIm * -1), ps.RightRe[row + band], 1e-4f);
            Assert.Equal((rightReFromRe * inIm) + (rightReFromIm * inRe), ps.RightIm[row + band], 1e-4f);
        }

        // Above the bands that carry phases (parameter index 10 of the 20 is the last, at the fifth channel) nothing turns.
        for (int band = 12; band < 40; band++)
        {
            Assert.Equal(re[row + band], ps.LeftRe[row + band], 1e-4f);
            Assert.Equal(re[row + band], ps.RightRe[row + band], 1e-4f);
        }
    }

    // In the 10-band mode the five parameters cover 20-band parameters 0 to 9, so the fifth QMF channel (parameter 10) stays as it was.
    [Fact]
    public void TheBandsOfTheTenBandModeCarryFiveParameters()
    {
        (float[] re, _, PsDecoder ps) = RunWithMode(0, 4, 0);
        int row = 20 * 64;
        for (int band = 3; band <= 4; band++)
        {
            Assert.Equal(re[row + band], ps.LeftRe[row + band], 1e-4f);
            Assert.Equal(-re[row + band], ps.RightRe[row + band], 1e-4f);
        }

        Assert.Equal(re[row + 5], ps.RightRe[row + 5], 1e-4f);
    }

    // The differences across time add to the last envelope's indices modulo 8: 2 and then 6 is 0, and the phases die away.
    [Fact]
    public void TheDifferencesAcrossTimeAddModuloEight()
    {
        var ps = new PsDecoder();
        int[] data = Data(1, 2, 0, mixB: false);
        (float[] re, float[] im) = Signal();
        float[] ahead = new float[6 * 64];
        for (int frame = 0; frame < 4; frame++)
        {
            ps.Process(re, im, ahead, ahead, data, 64);
        }

        int row = 20 * 64;
        Assert.Equal(im[row + 4], ps.RightRe[row + 4], 1e-4f);
        data[SbrRecord.PsIpdTime] = 1;
        for (int b = 0; b < 17; b++)
        {
            data[SbrRecord.PsIpd + b] = 6;
        }

        for (int frame = 0; frame < 4; frame++)
        {
            ps.Process(re, im, ahead, ahead, data, 64);
            for (int b = 0; b < 17; b++)
            {
                data[SbrRecord.PsIpd + b] = 0;
            }
        }

        Assert.Equal(re[row + 4], ps.RightRe[row + 4], 1e-4f);
        Assert.Equal(im[row + 4], ps.RightIm[row + 4], 1e-4f);
    }

    // A frame without phases after frames with them takes the real matrices at once where it holds no envelope, and a frame that holds the phases (an extension without envelopes) keeps them.
    [Fact]
    public void AnEnvelopeLessFrameKeepsOrDropsThePhases()
    {
        var ps = new PsDecoder();
        int[] data = Data(1, 4, 0, mixB: false);
        (float[] re, float[] im) = Signal();
        float[] ahead = new float[6 * 64];
        for (int frame = 0; frame < 4; frame++)
        {
            ps.Process(re, im, ahead, ahead, data, 64);
        }

        int row = 20 * 64;
        Assert.Equal(-re[row + 4], ps.RightRe[row + 4], 1e-4f);
        int[] held = Data(1, 4, 0, mixB: false);
        held[SbrRecord.PsEnvelopes] = 0;
        ps.Process(re, im, ahead, ahead, held, 64);
        Assert.Equal(-re[row + 4], ps.RightRe[row + 4], 1e-4f);
        held[SbrRecord.PsEnableIpdopd] = 0;
        ps.Process(re, im, ahead, ahead, held, 64);
        Assert.Equal(re[row + 4], ps.RightRe[row + 4], 1e-4f);
    }

    // The flag of phase differences is the block's own, whether or not the walk stores its values for a decoder: after blocks with phases, blocks without the extension count as having none.
    [Fact]
    public void ABlockWithoutTheExtensionHasNoPhasesWhetherOrNotItIsDecoded()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "ps-phase-then-none.aac"));
        foreach (bool decode in new[] { false, true })
        {
            var options = new AnalysisOptions { Decoding = decode ? new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink() } : null };
            Report report = Analyzer.CreateDefault().Analyze("ps-phase-then-none.aac", new MemoryStream(file), options);
            Node phase = Fixtures.Resolve(report.Streams.Single().Nodes[0], "Statistics/SBR/Parametric Stereo/Parametric Stereo Phase").Single();
            Assert.Equal("6 raw data blocks (50.0%)", phase.Children.Single(c => c.Name == "Phase differences").Value!.ToString());
        }
    }

    // Phases held through a frame without envelopes (Table 8.52) are the basis of the next frame's differences across time, and its smoothing history.
    [Fact]
    public void HeldPhasesAreTheBasisOfTheNextFramesDifferences()
    {
        var ps = new PsDecoder();
        int[] data = Data(1, 4, 0, mixB: false);
        (float[] re, float[] im) = Signal();
        float[] ahead = new float[6 * 64];
        for (int frame = 0; frame < 4; frame++)
        {
            ps.Process(re, im, ahead, ahead, data, 64);
        }

        int[] held = Data(1, 4, 0, mixB: false);
        held[SbrRecord.PsEnvelopes] = 0;
        ps.Process(re, im, ahead, ahead, held, 64);
        int[] next = Data(1, 0, 0, mixB: false);
        next[SbrRecord.PsIpdTime] = 1;
        next[SbrRecord.PsOpdTime] = 1;
        for (int frame = 0; frame < 4; frame++)
        {
            ps.Process(re, im, ahead, ahead, next, 64);
        }

        int row = 20 * 64;
        Assert.Equal(-re[row + 4], ps.RightRe[row + 4], 1e-4f);
    }

    // The envelope that VAR_BORDERS appends after the last border holds the matrices of the envelope before it: the last region of the frame does not turn on.
    [Fact]
    public void TheAppendedEnvelopeHoldsTheLastMatrices()
    {
        var ps = new PsDecoder();
        int[] data = Data(1, 2, 0, mixB: false);
        data[SbrRecord.PsFrameClass] = 1;
        data[SbrRecord.PsBorders + 1] = 16;
        float[] re = new float[32 * 64];
        float[] im = new float[32 * 64];
        Array.Fill(re, 1f);
        Array.Fill(im, 0.5f);
        float[] ahead = new float[6 * 64];

        // Alternating phases, so that the history is not constant: a second smoothing of the appended envelope would differ from the held matrices.
        for (int frame = 0; frame < 6; frame++)
        {
            data[SbrRecord.PsIpd] = frame % 2 == 0 ? 0 : 2;
            ps.Process(re, im, ahead, ahead, data, 64);
        }

        Assert.Equal(ps.RightRe[20 * 64 + 4], ps.RightRe[30 * 64 + 4], 1e-4f);
        Assert.Equal(ps.RightIm[20 * 64 + 4], ps.RightIm[30 * 64 + 4], 1e-4f);
    }

    // Until parametric stereo starts the output is the mono signal in both channels (8.6.6.2), and the first stereo frame's matrices are interpolated from those of that output: nothing fades in from
    // silence. This departs on purpose from 8.6.4.6.4 a's zero start (the lead, 2026-12-21).
    [Fact]
    public void TheMatricesOfTheFirstFrameStartAtTheMonoOutput()
    {
        var ps = new PsDecoder();
        int[] data = Data(1, 0, 0, mixB: false);
        data[SbrRecord.PsEnableIpdopd] = 0;
        float[] re = new float[32 * 64];
        float[] im = new float[32 * 64];
        Array.Fill(re, 1f);
        float[] ahead = new float[6 * 64];
        ps.Process(re, im, ahead, ahead, data, 64);
        Assert.Equal(1f, ps.LeftRe[(0 * 64) + 20], 0.05f);
        Assert.Equal(1f, ps.LeftRe[(31 * 64) + 20], 0.05f);
    }

    // The Type A filters of QMF channel 0 (8.6.4.3: G_q[n] = g0[n] exp(j 2 pi / Q (q + 1/2) (n - 6))) with the prototypes of Table 8.37 (Q = 8, the 10 and 20 band configurations) and Table 8.38 (Q = 12, the 34 band one).
    private static readonly double[] PrototypeQ8 =
    [
        0.00746082949812, 0.02270420949825, 0.04546865930473, 0.07266113929591, 0.09885108575264, 0.11793710567217, 0.125,
        0.11793710567217, 0.09885108575264, 0.07266113929591, 0.04546865930473, 0.02270420949825, 0.00746082949812,
    ];

    private static readonly double[] PrototypeQ12 =
    [
        0.04081179924692, 0.03812810994926, 0.05144908135699, 0.06399831151592, 0.07428313801106, 0.08100347892914, 0.08333333333333,
        0.08100347892914, 0.07428313801106, 0.06399831151592, 0.05144908135699, 0.03812810994926, 0.04081179924692,
    ];

    // A tone in QMF channel 0 as a complex exponential of baseband frequency f (the QMF rate is 689.06 Hz at 44,100 Hz, so f lies within 344.5 Hz of 0), and the phases of one index each in every band. A steady tone has
    // the real response sum g0[m] cos((w_q - theta)(m - 6)) in sub subband q, with theta = 2 pi f / rate. The sub subbands at negative frequencies are the ones Table 8.48 (k = 0 and 1, the sub subbands q = 6 and 7) and
    // Table 8.49 (k = 9 to 11, q = 9 to 11) mark with the complex conjugate; the others (Q = 8: q = 0 to 5, the sub subbands 4 and 5 added to 3 and 2, Figure 8.20) do not. The matrices h11 = h12 = 1 (procedure Rb,
    // intensity difference 0, coherence 1) take exp(j phi1) and exp(j phi2) (8.6.4.6.3.2: phi1 = opd, phi2 = opd - ipd), conjugated in the marked sub subbands, so that the left channel is exp(j phi1) P + exp(-j phi1) N
    // and the right exp(j phi2) P + exp(-j phi2) N for P the response of the sub subbands without the conjugate and N that of the marked ones. Returns the right channel's phase against the left, in degrees.
    private static double ExpectedRightAgainstLeft(bool wide, double theta, int ipd, int opd)
    {
        int count = wide ? 12 : 8;
        double[] prototype = wide ? PrototypeQ12 : PrototypeQ8;
        double plain = 0;
        double conjugated = 0;
        for (int q = 0; q < count; q++)
        {
            double w = 2 * Math.PI * (q + 0.5) / count;
            double response = 0;
            for (int m = 0; m < 13; m++)
            {
                response += prototype[m] * Math.Cos((w - theta) * (m - 6));
            }

            if (q >= (wide ? 9 : 6))
            {
                conjugated += response;
            }
            else
            {
                plain += response;
            }
        }

        double phi1 = opd * Math.PI / 4;
        double phi2 = (opd - ipd) * Math.PI / 4;
        var left = (plain * Complex.FromPolarCoordinates(1, phi1)) + (conjugated * Complex.FromPolarCoordinates(1, -phi1));
        var right = (plain * Complex.FromPolarCoordinates(1, phi2)) + (conjugated * Complex.FromPolarCoordinates(1, -phi2));
        return (right / left).Phase * 180 / Math.PI;
    }

    private static double MeasuredRightAgainstLeft(bool wide, double theta, int ipd, int opd)
    {
        var ps = new PsDecoder();
        int[] data = Data(wide ? 2 : 1, ipd, opd, mixB: true);
        float[] ahead = new float[6 * 64];
        float[] aheadIm = new float[6 * 64];
        for (int frame = 0; frame < 8; frame++)
        {
            float[] re = new float[32 * 64];
            float[] im = new float[32 * 64];
            for (int slot = 0; slot < 32; slot++)
            {
                re[slot * 64] = (float)Math.Cos(theta * ((frame * 32) + slot));
                im[slot * 64] = (float)Math.Sin(theta * ((frame * 32) + slot));
            }

            for (int slot = 0; slot < 6; slot++)
            {
                ahead[slot * 64] = (float)Math.Cos(theta * (((frame + 1) * 32) + slot));
                aheadIm[slot * 64] = (float)Math.Sin(theta * (((frame + 1) * 32) + slot));
            }

            ps.Process(re, im, ahead, aheadIm, data, 64);
        }

        var total = Complex.Zero;
        for (int slot = 16; slot < 32; slot++)
        {
            total += new Complex(ps.RightRe[slot * 64], ps.RightIm[slot * 64]) * Complex.Conjugate(new Complex(ps.LeftRe[slot * 64], ps.LeftIm[slot * 64]));
        }

        return total.Phase * 180 / Math.PI;
    }

    // Tones at the baseband frequencies of the sub subbands' centers and between them, below and above 0, where the conjugated sub subbands carry most of the energy (negative frequencies) and where they carry none: the
    // rotation the standard gives differs from the ideal inter-channel phase (-ipd) by as much as 130 degrees at the lowest, so a missing, moved or doubled conjugate fails.
    [Theory]
    [InlineData(false, -150.0, 2, 1)]
    [InlineData(false, -100.0, 2, 1)]
    [InlineData(false, -50.0, 2, 1)]
    [InlineData(false, -20.0, 2, 1)]
    [InlineData(false, 20.0, 2, 1)]
    [InlineData(false, 100.0, 2, 1)]
    [InlineData(false, 150.0, 2, 1)]
    [InlineData(false, -100.0, 4, 0)]
    [InlineData(false, -50.0, 0, 1)]
    [InlineData(true, -150.0, 2, 1)]
    [InlineData(true, -80.0, 2, 1)]
    [InlineData(true, -20.0, 2, 1)]
    [InlineData(true, 20.0, 2, 1)]
    [InlineData(true, 120.0, 2, 1)]
    [InlineData(true, -60.0, 3, 0)]
    public void TheConjugatedSubSubbandsRotateASingleToneAsTheStandardGives(bool wide, double baseband, int ipd, int opd)
    {
        double theta = 2 * Math.PI * baseband / (44100.0 / 64);
        double expected = ExpectedRightAgainstLeft(wide, theta, ipd, opd);
        double measured = MeasuredRightAgainstLeft(wide, theta, ipd, opd);
        Assert.True(Math.Abs(expected - measured) < 0.5, $"{baseband} Hz: expected {expected:F2}, measured {measured:F2}");
    }

    // The series of the indexes holds, for each raw data block, the last envelope's indexes of the coded bands as the standard adds them up (8.5.2): the fixture codes (3 b + 5 e + 1) mod 8 for the inter-channel and
    // (5 b + 3 e + 2) mod 8 for the overall phase difference of band b in envelope e, 11 bands and 2 envelopes, the first across frequency and the second across time.
    [Fact]
    public void TheSeriesOfPhaseIndexesHoldsTheLastEnvelopesIndexesOfEachBand()
    {
        Report report = Analyzer.CreateDefault().Analyze("ps-phase.aac", new MemoryStream(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "ps-phase.aac"))), new AnalysisOptions());
        StreamInfo stream = report.Streams.Single();
        CategorySeries ipd = stream.CategorySeries.Single(c => c.Name == "Inter-Channel Phase Differences");
        CategorySeries opd = stream.CategorySeries.Single(c => c.Name == "Overall Phase Differences");
        Assert.Equal(12, ipd.Count);
        Assert.Equal(17, ipd.ValuesPerUnit);
        Assert.Equal(8, ipd.Categories.Count);
        Assert.Equal("Band 1", ipd.ValueNames[0]);
        for (int unit = 0; unit < 12; unit++)
        {
            for (int band = 0; band < 17; band++)
            {
                Assert.Equal(band < 11 ? (byte)(((3 * band) + 6) % 8) : CategorySeries.None, ipd[unit, band]);
                Assert.Equal(band < 11 ? (byte)(((5 * band) + 5) % 8) : CategorySeries.None, opd[unit, band]);
            }
        }

        Node ipdNode = Fixtures.Resolve(stream.Nodes[0], "Statistics/SBR/Parametric Stereo/Inter-Channel Phase Differences").Single();
        Assert.Equal(132, ipd.Total);
        Assert.Equal("132 parameter bands", ipdNode.Value!.ToString());
        Assert.Equal(ipd.Counts.Select(c => c), Enumerable.Range(0, 8).Select(k => 12L * Enumerable.Range(0, 11).Count(b => (((3 * b) + 6) % 8) == k)));
    }

    // The same in the 10- and 34-band resolutions, which code 5 and 17 bands, so that the bands above them have no value.
    [Theory]
    [InlineData("ps-phase-10-bands.m4a", 5)]
    [InlineData("ps-phase-34-bands.m4a", 17)]
    public void TheSeriesOfPhaseIndexesHasTheBandsOfTheResolution(string name, int bands)
    {
        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", name))), new AnalysisOptions());
        StreamInfo stream = report.Streams.Single(s => s.CategorySeries.Any(c => c.Name == "Inter-Channel Phase Differences"));
        CategorySeries ipd = stream.CategorySeries.Single(c => c.Name == "Inter-Channel Phase Differences");
        CategorySeries opd = stream.CategorySeries.Single(c => c.Name == "Overall Phase Differences");
        for (int unit = 0; unit < ipd.Count; unit++)
        {
            for (int band = 0; band < 17; band++)
            {
                Assert.Equal(band < bands ? (byte)(((3 * band) + 6) % 8) : CategorySeries.None, ipd[unit, band]);
                Assert.Equal(band < bands ? (byte)(((5 * band) + 5) % 8) : CategorySeries.None, opd[unit, band]);
            }
        }
    }

    // A block without phase differences has no value in any row, and the next block's differences across time start from 0.
    [Fact]
    public void TheSeriesOfPhaseIndexesHasNoValuesForBlocksWithoutPhases()
    {
        Report report = Analyzer.CreateDefault().Analyze("ps-phase-then-none.aac", new MemoryStream(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "ps-phase-then-none.aac"))), new AnalysisOptions());
        CategorySeries ipd = report.Streams.Single().CategorySeries.Single(c => c.Name == "Inter-Channel Phase Differences");
        Assert.Equal(12, ipd.Count);
        for (int unit = 0; unit < 12; unit++)
        {
            Assert.Equal(unit < 6 ? (byte)6 : CategorySeries.None, ipd[unit, 0]);
        }

        Assert.Equal(66, ipd.Total);
    }

    // One raw data block's ps_data as the tracker takes it: the envelopes (each coded across time or not, with the same difference in every band) of both parameters.
    private static int[] PhaseBlock(int iidMode, int envelopes, bool enableIpdopd, bool time, int ipdRaw, int opdRaw)
    {
        int[] ps = new int[SbrRecord.PsEnd];
        ps[SbrRecord.PsIidMode] = iidMode;
        ps[SbrRecord.PsEnvelopes] = envelopes;
        ps[SbrRecord.PsEnableIpdopd] = enableIpdopd ? 1 : 0;
        for (int e = 0; e < envelopes; e++)
        {
            ps[SbrRecord.PsIpdTime + e] = time ? 1 : 0;
            ps[SbrRecord.PsOpdTime + e] = time ? 1 : 0;
            for (int i = 0; i < SbrRecord.PsPhaseStride; i++)
            {
                ps[SbrRecord.PsIpd + (e * SbrRecord.PsPhaseStride) + i] = ipdRaw;
                ps[SbrRecord.PsOpd + (e * SbrRecord.PsPhaseStride) + i] = opdRaw;
            }
        }

        return ps;
    }

    // The sums carry across blocks: a first envelope coded across time starts from the last envelope of the block before, a block without phase differences restarts them from 0 and a block with the extension
    // and no envelopes holds them (Table 8.52), in the 10-band form (whose values the 20-band grid holds twice) and in the 11-band one.
    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, 11)]
    public void ThePhaseIndexesCarryAcrossBlocksRestartAfterABlockWithoutPhasesAndHoldWithoutEnvelopes(int iidMode, int bands)
    {
        var phases = new PsPhaseIndices();

        // A: across frequency, so band b has (b + 1) mod 8 and the overall phase difference 3 (b + 1) mod 8, in both envelopes.
        phases.Add(PhaseBlock(iidMode, 2, true, false, 1, 3));
        Assert.True(phases.HasPhases);
        Assert.Equal(bands, phases.Count);
        for (int b = 0; b < bands; b++)
        {
            Assert.Equal((b + 1) & 7, phases.Ipd[b]);
            Assert.Equal((3 * (b + 1)) & 7, phases.Opd[b]);
        }

        // B: across time, its first envelope from the last of the block before (and its second from its first, so 2 + 2 more).
        phases.Add(PhaseBlock(iidMode, 2, true, true, 2, 6));
        for (int b = 0; b < bands; b++)
        {
            Assert.Equal((b + 1 + 4) & 7, phases.Ipd[b]);
            Assert.Equal(((3 * (b + 1)) + 12) & 7, phases.Opd[b]);
        }

        // E: the extension without envelopes holds B's.
        phases.Add(PhaseBlock(iidMode, 0, true, false, 0, 0));
        Assert.True(phases.HasPhases);
        for (int b = 0; b < bands; b++)
        {
            Assert.Equal((b + 1 + 4) & 7, phases.Ipd[b]);
            Assert.Equal(((3 * (b + 1)) + 12) & 7, phases.Opd[b]);
        }

        // C: no phase differences (enable_ipdopd 0), and D across time starts from 0.
        phases.Add(PhaseBlock(iidMode, 2, false, false, 1, 1));
        Assert.False(phases.HasPhases);
        phases.Add(PhaseBlock(iidMode, 1, true, true, 5, 7));
        for (int b = 0; b < bands; b++)
        {
            Assert.Equal(5, phases.Ipd[b]);
            Assert.Equal(7, phases.Opd[b]);
        }

        // A block that did not add (a payload found and not read, or none) restarts the sums at its end, as the decoder does for a block it takes as having no extension; one that did keeps them.
        phases.EndBlock();
        phases.Add(PhaseBlock(iidMode, 1, true, true, 1, 1));
        Assert.Equal(6, phases.Ipd[0]);
        phases.EndBlock();
        phases.EndBlock();
        phases.Add(PhaseBlock(iidMode, 1, true, true, 1, 1));
        Assert.Equal(1, phases.Ipd[0]);
        Assert.Equal(1, phases.Opd[bands - 1]);

        // Without anything to hold, a block with the extension and no envelopes holds 0.
        phases.Restart();
        phases.Add(PhaseBlock(iidMode, 0, true, false, 0, 0));
        Assert.True(phases.HasPhases);
        Assert.All(phases.Ipd.Take(bands), v => Assert.Equal(0, v));
    }

    // A unit of two raw data blocks (an ADTS frame with number_of_raw_data_blocks_in_frame 1) gets one column and one tally entry per band, those of the last block of the unit that has phase differences, whether
    // that block comes first or last in the unit.
    [Fact]
    public void AUnitOfSeveralRawDataBlocksHoldsTheLastBlocksIndexesInTheSeriesAndTheTally()
    {
        List<byte[]> withPhases = AdtsFrames(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "ps-phase.aac"));
        List<byte[]> without = AdtsFrames(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "ps-phase-then-none.aac")).Skip(6).ToList();
        byte[] file = [.. TwoBlockFrame(withPhases[0], without[0]), .. TwoBlockFrame(without[1], withPhases[1]), .. TwoBlockFrame(withPhases[2], withPhases[3])];
        Report report = Analyzer.CreateDefault().Analyze("two-blocks.aac", new MemoryStream(file), new AnalysisOptions());
        StreamInfo stream = report.Streams.Single();
        CategorySeries ipd = stream.CategorySeries.Single(c => c.Name == "Inter-Channel Phase Differences");
        Assert.Equal(3, ipd.Count);
        for (int unit = 0; unit < 3; unit++)
        {
            for (int band = 0; band < 11; band++)
            {
                Assert.Equal((byte)(((3 * band) + 6) % 8), ipd[unit, band]);
            }
        }

        Node ipdNode = Fixtures.Resolve(stream.Nodes[0], "Statistics/SBR/Parametric Stereo/Inter-Channel Phase Differences").Single();
        Assert.Equal(33, ipd.Total);
        Assert.Equal("33 parameter bands", ipdNode.Value!.ToString());
        Assert.Equal(ipd.Counts.Select(c => c), Enumerable.Range(0, 8).Select(k => 3L * Enumerable.Range(0, 11).Count(b => (((3 * b) + 6) % 8) == k)));
    }

    private static List<byte[]> AdtsFrames(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        List<byte[]> frames = [];
        for (int at = 0; at < data.Length;)
        {
            int length = ((data[at + 3] & 3) << 11) | (data[at + 4] << 3) | (data[at + 5] >> 5);
            frames.Add(data[at..(at + length)]);
            at += length;
        }

        return frames;
    }

    // The two frames' raw data blocks one after another behind the first's header (unprotected, 7 bytes), whose length and block count are set.
    private static byte[] TwoBlockFrame(byte[] first, byte[] second)
    {
        Assert.Equal(1, first[1] & 1);
        byte[] frame = [.. first, .. second[7..]];
        frame[3] = (byte)((frame[3] & 0xFC) | (frame.Length >> 11));
        frame[4] = (byte)((frame.Length >> 3) & 0xFF);
        frame[5] = (byte)(((frame.Length & 7) << 5) | (frame[5] & 0x1F));
        frame[6] = (byte)((frame[6] & 0xFC) | 1);
        return frame;
    }

    private (float[] Re, float[] Im, PsDecoder Ps) RunWithMode(int iidMode, int ipd, int opd)
    {
        (float[] re, float[] im) = Run(iidMode, ipd, opd, mixB: false, frames: 5, out PsDecoder ps);
        return (re, im, ps);
    }

    private static (float[] Re, float[] Im) Run(int iidMode, int ipd, int opd, bool mixB, int frames, out PsDecoder ps)
    {
        ps = new PsDecoder();
        int[] data = Data(iidMode, ipd, opd, mixB);
        (float[] re, float[] im) = Signal();
        float[] ahead = new float[6 * 64];
        for (int frame = 0; frame < frames; frame++)
        {
            ps.Process(re, im, ahead, ahead, data, 64);
        }

        return (re, im);
    }

    private static (float[] Re, float[] Im) Signal()
    {
        float[] re = new float[32 * 64];
        float[] im = new float[32 * 64];
        for (int i = 0; i < re.Length; i++)
        {
            re[i] = ((i % 3) - 1f) + 0.5f;
            im[i] = ((i % 5) - 2f) + 0.25f;
        }

        return (re, im);
    }

    // One envelope, intensity difference 0 and coherence index 0 in every band, and the phases of every band: ipd and opd as the first index with no differences after it.
    private static int[] Data(int iidMode, int ipd, int opd, bool mixB)
    {
        int[] data = new int[SbrRecord.PsEnd];
        data[SbrRecord.PsHasHeader] = 1;
        data[SbrRecord.PsEnableIid] = 1;
        data[SbrRecord.PsIidMode] = iidMode;
        data[SbrRecord.PsEnableIcc] = 1;
        data[SbrRecord.PsIccMode] = iidMode;
        data[SbrRecord.PsMixingB] = mixB ? 1 : 0;
        data[SbrRecord.PsFrameClass] = 0;
        data[SbrRecord.PsEnvelopes] = 1;
        data[SbrRecord.PsEnableIpdopd] = 1;
        data[SbrRecord.PsIpd] = ipd;
        data[SbrRecord.PsOpd] = opd;
        return data;
    }
}
