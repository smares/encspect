using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.Ogg;
using Encspect.Host;
using Encspect.Tags.VorbisComment;

namespace Encspect.Tests.Formats.Ogg;

// The Ogg parser's sync and declared end, the packets it hands a codec with their granule
// positions, and the Vorbis comment through both forms of the ParseTag route.
public class OggTests
{
    // A narrowband frame of submode 1 (43 bits) and its terminator.
    private static readonly byte[] Frame = [0x08, 0, 0, 0, 0, 0x0F];

    private static string OggFixture(string name) => Path.Combine(Fixtures.FixtureDirectory, "ogg", name);

    private static int Sniff(byte[] data) => new OggParser().Sniff(new SniffContext(new ByteReader(new MemoryStream(data)))).Class;

    [Fact]
    public void SniffingNeedsAChainOfPagesThatPassTheirCrc()
    {
        byte[] file = File.ReadAllBytes(OggFixture("external-speexenc-wb.spx"));
        Assert.Equal(100, Sniff(file));
        Assert.Equal(60, Sniff([.. new byte[100], .. file]));

        // A page that passes its CRC but is followed by neither a page nor the end is no chain.
        byte[] lone = new OggBuilder().Page(1, 0, 2, Frame).Bytes;
        Assert.Equal(100, Sniff(lone));
        Assert.Equal(0, Sniff([.. lone, .. "not a page"u8]));

        // A capture pattern and version in other data, with a CRC that does not hold.
        byte[] fake = [.. lone];
        fake[^1] ^= 1;
        Assert.Equal(0, Sniff([.. fake, .. fake]));
        Assert.Equal(60, Sniff([.. fake, .. lone]));
        var random = new Random(3533);
        byte[] noise = new byte[8192];
        random.NextBytes(noise);
        for (int i = 0; i < noise.Length - 32; i += 512)
        {
            "OggS\0"u8.CopyTo(noise.AsSpan(i));
        }

        Assert.Equal(0, Sniff(noise));
    }

    [Fact]
    public void TheCrcIsRfc3533s()
    {
        // Every page of an encoder's file passes the CRC the parser computes.
        byte[] file = File.ReadAllBytes(OggFixture("external-speexenc-wb.spx"));
        Report report = Analyzer.CreateDefault().Analyze("wb.spx", new MemoryStream(file));
        Node pages = report.Root.Children.Single().Children.Single(c => c.Name == "Pages");
        Assert.All(pages.Children, page =>
        {
            Node crc = page.Children.Single(c => c.Name == "CRC");
            Assert.Equal(crc.Value, crc.Children.Single().Value);
        });

        // And the test builder's, which writes them, agrees with the stored value.
        uint stored = BitConverter.ToUInt32(file, 22);
        byte[] zeroed = [.. file[..(int)pages.Children[0].Length]];
        zeroed.AsSpan(22, 4).Clear();
        Assert.Equal(stored, OggBuilder.Crc(zeroed));
    }

    [Fact]
    public void TheDeclaredEndIsWhereTheChainOfPagesEnds()
    {
        byte[] file = File.ReadAllBytes(OggFixture("external-speexenc-wb.spx"));
        long? End(byte[] data) => new OggParser().DeclaredEnd(new SniffContext(new ByteReader(new MemoryStream(data))));

        Assert.Equal(file.Length, End([.. file, .. new byte[128]]));
        Assert.Null(End([.. new byte[10], .. file]));

        // A last page cut short is not part of the chain, so a tag after the cut is the file's.
        byte[] cut = file[..^200];
        Report report = Analyzer.CreateDefault().Analyze("cut.spx", new MemoryStream([.. cut, .. Id3v1()]));
        Assert.Equal(["Ogg", "ID3v1"], report.Root.Children.Select(c => c.Name));
        Assert.Contains(report.Findings, f => f.Code == "ogg.page-truncated");
    }

