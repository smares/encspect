using Encspect.Core;
using Encspect.Formats.MpegAudio;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// A chain of frames further in than the start of the data identifies a file only where its frames are well-formed: data such as the
// tables of program files holds headers that chain. A genuine stream after other data is still found, in every layer.
public class MpegWeakChainTests
{
    private static SniffResult Sniff(byte[] data) => new MpegAudioParser().Sniff(new SniffContext(new ByteReader(new MemoryStream(data)), "mpeg"));

    private static byte[] Junk(int length)
    {
        var random = new Random(length);
        return random.GetItems(Enumerable.Range(0, 255).Select(i => (byte)i).ToArray(), length);
    }

    public static TheoryData<string> Streams() =>
    [
        "mpeg1-layer1-audio-data.mp1",
        "layer2/dual-channel.mp2",
        "external-lame-mpeg2-mono.mp3",
        "external-twolame-crc-stereo.mp2",
        "layer3/main-data-overflow.mp3",
    ];

    [Theory]
    [MemberData(nameof(Streams))]
    public void AStreamAfterOtherDataIsFound(string name)
    {
        byte[] stream = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        foreach (int length in new[] { 1, 300, 100_000 })
        {
            SniffResult result = Sniff([.. Junk(length), .. stream]);
            Assert.Equal(90, result.Class);
            Assert.Equal(length, result.Offset);
        }
    }

    // All-zero frames are silence in every layer, and well-formed.
    [Theory]
    [InlineData(0xFF, 312)]
    [InlineData(0xFD, 522)]
    [InlineData(0xFB, 417)]
    public void SilentFramesAfterOtherDataAreAStream(int layerByte, int length)
    {
        var frame = new byte[length];
        (frame[0], frame[1], frame[2]) = (0xFF, (byte)layerByte, 0x90);
        SniffResult result = Sniff([.. Junk(300), .. Enumerable.Range(0, 6).SelectMany(_ => frame)]);
        Assert.Equal((90, 300L), (result.Class, result.Offset));
    }

    [Theory]
    [InlineData("unprotected-weak-chain-layer1.mp1")]
    [InlineData("unprotected-weak-chain-layer2.mp2")]
    [InlineData("unprotected-weak-chain-layer3.mp3")]
    public void FramesThatAreNotWellFormedIdentifyNothingAndAreNamed(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", name));
        SniffResult result = Sniff(data);
        Assert.Equal((SniffResult.WeakClass, "frames not well-formed"), (result.Class, result.Note));

        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(data));
        Assert.Empty(report.Streams);
        Assert.Equal(["format.unrecognized", "format.weak-candidate"], report.Findings.Select(f => f.Code));
    }

    // The same frames at the start of the data are MPEG audio, as before.
    [Fact]
    public void ChainsAtTheStartOfTheDataAreTaken()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "unprotected-weak-chain-layer1.mp1"));
        Assert.Equal(90, Sniff(data[300..]).Class);
        Assert.Equal(90, Sniff([0, 0, 0, .. data[300..]]).Class);
    }
}
