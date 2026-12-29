using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Matroska;

// Blocks inside a Matroska element whose CRC-32 fails (docs/design/damaged-units.md, decision 2): a Cluster's CRC-32 covers the Cluster's blocks and the Segment's every block, the
// container marks the frames of each (MappedBytes.FailsChecksum), the codec parsers of packets hand them on as CodedFrame.FailsChecksum, and the measurements leave their positions out
// as withheld samples ("checksum failed"), with the span after them that the decoder's state carries (Opus: 3,840 samples). The decoded PCM, the codec's verification and the findings
// stay as they are.
public class MatroskaDamagedUnitsTests
{
    // The files and the samples withheld: the hand-made file with a Cluster whose data was edited after its CRC-32 was computed (three blocks of 960 samples, and nothing after them),
    // and an encoder-written file with the stored CRC-32 of its eighth Cluster changed (five blocks of 960 samples, then 3,840; make_ogg_matroska_damaged_units_fixtures.py).
    public static TheoryData<string, long> Names => new()
    {
        { "matroska/crc-damaged.mka", 3 * 960 },
        // Everything from the failed Cluster on: the trial decodes of this Opus stream do not agree for long enough before it ends (measured-bound.md).
        { "matroska/damaged-units/external-ffmpeg-small-clusters-cluster-crc-changed.mka", 30720 },
    };