    [Fact]
    public void PacketsCarryTheirPagesGranulePositions()
    {
        var codec = new RecordingCodec("speex");
        byte[] file = File.ReadAllBytes(OggFixture("bad-crc.spx"));
        new Analyzer(DefaultParsers.Tags, [new OggParser()], [codec]).Analyze("bad-crc.spx", new MemoryStream(file));

        // 2 headers and 30 audio packets on pages of 1, 1, 10, 10 and 10, the fourth page failing its CRC: its packets are handed over like the
        // others (docs/design/samples-definition.md, question 2).
        Assert.Equal(32, codec.Packets.Count);
        MappedBytes[] positioned = [.. codec.Packets.Where(p => p.EndPosition is not null)];
        Assert.Equal([0, 0, (10 * 160) - 40, (20 * 160) - 40, (30 * 160) - 40], positioned.Select(p => p.EndPosition!.Value));
        Assert.All(positioned, p => Assert.Equal(("Granule Position", 8L), (p.EndPositionField!.Name, p.EndPositionField.Length)));
        Assert.Equal([31], Indexes(codec.Packets, p => p.IsEndOfStream));
        Assert.Empty(Indexes(codec.Packets, p => p.FollowsGap));
        Assert.Empty(Indexes(codec.Packets, p => p.IsCut));
    }

    // A page that fails its CRC and is followed by a page cut short inside its header still ends where the next page starts, so its packets are handed over.
    [Fact]
    public void APageThatFailsItsCrcBeforeAPageCutInsideItsHeaderIsNotAGap()
    {
        byte[] file = File.ReadAllBytes(OggFixture("bad-crc.spx"));
        int last = file.AsSpan().LastIndexOf("OggS"u8);
        Report whole = Analyzer.CreateDefault().Analyze("bad-crc.spx", new MemoryStream(file));
        Report cut = Analyzer.CreateDefault().Analyze("cut.spx", new MemoryStream(file, 0, last + 28));

        Assert.DoesNotContain(cut.Findings, f => f.Code == "ogg.junk");
        Assert.Contains(cut.Findings, f => f.Code == "ogg.crc-mismatch");
        Assert.True(cut.Streams[0].Samples > whole.Streams[0].Samples - (10 * 160) - 400, $"{cut.Streams[0].Samples} of {whole.Streams[0].Samples}");
    }

