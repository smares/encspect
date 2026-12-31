using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Formats.Musepack;

// Damage in the coded data of a Musepack stream: a frame the walk cannot read is lost (libmpcdec stops decoding at it), the decoder starts again at the next frame it is
// handed and withholds the output that depends on what it lost (docs/design/lossy-decoders.md, decisions 4 and 15): 32 frames in SV4 to SV7, 480 samples in SV8.
public class MusepackGapTests
{
    private static StreamInfo Measure(byte[] file, out IReadOnlyList<Finding> findings)
    {
        using var stream = new MemoryStream(file);
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        Report report = Analyzer.CreateDefault().Analyze("damaged.mpc", stream, options);
        findings = report.Findings;
        return report.Streams.Single(s => s.Codec.StartsWith("Musepack", StringComparison.Ordinal));
    }

    // The first change of one byte at a multiple of 509 from the quarter of the file that loses samples without losing the whole stream.
    private static byte[] Damaged(string name, string finding) => Damaged(name, finding, null);

    // With firstFrameAt, the change is tried at each byte from that offset on instead, so that the first frame is the one that is lost.
    private static byte[] Damaged(string name, string finding, int? firstFrameAt)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "musepack", name));
        int from = firstFrameAt ?? original.Length / 4;
        int to = firstFrameAt + 64 ?? original.Length / 2;
        int step = firstFrameAt is null ? 509 : 1;
        for (int at = from; at < to; at += step)
        {
            byte[] variant = [.. original];
            variant[at] ^= 0xA5;
            StreamInfo info = Measure(variant, out IReadOnlyList<Finding> findings);
            if (findings.Any(f => f.Code == finding) && info.LostSamples > 0 && info.LostSamples < info.Samples)
            {
                return variant;
            }
        }

        throw new InvalidOperationException($"No change of one byte of {name} gives {finding}.");
    }

    [Fact]
    public void An_SV7_frame_that_takes_other_bits_than_its_length_is_lost_and_the_32_frames_after_it_are_withheld()
    {
        StreamInfo info = Measure(Damaged("external-mppenc-standard.mpc", "musepack.frame-length-mismatch"), out IReadOnlyList<Finding> findings);

        StreamMeasurements m = info.Measurements!;
        Assert.DoesNotContain(findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal(info.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
        Assert.True(m.WithheldSamples > 0);
        Assert.Equal(m.WithheldSamples, m.WithheldByReason.AfterGap);
        Assert.True(m.WithheldSamples <= 32 * 1152);
    }

    [Fact]
    public void An_SV8_packet_with_a_damaged_frame_loses_the_frames_after_it_and_the_next_packet_withholds_the_filters_history()
    {
        StreamInfo info = Measure(Damaged("external-mpcenc-packets.mpc", "musepack.packet-length-mismatch"), out IReadOnlyList<Finding> findings);

        StreamMeasurements m = info.Measurements!;
        Assert.DoesNotContain(findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal(info.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
        // The frames of the packet before the one that fails, and the filters' history after the gap.
        Assert.Equal(3 * 1152, m.WithheldByReason[WithholdReason.DamagedData]);
        Assert.Equal(480, m.WithheldByReason.AfterGap);
    }

    [Fact]
    public void An_SV7_stream_whose_first_frame_is_lost_withholds_the_frames_after_it()
    {
        StreamInfo info = Measure(Damaged("external-mppenc-standard.mpc", "musepack.frame-length-mismatch", 0x18), out IReadOnlyList<Finding> findings);

        StreamMeasurements m = info.Measurements!;
        Assert.DoesNotContain(findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal(info.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
        Assert.Equal(32 * 1152, m.WithheldSamples);
        Assert.Equal(m.WithheldSamples, m.WithheldByReason.AfterGap);
    }

    // Frame 0 of an SV8 packet has no length of its own, so no change of one byte loses it: a packet of 2 bytes of payload put before the first audio packet (at 0x2D) does, since its
    // first frame cannot be read from them.
    [Fact]
    public void An_SV8_stream_whose_first_frame_is_lost_withholds_the_filters_history_of_the_next_packet()
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "musepack", "external-mpcenc-packets.mpc"));
        Assert.Equal((byte)'A', original[0x2D]);
        Assert.Equal((byte)'P', original[0x2E]);
        byte[] file = [.. original[..0x2D], (byte)'A', (byte)'P', 5, 0xFF, 0xFF, .. original[0x2D..]];

        StreamInfo info = Measure(file, out IReadOnlyList<Finding> findings);

        StreamMeasurements m = info.Measurements!;
        Assert.DoesNotContain(findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Contains(findings, f => f.Code == "musepack.packet-length-mismatch" && f.Message.Contains("first at frame 0 of the packet at 0x2D", StringComparison.Ordinal));
        Assert.Equal(info.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
        Assert.True(m.LostSamples > 0);
        Assert.Equal(480, m.WithheldSamples);
        Assert.Equal(m.WithheldSamples, m.WithheldByReason.AfterGap);
    }

    // The frames of an SV8 packet have no lengths of their own: 16 bytes overwritten inside a packet decode to garbage in the frames before the one where the walk fails.
    [Fact]
    public void TheFramesBeforeTheOneThatFailsInAnSv8PacketAreNotMeasured()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "musepack", "external-mpcenc-packets.mpc"));
        StreamInfo undamaged = Measure(file, out _);
        ReadOnlySpan<byte> noise = [0xB8, 0x59, 0x1C, 0xE7, 0x52, 0x4A, 0xB7, 0x06, 0x2D, 0x98, 0xE0, 0x42, 0x25, 0x2A, 0xAE, 0x30];
        noise.CopyTo(file.AsSpan(4992));
        StreamInfo stream = Measure(file, out IReadOnlyList<Finding> findings);

        Assert.Single(findings, f => f.Code == "musepack.packet-length-mismatch");
        Assert.True(stream.Measurements!.WithheldByReason[WithholdReason.DamagedData] > 0);
        Assert.True(stream.Measurements.Levels!.Stream.SamplePeakTenths <= undamaged.Measurements!.Levels!.Stream.SamplePeakTenths);
    }

    // mpccut copies the last packet whole, so it holds frames past those the new header counts (here 58 coded, 18 counted).
    [Fact]
    public void AnSv8LastPacketThatHoldsMoreFramesThanTheHeaderCountsIsIntact()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "musepack", "external-mpcenc-standard.mpc"));
        int header = file.AsSpan().IndexOf("SH"u8);
        Span<byte> body = file.AsSpan(header + 3, file[header + 2] - 3);
        new byte[] { 0x81, 0x9C, 0x20 }.CopyTo(body[5..]); // 20,000 samples in place of 66,150.
        BinaryPrimitives.WriteUInt32BigEndian(body, Crc32.Of(body[4..]));

        StreamInfo info = Measure(file, out IReadOnlyList<Finding> findings);

        Assert.DoesNotContain(findings, f => f.Code.StartsWith("musepack.", StringComparison.Ordinal) && f.Severity != Severity.Info);
        Assert.Equal(20000, info.Samples);
        Assert.Equal((20000L, 0L, 0L), (info.Measurements!.Samples, info.Measurements.LostSamples, info.Measurements.WithheldSamples));
    }

    // One bit in the only, partly filled packet: every counted frame still walks, but no frame ends where the packet does.
    [Fact]
    public void DamageInAPartlyFilledSv8LastPacketIsNotMeasured()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "musepack", "external-mpcenc131-standard.mpc"));
        file[6955] ^= 16;
        StreamInfo info = Measure(file, out IReadOnlyList<Finding> findings);

        Assert.Single(findings, f => f.Code == "musepack.packet-length-mismatch");
        Assert.True(info.Measurements!.WithheldByReason[WithholdReason.DamagedData] > 0);
    }
}
