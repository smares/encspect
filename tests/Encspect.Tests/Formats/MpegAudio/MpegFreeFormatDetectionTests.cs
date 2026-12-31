using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.MpegAudio;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// A free-format stream is read as MPEG audio wherever the parser is asked to, with or without a CRC. A chain that data other than MPEG
// audio could make has a low score and never identifies a file: it is reported as unrecognized, with the weak-candidate finding.
public class MpegFreeFormatDetectionTests
{
    private static byte[] Bytes(string directory, string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, directory, name));

    private static int Sniff(byte[] data) => new MpegAudioParser().Sniff(new SniffContext(new ByteReader(new MemoryStream(data)), "mpeg")).Class;

    public static TheoryData<string, string, int, string, int> Streams() => new()
    {
        { "mpeg-audio/layer1", "mpeg1-layer1-free-format.mp1", 6, "Layer I", 90 },
        { "mpeg-audio/layer2", "free-format-44100-crc-mismatch.mp2", 6, "Layer II", 90 },
        { "mpeg-audio/layer2", "free-format-44100.mp2", 6, "Layer II", 90 },
        { "mpeg-audio/layer2", "free-format-mode-switching.mp2", 34, "Layer II", 90 },
        { "mpeg-audio/layer2", "free-format-zero-bytes.mp2", 12, "Layer II", 90 },
        { "mpeg-audio/layer2", "free-format-undefined-scalefactor.mp2", 6, "Layer II", 90 },
    };

    [Theory]
    [MemberData(nameof(Streams))]
    public void FreeFormatStreamsAreMpegAudioAloneAndWhenForced(string directory, string name, int frames, string layer, int score)
    {
        byte[] data = Bytes(directory, name);
        Assert.Equal(score, Sniff(data));
        foreach (var analyzer in new[] { Analyzer.CreateDefault(), new Analyzer([new MpegAudioParser()]) })
        {
            Report report = analyzer.Analyze(name, new MemoryStream(data));
            Assert.Equal("MPEG Audio", report.Root.Value?.ToString());
            StreamInfo stream = Assert.Single(report.Streams);
            Assert.Contains(layer, stream.Codec);
            Assert.Equal(frames, stream.Samples / (layer == "Layer I" ? 384 : 1152));
        }
    }

    // Random bytes under a repeating unprotected Layer II free-format header hold the undefined scalefactor index 63 in most frames.
    [Fact]
    public void RandomDataUnderALayer2FreeFormatHeaderIsNoStream()
    {
        for (int period = 1000; period <= 4000; period += 500)
        {
            foreach (byte mode in new byte[] { 0x00, 0xC0 })
            {
                var random = new Random(period + mode);
                var data = new List<byte>(random.GetItems(Enumerable.Range(0, 255).Select(i => (byte)i).ToArray(), 3000));
                for (int i = 0; i < 6; i++)
                {
                    data.AddRange([0xFF, 0xFD, 0x04, mode]);
                    data.AddRange(random.GetItems(Enumerable.Range(0, 255).Select(b => (byte)b).ToArray(), period - 4));
                }

                Assert.True(Sniff([.. data]) < 90, $"period {period}, mode {mode:X2}");
            }
        }
    }

    [Fact]
    public void TheFirstFrameWithABadCrcIsReported()
    {
        Report report = Analyzer.CreateDefault().Analyze("damaged.mp2", new MemoryStream(Bytes("mpeg-audio/layer2", "free-format-44100-crc-mismatch.mp2")));
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.crc-mismatch");
    }

    // A chain of free-format headers that hold nothing a frame holds is what DTS data with junk in front makes: it ranks below DTS's 50.
    [Fact]
    public void AFreeFormatChainWithoutCredibleFramesRanksBelowDtsFurtherIn()
    {
        byte[] junk = [.. Enumerable.Range(0, 30).Select(i => (byte)(0x80 | i))];
        foreach (string name in new[] { "core-16be.dts", "junk-around.dts", "external-ffmpeg-5.1-48k-768k.dts", "external-ffmpeg-stereo-44k-256k.dts", "14le-x96.dts", "exss-lossless.dts" })
        {
            Assert.True(Sniff([.. junk, .. Bytes("dts", name)]) < 50, name);
        }

        byte[] zeroLayer2 = [.. Enumerable.Range(0, 6).SelectMany(_ => new byte[] { 0xFF, 0xFD, 0x04, 0x00 }.Concat(new byte[236]))];
        Assert.Equal(30, Sniff(zeroLayer2));
    }

    // An unprotected free-format Layer II chain holds nothing but the frames themselves; it is no file's format, and the finding names it.
    [Fact]
    public void AWeakChainDoesNotIdentifyTheFileButIsNamedAndReadWhenForced()
    {
        byte[] zeroLayer2 = [.. Enumerable.Range(0, 6).SelectMany(_ => new byte[] { 0xFF, 0xFD, 0x04, 0x00 }.Concat(new byte[236]))];
        foreach (var analyzer in new[] { Analyzer.CreateDefault(), new Analyzer([new MpegAudioParser()]) })
        {
            Report report = analyzer.Analyze("zero.mp2", new MemoryStream(zeroLayer2));
            Assert.Empty(report.Streams);
            Assert.Null(report.Detection);
            Assert.NotEqual("MPEG Audio", report.Root.Value?.ToString());
            Assert.Equal(["format.unrecognized", "format.weak-candidate"], report.Findings.Select(f => f.Code));
            Finding weak = report.Findings[1];
            Assert.Equal(Severity.Info, weak.Severity);
            Assert.Contains("MPEG Audio", weak.Message);
            Assert.Contains("at 0x0", weak.Message);
            Assert.Contains("6 frames", weak.Message);
        }

        Report forced = Analyzer.CreateDefault().Analyze("zero.mp2", new MemoryStream(zeroLayer2), new AnalysisOptions { ForcedFormat = "mpeg" });
        Assert.Equal("MPEG Audio", forced.Root.Value?.ToString());
        Assert.Equal(6 * 1152, Assert.Single(forced.Streams).Samples);
    }

    // Binary data with a header-like word at a fixed distance is not MPEG audio, whatever else claims it.
    [Fact]
    public void AWeakChainLosesToAnotherFormatsClaimWithoutDisturbingIt()
    {
        byte[] wave = File.ReadAllBytes(Directory.EnumerateFiles(Path.Combine(Fixtures.FixtureDirectory, "wav"), "*.wav").Order(StringComparer.Ordinal).First());
        byte[] chain = Bytes("mpeg-audio", "free-format-weak-chain.mp3");
        Report report = Analyzer.CreateDefault().Analyze("both.wav", new MemoryStream([.. wave, .. chain]));
        Assert.Equal("WAV", report.Root.Value?.ToString());
        Assert.DoesNotContain(report.Findings, f => f.Code is "format.weak-candidate" or "format.unrecognized");
    }

    // Frames of another format can hold thousands of chains with a free-format Layer II header: the search for the tables, which reads up to 200 frames of a chain,
    // must not run for each of them (20 GB and ten seconds for this file, 60 MB without).
    [Fact]
    public void ManyFreeFormatChainsInOtherDataCostLittleToReject()
    {
        byte[] data = FlacBuilder.LpcStream(40_000);
        Sniff(data);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(Sniff(data) < 90);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 200_000_000, $"Rejecting the chains allocated {allocated:N0} bytes.");
    }

    // Random bytes that hold no header and, as an allocation, need more bits than a frame has.
    private static byte[] RandomBody(Random random, int length)
    {
        byte[] bytes = new byte[length];
        random.NextBytes(bytes);
        return [.. bytes.Select(b => (byte)Math.Min(b | 0x92, 0xFE))];
    }

    // The bytes as a free-format Layer II frame at 44.1 kHz whose CRC holds under the standard's table or the one of its real bitrate.
    private static byte[] Layer2Frame(byte[] bytes, bool isReal)
    {
        const uint raw = 0xFFFC0000;
        BinaryPrimitives.WriteUInt32BigEndian(bytes, raw);
        var header = new MpegHeader(raw);
        var audio = Layer2AudioData.Read(bytes, isReal ? header.WithFrameLength(bytes.Length) : header);
        ushort crc = Crc16.ComputeBits(bytes, audio.AllocationStart, audio.ScalefactorStart - audio.AllocationStart, Crc16.ComputeBits(bytes, 16, 16));
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), crc);
        return bytes;
    }

    // Two of every three frames of the first half are damaged: each chain in it is searched and ends soon, and the many short searches do not use up the limit.
    [Fact]
    public void AStreamDamagedInManyPlacesIsStillFoundThroughItsRealBitratesTable()
    {
        const int length = 256;
        var random = new Random(5);
        byte[] data = [.. Enumerable.Range(0, 300).SelectMany(frame =>
        {
            bool isDamaged = frame < 200 && frame % 3 != 0;
            byte[] bytes = isDamaged ? RandomBody(random, length) : new byte[length];
            bytes[6] |= 0x10;
            bytes = Layer2Frame(bytes, isReal: true);
            bytes[4] ^= (byte)(isDamaged ? 0x55 : 0);
            return bytes;
        })];

        Assert.Equal(90, Sniff(data));
    }

    // Made so that nearly every chain's frames hold their CRC under one table and the other in turn, and no search decides: only the limit on the
    // searches bounds them (1.4 GB and a second; 19 GB and ten seconds without it).
    [Fact]
    public void ChainsWhoseTablesDifferAreSearchedForALimitedNumberOnly()
    {
        const int length = 256;
        var random = new Random(1);
        byte[] data = new byte[1 << 20];
        for (int frame = 0; frame < data.Length / length; frame++)
        {
            byte[] bytes = Layer2Frame(RandomBody(random, length), isReal: frame % 34 == 0);
            bytes[4] ^= (byte)(frame % 17 == 0 ? 0 : 0x55);
            bytes.CopyTo(data, frame * length);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Sniff(data);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 3_000_000_000, $"The sniff allocated {allocated:N0} bytes.");
    }

    // A file whose streams change every three frames: the tables are searched for as many streams as a report keeps, not at every change
    // (0.3 GB; 2.3 GB without the limit, and more with the file's length).
    [Fact]
    public void ManyChangesBetweenFreeFormatStreamsAreSearchedForALimitedNumberOnly()
    {
        const int length = 250;
        var random = new Random(3);
        byte[] data = new byte[(1 << 20) / length * length];
        for (int frame = 0; frame < data.Length / length; frame++)
        {
            Span<byte> bytes = data.AsSpan(frame * length, length);
            for (int i = 40; i < length; i++)
            {
                bytes[i] = (byte)random.Next(0xF0);
            }

            bytes[0] = 0xFF;
            bytes[1] = 0xFD;
            bytes[2] = (byte)(frame / 3 % 2 == 0 ? 0 : 0x08);
            bytes[4] = 0x10;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Report report = Analyzer.CreateDefault().Analyze("streams.mp2", new MemoryStream(data), new AnalysisOptions());
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.NotEmpty(report.Streams);
        Assert.True(allocated < 800_000_000, $"The analysis allocated {allocated:N0} bytes.");
    }
}
