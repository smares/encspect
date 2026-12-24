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
    public void The_lossless_data_are_named_sized_and_not_decoded(string name, int bytes)
    {
        Report report = Fixtures.AnalyzeMpeg($"mpeg-audio/mp3hd/external-mp3hd-{name}.mp3");

        Node frame = report.Root.Children.First(c => c.Name == "ID3v2").Children.Single(c => c.Name == "XHD3");
        Assert.Equal("mp3HD lossless data (not decoded)", frame.Value!.ToString());
        Assert.Equal(bytes, frame.Children.Single(c => c.Name == "Lossless Data").Value!.AsInteger());
        Finding finding = Assert.Single(report.Findings, f => f.Code == "mp3hd.lossless-data");
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Contains("which is lossy", finding.Message);
        Assert.Equal("MPEG-1 Layer III", Assert.Single(report.Streams).Codec);
        Assert.Equal(CodingClass.Lossy, report.Streams[0].CodingClass);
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

        Assert.Contains("1000 bytes in 50 ID3v2 XHD3 frames", Assert.Single(report.Findings, f => f.Code == "mp3hd.lossless-data").Message);
    }

    private static byte[] Audio => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/layer3/mp3-surround-signature.mp3"));

    // An ID3v2.4 XHD3 frame.
    private static byte[] Frame(byte[] data) => [.. "XHD3"u8, 0, 0, (byte)(data.Length >> 7), (byte)(data.Length & 0x7F), 0, 0, .. data];

    private static byte[] Tag(byte version, byte[] frames) =>
        [.. "ID3"u8, version, 0, 0, 0, (byte)(frames.Length >> 14 & 0x7F), (byte)(frames.Length >> 7 & 0x7F), (byte)(frames.Length & 0x7F), .. frames];

    private static Report Tagged(byte[] tag, byte[] audio) => Analyzer.CreateDefault().Analyze("tagged.mp3", new MemoryStream([.. tag, .. audio]));
}
