using System.IO.Compression;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// mp3HD, named and sized (docs/design/mp3hd.md): the encoder's files, whose ID3v2.4 tag holds the frame XHD3 before the MP3 stream.
public class Mp3HdTests
{
    [Theory]
    [InlineData("st44-cbr128", 111566)]
    [InlineData("mo48-cbr64", 61228)]
    [InlineData("st44-title", 111566)]
    public void The_lossless_data_are_named_sized_and_decoded(string name, int bytes)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3hd/external-mp3hd-{name}.mp3");

        Node frame = report.Root.Children.First(c => c.Name == "ID3v2").Children.Single(c => c.Name == "XHD3");
        Assert.Equal("mp3HD lossless data", frame.Value!.ToString());
        Assert.Equal(bytes, frame.Children.Single(c => c.Name == "Lossless Data").Value!.AsInteger());
        // The stream is decoded: its statistics give the sizes and bitrates.
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.lossless-data");
        Assert.Equal("mp3HD", Assert.Single(report.Streams).Codec);
        Assert.Equal(CodingClass.Lossless, report.Streams[0].CodingClass);
    }

    // A compressed frame's content inflates to any size; the share is of what the file stores.
    [Fact]
    public void The_share_is_of_the_stored_size_of_a_compressed_frame()
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(new byte[400_000]);
        }

        byte[] body = [0, 0x06, 0x1A, 0x80, .. compressed.ToArray()];
        byte[] frame = [.. "XHD3"u8, 0, 0, (byte)(body.Length >> 8), (byte)body.Length, 0, 0x80, .. body];

        Report report = Tagged(Tag(3, frame), Audio);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.lossless-data");
        Assert.Contains($"{body.Length} bytes in an ID3v2 XHD3 frame", finding.Message);
    }

    [Fact]
    public void Repeated_frames_are_one_finding_with_their_count()
    {
        byte[] frames = [.. Enumerable.Range(0, 50).SelectMany(_ => Frame(new byte[20]))];

        Report report = Tagged(Tag(4, frames), Audio);

        Assert.Contains("1000 bytes in 50 ID3v2 XHD3 frames", Fixtures.Plain(Assert.Single(report.Findings, f => f.Code == "mp3hd.lossless-data").Message));
    }

    // The encoder writes its data only for MPEG-1 Layer III; before other audio they probably belong to something else.
    [Theory]
    [InlineData("mpeg-audio/layer1/mpeg2-layer1-stereo.mp1", "MPEG-2 Layer I at")]
    [InlineData("mpeg-audio/layer2/external-mctoolame-2-1.mp2", "MPEG-1 Layer II at")]
    [InlineData("mpeg-audio/layer3/external-fhg-acm19-mpeg2.mp3", "MPEG-2 Layer III at")]
    [InlineData("mpeg-audio/mp3pro/external-audition3-mp3pro-44k-cbr64.mp3", "MPEG-2 Layer III at")]
    [InlineData("mpeg-audio/mp3v/external-plusv-32k-stereo-cbr56.mp3", "MPEG-2 Layer III at")]
    [InlineData("flac/external-11025-stereo.flac", "FLAC")]
    public void A_frame_before_audio_it_does_not_go_with_is_a_warning(string name, string audio)
    {
        Report report = AssertSameAudio(name);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.unexpected-stream");
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains($"data of 300 bytes in an ID3v2 XHD3 frame, but the file's audio is {audio}", finding.Message);
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.lossless-data");
    }

    [Theory]
    [InlineData("mpeg-audio/layer3/external-fhg-surround-cbr.mp3", "MP3 Surround")]
    [InlineData("mpeg-audio/mp3v/external-plusv-44k-full-rate.mp3", "MP3+V (PlusV)")]
    public void A_frame_before_another_extension_is_a_warning_that_no_encoder_writes_both(string name, string extension)
    {
        Report report = AssertSameAudio(name);

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.unexpected-stream");
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains($"and the audio is {extension}; no known encoder writes both", finding.Message);
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.lossless-data");
    }

    // Before the format's name read with a vowel the article is "an".
    [Fact]
    public void The_article_before_AAC_is_an()
    {
        Report report = AssertSameAudio("aac/adts/cbr.aac");

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.unexpected-stream");
        Assert.Contains(" in an AAC file", finding.Message);
    }

    // mp3HD data that do not belong leave the stream to be decoded as MP3, and so as MP3 Surround where its first frames say so.
    [Fact]
    public void MP3_Surround_behind_data_that_do_not_belong_is_decoded_as_surround()
    {
        byte[] audio = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3-surround/external-fhg-moving-voices.mp3"));

        Report report = Tagged(Tag(4, Frame(new byte[16])), audio);

        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-decoded-as-core");
        Assert.Equal(6, Assert.Single(report.Streams).ChannelLayout!.Count);
    }

    // Where the data belong, the stream is decoded from them, and no finding says it is decoded as the downmix.
    [Fact]
    public void MP3_Surround_elements_beside_mp3HD_data_that_belong_are_read_only()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3"));
        Node[] frames = Analyzer.CreateDefault().Analyze("blocks.mp3", new MemoryStream(file)).Root.Children.Single(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").ToArray();
        byte[] element = SurroundBuilder.Element();
        // At the end of each frame but the first two, where no main data lie.
        foreach (Node frame in frames.Skip(2))
        {
            element.CopyTo(file, (int)(frame.Offset + frame.Length) - element.Length - 2);
        }

        Report report = Analyzer.CreateDefault().Analyze("blocks.mp3", new MemoryStream(file));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "mpeg-audio.mp3-surround");
        Assert.Contains("decoded from its mp3HD data", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-decoded-as-core");
        Assert.Equal("mp3HD", Assert.Single(report.Streams).Codec);
    }

    // Junk between the tag and the first frame does not hide the extension.
    [Fact]
    public void Junk_before_the_first_frame_does_not_hide_another_extension()
    {
        byte[] audio = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/layer3/external-fhg-surround-cbr.mp3"));

        Report report = Tagged(Tag(4, Frame(new byte[300])), [.. Enumerable.Repeat((byte)0x55, 3000), .. audio]);

        Assert.Contains("no known encoder writes both", Assert.Single(report.Findings, f => f.Code == "mp3hd.unexpected-stream").Message);
    }

    // The size limit is the mp3HD encoder's, which writes MPEG-1 Layer III only.
    [Fact]
    public void A_tag_near_the_limit_before_other_audio_is_not_noted()
    {
        int size = 268_435_455 - 100;
        byte[] head = [.. "ID3"u8, 4, 0, 0, .. Syncsafe(size), .. "XHD3"u8, .. Syncsafe(size - 10), 0, 0];
        byte[] audio = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/layer2/external-mctoolame-2-1.mp2"));
        using var stream = new GapStream(head, size - 10, audio);

        Report report = Analyzer.CreateDefault().Analyze("long.mp2", stream);

        Assert.Single(report.Findings, f => f.Code == "mp3hd.unexpected-stream");
        Assert.DoesNotContain(report.Findings, f => f.Code == "mp3hd.tag-size-limit");
    }

    // An empty frame, a cut one and one that declares more than the tag holds change nothing about the audio.
    [Theory]
    [InlineData("mpeg-audio/layer2/external-mctoolame-2-1.mp2")]
    [InlineData("mpeg-audio/mp3pro/external-audition3-mp3pro-44k-cbr64.mp3")]
    public void Broken_frames_leave_the_audio_as_it_is(string name)
    {
        byte[] longer = [.. "XHD3"u8, 0, 0, 0x07, 0x68, 0, 0, .. new byte[300]];
        byte[] cut = Frame(new byte[300])[..100];
        foreach (byte[] frames in new[] { Frame([]), cut, longer })
        {
            Report report = AssertSameAudio(name, Tag(4, frames));

            Assert.Contains(report.Findings, f => f.Code.StartsWith("id3v2.", StringComparison.Ordinal) || f.Code == "mp3hd.unexpected-stream");
        }
    }

    // The tagged file's streams, encoder and audio figures are those of the file alone.
    private static Report AssertSameAudio(string name, byte[]? tag = null)
    {
        byte[] audio = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        Report alone = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), new MemoryStream(audio));
        byte[] tagged = [.. tag ?? Tag(4, Frame(new byte[300])), .. audio];
        Report report = Analyzer.CreateDefault().Analyze(Path.GetFileName(name), new MemoryStream(tagged));

        Assert.Equal(alone.Streams.Select(Described), report.Streams.Select(Described));
        return report;
    }

    private static string Described(StreamInfo s) =>
        $"{s.Codec}, {s.SampleRate} Hz, {s.ChannelMode}, {s.Samples} samples, {s.Duration} s, {s.AverageBitrate}, {s.CodingClass}, encoder {s.Encoder} ({s.EncoderConfidence}), "
        + string.Join("; ", s.Series.Select(x => $"{x.Name}:{x.Values.Length}"));


    private static byte[] Syncsafe(int value) => [(byte)(value >> 21 & 0x7F), (byte)(value >> 14 & 0x7F), (byte)(value >> 7 & 0x7F), (byte)(value & 0x7F)];

    // head, then gap zero bytes, then tail.
    private sealed class GapStream(byte[] head, long gap, byte[] tail) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => head.Length + gap + tail.Length;

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int done = 0;
            for (; done < count && Position < Length; done++, Position++)
            {
                long at = Position;
                buffer[offset + done] = at < head.Length ? head[at] : at < head.Length + gap ? (byte)0 : tail[at - head.Length - gap];
            }

            return done;
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? Position + offset : Length + offset;

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static byte[] Audio => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/layer3/mp3-surround-signature.mp3"));

    // An ID3v2.4 XHD3 frame.
    private static byte[] Frame(byte[] data) => [.. "XHD3"u8, 0, 0, (byte)(data.Length >> 7), (byte)(data.Length & 0x7F), 0, 0, .. data];

    private static byte[] Tag(byte version, byte[] frames) =>
        [.. "ID3"u8, version, 0, 0, 0, (byte)(frames.Length >> 14 & 0x7F), (byte)(frames.Length >> 7 & 0x7F), (byte)(frames.Length & 0x7F), .. frames];

    private static Report Tagged(byte[] tag, byte[] audio) => Analyzer.CreateDefault().Analyze("tagged.mp3", new MemoryStream([.. tag, .. audio]));
}
