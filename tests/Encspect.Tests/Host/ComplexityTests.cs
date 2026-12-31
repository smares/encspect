using System.Buffers.Binary;
using System.Diagnostics;
using Encspect.Core;
using Encspect.Host;
using Encspect.Tests.Decoding;

namespace Encspect.Tests.Host;

[CollectionDefinition(nameof(ComplexityTests), DisableParallelization = true)]
public class ComplexityCollection;

// Inputs that once took minutes because some work grew with the square of their size, built in
// memory. Each must finish well within a bound that a slow machine meets with the linear code and
// that the quadratic code missed by far (each took 25 s to several minutes on a fast machine). They
// run alone, as the bound is on wall-clock time: beside the rest of the suite, a 4-core macOS
// runner once took 42 s for what takes 3 s.
[Collection(nameof(ComplexityTests))]
public class ComplexityTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    // Junk made of the capture pattern and a header whose segment table claims a page of about 64 KB, over and over: each
    // candidate once cost the CRC of those 64 KB before any other check (12.9 s for 2 MB).
    [Fact]
    public void JunkDenseInCapturePatterns()
    {
        byte[] junk = [.. Enumerable.Repeat("OggS\0"u8.ToArray().Concat(Enumerable.Repeat((byte)0xFF, 27)).ToArray(), 400_000).SelectMany(b => b)];
        byte[] page = new OggBuilder().Page(1, 0, 2, [0xAB]).Bytes;

        Report report = TimedOgg([.. page, .. junk]);

        Assert.Contains(report.Findings, f => f.Code == "ogg.junk");
    }

    // Candidates 32 bytes apart whose segment tables are chosen so that each claimed page ends at the next candidate: the follow-on check
    // passes for every one, so the CRC work is capped (ResyncBudget) in proportion to the data, with a finding.
    [Fact]
    public void CandidatesThatEachFollowTheNextAreCapped()
    {
        byte[] block = LinkedCandidate();
        byte[] junk = [.. Enumerable.Repeat(block, 250_000).SelectMany(b => b)];
        byte[] page = new OggBuilder().Page(1, 0, 2, [0xAB]).Bytes;

        Report report = TimedOgg([.. page, .. junk]);

        Assert.Contains(report.Findings, f => f.Code == "ogg.resync-limit");
    }

    // 32 bytes: "OggS", version 0, a header of 254 segments, and 254 lacing values, which are the bytes of the following copies; byte 25
    // is one of the two that those 254 values read seven times, and is chosen so that 27 + 254 + the values' sum is a multiple of 32.
    private static byte[] LinkedCandidate()
    {
        for (int tweak = 0; tweak < 256; tweak++)
        {
            byte[] block = new byte[32];
            "OggS"u8.CopyTo(block);
            block[25] = (byte)tweak;
            block[26] = 254;
            for (int i = 27; i < 32; i++)
            {
                block[i] = (byte)(60 + (i * 7));
            }

            int length = 27 + 254;
            for (int i = 0; i < 254; i++)
            {
                length += block[(27 + i) % 32];
            }

            if (length % 32 == 0)
            {
                return block;
            }
        }

        throw new InvalidOperationException("No candidate links to the next.");
    }

    // 300,000 streams of beginning-of-stream pages that never end: for each, a search of the streams for the first of the next link
    // (40,000 of them took 7.8 s, and the time grew with the square of the count).
    [Fact]
    public void ManyLogicalStreamsWithoutAnEnd()
    {
        var builder = new OggBuilder();
        for (uint serial = 1; serial <= 300_000; serial++)
        {
            builder.Page(serial, 0, 2, [0xAB]);
        }

        Report report = TimedOgg(builder.Bytes);

        Assert.Contains(report.Findings, f => f.Code == "ogg.too-many-streams");
    }

    // The search for the first stream of the next link, once per stream that never ends, was quadratic (40,000 streams took 7.8 s).
    // The stream limit keeps a whole file far below the counts that show it, so the closing pass is run on a region of 400,000
    // streams (the old search made 8 * 10^10 comparisons, about 13 minutes at the 40,000 streams' rate). The pass took 5.9 s on
    // macos-15-intel in the nightly run of 2026-11-15, so it is held to the class's bound, far under the quadratic time.
    [Fact]
    public void ClosingHundredsOfThousandsOfOpenStreamsIsLinear()
    {
        const int streams = 400_000;
        var region = new Encspect.Formats.Ogg.Region(0, streams * 28L);
        for (int i = 0; i < streams; i++)
        {
            region.Pages.Add(new Encspect.Formats.Ogg.PageRecord { Offset = i * 28L, Length = 28, Serial = (uint)i, Flags = 2, Stream = i });
            region.Streams.Add(new Encspect.Formats.Ogg.LogicalStream(i, (uint)i, 1 + (i / 3), hasBos: true) { Start = i * 28L, End = (i + 1) * 28L, FirstPage = i, LastPage = i });
        }

        var watch = Stopwatch.StartNew();
        Encspect.Formats.Ogg.OggParser.CloseStreams(region);
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
    }

    private static Report TimedOgg(byte[] data)
    {
        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("complexity.ogg", new MemoryStream(data));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
        return report;
    }

    [Fact]
    public void ManyTagsWithSeekFrames()
    {
        byte[] tag = Id3v2(Frame("SEEK", [0, 0, 0, 0]));
        Report report = Timed(Repeat(tag, 60_000).Concat(Enumerable.Range(0, 256).Select(i => (byte)i)).ToArray());
        Assert.Equal(60_000, report.Root.Children.Count(c => c.Name == "ID3v2"));
    }

    // MP3 Surround frames in stretches of nine, each behind an ID3v2.4 tag whose SEEK frame points past them to the next one: every stretch is a region of its
    // own, and the size series once searched every region's elements for every frame (41 s for 8,000 stretches).
    [Fact]
    public void ManyRegionsOfSurroundElements()
    {
        byte[] frames = SurroundBuilder.Frames(9, SurroundBuilder.Element());
        byte[] offset = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(offset, frames.Length);
        byte[] stretch = [.. Id3v2(Frame("SEEK", offset)), .. frames];
        byte[] last = [.. Id3v2(Frame("TIT2", [0, .. "x"u8])), .. frames];

        Report report = Timed([.. Repeat(stretch, 11_999), .. last]);

        Series size = Assert.Single(report.Streams).Series.Single(s => s.Name == "Surround Data Size");
        Assert.Equal(12_000 * 9, size.Values.Length);
        Assert.Equal(30, size.Values.Span[^1]);
    }

    // mp3HD data of which no check holds: the numbering searches each run of MP3 frames once, to its end, and finds none.
    [Fact]
    public void ManyMp3HdFramesWhoseChecksAllFail()
    {
        Report report = Timed(Mp3HdBuilder.Repeated(250, shift: 20));
        Assert.Contains(report.Findings, f => f.Code == "mp3hd.data-mismatch");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    // mp3HD data beside runs of four MP3 frames with bytes that are no frames between them, all of another bitrate than the last frame with a number: no run gets
    // one, and looking for that frame once walked back over all of them (161 s for this test, against 12 s without the walk).
    // Both times are of a Release build on the development machine under load.
    [Fact]
    public void ManyRunsOfMp3FramesThatGetNoNumberBesideMp3HdData()
    {
        const int audioFrames = 800_000;
        byte[] encode = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "mp3hd", "external-mp3hd-chord-st48-vbr2.mp3"));
        int info = 10 + (encode[6] << 21) + (encode[7] << 14) + (encode[8] << 7) + encode[9];
        int[] kbps = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        int audio = info + (144_000 * kbps[encode[info + 2] >> 4] / 48_000) + ((encode[info + 2] >> 1) & 1);

        // A frame of zeros at the bitrate of that index, 48 kHz, without padding.
        byte[] Zeros(int index) => [encode[audio], encode[audio + 1], (byte)((index << 4) | (encode[audio + 2] & 0x0C)), encode[audio + 3], .. new byte[(144_000 * kbps[index] / 48_000) - 4]];

        byte[] junk = [0x55, 0x55, 0x55];
        byte[] run = [.. Repeat(Zeros(1), 4), .. junk];

        Report report = Timed([.. encode[..audio], .. Repeat(Zeros(2), 4), .. junk, .. Repeat(run, audioFrames / 4)]);

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    // Packets of 40 bytes that each start a media object of 16 MiB and never finish it: the buffer of an object
    // grows with its fragments, where it was allocated at the size it stated (299 s for 200,000 of them).
    [Fact]
    public void ManyTinyPacketsEachStartingALargeMediaObject()
    {
        const int packets = 200_000;
        (byte[] properties, _) = AsfBuilder.Take("asf/external-ffmpeg-wmav2-stereo-44k-128k.wma", 0x0161);
        var list = new List<byte[]>(packets);
        for (int i = 0; i < packets; i++)
        {
            list.Add(AsfBuilder.Packet(AsfBuilder.SmallPacket, 1, i & 0xFF, 0, 1 << 24, (uint)i));
        }

        Report report = Timed(AsfBuilder.Assemble(properties, AsfBuilder.SmallPacket, list));
        Assert.Contains(report.Findings, f => f.Code == "asf.object-incomplete");
    }

    // An Extended Content Description Object of 30,000 WMFSDKVersion attributes: each one is a claim about the writer, and each claim of the
    // winner's family would be an Evidence node, so the claims the header makes are capped.
    [Fact]
    public void ManyAttributesThatNameTheWriter()
    {
        const int attributes = 30_000;
        (byte[] properties, _) = AsfBuilder.Take("asf/external-ffmpeg-wmav2-stereo-44k-128k.wma", 0x0161);
        byte[] file = AsfBuilder.Assemble(properties, AsfBuilder.SmallPacket, [AsfBuilder.Packet(AsfBuilder.SmallPacket, 1, 0, 0, 40, 0)]);
        var body = new List<byte> { (byte)(attributes & 0xFF), (byte)(attributes >> 8) };
        byte[] name = System.Text.Encoding.Unicode.GetBytes("WMFSDKVersion\0");
        byte[] value = System.Text.Encoding.Unicode.GetBytes("12.0.26100.1\0");
        for (int i = 0; i < attributes; i++)
        {
            body.AddRange([(byte)name.Length, 0, .. name, 0, 0, (byte)value.Length, 0, .. value]);
        }

        file = AsfBuilder.InHeader(file, AsfBuilder.Object("D2D0A440-E307-11D2-97F0-00A0C95EA850", [.. body]));
        Report report = Timed(file);
        Node writer = Descendant(Assert.Single(report.Streams).Nodes[0], "Writer")!;
        Assert.InRange(writer.Children.Count(c => c.Name == "Evidence"), 1, 300);
    }

    private static Node? Descendant(Node node, string name) => node.Name == name ? node : node.Children.Select(c => Descendant(c, name)).FirstOrDefault(n => n is not null);

    // Every "ID3" in the window a SEEK frame points to is a candidate; these declare a tag larger
    // than the file whose body starts with padding.
    [Fact]
    public void SearchWindowFullOfCandidates()
    {
        byte[] lead = Id3v2([.. Frame("TIT2", [0, .. "Title"u8]), .. Frame("SEEK", [0, 0, 0, 100])]);
        byte[] candidate = [.. "ID3"u8, 4, 0, 0, 0x7F, 0x7F, 0x7F, 0x7F, 0];
        byte[] data = [.. lead, .. Enumerable.Repeat((byte)1, 100), .. Repeat(candidate, 95_000), .. Enumerable.Repeat((byte)1, 2_000_000)];
        Report report = Timed(data);
        Assert.Contains(report.Findings, f => f.Code == "tag.next-missing");
    }

    // ID3v1 tags whose comment holds an ID3v2 footer signature that is rejected at every anchor.
    [Fact]
    public void ManyTrailingTagsWithRejectedCandidates()
    {
        var tag = new byte[128];
        "TAG"u8.CopyTo(tag);
        "3DI\u0005"u8.CopyTo(tag.AsSpan(118));
        Report report = Timed([.. Enumerable.Range(0, 1024).Select(i => (byte)i), .. Repeat(tag, 60_000)]);
        Assert.Equal(60_000, report.Root.Children.Count(c => c.Name == "ID3v1"));
    }

    // Every frame is an Info frame whose LAME tag's music CRC covers the rest of the file.
    [Fact]
    public void ManyLameTagsWithOverlappingMusicCrcs()
    {
        Report report = Timed(LameFrames(16_000, toEnd: true, musicCrcs: false));
        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.music-crc-mismatch");
    }

    [Fact]
    public void ManyVbrHeaderFrames()
    {
        Report report = Timed(LameFrames(80_000, toEnd: false, musicCrcs: true));
        Assert.DoesNotContain(report.Findings, f => f.Code is "mpeg-audio.music-crc-mismatch" or "mpeg-audio.lame-tag-crc-mismatch");
    }

    // The music CRCs of overlapping ranges come from one pass over the file; with the right CRCs
    // in every tag, a wrong combination of running CRCs would show as a mismatch.
    [Fact]
    public void OverlappingMusicCrcsAreVerified()
    {
        Report report = Analyzer.CreateDefault().Analyze("crcs.mp3", new MemoryStream(LameFrames(300, toEnd: true, musicCrcs: true)));
        Assert.DoesNotContain(report.Findings, f => f.Code is "mpeg-audio.music-crc-mismatch" or "mpeg-audio.lame-tag-crc-mismatch" or "mpeg-audio.music-crc-not-verified");
    }

    // Free-format MPEG-1 Layer III stereo frames of 36 bytes, the header and zero side information:
    // no frame adds data to the bit reservoir, which once kept every frame (95 s for these).
    [Fact]
    public void ManyFramesWithoutMainData()
    {
        byte[] frame = [0xFF, 0xFB, 0x00, 0x00, .. new byte[32]];
        Report report = Timed(Repeat(frame, 160_000).ToArray());
        Assert.Equal(NodeValue.Integer(160_000, "frames", "frame"), report.Root.Children.Single(c => c.Name == "MPEG Audio").Value);
    }

    // Block headers every 32 bytes that state a size which ends in no header: each is a candidate the
    // scan for a block rejects after a look a megabyte on; the time must stay linear in the data
    // (a megabyte is 2,000 times the headers' distance).
    [Fact]
    public void ManyWavPackHeadersThatEndInNoHeader()
    {
        byte[] template = new byte[32];
        "wvpk"u8.CopyTo(template);
        template[9] = 4;
        template[8] = 0x10;
        template[20] = 1;
        var data = new byte[24 << 20];
        for (int at = 0; at + 32 <= data.Length; at += 32)
        {
            template.CopyTo(data, at);

            // Sizes of 2 more than a multiple of 32, so no end falls on another header, and a little
            // different for each, so the ends are not all in one cache block.
            uint size = 1_044_002 + (uint)(at / 32 % 100 * 32);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 4), size);
        }

        var watch = Stopwatch.StartNew();
        Report report = new Encspect.Host.Analyzer([new ForcedWavPack()]).Analyze("flood.wv", new MemoryStream(data));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    // Major syncs whose CRC holds, in units that state a length but hold no directory that reads, over and over: each is a candidate that
    // the walk rejects and the search for the next major sync follows; the time must stay linear in the data.
    [Fact]
    public void ManyTrueHdMajorSyncsThatHoldNoUnit()
    {
        byte[] first = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "truehd", "built-tiny-truehd-stereo.thd"));
        byte[] pattern = [.. first[..32], .. new byte[8]];
        pattern[0] = 0x00;
        pattern[1] = 20;
        var data = new byte[24 << 20];
        for (int at = 0; at + pattern.Length <= data.Length; at += pattern.Length)
        {
            pattern.CopyTo(data, at);
        }

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("flood.thd", new MemoryStream(data), new AnalysisOptions { ForcedFormat = "thd" });
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    // Units of the least bytes for the most work: stereo at 192 kHz, 160 samples a unit with 8 matrices and filters of 8 taps on both channels, and
    // no bits of residual at all (codebook 0 with no LSBs). 60,000 of them (about 9 MB) charge about 220 units a byte (33,000 a unit over about 150 bytes); the budget lowered to 2^28 ends the
    // decoding after a few thousand, and the analysis costs by that and the bytes.
    [Fact]
    public void TrueHdUnitsThatCostTheMostForTheirBytes()
    {
        byte[] unit = DecoderWorkTests.TrueHdCases.Crafted(4, 4, 8, lsbCount: 0, repeat: false);
        byte[] data = new byte[unit.Length * 60_000];
        for (int at = 0; at < data.Length; at += unit.Length)
        {
            unit.CopyTo(data, at);
        }

        var options = new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = 1L << 28 } };
        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("work.thd", new MemoryStream(data), options);
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Contains(report.Findings, f => f.Code == "decode.limit");
        Assert.InRange(report.Streams.Single().Verification!.DecodedSamples, 160, 160L * 60_000 / 2);
    }

    // Mono blocks of 196,607 samples (the most a block may state) whose bitstream is 16 bytes, each a set of its own that states 100 channels
    // of a stream that has one: no set completes, so none reaches the sink. 60,000 blocks (3.4 MB) state 11.8 billion samples; every block is
    // charged when it is decoded (40 units for each of its samples), so the work budget ends the decoding after the 2^35 units of the floor
    // and the analysis costs by that and the bytes, not by the samples the blocks state.
    [Fact]
    public void WavPackBlocksThatStateMoreSamplesThanTheyCode()
    {
        byte[] block = WavPackBuilder.Blocks("external-lossless-16-mono.wv")[0];
        var blocks = new List<byte[]>();
        for (int i = 0; i < 60_000; i++)
        {
            byte[] copy = [.. block[..32], .. (i == 0 ? WavPackBuilder.Sub(0x0D, [99, 99, 0, 0, 0, 0]) : []), .. WavPackBuilder.Sub(0x0A, new byte[16]), .. WavPackBuilder.Sub(0x2F, new byte[4])];
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(20), 196_607);
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(12), (uint)(i * 196_607L));
            uint flags = 0x14BC1805u | 0x1800u;
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(24), flags);
            blocks.Add(WavPackBuilder.Join(copy, WavPackBuilder.Parts(copy)));
        }

        var options = new AnalysisOptions { Decoding = new DecodeOptions() };
        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("states.wv", new MemoryStream(WavPackBuilder.Concat(blocks)), options);
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal(0, report.Streams.Single().Verification!.DecodedSamples);
        Assert.Contains(report.Findings, f => f.Code == "decode.frame-invalid");
        Assert.Contains(report.Findings, f => f.Code == "decode.limit");

        // Each block decoded before the limit fails its CRC (it ends before its samples do), and is charged 40 units for each of its samples (the
        // 16 of the sample's fixed work and the 24 WavPack's entropy decoder and copies cost) and 16 for each byte of its bitstream:
        // 2^35 / (40 * 196,607 + 16 * 16) = 4,369 blocks.
        Finding crc = Assert.Single(report.Findings, f => f.Code == "wavpack.audio-crc-mismatch");
        Assert.InRange(crc.Count, 4_000, 4_750);
    }

    // The signature of a descriptor every four bytes: each is a candidate the scan for the descriptor passes over, and the time must stay linear in the data.
    [Fact]
    public void ManyMonkeysAudioSignatures()
    {
        var data = new byte[24 << 20];
        for (int at = 0; at + 4 <= data.Length; at += 4)
        {
            "MAC "u8.CopyTo(data.AsSpan(at));
        }

        var watch = Stopwatch.StartNew();
        Report report = new Encspect.Host.Analyzer([new ForcedMonkeysAudio()]).Analyze("flood.ape", new MemoryStream(data));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    // A seek table of four million entries that all point to the start of the frame data: each frame is empty, the first 1,048,576 are listed and the
    // rest read and counted, and decoding finds nothing to decode. The time stays linear in the table.
    [Fact]
    public void ManyEmptyMonkeysAudioFrames()
    {
        (byte[] header, byte[] headerData, _) = MonkeysAudioBuilder.Take("external-level-normal-16-stereo.ape");
        byte[] data = MonkeysAudioBuilder.Build(header, headerData, [.. Enumerable.Repeat(Array.Empty<byte>(), 4_000_000)], 64, 64);

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("empty.ape", new MemoryStream(data), new AnalysisOptions { Decoding = new DecodeOptions() });
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Contains(report.Findings, f => f.Code == "monkeys-audio.frames-not-listed");
        Assert.Contains(report.Findings, f => f.Code == "monkeys-audio.frame-too-short");
    }

    // Frames of 10,000,000 samples (the most the SDK accepts at level 5000) that are flagged silent: eight bytes each state 20 million samples to write.
    // Each is charged 16 units for each sample of each channel before it is decoded, so the work budget ends the decoding: here at 2^31 units, 3
    // frames (each is above the cap on held samples and decoded twice, 6.4 × 10^8 units; the default floor of 2^35 would take 53), and the analysis costs by that and the bytes, not by the samples the frames state.
    [Fact]
    public void MonkeysAudioFramesThatStateMoreSamplesThanTheyCode()
    {
        (byte[] header, byte[] headerData, _) = MonkeysAudioBuilder.Take("external-level-insane-16-stereo.ape");
        byte[] frame = MonkeysAudioBuilder.SilentFrame(10_000_000);
        byte[] data = MonkeysAudioBuilder.Build(header, headerData, [.. Enumerable.Repeat(frame, 200)], 10_000_000, 10_000_000);

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("states.ape", new MemoryStream(data), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = 1L << 31 } });
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Contains(report.Findings, f => f.Code == "decode.limit");
        Assert.InRange(report.Streams.Single().Verification!.DecodedSamples, 3 * 10_000_000L, 5 * 10_000_000L);
    }

    // Core frame headers every 96 bytes (the smallest frame) that state 16 KiB frames: each is a candidate whose chain the
    // scan looks for 16 KiB on, and finds none; the time must stay linear in the data.
    [Fact]
    public void ManyCoreHeadersThatChainNowhere()
    {
        byte[] header = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts", "core-16be.dts"))[..12];
        SetBits(header, 46, 14, 16383);
        var data = new byte[24 << 20];
        for (int at = 0; at + 96 <= data.Length; at += 96)
        {
            header.CopyTo(data, at);
        }

        TimedDts(data);
    }

    // Sync words one after the other, each a header that is invalid, and extension substream headers that state a megabyte.
    [Fact]
    public void ManySyncWordsWithoutHeaders()
    {
        TimedDts([.. Repeat([0x7F, 0xFE, 0x80, 0x01], 6 << 20)]);
        byte[] exss = [0x64, 0x58, 0x20, 0x25, 0, 0, 0x0F, 0x01, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0];
        TimedDts([.. Repeat(exss, 1 << 20)]);
    }

    // An extension substream sync word every 16 bytes, each header stating a size of 4,096 bytes and a megabyte of substream (so the next
    // header lies where the size points) and failing its CRC-16: each is a candidate that costs a 4 KiB read and a CRC if checked in full.
    // The search spends a bounded amount of that work, so the time stays linear in the data.
    [Fact]
    public void ManyExtensionSubstreamHeadersThatFailTheirCrc()
    {
        // Sync word, user bits 0, index 0, long header (1), header size 4095, substream size 0xFFFFF, then the first bit of the next field.
        byte[] header = (((new System.Numerics.BigInteger(0x64582025) << 43) | (System.Numerics.BigInteger.One << 32) | (4095L << 20) | 0xFFFFF) << 5).ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] template = new byte[16];
        header.CopyTo(template, 0);
        var data = new byte[32 << 20];
        for (int at = 0; at + 16 <= data.Length; at += 16)
        {
            template.CopyTo(data, at);
        }

        TimedDts(data);
    }

    // Short chains of core frames, each followed by 4 KiB of the extension substream headers above: each break in the chain starts a search
    // for the next one, and every search once had a CRC allowance of its own (1 MiB each, 190 times the size of the data in all). One
    // allowance for the whole data keeps the cost per byte as that of the headers alone: the same amount of data of each pattern is
    // timed in turn, and the chains must cost no more than a small multiple of the headers (about 10 times before, about 2 now).
    [Fact]
    public void ShortChainsFollowedByExtensionSubstreamHeadersThatFailTheirCrc()
    {
        byte[] header = (((new System.Numerics.BigInteger(0x64582025) << 43) | (System.Numerics.BigInteger.One << 32) | (4095L << 20) | 0xFFFFF) << 5).ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] template = new byte[16];
        header.CopyTo(template, 0);
        byte[] frame = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts", "core-16be.dts"))[..512];
        const int size = 16 << 20;
        const int group = (3 * 512) + 4096;
        var flood = new byte[size];
        var groups = new byte[size];
        for (int at = 0; at + 16 <= size; at += 16)
        {
            template.CopyTo(flood, at);
        }

        for (int at = 0; at + group <= size; at += group)
        {
            for (int i = 0; i < 3; i++)
            {
                frame.CopyTo(groups, at + (i * 512));
            }

            for (int junk = at + (3 * 512); junk < at + group; junk += 16)
            {
                template.CopyTo(groups, junk);
            }
        }

        // Each pattern is timed twice, in turn, and the shorter time counts, so that a pause of a slow runner in one measurement does not fail it.
        TimeSpan floodTime = TimedDtsAnalysis(flood);
        TimeSpan groupsTime = TimedDtsAnalysis(groups);
        floodTime = Min(floodTime, TimedDtsAnalysis(flood));
        groupsTime = Min(groupsTime, TimedDtsAnalysis(groups));
        Assert.True(groupsTime < (3 * floodTime) + TimeSpan.FromSeconds(1), $"The chains took {groupsTime.TotalSeconds:F1} s, the headers alone {floodTime.TotalSeconds:F1} s");
    }

    private static TimeSpan TimedDtsAnalysis(byte[] data)
    {
        var watch = Stopwatch.StartNew();
        Report report = new Analyzer([new ForcedDts()]).Analyze("flood.dts", new MemoryStream(data));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        return watch.Elapsed;
    }

    // Core frames whose arrangement and LFE flag change at every frame still chain (they share their form and sampling frequency), and each
    // change once made a stream, a finding and the nodes of both: 24 s for 2 MiB, 548 s for 8 MiB. The streams are limited, the changes
    // counted in one finding, and the time is linear.
    [Fact]
    public void ACoreConfigurationThatChangesAtEveryFrame()
    {
        byte[] frame = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts", "core-16be.dts"))[..512];
        var data = new byte[8 << 20];
        for (int i = 0; i * 512 < data.Length; i++)
        {
            frame.CopyTo(data, i * 512);
            byte[] header = frame[..12];
            SetBits(header, 60, 6, i % 64);
            SetBits(header, 85, 2, (i / 64) % 2);
            header.CopyTo(data, i * 512);
        }

        var watch = Stopwatch.StartNew();
        Report report = new Analyzer([new ForcedDts()]).Analyze("changes.dts", new MemoryStream(data));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.Equal(64, report.Streams.Count);
        Finding changed = Assert.Single(report.Findings, f => f.Code == "dts.stream-changed");
        Assert.Equal((data.Length / 512) - 1, changed.Count);
        Assert.Equal(Severity.Info, changed.Severity);
        Finding limited = Assert.Single(report.Findings, f => f.Code == "dts.streams-limited");
        Assert.Equal(Severity.Warning, limited.Severity);
        Assert.Equal((data.Length / 512) - 64, limited.Count);
    }

    // MPEG-1 Layer III frames of 128 kbit/s that alternate between 44100 and 32000 Hz in runs of three: every run is a stream,
    // so 4,000 runs once made 4,000 streams with a series each. The streams are limited to 64 and the changes counted in one
    // finding, which the counts check; the time is linear in the data (the bound only catches a collapse of that, as the
    // MPEG code was linear before the limit).
    [Fact]
    public void MpegAudioThatChangesItsSampleRateAlternately()
    {
        const int runs = 4_000;
        byte[] first = new byte[417];
        byte[] second = new byte[576];
        new byte[] { 0xFF, 0xFB, 0x90, 0x00 }.CopyTo(first, 0);
        new byte[] { 0xFF, 0xFB, 0x98, 0x00 }.CopyTo(second, 0);
        var data = new MemoryStream();
        for (int run = 0; run < runs; run++)
        {
            byte[] frame = run % 2 == 0 ? first : second;
            for (int i = 0; i < 3; i++)
            {
                data.Write(frame);
            }
        }

        Report report = Timed(data.ToArray());

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.Equal(Encspect.Formats.MpegAudio.MpegAudioParser.MaxStreams, report.Streams.Count);
        Finding changed = Assert.Single(report.Findings, f => f.Code == "mpeg-audio.stream-changed");
        Assert.Equal(Severity.Info, changed.Severity);
        Assert.Equal(runs - 1, changed.Count);
        Finding limited = Assert.Single(report.Findings, f => f.Code == "mpeg-audio.streams-limited");
        Assert.Equal(Severity.Warning, limited.Severity);
        Assert.Equal(3 * (runs - Encspect.Formats.MpegAudio.MpegAudioParser.MaxStreams), limited.Count);
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
    }

    // ADTS frames that alternate between 44100 and 48000 Hz in runs of three, from the committed stream-change fixture's two
    // frame shapes: the same limits as for MPEG audio, and a time linear in the data.
    [Fact]
    public void AdtsThatChangesItsSampleRateAlternately()
    {
        const int runs = 6_000;
        byte[] source = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "stream-change.aac"));
        byte[] first = source[..13];
        byte[] second = source[503..516];
        var data = new MemoryStream();
        for (int run = 0; run < runs; run++)
        {
            byte[] frame = run % 2 == 0 ? first : second;
            for (int i = 0; i < 3; i++)
            {
                data.Write(frame);
            }
        }

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("alternating.aac", new MemoryStream(data.ToArray()));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.Equal(Encspect.Formats.Aac.RawAacParser.MaxStreams, report.Streams.Count);
        Finding changed = Assert.Single(report.Findings, f => f.Code == "aac.stream-changed");
        Assert.Equal(Severity.Info, changed.Severity);
        Assert.Equal(runs - 1, changed.Count);
        Finding limited = Assert.Single(report.Findings, f => f.Code == "aac.streams-limited");
        Assert.Equal(Severity.Warning, limited.Severity);
        Assert.Equal(3 * (runs - Encspect.Formats.Aac.RawAacParser.MaxStreams), limited.Count);
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
    }

    // 65 runs of three frames that alternate between two headers, then more frames than the record cap of the header of the 65th run: the
    // frames past the limit of 64 streams are in no stream, those counted past the record cap among them (they have no node, only a run),
    // and aac.streams-limited counts every one.
    [Fact]
    public void AdtsFramesCountedPastTheRecordCapAreInNoStreamPastTheStreamLimit()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "stream-change.aac"));
        byte[][] frames = [source[..13], source[503..516]];
        const int tail = 2_200_000;
        var data = new MemoryStream();
        for (int run = 0; run < 65; run++)
        {
            for (int i = 0; i < 3; i++)
            {
                data.Write(frames[run % 2]);
            }
        }

        for (int i = 0; i < tail; i++)
        {
            data.Write(frames[0]);
        }

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("limited-overflow.aac", new MemoryStream(data.ToArray()));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.Contains(report.Findings, f => f.Code == "aac.frames-limit");

        Assert.Equal(Encspect.Formats.Aac.RawAacParser.MaxStreams, report.Streams.Count);
        Assert.Equal(64 * 3 * 1024L, report.Streams.Sum(s => s.Samples));
        Assert.Equal(3 + tail, Assert.Single(report.Findings, f => f.Code == "aac.streams-limited").Count);
    }

    // An APEv2 tag of four million items of 14 bytes each, 56 MB: 58 s and 8.4 GB when each item was seven nodes, a finding and a
    // set entry. The first 1,024 items are nodes and the next ones are listed from records up to a budget of 4 MiB; the time is linear in the items.
    [Fact]
    public void AnApeTagOfMillionsOfItems()
    {
        byte[] data = MemoryTests.ApeTagFile(4_000_000);

        Report report = Timed(data);

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        int listed = report.Root.Children.Single(c => c.Kind == NodeKind.Tag).Children.Single(c => c.Name == "Items").Children.Count;
        Assert.InRange(listed, 1024, 1024 + ((4 << 20) / 14));
        Assert.Equal(4_000_000 - listed, Assert.Single(report.Findings, f => f.Code == "ape.items-limited").Count);
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
    }

    private static void SetBits(byte[] data, int start, int width, int value)
    {
        for (int i = 0; i < width; i++)
        {
            int bit = start + i;
            int on = (value >> (width - 1 - i)) & 1;
            data[bit >> 3] = (byte)((data[bit >> 3] & ~(0x80 >> (bit & 7))) | (on << (7 - (bit & 7))));
        }
    }

    private static void TimedDts(byte[] data)
    {
        var watch = Stopwatch.StartNew();
        Report report = new Analyzer([new ForcedDts()]).Analyze("flood.dts", new MemoryStream(data));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
    }

    private sealed class ForcedDts : IFormatParser
    {
        private readonly Encspect.Formats.Dts.DtsParser _parser = new();

        public string Name => _parser.Name;

        public SniffResult Sniff(SniffContext context) => new(100);

        public void Parse(ParseContext context) => _parser.Parse(context);
    }

    private sealed class ForcedMonkeysAudio : IFormatParser
    {
        private readonly Encspect.Formats.MonkeysAudio.MonkeysAudioParser _parser = new();

        public string Name => _parser.Name;

        public SniffResult Sniff(SniffContext context) => new(100);

        public void Parse(ParseContext context) => _parser.Parse(context);
    }

    private sealed class ForcedWavPack : IFormatParser
    {
        private readonly Encspect.Formats.WavPack.WavPackParser _parser = new();

        public string Name => _parser.Name;

        public SniffResult Sniff(SniffContext context) => new(100);

        public void Parse(ParseContext context) => _parser.Parse(context);
    }

    // A track whose every ContentEncoding has ContentEncodingScope bit 4, so that the encodings hiding the next one are the whole run before it: 16,000
    // of them took 7.8 s and 2 GB, because each copied the run (25 s and 12 GB for 40,000), and raised a finding each, 40,000 of them.
    [Fact]
    public void ManyHidingContentEncodings()
    {
        byte[] encodings = MatroskaBuilder.Element(0x6D80, [.. Enumerable.Range(0, 40_000).Select(i => MatroskaBuilder.Element(0x6240, MatroskaBuilder.Unsigned(0x5031, (ulong)i), MatroskaBuilder.Unsigned(0x5032, 5)))]);
        byte[] tracks = MatroskaBuilder.Element(0x1654AE6B, MatroskaBuilder.OpusTrack(1, encodings));

        Report report = Timed(MatroskaBuilder.File(MatroskaBuilder.Info(), tracks, MatroskaBuilder.Cluster(0, MatroskaBuilder.SimpleBlock(1, 0, [0xFC, 0xFF, 0xFE]))));

        // The first hundred are listed, the rest counted in one more.
        List<Finding> hidden = [.. report.Findings.Where(f => f.Code == "matroska.encoding-hidden")];
        Assert.Equal(101, hidden.Count);
        Assert.Equal(39_999, hidden.Sum(f => f.Count));
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    // Thousands of audio tracks routed to a codec parser and many blocks of one of them: each track was routed by a pass over all the blocks, so
    // 4,000 tracks and 3 million blocks took 95 s. The time is compared with what its two parts cost apart, the same tracks with one block and the
    // same blocks with one track, so that a slow machine slows both sides alike: the parts add up to about the whole, while the 4,000 passes over
    // the blocks cost 16 s or more on x64, where the parts take under a second together. Each file is timed twice, in turn, and the shorter time counts.
    // The bound is four times the parts and a second: twice and half a second failed once on the macOS Intel runner (2.44 s against 2.14 s),
    // and the regression it guards against stays far above it.
    [Fact]
    public void ManyRoutedTracksAndManyBlocks()
    {
        const int blocks = 500_000;
        byte[] few = RoutedTracksAndBlocks(4000, 1);
        byte[] plain = RoutedTracksAndBlocks(1, blocks);
        byte[] many = RoutedTracksAndBlocks(4000, blocks);

        TimeSpan oneTime = TimedMatroska(few, 4000);
        TimeSpan plainTime = TimedMatroska(plain, 1);
        TimeSpan manyTime = TimedMatroska(many, 4000);
        oneTime = Min(oneTime, TimedMatroska(few, 4000));
        plainTime = Min(plainTime, TimedMatroska(plain, 1));
        manyTime = Min(manyTime, TimedMatroska(many, 4000));
        Assert.True(manyTime < (4 * (oneTime + plainTime)) + TimeSpan.FromSeconds(1), $"4,000 tracks and 500,000 blocks took {manyTime.TotalSeconds:F2} s, the tracks with one block {oneTime.TotalSeconds:F2} s, the blocks with one track {plainTime.TotalSeconds:F2} s");
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    // The first track holds every block and has a codec nobody parses, so that the blocks cost little to walk; the other tracks are Opus tracks routed to
    // a codec parser, one block each.
    private static byte[] RoutedTracksAndBlocks(int tracks, int blocks)
    {
        var stream = new MemoryStream();
        stream.Write(MatroskaBuilder.Header());
        stream.Write([0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        stream.Write(MatroskaBuilder.Info());
        stream.Write(MatroskaBuilder.Element(0x1654AE6B, [.. Enumerable.Range(1, tracks).Select(n => n == 1
            ? MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_UNKNOWN"))
            : MatroskaBuilder.OpusTrack((uint)n))]));
        byte[] first = MatroskaBuilder.SimpleBlockOf(1, 0, [0xFC, 0xFF, 0xFE]);
        var body = new MemoryStream();
        body.Write(MatroskaBuilder.Unsigned(0xE7, 0));
        for (uint n = 2; n <= tracks; n++)
        {
            body.Write(MatroskaBuilder.SimpleBlockOf(n, 0, [0xFC, 0xFF, 0xFE]));
        }

        for (int i = 0; i < blocks; i++)
        {
            body.Write(first);
        }

        // The size is the blocks' own: those of the tracks from 127 on have a track number of two bytes.
        stream.Write(MatroskaBuilder.WithSize(0x1F43B675, body.Length, []));
        stream.Write(body.ToArray());
        return stream.ToArray();
    }

    // The hang guard is the shared Bound; the comparison of the caller is the test.
    private static TimeSpan TimedMatroska(byte[] data, int tracks)
    {
        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("tracks.mkv", new MemoryStream(data));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.Equal(tracks, report.Streams.Count);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "matroska.element-overruns-parent" or "matroska.element-header-invalid");
        return watch.Elapsed;
    }

    // 90,000 empty mdat boxes (within the box budget) and then 400,000 samples of one byte in the last one: finding the mdat box that holds a sample was a scan over
    // all of them for each sample (5.5 s for 50,000 boxes and 100,000 samples, so about 40 s here, and more on a slower machine).
    [Fact]
    public void ManyMdatBoxesAndManySamples()
    {
        const int boxes = 90_000;
        const int samples = 400_000;
        byte[] empty = Mp4Builder.Box("mdat");
        byte[] head = Mp4Builder.FileWithMoov(_ => Mp4Builder.Trak(1, Mp4Builder.AlacEntry(), Mp4Builder.Stts(samples, 1024), Mp4Builder.Stsc(samples),
            Mp4Builder.ConstantSizes(1, samples), Mp4Builder.ChunkOffsets([0])), []);
        long payload = head.Length - 8 + (boxes * empty.Length) + 8;
        byte[] data = Mp4Builder.FileWithMoov(_ => Mp4Builder.Trak(1, Mp4Builder.AlacEntry(), Mp4Builder.Stts(samples, 1024), Mp4Builder.Stsc(samples),
            Mp4Builder.ConstantSizes(1, samples), Mp4Builder.ChunkOffsets([payload])), []);
        data = Mp4Builder.Join(data[..^8], Mp4Builder.Join([.. Enumerable.Repeat(empty, boxes)]), Mp4Builder.Box("mdat", new byte[samples]));

        Report report = Timed(data);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "mp4.sample-outside-mdat" or "mp4.sample-outside-file");
        Assert.Contains(report.Findings, f => f.Code == "mp4.codec-not-analyzed");
    }

    // The overlapping chunks of MemoryTests, bound on time: 20,000 chunks of 10,000 samples of 6 bytes from 60 KB of media data were 200 million
    // access units for the AAC parser (minutes), where the budget of bytes stops the walk at the 25,000 the file has room for.
    [Fact]
    public void OverlappingChunks()
    {
        byte[] unit = Mp4Builder.AacUnit()[..6];
        byte[] data = Mp4Builder.FileWithMoov(at => Mp4Builder.Trak(1, Mp4Builder.AacEntry(), Mp4Builder.Stts(200_000_000, 1024), Mp4Builder.Stsc(10_000),
            Mp4Builder.ConstantSizes(unit.Length, 200_000_000), Mp4Builder.ChunkOffsets(Enumerable.Repeat(at, 20_000))), [.. Enumerable.Repeat(unit, 10_000).SelectMany(u => u)]);

        Report report = Timed(data);

        Assert.Contains(report.Findings, f => f.Code == "mp4.samples-overlap");
        Assert.True(Assert.Single(report.Streams).Samples <= 1024L * (data.Length / unit.Length), "More access units than the file has bytes for.");
    }

    private static Report Timed(byte[] data)
    {
        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("complexity.mp3", new MemoryStream(data));
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        return report;
    }

    private static IEnumerable<byte> Repeat(byte[] item, int count) => Enumerable.Repeat(item, count).SelectMany(b => b);

    private static byte[] Syncsafe(int value) => [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];

    private static byte[] Frame(string id, byte[] data) => [.. System.Text.Encoding.ASCII.GetBytes(id), .. Syncsafe(data.Length), 0, 0, .. data];

    private static byte[] Id3v2(byte[] frames) => [.. "ID3"u8, 4, 0, 0, .. Syncsafe(frames.Length), .. frames];

    // MPEG-2 Layer III mono frames at 64 kbps and 24000 Hz, 192 bytes each, every one an Info frame
    // with a LAME tag; its music length reaches the end of the file or only its own frame. Without
    // musicCrcs the music CRC stays zero, since computing it here takes as long as the analyzer
    // once did.
    private static byte[] LameFrames(int count, bool toEnd, bool musicCrcs)
    {
        const int Length = 192;
        const int Lame = 133;
        var data = new byte[Length * count];
        for (int i = count - 1; i >= 0; i--)
        {
            Span<byte> frame = data.AsSpan(i * Length, Length);
            int music = toEnd ? Length * (count - i) : Length;
            new byte[] { 0xFF, 0xF3, 0x84, 0xC0 }.CopyTo(frame);
            "Info"u8.CopyTo(frame[13..]);
            BigEndian(frame[17..], 15);
            BigEndian(frame[21..], count - i);
            BigEndian(frame[25..], music);
            "LAME3.100"u8.CopyTo(frame[Lame..]);
            BigEndian(frame[(Lame + 28)..], music);
            int musicCrc = musicCrcs ? Crc(data.AsSpan((i + 1) * Length, music - Length)) : 0;
            frame[Lame + 32] = (byte)(musicCrc >> 8);
            frame[Lame + 33] = (byte)musicCrc;
            int tagCrc = Crc(frame[..(Lame + 34)]);
            frame[Lame + 34] = (byte)(tagCrc >> 8);
            frame[Lame + 35] = (byte)tagCrc;
        }

        return data;
    }

    private static void BigEndian(Span<byte> target, int value)
    {
        target[0] = (byte)(value >> 24);
        target[1] = (byte)(value >> 16);
        target[2] = (byte)(value >> 8);
        target[3] = (byte)value;
    }

    // CRC-16 with the reflected polynomial 0xA001 and initial value 0, as LAME computes it, bit by bit.
    private static int Crc(ReadOnlySpan<byte> data)
    {
        int crc = 0;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
            }
        }

        return crc;
    }

    // Frames of 65,535 samples of eight 32-bit channels that are all constant: 55 bytes code 2 MB of PCM each (RFC 9639, section 11), so 4 MB of
    // them code 150 GB. The budget of the decoding stops the decoder after about 90 frames, and the parser, which only walks the constants, goes on to
    // the end. The size is what the time allows: the structure pass costs about 25 to 55 microseconds a frame (about 4 for each subframe and 20 for the frame:
    // the walk and the nodes the stream's path is looked up through), the same with decoding off, not GC (1.3 KB a frame, no pause), so 20 MB of them,
    // 400,000 frames, took 25 to 27 s against the 30 s bound on this machine and on main; 4 MB is a fifth of that and still thousands of times the budget.
    [Fact]
    public void FlacFramesThatCodeMegabytesEach()
    {
        byte[] frame = FlacBuilder.ConstantFrame(0, 65535, 44100, 8, 32, 7);
        int count = (4 << 20) / frame.Length;
        byte[] data = [.. FlacBuilder.Marker, .. FlacBuilder.Block(0, FlacBuilder.StreamInfo(65535, 44100, 8, 32, 65535L * count), isLast: true),
            .. Enumerable.Range(0, count).SelectMany(i => FlacBuilder.ConstantFrame(i, 65535, 44100, 8, 32, 7))];
        var options = new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = 1L << 30 } };

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("megabytes.flac", new MemoryStream(data), options);
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.Contains(report.Findings, f => f.Code == "decode.limit");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal(count, report.Streams.Single().Samples / 65535);
        Assert.Equal(DecodeStatus.Stopped, report.Streams.Single().Verification!.Decoding);
    }

    // A header of sample rate 1 and 4,294,967,295 samples calls for 4,294,967,295 frames of one sample, a seek table of 16 GB: the file holds 8 MB of it, so
    // the entries read are those the data holds (2 million) and every frame lies past the end.
    [Fact]
    public void ATtaSeekTableOfBillionsOfEntriesOverASmallFile()
    {
        byte[] data = [.. TtaBuilder.Header(1, 1, 16, uint.MaxValue), .. new byte[8 << 20]];

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("table.tta", new MemoryStream(data));
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.Contains(report.Findings, f => f.Code == "tta.seek-table-truncated");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed");
    }

    // Entries of 4 GB each: the first frame is cut by the end of the data and the rest lie past it, however many the table lists.
    [Fact]
    public void ATtaSeekTableOfFramesFourGigabytesLong()
    {
        const int frames = 200_000;
        byte[] data = [.. TtaBuilder.Header(8000, 1, 16, TtaBuilder.FrameLength(8000) * frames), .. TtaBuilder.Table(Enumerable.Repeat(uint.MaxValue, frames)), .. new byte[1000]];

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("long.tta", new MemoryStream(data));
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.Contains(report.Findings, f => f.Code == "tta.frame-cut");
        Assert.Contains(report.Findings, f => f.Code == "tta.frames-missing");
    }

    // One frame of 48 MB with its CRC-32: the file is read in chunks, once.
    [Fact]
    public void ATtaFrameOfManyMegabytes()
    {
        byte[] data = TtaBuilder.Stream(44100, 2, 16, 46080, [48 << 20]);

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("big.tta", new MemoryStream(data));
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.Empty(report.Findings);
        Assert.Equal(true, report.Streams.Single().Verification!.IsVerified);
    }

    // A frame header that reads, a fixed predictor and a Rice code of parameter 0 that is followed by nothing but zero bits: the unary code runs to
    // the end of the data. 24 MB of zeros hold such a header every 4 KB; each is a candidate whose walk reads on as far as a frame may be long.
    // The searches are limited in proportion to the data, so the time stays linear.
    [Fact]
    public void RiceCodesThatRunToTheEndOfTheData()
    {
        byte[] head = FlacBuilder.Frame(0, 4096, 44100, 1, 16, false, body =>
        {
            FlacBuilder.Bits(body, 0, 1);
            FlacBuilder.Bits(body, 9, 6);
            FlacBuilder.Bits(body, 0, 1);
            FlacBuilder.Bits(body, 0, 16);
            FlacBuilder.Bits(body, 0, 2);
            FlacBuilder.Bits(body, 0, 4);
            FlacBuilder.Bits(body, 0, 4);
        })[..14];
        var data = new byte[24 << 20];
        FlacBuilder.Marker.CopyTo(data, 0);
        FlacBuilder.Block(0, FlacBuilder.StreamInfo(4096, 44100, 1, 16, 4096), isLast: true).CopyTo(data, 4);
        for (int at = 42; at + head.Length < data.Length; at += 4096)
        {
            head.CopyTo(data, at);
        }

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("zeros.flac", new MemoryStream(data));
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
    }

    // A 12-byte unit repeated: a frame header of 65,535 samples (a fixed order 0 subframe whose Rice code of parameter 0 would run on for 65,535
    // residuals) followed by the subframe, so that every 12th byte starts a candidate. The review's input: before every walk counted against the
    // search budget, a candidate with a wrong CRC-8 or one that disagrees with STREAMINFO cost a full walk each and the budget never ran out.
    private static byte[] DenseCandidates(int size, bool isCrc8Right, int channels, bool hasMarker)
    {
        byte[] header = [0xFF, 0xF8, 0x70, (byte)(((channels - 1) << 4) | 0x08), 0x00, 0xFF, 0xFE];
        byte crc = FlacBuilder.Crc8(header);
        byte[] unit = [.. header, isCrc8Right ? crc : (byte)(crc ^ 1), 0x10, 0x00, 0x0F, 0xFF];
        var data = new List<byte>(size);
        if (hasMarker)
        {
            data.AddRange(FlacBuilder.Marker);
            data.AddRange(FlacBuilder.Block(0, FlacBuilder.StreamInfo(16, 44100, 1, 16, 0), isLast: true));
        }

        while (data.Count < size)
        {
            data.AddRange(unit);
        }

        return [.. data.Take(size)];
    }

    [Theory]
    [InlineData(false, 1, true)]
    [InlineData(true, 2, true)]
    [InlineData(false, 1, false)]
    [InlineData(true, 1, false)]
    public void FlacCandidatesThatAreDenseButDoNotHold(bool isCrc8Right, int channels, bool hasMarker)
    {
        byte[] data = DenseCandidates(8 << 20, isCrc8Right, channels, hasMarker);

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("dense.bin", new MemoryStream(data));
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    // Ogg packets of about 16 bytes whose frame headers claim 65,535 samples: a fixed predictor and a Rice code of parameter 0 that the data ends in.
    // The walk of a packet costs what the packet holds, not the 65,535 residuals it declares (the loops are skipped where the data cannot hold them).
    [Fact]
    public void TinyOggFlacPacketsThatClaimLargeBlocks()
    {
        byte[] packet = FlacBuilder.Frame(0, 65535, 44100, 1, 16, false, body =>
        {
            FlacBuilder.Bits(body, 0, 1);
            FlacBuilder.Bits(body, 9, 6);
            FlacBuilder.Bits(body, 0, 1);
            FlacBuilder.Bits(body, 0, 16);
            FlacBuilder.Bits(body, 0, 2);
            FlacBuilder.Bits(body, 0, 4);
            FlacBuilder.Bits(body, 0, 4);
        });
        byte[] first = [0x7F, .. "FLAC"u8, 1, 0, 0, 0, .. "fLaC"u8, .. FlacBuilder.Block(0, FlacBuilder.StreamInfo(16, 44100, 1, 16, 0), isLast: true)];
        var ogg = new OggBuilder();
        ogg.Page(7, 0, 2, first);
        for (int page = 0; page < 400; page++)
        {
            ogg.Page(7, 0, 0, [.. Enumerable.Repeat(packet, 250)]);
        }

        byte[] data = ogg.Bytes;
        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("tiny.ogg", new MemoryStream(data), new AnalysisOptions { Decoding = new DecodeOptions() });
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
    }

    // Only the detection: the sniffers of every format run over a file that is no FLAC, whose first megabyte is dense in sync codes.
    [Fact]
    public void SniffingDenseSyncCodesWithoutTheMarker()
    {
        byte[] data = DenseCandidates(4 << 20, isCrc8Right: false, channels: 1, hasMarker: false);
        var parser = new Encspect.Formats.Flac.FlacParser();

        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++)
        {
            parser.Sniff(new SniffContext(new ByteReader(new MemoryStream(data))));
        }

        watch.Stop();
        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
    }

    // Linear predictors of order 32 in frames of 65,535 samples, decoded: 2 million multiplications per frame, which the budget counts (32 units
    // a sample on top of the 16 of its fixed work).
    [Fact]
    public void FlacPredictorsOfTheHighestOrderAtTheLargestBlock()
    {
        const int block = 65535;
        byte[] frame = FlacBuilder.Frame(0, block, 44100, 1, 16, false, body =>
        {
            FlacBuilder.Bits(body, 0, 1);
            FlacBuilder.Bits(body, 63, 6);
            FlacBuilder.Bits(body, 0, 1);
            for (int i = 0; i < 32; i++)
            {
                FlacBuilder.Bits(body, 0, 16);
            }

            FlacBuilder.Bits(body, 14, 4);
            FlacBuilder.Bits(body, 0, 5);
            for (int i = 0; i < 32; i++)
            {
                FlacBuilder.Bits(body, (uint)(i == 0 ? 1 : 0), 15);
            }

            FlacBuilder.Bits(body, 0, 2);
            FlacBuilder.Bits(body, 0, 4);
            FlacBuilder.Bits(body, 0, 4);
            for (int i = 32; i < block; i++)
            {
                body.Add(true);
            }
        });
        const int count = 300;
        bool[] bits = [.. SubframeBits(frame)];
        byte[] data = [.. FlacBuilder.Marker, .. FlacBuilder.Block(0, FlacBuilder.StreamInfo(block, 44100, 1, 16, (long)block * count), isLast: true),
            .. Enumerable.Range(0, count).SelectMany(i => FlacBuilder.Frame(i, block, 44100, 1, 16, false, body => body.AddRange(bits)))];

        var watch = Stopwatch.StartNew();
        Report report = Analyzer.CreateDefault().Analyze("order32.flac", new MemoryStream(data), new AnalysisOptions { Decoding = new DecodeOptions() });
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal((long)block * count, report.Streams.Single().Verification!.DecodedSamples);
    }

    // The bits of a frame's subframes: the bytes after its 10-byte header (frame number 0, block size and sample rate in 16 bits each), up to its CRC-16.
    private static IEnumerable<bool> SubframeBits(byte[] frame)
    {
        foreach (byte b in frame[10..^2])
        {
            for (int bit = 7; bit >= 0; bit--)
            {
                yield return ((b >> bit) & 1) != 0;
            }
        }
    }

    // Runs of WMA Lossless frames of a few bits each over packets of 8 bytes that continue them: tens of thousands of parts to a run, which each frame's parts
    // were once searched among from the first (34 s for 964 KB).
    [Fact]
    public void LosslessFramesInRunsOfManyPackets()
    {
        List<byte[]> packets = LosslessRuns(channels: 8, runs: 4, runBytes: 256_000);

        var watch = Stopwatch.StartNew();
        CodecContext context = LosslessBuilder.Run(packets, 8, 8);
        watch.Stop();

        Assert.True(watch.Elapsed < Bound, $"Took {watch.Elapsed.TotalSeconds:F1} s");
        Assert.DoesNotContain(context.Findings, f => f.Code is "wma.run-too-long" or "wma.frame-invalid");
    }

    // Packets of 8 bytes whose counts say that they continue the frame of the packet before, until runBytes have gone into the run; the next count then ends the frame
    // it is in, and a run begins. Every frame says that another follows.
    private static List<byte[]> LosslessRuns(int channels, int runs, int runBytes)
    {
        const int Align = 8;
        int width = LosslessBuilder.WidthOf(Align);
        int payload = (Align * 8) - 6 - width;
        var bits = new LosslessBits();
        LosslessBuilder.SeekableFrame(bits, channels);
        bits.PutBit(true);
        long first = bits.Count;
        LosslessBuilder.TinyFrame(bits, channels);
        bits.PutBit(true);
        long frame = bits.Count - first;
        while (bits.Count < runs * runBytes * 8L)
        {
            LosslessBuilder.TinyFrame(bits, channels);
            bits.PutBit(true);
        }

        var packets = new List<byte[]>();
        long run = 0;
        for (long position = 0; position < bits.Count; position += payload)
        {
            bool isContinued = packets.Count > 0 && run + payload < runBytes * 8L;
            long count = packets.Count == 0 ? 0 : isContinued ? (1 << width) - 1 : (frame - ((position - first) % frame)) % frame;
            run = isContinued ? run + payload : payload - count;
            var packet = new byte[Align];
            WmaStream.SetBits(packet, 0, 4, (uint)(packets.Count & 15));
            WmaStream.SetBits(packet, 4, 1, packets.Count == 0 ? 1u : 0);
            WmaStream.SetBits(packet, 6, width, (uint)count);
            for (int i = 0; i < payload && position + i < bits.Count; i++)
            {
                WmaStream.SetBits(packet, 6 + width + i, 1, bits.Bit(position + i) ? 1u : 0);
            }

            packets.Add(packet);
        }

        return packets;
    }
}