    [Fact]
    public void ACommentHeaderTheContainerCutIsNotReadAsAComment()
    {
        byte[] file = File.ReadAllBytes(OggFixture("comment-many.spx"));
        int second = 0;
        int at = -1;
        for (int i = 0; i + 4 <= file.Length && second < 2; i++)
        {
            if (file.AsSpan(i, 4).SequenceEqual("OggS"u8))
            {
                second++;
                at = i;
            }
        }

        Report report = Analyzer.CreateDefault().Analyze("cut.spx", new MemoryStream(file, 0, at + 27 + file[at + 26] + 30));
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("vorbis-comment.", StringComparison.Ordinal));
        Assert.Contains(report.Findings, f => f.Code == "ogg.page-truncated");
    }

    // A page cut inside its segment table has no body in the file; its empty packets (lacing values of 0) are not handed over, since their position
    // would lie past the page (found by the fuzz test: a finding on a node outside the tree).
    [Fact]
    public void AnEmptyPacketOnAPageCutInsideItsSegmentTableIsNotHandedOver()
    {
        byte[] file = File.ReadAllBytes(OggFixture("speex-narrowband.spx"));
        int last = file.AsSpan().LastIndexOf("OggS"u8);
        byte[] cut = file[..(last + 27 + 3)];
        cut[last + 27] = 0;
        cut[last + 28] = 0;
        cut[last + 29] = 0;

        Report report = Analyzer.CreateDefault().Analyze("cut.spx", new MemoryStream(cut));

        Assert.DoesNotContain(report.Findings, f => f.Code == "speex.empty-packet");
        Assert.All(report.Findings, f => Assert.True(f.Node is null || f.Path is not null, f.Code));
    }

    [Fact]
    public void ACommentThatSpansPagesKeepsItsRanges()
    {
        Report report = Fixtures.AnalyzeMpeg("ogg/packet-spanning-pages.spx");
        Node tag = report.Root.Children.Single().Children.Single(c => c.Name == "Logical Stream").Children.Single(c => c.Kind == NodeKind.Tag);

        Assert.Equal(3, tag.Ranges!.Count);
        Node detection = tag.Children.Single(c => c.Name == "Detection");
        Assert.Equal(tag.Ranges, detection.Ranges);
        TestFiles.CheckInsideParents(tag);
        Assert.Contains("Vorbis Comment", ReportSummary.From(report).Tags);
    }

    [Fact]
    public void ATagParserThatDoesNotReadMappedBytesFindsNoTag()
    {
        byte[] file = File.ReadAllBytes(OggFixture("speex-narrowband.spx"));
        var tags = new ITagParser[] { new ActionTagParser(VorbisCommentTagParser.TagName, _ => throw new InvalidOperationException("not this route")) };
        Report report = new Analyzer(tags, DefaultParsers.Formats, DefaultParsers.Codecs).Analyze("nb.spx", new MemoryStream(file));

        Assert.Contains(report.Findings, f => f.Code == "tag.not-found");
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
    }

    [Fact]
    public void TheSummaryAndTheCsvComeFromTheStreams()
    {
        Report report = Fixtures.AnalyzeMpeg("ogg/external-speexenc-wb.spx");
        var writer = new StringWriter();
        ReportCsvWriter.Write([report], writer);

        Assert.Equal("external-speexenc-wb.spx,Ogg,1,Speex wideband,lossy,1.500,24000,0,28.0,16000,Mono,mono (front center),speexenc 1.2.1,High,,,,,,,,,Vorbis Comment,0,0,0,false,,false,,,,,,,,,,,,,0,,,,,,,,,,,,,,,,",
            writer.ToString().Split("\r\n")[1]);

        ReportSummary chained = ReportSummary.From(Fixtures.AnalyzeMpeg("ogg/external-chained.spx"));
        Assert.Equal((2, "Speex narrowband", "speexenc 1.2.1"), (chained.Streams, chained.Codec, chained.Encoder));
        Assert.Equal(1.5 + (23857 / 16000.0), chained.Duration!.Value, 9);
    }

    // Vorbis and Opus name their codec, encoder and channel layout in the summary; Opus always
    // decodes at 48 kHz, whatever the input's rate (44100 Hz here), which its header keeps apart.
    [Fact]
    public void VorbisAndOpusSummariesComeFromTheirStreams()
    {
        Report[] reports = [.. new[] { "external-oggenc-51.ogg", "external-opusenc-cvbr.opus", "external-ffmpeg-opus.opus" }.Select(n => Fixtures.AnalyzeMpeg("ogg/" + n))];
        var writer = new StringWriter();
        ReportCsvWriter.Write(reports, writer);
        string[] lines = writer.ToString().Split("\r\n");

        Assert.Equal("external-oggenc-51.ogg,Ogg,1,Vorbis,lossy,1.000,48000,0,113.8,48000,5.1,\"5.1 (front left, front center, front right, back left, back right, LFE)\",libvorbis 1.3.7,High,,,,,,,,,Vorbis Comment,0,0,0,false,,false,,,,,,,,,,,,,0,,,,,,,,,,,,,,,,", lines[1]);
        Assert.StartsWith("external-opusenc-cvbr.opus,Ogg,1,Opus,lossy,1.500,72000,", lines[2], StringComparison.Ordinal);
        Assert.EndsWith(",48000,Joint stereo,\"stereo (front left, front right)\",libopus 1.4,Medium,opusenc 0.2,Low,,,,,,,Vorbis Comment,0,0,0,false,,false,,,,,,,,,,,,,1,,,,,,,,,,,,,,,,", lines[2], StringComparison.Ordinal);
        Assert.EndsWith(",48000,Joint stereo,\"stereo (front left, front right)\",FFmpeg (Lavc60.31.102 opus),Medium,FFmpeg (Lavf60.16.100),Low,,,,,,,Vorbis Comment,0,0,0,false,,false,,,,,,,,,,,,,1,,,,,,,,,,,,,,,,", lines[3], StringComparison.Ordinal);
        Node head = reports[1].Root.Children.Single().Children.Single(c => c.Name == "Logical Stream").Children.Single(c => c.Name == "Opus Head");
        Assert.Equal("44100 Hz", Fixtures.Plain(head.Children.Single(c => c.Name == "Input Sample Rate").Value?.ToString()));
        Assert.False(reports[2].Streams.Single().IsVbr);
    }

    // Streams multiplexed in one link play at the same time, so the summary counts the longer of them; the links of a chain follow one
    // another and add up. The first file holds two Speex streams of 0.59 s each.
    [Fact]
    public void TheStreamsOfOneLinkPlayTogetherAndThoseOfAChainFollowEachOther()
    {
        Report together = Fixtures.AnalyzeMpeg("ogg/multiplexed.ogg");
        Assert.Equal(2, together.Streams.Count);
        Assert.All(together.Streams, s => Assert.Equal(1, s.PlaybackGroup));
        ReportSummary summary = ReportSummary.From(together);
        Assert.Equal(together.Streams.Max(s => s.Duration), summary.Duration);
        Assert.Equal(together.Streams.MaxBy(s => s.Duration)!.Samples, summary.Samples);
        Assert.True(summary.Duration < 0.7, $"{summary.Duration} s");

        Report chain = Fixtures.AnalyzeMpeg("ogg/chained.ogg");
        Assert.Equal([1, 2], chain.Streams.Select(s => s.PlaybackGroup));
        Assert.Equal(chain.Streams.Sum(s => s.Duration), ReportSummary.From(chain).Duration);
        Assert.Equal(chain.Streams.Sum(s => s.Samples), ReportSummary.From(chain).Samples);

        // A serial number used again in the next link does not join the two streams.
        Report apart = Fixtures.AnalyzeMpeg("ogg/chained-same-serial.ogg");
        Assert.Equal([1, 2], apart.Streams.Select(s => s.PlaybackGroup));
    }

    // Two files of one serial number joined, the second without its header pages and first audio page (zero bytes in their place): from its
    // first page on it is a stream of its own, without a known codec, and nothing of it is measured under the first one's headers.
    [Theory]
    [InlineData("external-aotuv-b5.7-q5.ogg", "external-oggenc-q10.ogg")]
    [InlineData("external-opusenc-varied-24-4-hard-cbr.opus", "external-libopus-mono-silk-wb-level-steps.opus")]
    public void AJoinedStreamWithoutItsFirstPagesIsNotReadAsTheOneBefore(string first, string second)
    {
        byte[] a = File.ReadAllBytes(OggFixture(first));
        List<byte[]> b = SplitPages(File.ReadAllBytes(OggFixture(second)));
        uint serial = BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(14));
        int audio = b.FindIndex(p => BinaryPrimitives.ReadInt64LittleEndian(p.AsSpan(6)) > 0);
        byte[] joined = [.. a, .. new byte[b.Take(audio + 1).Sum(p => p.Length)], .. b.Skip(audio + 1).SelectMany(p => WithSerial(p, serial))];

        Report alone = Analyzer.CreateDefault().Analyze(first, new MemoryStream(a), Measure);
        Report report = Analyzer.CreateDefault().Analyze(first, new MemoryStream(joined), Measure);

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal(Assert.Single(alone.Streams).Samples, stream.Samples);
        Assert.Equal(Assert.Single(alone.Streams).Measurements!.Samples, stream.Measurements!.Samples);
        Assert.Contains("start again", report.Findings.Single(f => f.Code == "ogg.bos-missing").Message, StringComparison.Ordinal);
        Assert.Equal(2, report.Root.Children.Single().Children.Count(c => c.Name == "Logical Stream"));
    }

    // What moves or spoils pages of one stream starts no stream again: the page sequence number and the granule position of a page must both go
    // back to values the stream neither held nor skipped, and a later page must go on from them.
    [Theory]
    [InlineData("a lost stretch", 0, 1, 2, 3, 7, 8, 9)]
    [InlineData("a start cut off", 5, 6, 7, 8, 9)]
    [InlineData("a page moved later", 0, 1, 2, 4, 5, 6, 3, 7, 8, 9)]
    [InlineData("two pages swapped", 0, 1, 2, 4, 3, 5, 6, 7, 8, 9)]
    [InlineData("a stretch moved later", 0, 1, 2, 6, 7, 8, 3, 4, 5, 9)]
    [InlineData("a stretch repeated", 0, 1, 2, 3, 4, 5, 3, 4, 5, 6, 7, 8, 9)]
    public void MovedRepeatedAndLostPagesStartNoStreamAgain(string what, params int[] order)
    {
        List<byte[]> pages = SplitPages(Numbered(10).Bytes);

        Report report = Analyzer.CreateDefault().Analyze(what, new MemoryStream([.. order.SelectMany(i => pages[i])]));

        Assert.DoesNotContain(report.Findings, f => f.Code == "ogg.bos-missing" && f.Message.Contains("start again", StringComparison.Ordinal));
        Assert.Single(report.Root.Children.Single().Children, c => c.Name == "Logical Stream");
    }

    // Two whole pages of another file under the same serial number, inside a stream: the pages after them are the stream's again.
    [Fact]
    public void PagesThatGoOnFromTheStreamBeforeARestartReturnToIt()
    {
        byte[] a = File.ReadAllBytes(OggFixture("external-opusenc-varied-24-4-hard-cbr.opus"));
        List<byte[]> pages = SplitPages(a);
        uint serial = BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(14));
        List<byte[]> foreign = SplitPages(File.ReadAllBytes(OggFixture("external-opusenc-bandlimited-speech-24-4-hard-cbr.opus")));
        byte[] crossed = [.. pages.Take(9).SelectMany(p => p), .. WithSerial(foreign[3], serial), .. WithSerial(foreign[4], serial), .. pages.Skip(9).SelectMany(p => p)];

        StreamInfo alone = Analyzer.CreateDefault().Analyze("x.opus", new MemoryStream(a), Measure).Streams[0];
        StreamInfo stream = Analyzer.CreateDefault().Analyze("x.opus", new MemoryStream(crossed), Measure).Streams[0];

        Assert.InRange(stream.Measurements!.Samples, alone.Measurements!.Samples * 9 / 10, alone.Measurements.Samples);
        Report report = Analyzer.CreateDefault().Analyze("x.opus", new MemoryStream(crossed));
        Assert.Contains("goes on after them", report.Findings.Single(f => f.Code == "ogg.bos-missing").Message, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Findings, f => f.Code == "ogg.eos-missing");
    }

    // One page of another file with a later number becomes the stream's newest page: the stream's own pages after it still go on from each
    // other, and start nothing.
    [Fact]
    public void AForeignPageWithALaterNumberStartsNoStream()
    {
        byte[] a = File.ReadAllBytes(OggFixture("external-opusenc-varied-24-4-hard-cbr.opus"));
        List<byte[]> pages = SplitPages(a);
        uint serial = BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(14));
        byte[] foreign = SplitPages(File.ReadAllBytes(OggFixture("external-opusenc-bandlimited-speech-24-4-hard-cbr.opus")))[3];
        byte[] later = Patched(Renumbered(WithSerial(foreign, serial), 9), 6, 3_000_000);
        byte[] crossed = [.. pages.Take(5).SelectMany(p => p), .. later, .. pages.Skip(5).SelectMany(p => p)];

        Report report = Analyzer.CreateDefault().Analyze("x.opus", new MemoryStream(crossed), Measure);

        Assert.InRange(report.Streams[0].Measurements!.Samples, 600_000, 672_000);
        Assert.DoesNotContain(report.Findings, f => f.Code == "ogg.bos-missing");
    }

    [Fact]
    public void AStreamStartsAgainOnlyWhereBothNumbersGoBackAndTheNextPageGoesOn()
    {
        List<byte[]> pages = SplitPages(Numbered(10).Bytes);
        static int Streams(IEnumerable<byte[]> pages) => Analyzer.CreateDefault().Analyze("x.ogg", new MemoryStream([.. pages.SelectMany(p => p)]))
            .Root.Children.Single().Children.Count(c => c.Name == "Logical Stream");

        // Pages 0 to 9, then a second file's pages from its third on.
        Assert.Equal(2, Streams([.. pages, .. SplitPages(Numbered(6).Bytes).Skip(2)]));
        // The same with the sequence numbers wrapping from the largest one to 0 on the way: nothing goes back.
        Assert.Equal(1, Streams(pages.Select((p, i) => Renumbered(p, unchecked(uint.MaxValue - 4 + (uint)i)))));
        // A page no packet ends on is not one the stream skipped, so the number after it can start again.
        Assert.Equal(2, Streams([.. SplitPages(Numbered(10, unended: 5).Bytes), .. SplitPages(Numbered(8).Bytes).Skip(5)]));
        // The second file's next page is damaged: the one after it confirms the restart.
        List<byte[]> second = SplitPages(Numbered(5).Bytes);
        second[3][^1] ^= 1;
        Assert.Equal(2, Streams([.. pages, .. second.Skip(2)]));
        // One page whose numbers say it, with no page going on from them.
        Assert.Equal(1, Streams([.. pages.Take(8), Renumbered(SplitPages(Numbered(6).Bytes)[2], 2), pages[8], pages[9]]));
        // A second file longer than the first by the time its first whole page comes has a granule position that goes on: not told apart.
        Assert.Equal(1, Streams([.. pages.Take(3), .. SplitPages(Numbered(10).Bytes).Skip(3).Select((p, i) => Renumbered(p, (uint)i + 1))]));
    }

    // 200 streams in turn whose pages all go back and are never confirmed: each look ahead passes the 199 others, so the budget runs out long
    // before the end, and the restart there is no longer looked for.
    [Fact]
    public void LookingAheadForARestartIsBoundedByTheSizeOfTheFile()
    {
        const int Count = 200;
        var builder = new OggBuilder();
        for (int round = 0; round < 40; round++)
        {
            for (uint serial = 1; serial <= Count; serial++)
            {
                byte[] page = new OggBuilder().Page(serial, round == 0 ? 1000 : 0, (byte)(round == 0 ? 2 : 0), "CELT    "u8.ToArray()).Bytes;
                builder.Raw(Renumbered(page, round == 0 ? 100 : (uint)(50 - round)));
            }
        }

        byte[] restart = new OggBuilder().Page(1, 160, 0, new byte[100]).Page(1, 320, 0, new byte[100]).Bytes;
        foreach ((byte[] page, int i) in SplitPages(restart).Select((p, i) => (p, i)))
        {
            builder.Raw(Renumbered(page, (uint)(i + 2)));
        }

        Report report = Analyzer.CreateDefault().Analyze("x.ogg", new MemoryStream(builder.Bytes));

        Assert.DoesNotContain(report.Findings, f => f.Code == "ogg.bos-missing" && f.Message.Contains("start again", StringComparison.Ordinal));
    }

    [Fact]
    public void AStreamWhoseCodecIsUnknownDoesNotStartAgain()
    {
        var builder = new OggBuilder();
        for (int i = 0; i < 10; i++)
        {
            builder.Page(7, i * 160, (byte)(i == 0 ? 2 : 0), [(byte)i]);
        }

        List<byte[]> pages = SplitPages(builder.Bytes);
        byte[] file = [.. pages.SelectMany(p => p), .. pages.Skip(2).Take(3).SelectMany(p => Patched(p, 6, 100))];

        Report report = Analyzer.CreateDefault().Analyze("x.ogg", new MemoryStream(file));

        Assert.Single(report.Root.Children.Single().Children, c => c.Name == "Logical Stream");
    }

    // A stream whose own granule positions go back from its sixth page on: pages that arrive out of place in it start nothing.
    [Fact]
    public void AStreamWhoseGranulePositionsGoBackByThemselvesDoesNotStartAgain()
    {
        var builder = new OggBuilder();
        for (int i = 0; i < 10; i++)
        {
            builder.Page(7, i < 5 ? i * 160 : (i * 160) - 700, (byte)(i == 0 ? 2 : 0), i == 0 ? "CELT    "u8.ToArray() : [(byte)i]);
        }

        byte[] file = [.. builder.Bytes, .. SplitPages(Numbered(6).Bytes).Skip(2).SelectMany(p => p)];

        Report report = Analyzer.CreateDefault().Analyze("x.ogg", new MemoryStream(file));

        Assert.Single(report.Root.Children.Single().Children, c => c.Name == "Logical Stream");
    }

    private static readonly AnalysisOptions Measure = new() { Decoding = new DecodeOptions { Measure = new MeasureOptions { Include = MeasurementSets.All } } };

    // Pages of one packet each, sequence numbers from 0 and granule positions 160 apart, under one serial number.
    private static OggBuilder Numbered(int count, int unended = -1)
    {
        var builder = new OggBuilder();
        for (int i = 0; i < count; i++)
        {
            builder.Page(7, i == unended ? -1 : i * 160, (byte)(i == 0 ? 2 : 0), i == 0 ? "CELT    "u8.ToArray() : [(byte)i, (byte)count]);
        }

        return builder;
    }

    private static List<byte[]> SplitPages(byte[] data)
    {
        var pages = new List<byte[]>();
        for (int at = 0; at < data.Length;)
        {
            int length = 27 + data[at + 26];
            for (int i = 0; i < data[at + 26]; i++)
            {
                length += data[at + 27 + i];
            }

            pages.Add(data[at..(at + length)]);
            at += length;
        }

        return pages;
    }

    private static byte[] WithSerial(byte[] page, uint serial) => Patched(page, 14, serial);

    private static byte[] Renumbered(byte[] page, uint sequence) => Patched(page, 18, sequence);

    private static byte[] Patched(byte[] page, int at, uint value)
    {
        byte[] patched = [.. page];
        BinaryPrimitives.WriteUInt32LittleEndian(patched.AsSpan(at), value);
        patched.AsSpan(22, 4).Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(patched.AsSpan(22), OggBuilder.Crc(patched));
        return patched;
    }

    // Pages of streams past the analyzer's limit are recorded, with their segment tables, and their nodes say why their packets are not read.
    [Fact]
    public void PagesOfStreamsPastTheLimitKeepTheirSegmentTables()
    {
        var builder = new OggBuilder();
        for (uint serial = 1; serial <= 4_300; serial++)
        {
            builder.Page(serial, 0, 2, [0xAB], [1, 2, 3]);
        }

        Report report = Analyzer.CreateDefault().Analyze("many.ogg", new MemoryStream(builder.Bytes));

        Finding finding = report.Findings.Single(f => f.Code == "ogg.too-many-streams");
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Contains("analyzer's limit", finding.Message, StringComparison.Ordinal);
        Node pages = report.Root.Children.Single().Children.Single(c => c.Name == "Pages");
        Node last = pages.Children[^1];
        Assert.EndsWith("stream not followed", last.Value?.ToString(), StringComparison.Ordinal);
        Node table = last.Children.Single(c => c.Name == "Segment Table");
        Assert.Equal(["1 byte", "3 bytes"], table.Children.Select(c => c.Value?.ToString()));
        Node body = last.Children.Single(c => c.Name == "Body");
        Assert.Contains("past the number of streams", body.Description, StringComparison.Ordinal);
        Assert.Equal(1, report.Findings.Count(f => f.Code == "ogg.too-many-streams"));
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));

        // One page past the limit reads in the singular.
        var one = new OggBuilder();
        for (uint serial = 1; serial <= 4_111; serial++)
        {
            one.Page(serial, 0, 2, [0xAB]);
        }

        string message = Analyzer.CreateDefault().Analyze("one.ogg", new MemoryStream(one.Bytes)).Findings.Single(f => f.Code == "ogg.too-many-streams").Message;
        Assert.StartsWith("1 page of logical streams past", message, StringComparison.Ordinal);
        Assert.Contains(" is not followed", message, StringComparison.Ordinal);
    }

    // Scans of files of small pages read each stretch once: a read per page, as a side buffer for small reads once made, would be 16,000 or more.
    [Fact]
    public void ReadsOfSmallPagesFollowTheWindow()
    {
        var builder = new OggBuilder();
        byte[] packet = new byte[223];
        for (int i = 0; i < 16_000; i++)
        {
            builder.Page(1, i, (byte)(i == 0 ? 2 : i == 15_999 ? 4 : 0), packet);
        }

        var stream = new CountingStream(builder.Bytes);
        Report report = new Analyzer(DefaultParsers.Tags, [new OggParser()], DefaultParsers.Codecs).Analyze("small.ogg", stream);

        Assert.DoesNotContain(report.Findings, f => f.Severity >= Severity.Warning && f.Code.StartsWith("ogg.", StringComparison.Ordinal) && f.Code != "ogg.granule-without-packet");
        // About 4 MB is 16 windows of 256 KiB, read a few times over (sniffing, the declared end, the scan, the packets): 84 reads.
        Assert.True(stream.Reads < 150, $"{stream.Reads} reads for {builder.Length} bytes");
    }

    private sealed class CountingStream(byte[] data) : MemoryStream(data)
    {
        public int Reads { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            return base.Read(buffer);
        }
    }

    [Fact]
    public void CancelingMidFileStopsTheAnalysis()
    {
        byte[] file = File.ReadAllBytes(OggFixture("external-speexenc-wb.spx"));
        byte[] chain = [.. Enumerable.Repeat(file, 400).SelectMany(b => b)];
        using var cancellation = new CancellationTokenSource();
        var progress = new SyncProgress(value =>
        {
            if (value >= chain.Length / 2)
            {
                cancellation.Cancel();
            }
        });

        Assert.Throws<OperationCanceledException>(() => Analyzer.CreateDefault().Analyze(
            "chain.spx", new MemoryStream(chain), new AnalysisOptions { CancellationToken = cancellation.Token, BytesRead = progress }));
    }

    // The segment tables of the pages fill the record store's blocks (4,096 bytes, doubling to 64 KiB)
    // exactly; the end-of-stream page has no segments, so its table is an empty item added to a
    // full block.
    [Fact]
    public void ASegmentLessPageAfterAFullStoreBlockIsParsed()
    {
        byte[] head = [.. "OpusHead"u8, 1, 1, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        byte[] tags = [.. "OpusTags"u8, 8, 0, 0, 0, .. "Encspect"u8, 0, 0, 0, 0];
        var builder = new OggBuilder()
            .Segments(7, 0, 2, [(byte)head.Length], head)
            .Segments(7, 0, 0, [(byte)tags.Length], tags);
        int used = 2;
        long granule = 0;
        foreach (int target in new[] { 4096, 4096 + 8192, 4096 + 8192 + 16384, 4096 + 8192 + 16384 + 32768, 4096 + 8192 + 16384 + 32768 + 65536 })
        {
            while (used < target)
            {
                int count = Math.Min(255, target - used);
                granule += 960;
                builder.Segments(7, granule, 0, [.. Enumerable.Repeat((byte)1, count)], [.. Enumerable.Repeat((byte)0xF8, count)]);
                used += count;
            }
        }

        builder.Segments(7, granule, 4, [], []);

        Report report = Analyzer.CreateDefault().Analyze("full-block.opus", new MemoryStream(builder.Bytes));

        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Node stream = report.Root.Children.Single().Children.Single(c => c.Name == "Logical Stream");
        Assert.Equal("True", stream.Children.Single(c => c.Name == "HasEndOfStream").Value?.ToString(), ignoreCase: true);
    }

    [Fact]
    public void ManyStreamsAndLinksStayShallow()
    {
        var builder = new OggBuilder();
        for (uint link = 0; link < 2000; link++)
        {
            builder.Page(link, 0, 2 | 4, OggBuilder.SpeexHeader(8000, 0)[..40]);
        }

        Report report = Analyzer.CreateDefault().Analyze("links.ogg", new MemoryStream(builder.Bytes));
        Node ogg = report.Root.Children.Single();
        Assert.Equal(2000, ogg.Children.Count(c => c.Name == "Logical Stream"));
        Assert.Equal("2000", ogg.Children.Last(c => c.Name == "Logical Stream").Children.Single(c => c.Name == "Chain Link").Value?.ToString());
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "parse.too-deep");
    }

    public static TheoryData<string> FuzzFindings()
    {
        var data = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(Fixtures.FixtureDirectory, "ogg", "fuzz"), "*.bin").Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(path));
        }

        return data;
    }

    // Inputs the fuzzer found, each a hang or a parser exception before its fix: a Speex header
    // with two billion frames per packet once made the per-second series count centuries, and a
    // Vorbis setup header cut inside a codebook's multiplicands left that node outside its group.
    [Theory]
    [MemberData(nameof(FuzzFindings))]
    public async Task FuzzFindingsAreAnalyzedQuickly(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ogg", "fuzz", name));
        Task<Report> work = Task.Run(() => Analyzer.CreateDefault().Analyze(name, new MemoryStream(data)));
        Assert.True(await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(20))) == work, $"{name} took longer than 20 s.");

        Report report = await work;
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed");
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
        TestFiles.CheckInsideParents(report.Root);
    }

    private static int[] Indexes(List<MappedBytes> packets, Func<MappedBytes, bool> predicate) =>
        [.. packets.Select((p, i) => (p, i)).Where(x => predicate(x.p)).Select(x => x.i)];

    private static byte[] Id3v1()
    {
        byte[] tag = new byte[128];
        "TAGTitle"u8.CopyTo(tag);
        return tag;
    }

    // Keeps the packets an Ogg stream hands over, under a codec ID.
    private sealed class RecordingCodec(string id) : ICodecParser
    {
        public List<MappedBytes> Packets { get; } = [];

        public string Id => id;

        public void Parse(CodecContext context) => Packets.AddRange(context.Packets!);
    }

    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
