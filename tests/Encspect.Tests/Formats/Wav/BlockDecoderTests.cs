using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wav;

// The decoders "adpcm" and "gsm610" on small hand-built files: the samples of worked examples (values worked out by scripts/fixtures/adpcm_model.py, which equals FFmpeg's decoders
// and libgsm on the committed fixtures: scripts/fixtures/crosscheck_adpcm_gsm_pcm.py), the layouts that start no session, and damaged data.
public class BlockDecoderTests
{
    private static readonly (short, short)[] Coefficients = [(256, 0), (512, -256), (0, 0), (192, 64), (240, 0), (460, -208), (392, -232)];

    private sealed class CollectingSink : IPcmSink
    {
        public List<int>[] Channels { get; private set; } = [];

        public void Write(PcmBlock block)
        {
            if (Channels.Length == 0)
            {
                Channels = [.. Enumerable.Range(0, block.Channels).Select(_ => new List<int>())];
            }

            for (int c = 0; c < block.Channels; c++)
            {
                for (int i = 0; i < block.Length; i++)
                {
                    Channels[c].Add(block.Integers[(c * block.Stride) + i]);
                }
            }
        }

        public void End(long samples)
        {
        }
    }

    private static byte[] Wav(ushort tag, ushort channels, ushort align, ushort bits, byte[] extra, byte[] data)
    {
        var file = new List<byte>();
        file.AddRange(Encoding.ASCII.GetBytes("RIFF"));
        file.AddRange(BitConverter.GetBytes((uint)(4 + 8 + 18 + extra.Length + 8 + data.Length)));
        file.AddRange(Encoding.ASCII.GetBytes("WAVEfmt "));
        file.AddRange(BitConverter.GetBytes((uint)(18 + extra.Length)));
        file.AddRange(BitConverter.GetBytes(tag));
        file.AddRange(BitConverter.GetBytes(channels));
        file.AddRange(BitConverter.GetBytes(8000u));
        file.AddRange(BitConverter.GetBytes(8000u * align / 100));
        file.AddRange(BitConverter.GetBytes(align));
        file.AddRange(BitConverter.GetBytes(bits));
        file.AddRange(BitConverter.GetBytes((ushort)extra.Length));
        file.AddRange(extra);
        file.AddRange(Encoding.ASCII.GetBytes("data"));
        file.AddRange(BitConverter.GetBytes((uint)data.Length));
        file.AddRange(data);
        return [.. file];
    }

    private static byte[] MsExtra(int samplesPerBlock, int sets = 7)
    {
        var extra = new List<byte>();
        extra.AddRange(BitConverter.GetBytes((ushort)samplesPerBlock));
        extra.AddRange(BitConverter.GetBytes((ushort)sets));
        for (int i = 0; i < sets; i++)
        {
            (short a, short b) = i < Coefficients.Length ? Coefficients[i] : ((short)0, (short)0);
            extra.AddRange(BitConverter.GetBytes(a));
            extra.AddRange(BitConverter.GetBytes(b));
        }

        return [.. extra];
    }