    private static (Report Report, string Pcm) Analyze(string name, byte[]? data = null, bool measure = true)
    {
        using Stream stream = data is null ? File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, name)) : new MemoryStream(data);
        var sink = new PcmHashingSink();
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare, Measure = measure ? new MeasureOptions() : null } });
        return (report, sink.Hash());
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));

    // The offsets of the Clusters' CRC-32 element data.
    private static List<int> ClusterCrcs(byte[] data)
    {
        var offsets = new List<int>();
        for (int at = 0; at + 8 < data.Length; at++)
        {
            if (data[at] == 0x1F && data[at + 1] == 0x43 && data[at + 2] == 0xB6 && data[at + 3] == 0x75)
            {
                int size = Ebml(data, at + 4, out int length);
                int body = at + 4 + length;
                if (size >= 6 && data[body] == 0xBF && data[body + 1] == 0x84)
                {
                    offsets.Add(body + 2);
                }
            }
        }

        return offsets;
    }

    private static byte[] ToBigEndianDouble(double value)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        Array.Reverse(bytes);
        return bytes;
    }

    private static int Ebml(byte[] data, int at, out int length)
    {
        length = 1;
        while ((data[at] & (0x80 >> (length - 1))) == 0)
        {
            length++;
        }

        long value = data[at] & ((0x80 >> (length - 1)) - 1);
        for (int i = 1; i < length; i++)
        {
            value = (value << 8) | data[at + i];
        }

        return (int)Math.Min(value, int.MaxValue);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheWithheldPositionsAreThoseOfTheBlocksInTheFailedClusterAndTheSpanAfterThem(string name, long withheld)
    {
        (Report report, _) = Analyze(name);
        StreamMeasurements m = report.Streams[0].Measurements!;

        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(withheld, m.WithheldSamples);
        Assert.Equal(withheld, m.WithheldByReason[WithholdReason.ChecksumFailed]);
        Assert.Equal(1, m.Gaps);
        Assert.Equal(0, m.LostSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed");
    }

    [Fact]
    public void ChangingAClusterCrcChangesNeitherTheDecodedPcmNorTheSamplesDecodedNorTheVerification()
    {
        (Report before, string beforePcm) = Analyze("matroska/external-ffmpeg-small-clusters.mka");
        (Report after, string afterPcm) = Analyze("matroska/damaged-units/external-ffmpeg-small-clusters-cluster-crc-changed.mka");

        Assert.Equal(beforePcm, afterPcm);
        Assert.Equal(before.Streams[0].Verification!.DecodedSamples, after.Streams[0].Verification!.DecodedSamples);
        Assert.True(before.Streams[0].Verification!.Checksums.SequenceEqual(after.Streams[0].Verification!.Checksums));
        Assert.Equal(0, before.Streams[0].Measurements!.WithheldSamples);
        Assert.Equal(before.Streams[0].Samples, after.Streams[0].Samples);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void MeasuringTheMeasurementsAddsWhatTheMeasureGoldenHolds(string name, long withheld)
    {
        Assert.True(withheld > 0);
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

    [Theory]
    [MemberData(nameof(Names))]
    public void WithholdingChangesNeitherTheDecodedSamplesNorTheVerificationNorAFinding(string name, long withheld)
    {
        Assert.True(withheld > 0);
        (Report plain, string plainPcm) = Analyze(name, measure: false);
        (Report measured, string measuredPcm) = Analyze(name);

        Assert.Equal(plainPcm, measuredPcm);
        Assert.Equal(plain.Streams[0].Verification!.DecodedSamples, measured.Streams[0].Verification!.DecodedSamples);
        Assert.True(plain.Streams[0].Verification!.Checksums.SequenceEqual(measured.Streams[0].Verification!.Checksums));
        Assert.Equal(plain.Findings.Select(f => f.Code).Order(), measured.Findings.Where(f => !f.Code.StartsWith("measure.", StringComparison.Ordinal)).Select(f => f.Code).Order());
    }

    // Clusters that hold their CRC-32, ones without it and ones whose CRC-32 element is not compared (misplaced, the wrong size) withhold nothing.
    [Theory]
    [InlineData("matroska/crc-valid.mka")]
    [InlineData("matroska/crc-misplaced.mka")]
    [InlineData("matroska/external-ffmpeg-small-clusters.mka")]
    [InlineData("matroska/opus-stereo-clusters.mka")]
    public void ClustersWithoutAFailedCrcWithholdNothing(string name)
    {
        (Report report, _) = Analyze(name);
        StreamMeasurements m = report.Streams[0].Measurements!;

        Assert.DoesNotContain(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(0, m.WithheldSamples);
        Assert.Equal(0, m.Gaps);
    }

    // One Cluster, so every block of the track fails: nothing is measured, with no error (decision 7 of the design), and each codec parser of packets hands the flag on: FLAC, Vorbis, ALAC,
    // TTA and WavPack, whose frames or packets are the blocks' frames, Opus, and Windows Media Audio versions 1 and 2 (A_MS/ACM, whose frames the packets carry).
    [Theory]
    [InlineData("matroska/external-ffmpeg-flac.mka")]
    [InlineData("matroska/external-ffmpeg-vorbis.mka")]
    [InlineData("matroska/external-ffmpeg-opus.mka")]
    [InlineData("matroska/external-ffmpeg-alac.mka")]
    [InlineData("matroska/external-ffmpeg-tta.mka")]
    [InlineData("matroska/external-ffmpeg-wavpack.mka")]
    [InlineData("matroska/external-ffmpeg-pcm.mka")]
    [InlineData("matroska/external-ffmpeg-acm-wma1.mka")]
    [InlineData("matroska/external-ffmpeg-acm-wma2.mka")]
    public void ACodecParserOfPacketsPassesTheContainersFailureOn(string name)
    {
        byte[] data = Read(name);
        int crc = Assert.Single(ClusterCrcs(data));
        data[crc] ^= 0x55;
        (Report intact, string intactPcm) = Analyze(name);
        (Report report, string pcm) = Analyze(Path.GetFileName(name), data);
        StreamMeasurements m = report.Streams[0].Measurements!;

        Assert.Equal(intactPcm, pcm);
        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(0, m.Samples);
        Assert.True(m.WithheldSamples > 0);
        Assert.Equal(intact.Streams[0].Measurements!.Samples, m.WithheldSamples);
        Assert.Equal(intact.Streams[0].Verification!.DecodedSamples, report.Streams[0].Verification!.DecodedSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed");
    }

    // Overwritten bytes make a frame invalid, which is a gap, and the Cluster's CRC-32 fails: the tail of the last frame before the gap, which Microsoft's decoder writes where
    // the frame is good, is the end of a frame of a failed unit, so it is left out of the measurements with the rest of the Cluster ("checksum failed"), as at the end of a stream.
    // The superframes are those of a Windows file (variable block lengths, so the tail is not empty), in one Matroska Cluster as A_MS/ACM; without damage the tail is the end of the stream's.
    [Theory]
    [InlineData("asf/external-windows-wma92-cbr-stereo-44k-128.wma", 0x0161, 3, 44100)]
    [InlineData("asf/external-windows-wma92-cbr-stereo-44k-128.wma", 0x0161, -1, 44100)]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-44k-128.wma", 0x0162, 3, 44100)]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-44k-128.wma", 0x0162, -1, 44100)]
    public void TheTailBeforeAGapOfAFailedUnitIsWithheld(string fixture, int tag, int damaged, int rate)
    {
        byte[] properties = AsfBuilder.Take(fixture, tag).StreamProperties;
        byte[] format = properties[78..(78 + System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(properties.AsSpan(64)))];
        List<byte[]> objects = AsfBuilder.Objects(fixture, tag);
        if (damaged >= 0)
        {
            Array.Fill(objects[damaged], (byte)0xFF, 20, 4);
        }

        byte[] audio = MatroskaBuilder.Element(0xE1, MatroskaBuilder.Element(0xB5, ToBigEndianDouble(rate)),
            MatroskaBuilder.Unsigned(0x9F, 2));
        byte[] entry = MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_MS/ACM"),
            MatroskaBuilder.Element(0x63A2, format), audio);
        var blocks = new List<byte[]> { MatroskaBuilder.Unsigned(0xE7, 0) };
        for (int i = 0; i < objects.Count; i++)
        {
            blocks.Add(MatroskaBuilder.SimpleBlock(1, i * 20, objects[i]));
        }

        byte[] body = MatroskaBuilder.Concat([.. blocks]);
        uint crc = Crc32(body) ^ 0x55u;
        byte[] element = [0xBF, 0x84, (byte)crc, (byte)(crc >> 8), (byte)(crc >> 16), (byte)(crc >> 24)];
        byte[] file = MatroskaBuilder.File(MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, entry), MatroskaBuilder.Element(0x1F43B675, MatroskaBuilder.Concat(element, body)));
        (Report report, _) = Analyze("wma-cluster.mka", file);
        StreamMeasurements m = report.Streams[0].Measurements!;

        Assert.Equal(damaged >= 0, report.Findings.Any(f => f.Code == "wma.frame-invalid"));
        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.Equal(0, m.Samples);
        Assert.True(m.WithheldSamples > 0);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed");
    }

    // A wrong CRC-32 alone, the bytes being sound: every packet is decoded as without it, also where it lies wholly inside a frame longer than a packet and so starts
    // and ends none (WMA Professional's long frames, WMA Lossless). One Cluster per packet, each in turn with a wrong CRC-32.
    [Theory]
    [InlineData("asf/external-windows-wma10pro-cbr-stereo-44k-48-av-long-frames.wma", 0x0162)]
    [InlineData("asf/external-windows-wma92lossless-5.1-48k-24.wma", 0x0163)]
    [InlineData("asf/external-windows-wma92lossless-stereo-44k-24.wma", 0x0163)]
    public void AWrongCrcOverSoundWindowsMediaPacketsChangesNoSample(string fixture, int tag)
    {
        byte[] properties = AsfBuilder.Take(fixture, tag).StreamProperties;
        byte[] format = properties[78..(78 + System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(properties.AsSpan(64)))];
        List<byte[]> objects = AsfBuilder.Objects(fixture, tag);
        byte[] audio = MatroskaBuilder.Element(0xE1, MatroskaBuilder.Element(0xB5, ToBigEndianDouble(44100)), MatroskaBuilder.Unsigned(0x9F, 2));
        byte[] entry = MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_MS/ACM"),
            MatroskaBuilder.Element(0x63A2, format), audio);

        string Pcm(int failing)
        {
            var parts = new List<byte[]> { MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, entry) };
            for (int i = 0; i < objects.Count; i++)
            {
                byte[] body = MatroskaBuilder.Concat(MatroskaBuilder.Unsigned(0xE7, (ulong)i * 20), MatroskaBuilder.SimpleBlock(1, 0, objects[i]));
                uint crc = Crc32(body) ^ (i == failing ? 0x55u : 0u);
                byte[] element = [0xBF, 0x84, (byte)crc, (byte)(crc >> 8), (byte)(crc >> 16), (byte)(crc >> 24)];
                parts.Add(MatroskaBuilder.Element(0x1F43B675, MatroskaBuilder.Concat(element, body)));
            }

            (Report report, string pcm) = Analyze("wma-clusters.mka", MatroskaBuilder.File([.. parts]), measure: false);
            Assert.Equal(failing >= 0, report.Findings.Any(f => f.Code == "matroska.crc-mismatch"));
            return pcm;
        }

        string intact = Pcm(-1);

        Assert.Equal([], Enumerable.Range(0, objects.Count).Where(i => Pcm(i) != intact));
    }

    // PCM keeps no state, so a Cluster whose CRC-32 fails withholds exactly its own sample frames, not the 64 KiB slices the packets are handed on in: the Clusters before and
    // after it, whose CRC-32 holds, are measured whole, also where a sample frame spans the packets of two Clusters.
    [Theory]
    [InlineData(16, 2, 8192)]
    [InlineData(24, 1, 8190)]
    [InlineData(24, 1, 8191)]
    public void APcmClusterThatFailsItsCrcWithholdsOnlyItsOwnSampleFrames(int bits, int channels, int blockBytes)
    {
        int frameBytes = bits / 8 * channels;
        const int clusters = 5;
        const int blocksPerCluster = 5;
        const int failing = 2;
        byte[] audio = MatroskaBuilder.Element(0xE1, MatroskaBuilder.Element(0xB5, [0x40, 0xE7, 0x70, 0, 0, 0, 0, 0]),
            MatroskaBuilder.Unsigned(0x9F, (ulong)channels), MatroskaBuilder.Unsigned(0x6264, (ulong)bits));
        byte[] entry = MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_PCM/INT/LIT"), audio);
        var parts = new List<byte[]> { MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, entry) };
        for (int c = 0; c < clusters; c++)
        {
            var blocks = new List<byte[]> { MatroskaBuilder.Unsigned(0xE7, (ulong)c * 100) };
            for (int b = 0; b < blocksPerCluster; b++)
            {
                byte[] media = new byte[blockBytes];
                for (int i = 0; i < media.Length; i++)
                {
                    media[i] = (byte)((i * 31 >> 3) + c);
                }

                blocks.Add(MatroskaBuilder.SimpleBlock(1, b, media));
            }

            byte[] body = MatroskaBuilder.Concat([.. blocks]);
            uint crc = Crc32(body) ^ (c == failing ? 0x55u : 0u);
            byte[] element = [0xBF, 0x84, (byte)crc, (byte)(crc >> 8), (byte)(crc >> 16), (byte)(crc >> 24)];
            parts.Add(MatroskaBuilder.Element(0x1F43B675, MatroskaBuilder.Concat(element, body)));
        }

        (Report report, _) = Analyze("pcm-clusters.mka", MatroskaBuilder.File([.. parts]));
        StreamMeasurements m = report.Streams[0].Measurements!;

        long total = (long)clusters * blocksPerCluster * blockBytes / frameBytes;
        long ownFrames = (long)blocksPerCluster * blockBytes / frameBytes;
        Assert.Equal(total, report.Streams[0].Samples);
        Assert.Contains(report.Findings, f => f.Code == "matroska.crc-mismatch");
        Assert.InRange(m.WithheldSamples, ownFrames, ownFrames + 1);
        Assert.Equal(total, m.Samples + m.WithheldSamples);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed");
    }

    // The Segment's CRC-32 covers every Cluster: the same file with a CRC-32 that holds withholds nothing, and one that does not withholds every block.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 72000)]
    public void ASegmentCrcThatFailsMarksEveryBlock(bool isChanged, long withheld)
    {
        byte[] source = Read("matroska/external-ffmpeg-small-clusters.mka");
        byte[] data = WithSegmentCrc(source, isChanged);
        (Report report, string pcm) = Analyze("segment-crc.mka", data);
        (_, string intactPcm) = Analyze("matroska/external-ffmpeg-small-clusters.mka");
        StreamMeasurements m = report.Streams[0].Measurements!;

        Assert.Equal(intactPcm, pcm);
        Assert.Equal(isChanged, report.Findings.Any(f => f.Code == "matroska.crc-mismatch"));
        Assert.Equal(withheld, m.WithheldSamples);
        Assert.Equal(withheld == 0 ? 72000 : 0, m.Samples);
    }

    // The file with a CRC-32 element as the first child of its Segment, which covers the rest of the Segment: the Segment is rewritten with an eight-octet size.
    private static byte[] WithSegmentCrc(byte[] data, bool isChanged)
    {
        int segment = data.AsSpan().IndexOf<byte>([0x18, 0x53, 0x80, 0x67]);
        Assert.True(segment > 0);
        int size = Ebml(data, segment + 4, out int length);
        int start = segment + 4 + length;
        byte[] rest = data[start..(start + size)];
        uint crc = Crc32(rest) ^ (isChanged ? 0x55u : 0u);
        byte[] element = [0xBF, 0x84, (byte)crc, (byte)(crc >> 8), (byte)(crc >> 16), (byte)(crc >> 24)];
        long total = element.Length + rest.Length;
        byte[] header = [0x18, 0x53, 0x80, 0x67, 0x01, .. Enumerable.Range(0, 7).Select(i => (byte)(total >> (8 * (6 - i))))];
        return [.. data[..segment], .. header, .. element, .. rest, .. data[(start + size)..]];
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
