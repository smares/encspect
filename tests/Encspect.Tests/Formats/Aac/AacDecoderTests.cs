using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;
using Encspect.Tests.Support;

namespace Encspect.Tests.Formats.Aac;

// The parts of the AAC LC decoder that a fixture's hash does not explain: the filter bank against the sum it computes, the windows, the tables, the output after a gap and
// the end trimming a container states.
public class AacDecoderTests
{
    [Theory]
    [InlineData(256)]
    [InlineData(2048)]
    public void The_inverse_MDCT_equals_the_sum_it_computes(int n)
    {
        var random = new Random(7);
        var spectrum = new float[n / 2];
        for (int k = 0; k < spectrum.Length; k++)
        {
            spectrum[k] = (float)((random.NextDouble() * 2) - 1) * (1 + (k % 5));
        }

        const float scale = 1f / 1024f;
        var output = new float[n];
        new InverseMdct(n, scale).Transform(spectrum, output);

        double peak = 0;
        double worst = 0;
        for (int i = 0; i < n; i++)
        {
            double sum = 0;
            for (int k = 0; k < spectrum.Length; k++)
            {
                sum += spectrum[k] * Math.Cos(2 * Math.PI / n * (i + 0.5 + (n / 4.0)) * (k + 0.5));
            }

            sum *= scale;
            peak = Math.Max(peak, Math.Abs(sum));
            worst = Math.Max(worst, Math.Abs(sum - output[i]));
        }

        Assert.True(worst < peak * 1e-5, $"The largest difference is {worst:G3} for a peak of {peak:G3}.");
    }

    // The two halves of a window add up in power to one where they overlap (ISO/IEC 14496-3 4.6.11.3.2), for both shapes and both lengths.
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void A_window_slope_and_its_mirror_add_up_to_one_in_power(int shape, bool isLong)
    {
        float[] rise = isLong ? Tables.LongRise[shape] : Tables.ShortRise[shape];

        Assert.Equal(isLong ? 1024 : 128, rise.Length);
        for (int n = 0; n < rise.Length; n++)
        {
            Assert.InRange((rise[n] * rise[n]) + (rise[rise.Length - 1 - n] * rise[rise.Length - 1 - n]), 0.99999, 1.00001);
        }

        Assert.True(rise[0] < rise[^1]);
    }

    [Fact]
    public void The_tables_hold_what_their_formulas_give()
    {
        Assert.Equal(0f, Tables.Pow43[0]);
        Assert.Equal(16f, Tables.Pow43[8], 4);
        Assert.Equal(1f, Tables.Gain[100]);
        Assert.Equal(2f, Tables.Gain[104]);
        Assert.Equal(0.5f, Tables.Gain[96]);
        Assert.Equal(1f, Tables.IntensityGain[255]);
        Assert.Equal(0.5f, Tables.IntensityGain[255 + 4]);
        // 3-bit parcor coefficients: sin(index / iqfac) with iqfac = (4 - 0.5) / (pi / 2) for the positive indexes and (4 + 0.5) / (pi / 2) for the others.
        Assert.Equal(0f, Tables.Tns[0][4]);
        Assert.Equal(-0.98481, Tables.Tns[0][0], 4);
        Assert.Equal(0.97492, Tables.Tns[0][7], 4);
    }

    private sealed class CollectingSink : IPcmSink
    {
        public SortedDictionary<long, float[]> Blocks { get; } = [];

        public void Write(PcmBlock block) => Blocks[block.Position] = block.Floats.ToArray();

        public void End(long samples)
        {
        }
    }

