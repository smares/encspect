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

    // Figures about the whole stream that differ between the parts' descriptions hold for their own part, so nothing is checked against them.
    [Theory]
    [InlineData("mp4/external-ffmpeg-flac-in-mp4.mp4", "flac")]
    [InlineData("alac/apple-alac-m4a-st44q16.m4a", "alac")]
    public void JoinedPartsAreNotCheckedAgainstOnePartsFigures(string fixture, string codec)
    {
        (byte[] entry, List<byte[]> samples) = Read(fixture);
        byte[] first = (byte[])entry.Clone();
        if (codec == "alac")
        {
            // A largest frame of 1 byte in the read description.
            int cookie = first.AsSpan(36).IndexOf("alac"u8) + 36 + 8;
            first.AsSpan(cookie + 12, 4).Clear();
            first[cookie + 15] = 1;
        }

        byte[] second = (byte[])first.Clone();
        int figure = codec == "flac" ? Payload(second, "dfLa") + 4 + 4 + 20 : second.AsSpan(36).IndexOf("alac"u8) + 36 + 8 + 13;
        second[figure] ^= 0x55;

        Report report = Analyze(Movie([first, second], (0, samples), (1, samples)));

        Assert.Single(report.Findings, f => f.Code == "mp4.description-figures-differ");
        Assert.DoesNotContain(report.Findings, f => f.Code is "flac.total-samples-mismatch" or "flac.md5-mismatch" or "flac.block-size-out-of-range" or "alac.frame-larger-than-stated" or "mp4.mixed-sample-descriptions");
    }

    // The MD5 of joined parts is one part's: the text says so, and not that the stream is incomplete.
    [Fact]
    public void JoinedPartsSayWhyTheMd5IsNotCompared()
    {
        (byte[] entry, List<byte[]> samples) = Read("mp4/external-ffmpeg-flac-in-mp4.mp4");

        Report report = Analyze(Movie([entry, WithAnotherMd5(entry)], (0, samples), (1, samples)));

        string text = VerificationText.Describe(report.Streams[0].Verification!);
        Assert.Contains("STREAMINFO MD5 not compared: the stored MD5 is of one part of the stream's audio", text);
    }

    // A description that no sample uses is no part of the stream: the MD5 is compared as without it, whether it holds or not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnusedDescriptionLeavesTheMd5Compared(bool isWrong)
    {
        (byte[] entry, List<byte[]> samples) = Read("mp4/external-ffmpeg-flac-in-mp4.mp4");
        byte[] read = isWrong ? WithAnotherMd5(entry) : entry;
        byte[] unused = WithAnotherMd5(WithAnotherMd5(WithAnotherMd5(entry, 1), 2), 3);

        Report report = Analyze(Movie([read, unused], (0, samples)));

        Assert.Equal(!isWrong, report.Streams[0].Verification!.IsVerified);
        Assert.Equal(isWrong, report.Findings.Any(f => f.Code == "flac.md5-mismatch"));
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp4.description-figures-differ");
    }

    private static byte[] WithAnotherMd5(byte[] entry, int at = 0)
    {
        byte[] changed = (byte[])entry.Clone();
        changed[Payload(changed, "dfLa") + 4 + 4 + 18 + at] ^= 0x55;
        return changed;
    }

    // Opus's decoder applies the output gain of the description it is set up from.
    [Fact]
    public void AnotherOpusOutputGainIsAnotherDescription()
    {
        (byte[] entry, List<byte[]> samples) = Read("mp4/opus-mono-in-mp4.m4a");
        byte[] louder = (byte[])entry.Clone();
        louder[Payload(louder, "dOps") + 8] ^= 0x10;

        Report report = Analyze(Movie([entry, louder], (0, samples[..(samples.Count / 2)]), (1, samples[(samples.Count / 2)..])));

        Assert.Single(report.Findings, f => f.Code == "mp4.mixed-sample-descriptions");
    }

    // AAC at 22.05 kHz that says it has no SBR reads alike with itself, but not with a description that leaves SBR unsignaled.
    [Theory]
    [InlineData(new byte[] { 0x13, 0x90, 0x56, 0xE5, 0x00 }, new byte[] { 0x13, 0x90, 0x00, 0x00, 0x00 }, false)]
    [InlineData(new byte[] { 0x13, 0x90, 0x00, 0x00, 0x00 }, new byte[] { 0x13, 0x90, 0x56, 0xE5, 0x00 }, true)]
    [InlineData(new byte[] { 0x12, 0x10, 0x56, 0xE5, 0x00 }, new byte[] { 0x12, 0x10, 0x00, 0x00, 0x00 }, true)]
    public void SignaledAbsentSbrIsToldFromUnsignaled(byte[] first, byte[] second, bool isAlike)
    {
        Report report = Analyze(Movie([Aac(first), Aac(second)], (0, [Mp4Builder.AacUnit()]), (1, [Mp4Builder.AacUnit()])));

        Assert.Equal(!isAlike, report.Findings.Any(f => f.Code == "mp4.mixed-sample-descriptions"));
    }

    // Many descriptions after one with a large configuration: the work is that of reading them, not of the large one once for each.
    [Fact]
    public void TheReadDescriptionsConfigurationIsNotCopiedForEveryOther()
    {
        byte[] large = Box("alac", new byte[6], [0, 1], new byte[8], [0, 2, 0, 16, 0, 0, 0, 0, 0xAC, 0x44, 0, 0], Box("alac", new byte[4 + (1 << 20)]));
        byte[] small = Mp4Builder.AlacEntry(Box("alac", new byte[4 + 24]));
        byte[] file = Movie([large, .. Enumerable.Repeat(small, 500)], (0, [new byte[16]]));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Analyze(file);

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 100L << 20);
    }

    private static byte[] Aac(byte[] configuration) => Box("mp4a", new byte[6], [0, 1], new byte[8], [0, 2, 0, 16, 0, 0, 0, 0, 0x56, 0x22, 0, 0],
        FullBox("esds", [0x03, (byte)(23 + configuration.Length), 0, 1, 0, 0x04, (byte)(15 + configuration.Length), 0x40, 0x15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x05, (byte)configuration.Length, .. configuration, 0x06, 1, 2]));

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
        List<byte[]> frames = Frames("mpeg-audio/layer3/external-lame-cbr128-no-info.mp3");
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
