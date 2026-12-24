using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Mp4;

// Two parts of one track whose sample descriptions differ only in what does not change how a sample is read, as joined files have them, are one stream with every sample
// analyzed and no finding about it. Each case takes a fixture's samples and gives the second half a copy of its description with such a figure changed.
public class Mp4ReadAlikeTests
{
    private static byte[] U32(long value) => Mp4Builder.U32(value);

    private static byte[] Box(string type, params byte[][] parts) => Mp4Builder.Box(type, parts);

    private static byte[] FullBox(string type, params byte[][] parts) => Mp4Builder.FullBox(type, parts);

    [Theory]
    [InlineData("aac/ffmpeg-lc.m4a", "AscExtension")]
    [InlineData("ac3/external-ffmpeg-mp4-5.1-448k.mp4", "Ac3BitRate")]
    [InlineData("ac3/external-ffmpeg-mp4-5.1-448k.mp4", "Ac3Layout")]
    [InlineData("ac3/external-ffmpeg-mp4-eac3-stereo-96k.mp4", "Eac3DataRate")]
    [InlineData("alac/apple-alac-m4a-st44q16.m4a", "AlacFigures")]
    [InlineData("mp4/external-ffmpeg-flac-in-mp4.mp4", "FlacMd5")]
    [InlineData("mp4/opus-mono-in-mp4.m4a", "OpusPreSkip")]
    public void DescriptionsThatReadAlikeAreOneStream(string fixture, string change)
    {
        (byte[] entry, List<byte[]> samples) = Read(fixture);
        byte[] other = (byte[])entry.Clone();
        switch (change)
        {
            // AAC LC with the sync extension that says there is no SBR, and without it.
            case "AscExtension":
                int extension = other.AsSpan().IndexOf<byte>([0x12, 0x10, 0x56, 0xE5, 0x00]);
                Assert.True(extension > 0);
                other.AsSpan(extension + 2, 3).Clear();
                break;
            case "Ac3BitRate":
                other[Payload(other, "dac3") + 2] ^= 0x20;
                break;
            case "Ac3Layout":
                other[Payload(other, "dac3") + 1] ^= 0x10;
                break;
            case "Eac3DataRate":
                other[Payload(other, "dec3")] ^= 0x01;
                break;
            // maxFrameBytes and avgBitRate of the cookie, after the box's version and flags.
            case "AlacFigures":
                int cookie = other.AsSpan(36).IndexOf("alac"u8) + 36 + 8;
                other[cookie + 15] ^= 0x55;
                other[cookie + 19] ^= 0x55;
                break;
            case "FlacMd5":
                other[Payload(other, "dfLa") + 4 + 4 + 20] ^= 0x55;
                break;
            case "OpusPreSkip":
                other[Payload(other, "dOps") + 3] ^= 0x01;
                break;
        }

        Report one = Analyze(Movie([entry], (0, samples)));
        Report two = Analyze(Movie([entry, other], (0, samples[..(samples.Count / 2)]), (1, samples[(samples.Count / 2)..])));

        Assert.DoesNotContain(two.Findings, f => f.Code == "mp4.mixed-sample-descriptions");
        Assert.Equal(Assert.Single(one.Streams).Samples, Assert.Single(two.Streams).Samples);
    }

    // Linear PCM of the other byte order is read as other samples, so it is not the track's.
    [Fact]
    public void PcmOfAnotherByteOrderIsLeftOutAndItsMeasurementsHaveAGap()
    {
        byte[] sowt = Pcm("sowt");
        List<byte[]> blocks = [.. Enumerable.Range(0, 4).Select(i => Enumerable.Range(0, 44100).Select(j => (byte)(j + i)).ToArray())];

        Report report = Analyze(Movie([sowt, Pcm("twos")], (0, blocks[..2]), (1, blocks[2..3]), (0, blocks[3..])), measure: true);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp4.mixed-sample-descriptions");
        Assert.Contains("1 sample uses description 2 (twos)", finding.Message, StringComparison.Ordinal);
        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(3 * 11025, stream.Samples);
        Assert.Equal(1, stream.Measurements!.Gaps);
    }

    // MPEG audio around samples of another coding: the frame after them cannot take main data from before them.
    [Fact]
    public void Mp3AfterLeftOutSamplesDoesNotReachBackAcrossThem()
    {
        List<byte[]> frames = Frames("mpeg-audio/external-lame-cbr128-no-info.mp3");
        byte[] mp3 = Box(".mp3", new byte[6], [0, 1], new byte[8], [0, 2, 0, 16, 0, 0, 0, 0, 0xAC, 0x44, 0, 0]);
        int half = frames.Count / 2;

        Report report = Analyze(Movie([mp3, Mp4Builder.AacEntry()], (0, frames[..half]), (1, [Mp4Builder.AacUnit()]), (0, frames[half..])));

        Assert.Contains(report.Findings, f => f.Code == "mp4.mixed-sample-descriptions");
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.reservoir-across-gap");
        Assert.DoesNotContain(report.Findings, f => f.Code is "mpeg-audio.sync-lost" or "parse.failed" or "decode.failed");
    }

