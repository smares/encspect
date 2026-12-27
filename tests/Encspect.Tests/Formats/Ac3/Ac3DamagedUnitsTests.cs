using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Ac3;

// Frames whose CRC fails (docs/design/damaged-units.md): AC-3's parser flags a syncframe whose CRC1 or CRC2 fails, E-AC-3's one whose CRC fails, and a program frame in which
// a dependent frame's fails; the decoders withhold the first block after it (256 samples), which depends on the overlap the failed frame left. The measurements leave all of it
// out as withheld samples ("checksum failed") while the verification and the findings stay as they are and the decoded PCM is the frame's as decoded, except for an E-AC-3 syncframe, whose blocks are written as silence.
public class Ac3DamagedUnitsTests
{
    // The failed frames (or program frames) and the samples withheld: each failed frame's own and the 256 after it, and for an E-AC-3 syncframe the 1,024 before it that its transient data could have rewritten.
    public static TheoryData<string, int, long> Names => new()
    {
        { "ac3/crc-damaged.ac3", 2, 2 * (1536 + 256) },
        { "ac3/substreams-dependent-crc.eac3", 1, 4092 },
        { "ac3/damaged-units/external-ffmpeg-stereo-192k-crc1-crc2-changed.ac3", 2, 2 * (1536 + 256) },
        { "ac3/damaged-units/external-ffmpeg-eac3-stereo-96k-crc-changed.eac3", 1, 1024 + 4092 },
    };

