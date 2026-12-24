using Encspect.Core;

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
}
