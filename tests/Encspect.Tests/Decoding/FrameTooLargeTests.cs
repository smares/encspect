using Encspect.Core;
using Encspect.Formats.Ac3;
using Encspect.Formats.Ac3.Decoding;

namespace Encspect.Tests.Decoding;

// A decoder is handed a unit the parser did not walk into lent buffers (a unit whose records would need more values than the host lends, 2^24 over all channels): it writes nothing,
// reports decode.frame-too-large and takes the unit after it as following a loss. No committed input is large enough to make the host lend nothing, so the decoder is opened directly.
public class FrameTooLargeTests
{
    [Fact]
    public void AnAc3UnitThatWasNotWalkedIsNotDecodedAndIsReported()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ac3", "external-ffmpeg-stereo-192k.ac3"));
        int length = SyncFrame.Read(data).FrameLength;
        var findings = new List<(string Code, int Count)>();
        var setup = new DecodeSetup { Stream = new Node("Stream", 0, length), Channels = 2, BitsPerSample = 16, Configuration = new MappedBytes(data.AsMemory(0, length), 0) };
        var context = new DecodeContext(setup, CancellationToken.None, (_, code, _, _, count) => findings.Add((code, count)), _ => throw new InvalidOperationException("No output is declared."), _ => { });
        IFrameDecoder decoder = new Ac3Decoder().Open(context);

        int samples = decoder.Decode(new CodedFrame(new MappedBytes(data.AsMemory(0, length), 0), "Frame", 0, 1536) { IsWalked = false });

        Assert.Equal(0, samples);
        Assert.Equal("decode.frame-too-large", Assert.Single(findings).Code);
    }
}