    private static (Report Report, string Pcm) Analyze(string name, bool measure = true)
    {
        using Stream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name));
        var sink = new PcmHashingSink();
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare, Measure = measure ? new MeasureOptions() : null } });
        return (report, sink.Hash());
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void AFailedFrameAndTheBlockAfterItAreWithheld(string name, int gaps, long withheld)
    {
        (Report report, _) = Analyze(name);
        StreamInfo stream = report.Streams[0];
        StreamMeasurements m = stream.Measurements!;

        Assert.Equal(withheld, m.WithheldSamples);
        Assert.Equal(withheld, m.WithheldByReason[WithholdReason.ChecksumFailed]);
        Assert.Equal(gaps, m.Gaps);
        Assert.Equal(0, m.LostSamples);
        Assert.Equal(stream.Verification!.DecodedSamples, m.Samples + m.WithheldSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed");
    }

    // The file is external-ffmpeg-stereo-192k.ac3 with the CRC1 of one syncframe and the CRC2 of another changed: the audio is intact, so the PCM is the undamaged file's.
    [Fact]
    public void ChangingTheCrcsChangesNeitherTheDecodedPcmNorTheSamplesDecoded()
    {
        (Report before, string beforePcm) = Analyze("ac3/external-ffmpeg-stereo-192k.ac3");
        (Report after, string afterPcm) = Analyze("ac3/damaged-units/external-ffmpeg-stereo-192k-crc1-crc2-changed.ac3");

        Assert.Equal(beforePcm, afterPcm);
        Assert.Equal(before.Streams[0].Verification!.DecodedSamples, after.Streams[0].Verification!.DecodedSamples);
        Assert.Equal(0, before.Streams[0].Measurements!.WithheldSamples);
        // CRC2 covers the whole frame, CRC1 included, so the frame with the changed CRC1 fails both.
        Assert.Equal(3, after.Streams[0].Verification!.Checksums.Sum(c => c.Failed));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void MeasuringTheMeasurementsAddsWhatTheMeasureGoldenHolds(string name, int gaps, long withheld)
    {
        Assert.True(gaps > 0 && withheld > 0);
        string actual = Encspect.Tests.Measurement.MeasurementFixtureTests.Golden(Analyze(name).Report, Path.GetFileNameWithoutExtension(name));
        string path = Fixtures.MpegCompanion(name, ".measure.json");
        if (Fixtures.UpdateGolden)
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing golden file {path}; run the tests with ENCSPECT_UPDATE_GOLDEN=1 to create it.");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    // external-ffmpeg-eac3-stereo-96k-crc-changed.eac3 is the encoder's file with the CRC of its seventh syncframe changed (ATSC A/52 Annex E 3.2): the decoder writes silence for
    // that syncframe's blocks, every channel, and decodes the rest as the undamaged file; an AC-3 syncframe whose CRC fails is written as decoded (the test above).
    [Fact]
    public void AnEac3SyncframeWhoseCrcFailsIsWrittenAsSilenceAndNothingElseChanges()
    {
        const int frame = 6;
        const int length = 1536;
        byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        (_, VorbisStreams.RecordingSink before) = VorbisStreams.Decode(Read("ac3/external-ffmpeg-eac3-stereo-96k.eac3"), "x.eac3");
        (Report report, VorbisStreams.RecordingSink after) = VorbisStreams.Decode(Read("ac3/damaged-units/external-ffmpeg-eac3-stereo-96k-crc-changed.eac3"), "x.eac3");

        Assert.Equal(1, report.Streams[0].Verification!.Checksums.Sum(c => c.Failed));
        for (int channel = 0; channel < 2; channel++)
        {
            Dictionary<long, float> original = VorbisStreams.ByPosition(before, channel);
            Dictionary<long, float> damaged = VorbisStreams.ByPosition(after, channel);
            Assert.Equal(original.Count, damaged.Count);
            bool isLoud = false;
            foreach ((long position, float value) in original)
            {
                if (position >= frame * length && position < (frame + 1) * length)
                {
                    Assert.Equal(0f, damaged[position]);
                    isLoud |= value != 0f;
                }
                else
                {
                    Assert.Equal(value, damaged[position]);
                }
            }

            Assert.True(isLoud, "the undamaged frame holds audio");
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void WithholdingChangesNeitherTheDecodedSamplesNorTheVerificationNorAFinding(string name, int gaps, long withheld)
    {
        Assert.True(gaps > 0 && withheld > 0);
        (Report plain, string plainPcm) = Analyze(name, measure: false);
        (Report measured, string measuredPcm) = Analyze(name);

        Assert.Equal(plainPcm, measuredPcm);
        Assert.Equal(plain.Streams[0].Verification!.DecodedSamples, measured.Streams[0].Verification!.DecodedSamples);
        Assert.True(plain.Streams[0].Verification!.Checksums.SequenceEqual(measured.Streams[0].Verification!.Checksums));
        Assert.Equal(plain.Findings.Select(f => f.Code).Order(), measured.Findings.Where(f => !f.Code.StartsWith("measure.", StringComparison.Ordinal)).Select(f => f.Code).Order());
    }

    [Fact]
    public void FramesWithoutAFailedCheckWithholdNothing()
    {
        (Report report, _) = Analyze("ac3/external-ffmpeg-stereo-192k.ac3");

        Assert.Equal(0, report.Streams[0].Measurements!.WithheldSamples);
        Assert.Equal(0, report.Streams[0].Measurements!.Gaps);
    }

    // eac3-signal-transient.eac3 has transient pre-noise processing data in every frame, some for a transient in the next frame. With the CRC of one frame changed in memory (the
    // frame's blocks are written as silence, Annex E 3.2): the frame's samples are exactly zero in both channels, also where a correction of the frame before, with data that is intact,
    // reaches into it (frame 4's left transient lies 1,616 samples in, inside frame 5, and its correction would write 7,078 to 7,760); the frame's own transient data is not used, and
    // the 1,024 samples before the frame, which it could have rewritten, are withheld whatever its damaged fields state; the corrections that copy from the frame are withheld too. The
    // same file without the data (eac3-signal-transient-off) withholds exactly the reach before the frame and the reach a frame can state ahead (4,092 samples, past the frame and the block after it). The counts are pins; their floor is derived from the layout (the reach before
    // the frame, the frame, the block after it).
    [Theory]
    [InlineData(5, 5116)]
    [InlineData(8, 6099)]
    public void CorrectionsThatCopyFromAFailedFrameAreWithheldBeyondItsBlock(int frame, long expected)
    {
        byte[] Change(string name)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
            data[((frame + 1) * 4096) - 1] ^= 0x55;
            return data;
        }

        (Report Report, string Pcm) Run(byte[] data, bool measure)
        {
            using var stream = new MemoryStream(data);
            var sink = new PcmHashingSink();
            Report report = Analyzer.CreateDefault().Analyze("x.eac3", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare, Measure = measure ? new MeasureOptions() : null } });
            return (report, sink.Hash());
        }

        (Report plain, string plainPcm) = Run(Change("ac3/eac3-signal-transient.eac3"), measure: false);
        (Report measured, string pcm) = Run(Change("ac3/eac3-signal-transient.eac3"), measure: true);
        (Report off, _) = Run(Change("ac3/eac3-signal-transient-off.eac3"), measure: true);
        (_, string undamagedPcm) = Run(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ac3/eac3-signal-transient.eac3")), measure: false);

        Assert.Equal(1, measured.Streams[0].Verification!.Checksums.Single().Failed);
        Assert.Equal(1024 + 4092, off.Streams[0].Measurements!.WithheldSamples);
        long withheld = measured.Streams[0].Measurements!.WithheldSamples;
        Assert.True(withheld > 1536 + 256, $"{withheld} samples withheld");
        Assert.True(withheld >= 1024 + 1536 + 256, $"{withheld} samples withheld");
        Assert.Equal(expected, withheld);
        Assert.Equal(withheld, measured.Streams[0].Measurements!.WithheldByReason[WithholdReason.ChecksumFailed]);
        Assert.NotEqual(undamagedPcm, pcm);
        (_, VorbisStreams.RecordingSink sink) = VorbisStreams.Decode(Change("ac3/eac3-signal-transient.eac3"), "x.eac3");
        for (int channel = 0; channel < 2; channel++)
        {
            Dictionary<long, float> samples = VorbisStreams.ByPosition(sink, channel);
            for (long position = frame * 1536L; position < (frame + 1) * 1536L; position++)
            {
                Assert.Equal(0f, samples[position]);
            }
        }

        Assert.Equal(plainPcm, pcm);
        Assert.DoesNotContain(measured.Findings, f => f.Code is "decode.failed" or "measure.failed");
    }

    // substreams-dependent-crc.eac3 is substreams.eac3 with a byte of the first dependent frame changed: the dependent frame's channels are written as silence over its program frame
    // (the first 1,536 samples) and nothing else changes in the output but the 256 samples after it that the failed frame's state reaches in those channels; the channels it does not
    // carry are those of the undamaged decode everywhere.
    [Fact]
    public void ADependentFrameWhoseCrcFailsSilencesOnlyItsOwnChannels()
    {
        byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        // The file holds two programs; the first has the dependent frame.
        (Report Report, VorbisStreams.RecordingSink First) DecodeFirstProgram(byte[] file)
        {
            var sinks = new List<VorbisStreams.RecordingSink>();
            using var stream = new MemoryStream(file);
            Report report = Analyzer.CreateDefault().Analyze("x.eac3", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => { sinks.Add(new VorbisStreams.RecordingSink()); return sinks[^1]; } } });
            return (report, sinks[0]);
        }

        (_, VorbisStreams.RecordingSink before) = DecodeFirstProgram(Read("ac3/substreams.eac3"));
        (Report report, VorbisStreams.RecordingSink after) = DecodeFirstProgram(Read("ac3/substreams-dependent-crc.eac3"));

        Assert.Equal(1, report.Streams[0].Verification!.Checksums.Sum(c => c.Failed));
        int channels = before.Blocks[0].Channels.Length;
        var silenced = new List<int>();
        for (int channel = 0; channel < channels; channel++)
        {
            Dictionary<long, float> original = VorbisStreams.ByPosition(before, channel);
            Dictionary<long, float> damaged = VorbisStreams.ByPosition(after, channel);
            Assert.Equal(original.Count, damaged.Count);
            bool isSilenced = Enumerable.Range(0, 1536).All(n => damaged[n] == 0f) && Enumerable.Range(0, 1536).Any(n => original[n] != 0f);
            if (isSilenced)
            {
                silenced.Add(channel);
            }
            else
            {
                Assert.All(original, p => Assert.Equal(p.Value, damaged[p.Key]));
            }

            foreach ((long position, float value) in original)
            {
                if (position >= 1536 + 256)
                {
                    Assert.Equal(value, damaged[position]);
                }
            }
        }

        // The program's channels are front left, front right, front center, low-frequency effects, side left, side right, back left, back right: the dependent frame carries the back pair.
        Assert.Equal([6, 7], silenced);
    }

    // A second program that starts in the middle of an undamaged stream is no sign of damage: the first one keeps every sample and every measurement. The frames of the second are
    // those of the first from the ninth on, as independent substream 1, with their CRC recomputed.
    [Fact]
    public void ASecondProgramThatStartsLaterLeavesTheFirstOneWhole()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ac3/external-ffmpeg-eac3-stereo-96k.eac3"));
        var both = new List<byte>();
        int index = 0;
        for (int at = 0; at < source.Length; index++)
        {
            int length = Encspect.Formats.Ac3.SyncFrame.Read(source.AsSpan(at)).FrameLength;
            byte[] frame = source[at..(at + length)];
            both.AddRange(frame);
            if (index >= 8)
            {
                frame[2] = (byte)((frame[2] & 0xC7) | (1 << 3));
                BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(length - 2), FlacBuilder.Crc16(frame.AsSpan(2, length - 4)));
                both.AddRange(frame);
            }

            at += length;
        }

        StreamInfo alone = Measured(source);
        Report report = Analyzer.CreateDefault().Analyze("x.eac3", new MemoryStream([.. both]), new AnalysisOptions { Decoding = new DecodeOptions { Output = new PcmHashingSink().Declare, Measure = new MeasureOptions() } });

        Assert.Equal(2, report.Streams.Count);
        Assert.Equal(alone.Measurements!.Samples, report.Streams[0].Measurements!.Samples);
        Assert.Equal(alone.Measurements.WithheldSamples, report.Streams[0].Measurements!.WithheldSamples);

        static StreamInfo Measured(byte[] file) =>
            Assert.Single(Analyzer.CreateDefault().Analyze("x.eac3", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = new PcmHashingSink().Declare, Measure = new MeasureOptions() } }).Streams);
    }

    // The E-AC-3 frames of eac3-signal-transient.eac3 in a Matroska file, one frame to a Cluster, the Cluster of the last frame (11, from sample 16896) with a CRC-32 that fails; the frames'
    // own CRCs hold, so nothing is silenced and the transient data is used. Frame 11's right channel states a transient 692 samples into the frame with length 71: its block starts at
    // 17152, so the pre-noise is 436, the correction covers 436 + 71 + 256 = 763 samples before 17588 and starts at 16825, 71 samples before the frame. The failed packet's data may be
    // damaged, so the whole reach of a correction before the frame, 1,024 samples, is left out: [15872, 18432), with no frame after it.
    [Fact]
    public void AFrameThatFailsOnlyItsContainersCheckWithholdsTheWholeReachBeforeIt()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ac3/eac3-signal-transient.eac3"));
        const int failing = 11;
        byte[] audio = MatroskaBuilder.Element(0xE1, MatroskaBuilder.Element(0xB5, [0x40, 0xE7, 0x70, 0, 0, 0, 0, 0]), MatroskaBuilder.Unsigned(0x9F, 2));
        byte[] entry = MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_EAC3"), audio);
        var parts = new List<byte[]> { MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, entry) };
        for (int f = 0; f < source.Length / 4096; f++)
        {
            byte[] body = MatroskaBuilder.Concat(MatroskaBuilder.Unsigned(0xE7, (ulong)f * 32), MatroskaBuilder.SimpleBlock(1, 0, source[(f * 4096)..((f + 1) * 4096)]));
            uint crc = Crc32(body) ^ (f == failing ? 0x55u : 0u);
            byte[] element = [0xBF, 0x84, (byte)crc, (byte)(crc >> 8), (byte)(crc >> 16), (byte)(crc >> 24)];
            parts.Add(MatroskaBuilder.Element(0x1F43B675, MatroskaBuilder.Concat(element, body)));
        }

        using var stream = new MemoryStream(MatroskaBuilder.File([.. parts]));
        Report report = Analyzer.CreateDefault().Analyze("x.mka", stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = new PcmHashingSink().Declare, Measure = new MeasureOptions() } });

        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(0, report.Streams[0].Verification!.Checksums.Sum(c => c.Failed));
        Assert.Equal(18432 - (16896 - 1024), report.Streams[0].Measurements!.WithheldSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed");
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }
}