    [Fact]
    public void TheFindingNamesAFewDescriptionsAndCountsTheRest()
    {
        byte[][] entries = [Mp4Builder.AacEntry(), .. Enumerable.Repeat(Pcm("sowt"), 40)];
        (int, List<byte[]>)[] chunks = [.. Enumerable.Range(0, 41).Select(i => (i, new List<byte[]> { Mp4Builder.AacUnit() }))];

        Finding finding = Assert.Single(Analyze(Movie(entries, chunks)).Findings, f => f.Code == "mp4.mixed-sample-descriptions");

        Assert.Contains("37 samples use 37 more", finding.Message, StringComparison.Ordinal);
        Assert.True(finding.Message.Length < 500, finding.Message);
    }

    private static byte[] Pcm(string format) => Box(format, new byte[6], [0, 1], new byte[8], [0, 2, 0, 16, 0, 0, 0, 0, 0xAC, 0x44, 0, 0]);

    private static Report Analyze(byte[] data, bool measure = false) => Analyzer.CreateDefault().Analyze("joined.m4a", new MemoryStream(data),
        new AnalysisOptions { Decoding = new DecodeOptions { Measure = measure ? new MeasureOptions { Include = MeasurementKinds.Levels } : null } });

    // Where the payload of the first box of the type starts in a sample entry.
    private static int Payload(byte[] entry, string type) => entry.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(type)) + 4;

    // A movie of one track with the descriptions, whose chunks each use one of them (by index).
    private static byte[] Movie(byte[][] entries, params (int Entry, List<byte[]> Samples)[] chunks) => Mp4Builder.FileWithMoov(payload =>
    {
        var offsets = new List<long>();
        long at = payload;
        foreach ((_, List<byte[]> samples) in chunks)
        {
            offsets.Add(at);
            at += samples.Sum(s => (long)s.Length);
        }

        byte[] stsc = FullBox("stsc", [U32(chunks.Length), .. chunks.Select((c, i) => Mp4Builder.Join(U32(i + 1), U32(c.Samples.Count), U32(c.Entry + 1)))]);
        int count = chunks.Sum(c => c.Samples.Count);
        byte[] stbl = Box("stbl", FullBox("stsd", [U32(entries.Length), .. entries]), Mp4Builder.Stts(count, 1024), stsc,
            Mp4Builder.Sizes(chunks.SelectMany(c => c.Samples).Select(s => s.Length)), Mp4Builder.ChunkOffsets(offsets));
        byte[] mdia = Box("mdia",
            FullBox("mdhd", new byte[8], U32(44100), U32(count * 1024), [0x55, 0xC4, 0, 0]),
            FullBox("hdlr", new byte[4], "soun"u8.ToArray(), new byte[13]),
            Box("minf", FullBox("smhd", new byte[4]), stbl));
        return Box("trak", FullBox("tkhd", new byte[8], U32(1), new byte[4], U32(1000), new byte[60]), mdia);
    }, Mp4Builder.Join([.. chunks.SelectMany(c => c.Samples)]));

    // The first sample entry of a fixture's only audio track and its samples, from its sample tables.
    private static (byte[] Entry, List<byte[]> Samples) Read(string fixture)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        var boxes = new Dictionary<string, (int Start, int Length)>();
        void Walk(int start, int end)
        {
            while (start + 8 <= end)
            {
                int length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start));
                string type = System.Text.Encoding.ASCII.GetString(data, start + 4, 4);
                if (length < 8)
                {
                    return;
                }

                boxes.TryAdd(type, (start + 8, length - 8));
                if (type is "moov" or "trak" or "mdia" or "minf" or "stbl")
                {
                    Walk(start + 8, start + length);
                }

                start += length;
            }
        }

        Walk(0, data.Length);
        uint At(string type, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(boxes[type].Start + offset));
        int entryStart = boxes["stsd"].Start + 8;
        byte[] entry = data[entryStart..(entryStart + (int)At("stsd", 8))];
        var runs = Enumerable.Range(0, (int)At("stsc", 4)).Select(i => (First: At("stsc", 8 + (i * 12)), PerChunk: At("stsc", 12 + (i * 12)))).ToList();
        var samples = new List<byte[]>();
        int uniform = (int)At("stsz", 4);
        int total = (int)At("stsz", 8);
        for (int chunk = 1; chunk <= At("stco", 4) && samples.Count < total; chunk++)
        {
            int offset = (int)At("stco", 4 + (chunk * 4));
            uint count = runs.Last(r => r.First <= chunk).PerChunk;
            for (int i = 0; i < count && samples.Count < total; i++)
            {
                int size = uniform != 0 ? uniform : (int)At("stsz", 12 + (samples.Count * 4));
                samples.Add(data[offset..(offset + size)]);
                offset += size;
            }
        }

        return (entry, samples);
    }

    // The frames of an MPEG-1 Layer III file of 44.1 kHz that holds nothing else.
    private static List<byte[]> Frames(string fixture)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        int[] kilobits = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0];
        var frames = new List<byte[]>();
        for (int at = 0; at + 4 <= data.Length && data[at] == 0xFF;)
        {
            int length = (144000 * kilobits[data[at + 2] >> 4] / 44100) + ((data[at + 2] >> 1) & 1);
            frames.Add(data[at..Math.Min(data.Length, at + length)]);
            at += length;
        }

        return frames;
    }
}