    private static byte[] Aifc(string type, ushort channels, byte[] sound)
    {
        byte[] Be32(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
        var comm = new List<byte> { (byte)(channels >> 8), (byte)channels };
        comm.AddRange(Be32(1));
        comm.AddRange([0, 16]);
        comm.AddRange([0x40, 0x0B, 0x9F, 0x40, 0, 0, 0, 0, 0, 0]);
        comm.AddRange(Encoding.ASCII.GetBytes(type));
        comm.AddRange([0, 0]);
        var file = new List<byte>();
        file.AddRange(Encoding.ASCII.GetBytes("FORM"));
        file.AddRange(Be32((uint)(4 + 8 + 4 + 8 + comm.Count + 8 + 8 + sound.Length)));
        file.AddRange(Encoding.ASCII.GetBytes("AIFCFVER"));
        file.AddRange(Be32(4));
        file.AddRange(Be32(0xA2805140));
        file.AddRange(Encoding.ASCII.GetBytes("COMM"));
        file.AddRange(Be32((uint)comm.Count));
        file.AddRange(comm);
        file.AddRange(Encoding.ASCII.GetBytes("SSND"));
        file.AddRange(Be32((uint)(8 + sound.Length)));
        file.AddRange(Be32(0));
        file.AddRange(Be32(0));
        file.AddRange(sound);
        return [.. file];
    }

    private static (Report Report, CollectingSink Sink) Decode(string name, byte[] data, bool measures = false, bool allowInvalid = false)
    {
        var sink = new CollectingSink();
        var options = new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = 1 << 30, Output = _ => sink, Measure = measures ? new MeasureOptions() : null } };
        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(data), options);
        Assert.True(!report.Findings.Any(f => f.Code is "parse.failed" or "decode.failed" || (f.Code == "decode.frame-invalid" && !measures && !allowInvalid)), string.Join("; ", report.Findings.Where(f => f.Code is "parse.failed" or "decode.failed" or "decode.frame-invalid").Select(f => f.Code + " " + f.Message)));
        return (report, sink);
    }

    [Fact]
    public void IMA_ADPCM_of_a_block_follows_the_step_table_and_clamps_nothing_here()
    {
        byte[] block = [100, 0, 0, 0, 0x44, 0x8C, 0x17, 0xF0];
        (_, CollectingSink sink) = Decode("ima.wav", Wav(0x11, 1, 8, 4, BitConverter.GetBytes((ushort)9), block));

        Assert.Equal([100, 107, 117, 105, 104, 126, 135, 137, 99], sink.Channels[0]);
    }

    [Fact]
    public void IMA_ADPCM_of_stereo_takes_groups_of_four_bytes_a_channel_in_turn()
    {
        byte[] block = [0, 0, 10, 0, 0xCE, 0xFF, 20, 0, 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0];
        (_, CollectingSink sink) = Decode("ima2.wav", Wav(0x11, 2, 16, 4, BitConverter.GetBytes((ushort)9), block));

        Assert.Equal([0, 11, 17, 35, 50, 77, 118, 113, 189], sink.Channels[0]);
        Assert.Equal([-50, -81, -97, -143, -186, -258, -368, -354, -553], sink.Channels[1]);
    }

    [Fact]
    public void Microsoft_ADPCM_starts_with_the_two_samples_of_the_header_and_reads_the_high_nibble_first()
    {
        byte[] block = [3, 40, 0, 0xE8, 0x03, 0x84, 0x03, 0x07, 0xF8, 0x31, 0xC2];
        (_, CollectingSink sink) = Decode("ms.wav", Wav(2, 1, 11, 4, MsExtra(10), block));

        Assert.Equal([900, 1000, 975, 1226, 1080, 524, 1329, 1326, 614, 1218], sink.Channels[0]);
    }

    [Fact]
    public void Microsoft_ADPCM_of_stereo_gives_the_high_nibble_to_the_left_channel()
    {
        byte[] block = [0, 1, 20, 0, 30, 0, 0xF4, 0x01, 0x0C, 0xFE, 0x90, 0x01, 0x70, 0xFE, 0x1F, 0x2E];
        (_, CollectingSink sink) = Decode("ms2.wav", Wav(2, 2, 16, 4, MsExtra(4), block));

        Assert.Equal([400, 500, 520, 554], sink.Channels[0]);
        Assert.Equal([-400, -500, -630, -812], sink.Channels[1]);
    }

    // Nothing states how far a stream can drive the delta up; the decoder saturates it, where an unbounded one (and a 32-bit one) would overflow. FFmpeg 6.1.1 on the same stream
    // returns to samples inside the range 36 samples after the codes that grow it end, and so does the decoder (the cross-check's probe, docs/formats/wav.md).
    [Fact]
    public void The_delta_of_Microsoft_ADPCM_saturates_instead_of_overflowing()
    {
        const int growth = 20;
        var data = new List<byte> { 0, 16, 0, 0, 0, 0, 0 };
        data.AddRange(Enumerable.Repeat((byte)0x77, growth));
        data.AddRange(Enumerable.Repeat((byte)0x1F, 600));
        (_, CollectingSink sink) = Decode("grow.wav", Wav(2, 1, (ushort)data.Count, 4, MsExtra(500), [.. data]));

        List<int> samples = sink.Channels[0];
        int start = 2 + (growth * 2) + 2;
        int firstInRange = Enumerable.Range(start + 1, samples.Count - start - 1).First(i => samples[i] is not (32767 or -32768));
        Assert.Equal(78, firstInRange);
    }

    [Fact]
    public void A_Microsoft_ADPCM_predictor_index_past_the_listed_sets_takes_the_last_set()
    {
        byte[] block = [9, 40, 0, 0xE8, 0x03, 0x84, 0x03, 0x07, 0xF8, 0x31, 0xC2];
        byte[] last = [6, 40, 0, 0xE8, 0x03, 0x84, 0x03, 0x07, 0xF8, 0x31, 0xC2];
        (_, CollectingSink past) = Decode("past.wav", Wav(2, 1, 11, 4, MsExtra(10), block));
        (_, CollectingSink same) = Decode("last.wav", Wav(2, 1, 11, 4, MsExtra(10), last));

        Assert.Equal(same.Channels[0], past.Channels[0]);
    }

    [Fact]
    public void An_IMA_step_index_past_88_is_taken_as_88()
    {
        byte[] high = [0, 0, 200, 0, 0x44, 0x44, 0x44, 0x44];
        byte[] top = [0, 0, 88, 0, 0x44, 0x44, 0x44, 0x44];
        (_, CollectingSink a) = Decode("high.wav", Wav(0x11, 1, 8, 4, BitConverter.GetBytes((ushort)9), high));
        (_, CollectingSink b) = Decode("top.wav", Wav(0x11, 1, 8, 4, BitConverter.GetBytes((ushort)9), top));

        Assert.Equal(b.Channels[0], a.Channels[0]);
    }

    [Fact]
    public void The_last_block_that_the_data_cuts_short_decodes_as_far_as_it_goes()
    {
        byte[] data = [100, 0, 0, 0, 0x44, 0x8C, 0x17, 0xF0, 100, 0, 0, 0, 0x44, 0x8C, 0x17, 0xF0, 100, 0, 0, 0, 0x44, 0x8C, 0x17, 0xF0, 100, 0, 0, 0, 0x44, 0x8C];
        (_, CollectingSink sink) = Decode("cut.wav", Wav(0x11, 1, 8, 4, BitConverter.GetBytes((ushort)9), data));

        // Three whole blocks of 9 samples; the fourth holds its header and no whole group of codes, so it gives its first sample.
        Assert.Equal(28, sink.Channels[0].Count);
        Assert.Equal(100, sink.Channels[0][27]);
    }

    [Fact]
    public void IMA_ADPCM_of_QuickTime_takes_a_predictor_of_nine_bits_and_a_step_index()
    {
        ushort header = (ushort)((0x1234 & 0xFF80) | 5);
        var packet = new List<byte> { (byte)(header >> 8), (byte)header };
        packet.AddRange(Enumerable.Range(0, 32).Select(i => (byte)((i * 37) + 11)));
        (_, CollectingSink sink) = Decode("ima4.aifc", Aifc("ima4", 1, [.. packet]));

        List<int> samples = sink.Channels[0];
        Assert.Equal(64, samples.Count);
        Assert.Equal([4598, 4599, 4600, 4607, 4618, 4634, 4624, 4654], samples.Take(8));
        Assert.Equal([32767, 32767, 28672], samples.TakeLast(3));
    }

    [Fact]
    public void A_GSM_frame_of_zero_parameters_decodes_to_the_state_of_the_filters_and_has_the_low_three_bits_clear()
    {
        byte[] frame = [0xD0, .. new byte[32]];
        (_, CollectingSink sink) = Decode("gsm.aifc", Aifc("GSM ", 1, frame));

        List<int> samples = sink.Channels[0];
        Assert.Equal(160, samples.Count);
        Assert.Equal([-56, -56, -64, -120], samples.Take(4));
        Assert.Equal(207432, samples.Sum(Math.Abs));
        Assert.All(samples, s => Assert.Equal(0, s & 7));
    }

    [Fact]
    public void A_GSM_frame_with_parameters_reaches_the_saturation_of_the_filters()
    {
        byte[] frame = [0xD3, .. Enumerable.Range(0, 32).Select(i => (byte)((i * 53) + 7))];
        (_, CollectingSink sink) = Decode("gsm.aifc", Aifc("GSM ", 1, frame));

        List<int> samples = sink.Channels[0];
        Assert.Equal([576, 560, 672, -992, -1016, -1376], samples.Take(6));
        Assert.Equal([-32768, -32768, -32768], samples.Skip(100).Take(3));
        Assert.Equal([32760, 32760, 32760], samples.TakeLast(3));
    }

    [Fact]
    public void A_GSM_block_of_the_WAVE_format_holds_two_frames_of_260_bits()
    {
        (_, CollectingSink sink) = Decode("gsm.wav", Wav(0x31, 1, 65, 0, BitConverter.GetBytes((ushort)320), new byte[65]));

        Assert.Equal(320, sink.Channels[0].Count);
        Assert.Equal(613408, sink.Channels[0].Sum(Math.Abs));
    }

    // libgsm refuses a frame without the magic nibble. The frame's 160 samples are lost (no output, a jump), the filters' state goes with it (the decoder resets), and the five frames after it are
    // not written. Nothing after it is measured, so that audio decoded on a state that is not the encoder's is not measured.
    [Fact]
    public void A_GSM_frame_without_the_magic_nibble_is_lost_and_the_frames_after_it_are_withheld()
    {
        byte[] good = [0xD3, .. Enumerable.Range(0, 32).Select(i => (byte)((i * 53) + 7))];
        byte[] bad = [0x03, .. Enumerable.Range(0, 32).Select(i => (byte)((i * 53) + 7))];
        (Report report, CollectingSink sink) = Decode("bad.aifc", Aifc("GSM ", 1, [.. good, .. bad, .. good, .. good, .. good, .. good, .. good, .. good, .. good]), measures: true);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "decode.frame-invalid");
        Assert.Equal(1, finding.Count);
        // One frame before the lost one, five withheld after it, two written and left out of the measurements.
        Assert.Equal(480, sink.Channels[0].Count);
        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(1120, stream.Measurements!.WithheldSamples);
        Assert.Equal(1120, stream.Measurements.WithheldByReason.AfterGap);
        Assert.Equal(160, stream.Measurements.Samples);
    }

    [Theory]
    [InlineData(2, 1)] // Microsoft ADPCM of three channels
    [InlineData(0x31, 2)] // GSM 6.10 of two channels
    public void A_layout_the_decoders_do_not_take_starts_no_session_and_is_no_error(int tag, int variant)
    {
        byte[] data = new byte[200];
        byte[] file = (tag, variant) switch
        {
            (2, _) => Wav(2, 3, 100, 4, MsExtra(100), data),
            _ => Wav(0x31, 2, 65, 0, BitConverter.GetBytes((ushort)320), data),
        };
        (Report report, CollectingSink sink) = Decode("layout.wav", file);

        Assert.Empty(sink.Channels);
        Assert.DoesNotContain(report.Streams, s => s.Verification is { Decoding: DecodeStatus.Decoded });
    }

    // The extensible format tag and IMA ADPCM of 3 or 5 bits name a coding of the family that the decoders do not take: the session starts and the decoder refuses it, with the reason.
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    public void IMA_ADPCM_of_another_width_than_4_bits_is_refused_with_its_reason(int bits)
    {
        Report report = Analyze("wide.wav", Wav(0x11, 1, 8, (ushort)bits, BitConverter.GetBytes((ushort)9), new byte[64]));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "decode.not-possible");
        Assert.Contains($"IMA ADPCM of {bits} bits", finding.Message, StringComparison.Ordinal);
        Assert.Equal(DecodeStatus.NotPossible, Assert.Single(report.Streams).Verification!.Decoding);
    }

    [Fact]
    public void ADPCM_under_the_extensible_format_tag_is_refused_with_its_reason()
    {
        // wValidBitsPerSample, the channel mask and the sub-format GUID of format tag 0x0011 (IMA ADPCM) on Microsoft's base GUID.
        byte[] extra = [4, 0, 0, 0, 0, 0, 0x11, 0, 0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71];
        Report report = Analyze("extensible.wav", Wav(0xFFFE, 1, 8, 4, extra, new byte[64]));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "decode.not-possible");
        Assert.Contains("extensible format tag", finding.Message, StringComparison.Ordinal);
    }

    private static Report Analyze(string name, byte[] data)
    {
        var options = new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = 1 << 30, Output = _ => new CollectingSink() } };
        return Analyzer.CreateDefault().Analyze(name, new MemoryStream(data), options);
    }

    // The fact chunk's count is the trimmed stage: the sink gets every sample of the blocks (the padding of the last block included), and the measurements leave the positions from the count on out as
    // trimmed samples. A file without a fact chunk, and one whose count the blocks do not reach, trim nothing.
    [Theory]
    [InlineData("wav/external-adpcm-ms.wav", 11025, 11132)]
    [InlineData("wav/external-adpcm-ima.wav", 11025, 11187)]
    [InlineData("wav/external-gsm-ms.wav", 2000, 2240)]
    [InlineData("wav/built-ms-adpcm-fact-missing.wav", 0, 1000)]
    [InlineData("wav/built-ima-adpcm-fact-past-blocks.wav", 0, 1010)]
    [InlineData("wav/built-ms-adpcm-fact-zero.wav", 0, 1000)]
    [InlineData("aiff/built-aifc-ima4-count-zero.aifc", 0, 256)]
    public void The_fact_chunks_count_is_trimmed_from_the_measurements_and_not_from_the_output(string name, long trimmedTo, long decoded)
    {
        (Report report, CollectingSink sink) = Decode(name, File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name)), measures: true);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(decoded, sink.Channels[0].Count);
        Assert.Equal(trimmedTo == 0 ? 0 : decoded - trimmedTo, stream.Measurements!.TrimmedSamples);
        Assert.Equal(trimmedTo == 0 ? decoded : trimmedTo, stream.Measurements.Samples);
    }

    [Fact]
    public void Random_bytes_decode_without_an_error_in_every_coding()
    {
        var random = new Random(7);
        byte[] noise = new byte[4096];
        random.NextBytes(noise);
        byte[][] files =
        [
            Wav(2, 2, 512, 4, MsExtra(500), noise),
            Wav(0x11, 2, 512, 4, BitConverter.GetBytes((ushort)1017), noise),
            Wav(0x31, 1, 65, 0, BitConverter.GetBytes((ushort)320), noise),
            Aifc("ima4", 2, noise),
            Aifc("GSM ", 1, noise),
        ];
        foreach (byte[] file in files)
        {
            (Report report, CollectingSink sink) = Decode("noise.wav", file, allowInvalid: true);
            // Random bytes carry the magic nibble of a GSM frame in one frame of 16, so that file may write nothing.
            Assert.True(sink.Channels.Length > 0 || Array.IndexOf(files, file) == files.Length - 1, $"File {Array.IndexOf(files, file)} decoded nothing.");
            Assert.All(sink.Channels, c => Assert.All(c, s => Assert.InRange(s, short.MinValue, short.MaxValue)));
        }
    }

    // Data cut at every length around a header, a group, a packet, a frame and a block of each coding: a report with the samples that are whole, never an exception.
    [Fact]
    public void Data_cut_at_any_length_decodes_as_far_as_it_goes()
    {
        var random = new Random(11);
        byte[] noise = new byte[400];
        random.NextBytes(noise);
        for (int n = 0; n <= 140; n++)
        {
            byte[][] files =
            [
                Wav(2, 1, 256, 4, MsExtra(500), noise[..n]),
                Wav(2, 2, 256, 4, MsExtra(500), noise[..n]),
                Wav(0x11, 1, 256, 4, BitConverter.GetBytes((ushort)505), noise[..n]),
                Wav(0x11, 2, 256, 4, BitConverter.GetBytes((ushort)505), noise[..n]),
                Wav(0x31, 1, 65, 0, BitConverter.GetBytes((ushort)320), noise[..n]),
                Aifc("ima4", 1, noise[..n]),
                Aifc("ima4", 2, noise[..n]),
                Aifc("GSM ", 1, noise[..n]),
            ];
            foreach (byte[] file in files)
            {
                (_, CollectingSink sink) = Decode("cut.wav", file, allowInvalid: true);
                Assert.All(sink.Channels, c => Assert.All(c, s => Assert.InRange(s, short.MinValue, short.MaxValue)));
            }
        }
    }
}