    // The allowance per byte covers HE-AAC v2 at the lowest rate fdkaac 1.0.0 writes for 48 kHz of stereo output (-p 29 -b 4 is raised to 12 kbps: 3,603,064 bytes for
    // 40 minutes, about 1,502 bytes a second; docs/design/lossy-decoders.md, "Per-byte allowance"): what the decoder charges a sample of each channel of an HE-AAC v2 fixture,
    // at 96,000 such samples a second, fits in the allowance of 1,502 bytes, with room for the parametric stereo data's own work.
    [Fact]
    public void The_allowance_per_byte_covers_HE_AAC_v2_at_the_lowest_rate_fdkaac_writes()
    {
        var decoder = new CountingDecoder(new AacDecoder());
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [decoder]);
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "fdkaac-he-v2-adts.aac"));

        Report report = analyzer.Analyze("fdkaac-he-v2-adts.aac", new MemoryStream(file, writable: false),
            new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink() } });

        StreamInfo info = Assert.Single(report.Streams);
        Assert.Equal(2, info.Channels);
        double perSampleOfEachChannel = (double)decoder.Units / (info.Samples * 2);
        double perByte = perSampleOfEachChannel * 96_000 / 1_502;
        Assert.InRange(perSampleOfEachChannel, 400, 500);
        Assert.True(perByte * 1.1 <= new AacDecoder().WorkPerInputByte, $"{perByte:F0} units a byte");
    }

    private static (Report Report, CollectingSink Sink) Decode(byte[] file, string name)
    {
        var sink = new CollectingSink();
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } };
        return (Analyzer.CreateDefault().Analyze(name, new MemoryStream(file, writable: false), options), sink);
    }

    private static List<byte[]> Frames(byte[] file)
    {
        var frames = new List<byte[]>();
        for (int at = 0; at + 7 <= file.Length;)
        {
            int length = ((file[at + 3] & 3) << 11) | (file[at + 4] << 3) | (file[at + 5] >> 5);
            frames.Add(file[at..(at + length)]);
            at += length;
        }

        return frames;
    }

    // The blocks of a protected frame wait for the frame's CRC before they are decoded: each is still decoded with its own values, as it is in a frame of its own.
    [Fact]
    public void The_blocks_of_a_protected_frame_decode_as_in_frames_of_their_own()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "crc-blocks-audible.aac"));
        var own = new List<byte>();
        foreach (byte[] frame in Frames(file))
        {
            // Four blocks: the header, three block positions and the header's CRC, then each block with its own CRC (ISO/IEC 13818-7 6.2.1).
            const int HeaderLength = 7 + (3 * 2) + 2;
            int[] starts = [0, (frame[7] << 8) | frame[8], (frame[9] << 8) | frame[10], (frame[11] << 8) | frame[12], frame.Length - HeaderLength];
            for (int i = 0; i < 4; i++)
            {
                byte[] block = frame[(HeaderLength + starts[i])..(HeaderLength + starts[i + 1] - 2)];
                int length = 7 + block.Length;
                own.AddRange([frame[0], (byte)(frame[1] | 1), frame[2], (byte)((frame[3] & 0xFC) | (length >> 11)), (byte)(length >> 3), (byte)((length << 5) | (frame[5] & 0x1F)), (byte)(frame[6] & 0xFC)]);
                own.AddRange(block);
            }
        }

        (Report report, CollectingSink protectedFrames) = Decode(file, "crc-blocks-audible.aac");
        (_, CollectingSink ownFrames) = Decode([.. own], "own-frames.aac");

        Assert.DoesNotContain(report.Findings, f => f.Code == "aac.crc-mismatch");
        Assert.Equal(16, ownFrames.Blocks.Count);
        Assert.Contains(ownFrames.Blocks.Values, b => b.Any(s => Math.Abs(s) > 0.1f));
        Assert.Equal(ownFrames.Blocks, protectedFrames.Blocks);
    }

    // Bytes that are no frame between two frames lose ADTS sync: the next frame follows a gap, and the decoder withholds its output, which depends on the overlap of a frame
    // it did not get. The frames after it decode to what an undamaged stream gives, since their state is a function of the frame before them alone.
    [Fact]
    public void A_gap_withholds_the_block_after_it_and_the_rest_decodes_as_without_it()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "apple", "apple-passthru-adts-from-fdkaac-m4a.aac"));
        List<byte[]> frames = Frames(file);
        const int At = 12;
        var damaged = new List<byte>();
        for (int i = 0; i < frames.Count; i++)
        {
            if (i == At)
            {
                damaged.AddRange(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 });
            }

            damaged.AddRange(frames[i]);
        }

        (_, CollectingSink clean) = Decode(file, "clean.aac");
        (Report report, CollectingSink gapped) = Decode([.. damaged], "gap.aac");

        Assert.Contains(report.Findings, f => f.Code == "aac.sync-lost");
        Assert.DoesNotContain(clean.Blocks.Keys, k => k % 1024 != 0);
        Assert.Equal(frames.Count, clean.Blocks.Count);
        Assert.Equal(frames.Count - 1, gapped.Blocks.Count);
        Assert.DoesNotContain(At * 1024L, gapped.Blocks.Keys);
        foreach ((long position, float[] samples) in gapped.Blocks)
        {
            Assert.Equal(clean.Blocks[position], samples);
        }
    }

    // Intensity stereo follows the second channel's own window sequence and groups over the first channel's spectrum, whatever the pair's windows are (libxaac's
    // ixheaacd_intensity_stereo_process): in block 10 of stereo-coding.aac the first channel is one long window and the second eight short ones with bands of intensity stereo.
    [Fact]
    public void Intensity_stereo_applies_to_a_pair_whose_windows_differ()
    {
        (_, CollectingSink sink) = Decode(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "stereo-coding.aac")), "stereo-coding.aac");

        float[] block = sink.Blocks[10 * 1024L];
        float peak = 0;
        for (int i = 1024; i < 2048; i++)
        {
            peak = Math.Max(peak, Math.Abs(block[i]));
        }

        // Without the intensity bands the second channel keeps only what the overlap and the coded bands give (9e-5); with them it is 0.12.
        Assert.True(peak > 0.01f, $"The second channel of block 10 lacks its intensity stereo bands (peak {peak:G3}).");
    }

    // A TNS filter near its poles on the largest scalefactors reaches infinity in float, and an infinity minus an infinity is a NaN whose sign differs between x64 and ARM64: the
    // spectrum saturates, so the output is finite and the hash is the same everywhere.
    [Fact]
    public void A_TNS_filter_on_crafted_values_saturates_and_stays_finite()
    {
        (Report report, CollectingSink sink) = Decode(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "tns-overflow.aac")), "tns-overflow.aac");

        Assert.Equal(3, sink.Blocks.Count);
        Assert.All(sink.Blocks.Values, block => Assert.All(block, x => Assert.True(float.IsFinite(x))));
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "decode.frame-invalid");
    }

    // The same in USAC, where a linear prediction unit follows: it multiplies the frequency domain core's output with itself, which overflows on a spectrum held too high, and the NaN
    // reaches the output, through eSBR too. The stream is xaac-switched.m4a with the two TNS filters of its first pre-roll unit rewritten to order 15 near their poles and global gain 255:
    // 442 bytes of the first access unit (at byte 2 of the mdat) become the 453 below.
    [Fact]
    public void A_USAC_linear_prediction_unit_after_a_TNS_filter_on_crafted_values_stays_finite()
    {
        const int Replaced = 442;
        byte[] patch = Convert.FromBase64String(
            "ZR6jYizAQAgYAVyAAAoABAAS4AjalgQEwRq+/No/////f/SygGqlqkpzAFFSAS2t47u7u7u7u7uAAQjA1Rqi/rGQGVLWafZPERAQdMZ7AGTLvYrwfvJERG0GscsF7akOCC6SSBsfe2HBYcRe2xer5OMKjH86GL83MzrsuvWvHUe6TfogBOhm" +
            "ipFSqduiWDAXgVaLAIoVrU+vho22tQUkM5sigG+wD3cQNfq1v78nDRVeKgE5JJQtXWfFtrHXA4J/tAQ5NNxOQmfNnjkzZ2FcxXWW6IhOtgFAcuux+5CJAjSGJAQch4BbXRwzUcUYfLt/oiCjCCoPkUOX4P4bSZkTQ0pgfON1gLS05PZWtmL3" +
            "LmpKIiRGoZ61qmOB/xG217crQACGiHR+rV/zKDNaFDmJRERoYsNEoqzx9ksEdY/8UNDkEKUXm7upxuslPU2aVEhSRXVMcXuJrw7EhZdSV7KTwMwD/+AAf/gB//AAB//wAB//wAB//4AwP/+AAP/+AAP/8AA//wAD/+AA//gA/+AD/4AH/wAf" +
            "/AA/+AH//AP8B/gD/g/gH8D+A4/AP+Af/B/iTaVuyalSVRQU5AADW8d3d3d3d3d3");
        byte[] source = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-switched.m4a"));
        int mediaData = source.AsSpan().IndexOf("mdat"u8) + 4;
        byte[] file = [.. source[..(mediaData + 2)], .. patch, .. source[(mediaData + 2 + Replaced)..]];
        int longer = patch.Length - Replaced;
        int size = source.AsSpan().IndexOf("stsz"u8) + 16; // the first unit's entry
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(size), BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(size)) + longer);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(mediaData - 8), BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(mediaData - 8)) + longer);

        (Report report, CollectingSink sink) = Decode(file, "usac.m4a");

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.frame-invalid");
        Assert.NotEmpty(sink.Blocks);
        Assert.All(sink.Blocks.Values, block => Assert.All(block, x => Assert.True(float.IsFinite(x))));
    }

    // A Matroska block's DiscardPadding (RFC 9559, 5.1.3.5.7) is the end trimming of the track's last block: the decoder is told before the frame the padding takes samples from,
    // so the measurements leave those samples out as trimmed and the measured samples are the stream's.
    [Theory]
    [InlineData("matroska/aac-discard-padding.mka", 512)]
    [InlineData("matroska/aac-discard-padding-large.mka", 1024)]
    public void The_end_trimming_of_a_container_is_stated_before_the_frame_it_reaches(string name, long trimmed)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, options).Streams.Single();

        Assert.Equal((6 * 1024) - trimmed, info.Samples);
        Assert.NotNull(info.Measurements);
        Assert.Equal(trimmed, info.Measurements.TrailingTrimmedSamples);
        Assert.Equal(info.Samples, info.Measurements.Samples + info.Measurements.LostSamples + info.Measurements.WithheldSamples);
    }
}
