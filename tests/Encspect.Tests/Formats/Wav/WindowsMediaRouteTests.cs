using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;
using Encspect.Tests.Formats.Asf;

namespace Encspect.Tests.Formats.Wav;

// The Windows Media Audio tags in a WAVE file: the data chunk is cut into blocks of the block alignment and read by the parsers ASF and Matroska's A_MS/ACM route to.
public class WindowsMediaRouteTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "wav", name));

    private static Report Analyze(byte[] data) => Analyzer.CreateDefault().Analyze("wma.wav", new MemoryStream(data));

    [Theory]
    [InlineData("external-wmav1-in-wav.wav", "Windows Media Audio 1")]
    [InlineData("external-wmav2-in-wav.wav", "Windows Media Audio 2")]
    public void TheDataChunkIsReadByTheWindowsMediaAudioParser(string name, string codec)
    {
        Report report = Analyze(Fixture(name));

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(codec, stream.Codec);
        Assert.Equal(44100, stream.SampleRate);
        Assert.Equal(2, stream.Channels);
        Assert.True(stream.Samples > 0);
        Assert.Empty(report.Findings);
        TestFiles.CheckInsideParents(report.Root);
    }

    [Fact]
    public void WithoutABlockAlignmentTheBlocksCannotBeCutAndTheCodingIsNotAnalyzed()
    {
        byte[] data = Fixture("external-wmav2-in-wav.wav");
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32), 0);

        Report report = Analyze(data);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("wav.coding-not-analyzed", finding.Code);
        Assert.Contains("block alignment", finding.Message, StringComparison.Ordinal);
    }

    // The frames of the 32 kbit/s mode as ASF carries them, in a WAVE or Wave64 file that ends after two of the four blocks its data chunk states: the last frames need the next
    // block, and only the chunk's size shows that there was one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADataChunkThatEndsBeforeItsStatedSizeIsAGapAtTheEnd(bool isWave64)
    {
        byte[] asf = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", "external-windows-wma10pro-cbr-32k-vdrums.wma"));
        byte[] wave = AsWave(asf, out int block);
        if (isWave64)
        {
            wave = AsWave64(wave);
        }

        (Dictionary<(long, int), double> whole, _, _) = AsfCutEndTests.Decode(wave);
        Assert.Equal(AsfCutEndTests.Decode(asf).Written, whole);

        (Dictionary<(long, int), double> written, List<(long First, long Length)> held, _) = AsfCutEndTests.Decode(wave[..^(2 * block)]);

        (long, int)[] measured = [.. written.Keys.Where(k => !held.Any(h => k.Item1 >= h.First && k.Item1 < h.First + h.Length))];
        Assert.NotEmpty(measured);
        Assert.All(measured, k => Assert.InRange(written[k], whole[k] - (1.0 / 32768), whole[k] + (1.0 / 32768)));
    }

    // The fmt chunk is the stream's WAVEFORMATEX from the Stream Properties Object, the data chunk the media objects: each packet holds one of the block alignment, after its 8
    // bytes of replicated data, which begin with that size.
    private static byte[] AsWave(byte[] asf, out int block)
    {
        int stream = asf.AsSpan().IndexOf(Convert.FromHexString("9107DCB7B7A9CF118EE600C00C205365"));
        byte[] format = asf.AsSpan(stream + 78, BinaryPrimitives.ReadInt32LittleEndian(asf.AsSpan(stream + 64))).ToArray();
        block = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(12));
        int data = asf.AsSpan().IndexOf(Convert.FromHexString("3626B2758E66CF11A6D9"));
        int count = (int)BinaryPrimitives.ReadInt64LittleEndian(asf.AsSpan(data + 40));
        int size = (int)((BinaryPrimitives.ReadInt64LittleEndian(asf.AsSpan(data + 16)) - 50) / count);

        var wave = new MemoryStream();
        using var writer = new BinaryWriter(wave);
        writer.Write("RIFF"u8);
        writer.Write(20 + format.Length + (count * block));
        writer.Write("WAVEfmt "u8);
        writer.Write(format.Length);
        writer.Write(format);
        writer.Write("data"u8);
        writer.Write(count * block);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> packet = asf.AsSpan(data + 50 + (i * size), size);
            byte[] replicated = [8, (byte)block, (byte)(block >> 8), 0, 0];
            writer.Write(packet.Slice(packet.IndexOf(replicated) + 9, block));
        }

        writer.Flush();
        return wave.ToArray();
    }

    // The fmt and data chunks of the file AsWave builds, as Wave64 writes them.
    private static byte[] AsWave64(byte[] wave)
    {
        static byte[] Id(string id) => [.. System.Text.Encoding.ASCII.GetBytes(id), .. Convert.FromHexString("F3ACD3118CD100C04F8EDB8A")];
        static byte[] Chunk(string id, byte[] body) => [.. Id(id), .. BitConverter.GetBytes(24L + body.Length), .. body, .. new byte[-body.Length & 7]];

        int length = BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(16));
        byte[] chunks = [.. Id("wave"), .. Chunk("fmt ", wave[20..(20 + length)]), .. Chunk("data", wave[(28 + length)..])];
        return [.. Convert.FromHexString("726966662E91CF11A5D628DB04C10000"), .. BitConverter.GetBytes(24L + chunks.Length), .. chunks];
    }

    // A data chunk that ends inside a block hands the block over cut, and the analysis goes on without a failure.
    [Fact]
    public void ABlockTheDataEndsInsideIsHandedOverCut()
    {
        byte[] data = Fixture("external-wmav2-in-wav.wav");

        Report report = Analyze(data[..^100]);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Single(report.Streams);
    }
}
