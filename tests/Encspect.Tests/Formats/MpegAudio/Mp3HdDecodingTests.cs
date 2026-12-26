using System.Security.Cryptography;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The decoder of mp3HD (docs/design/mp3hd.md, "Encodes of our own signals"): the acceptance test is bit-exact or failed.
public class Mp3HdDecodingTests
{
    // The delay of the transforms, in samples at the start of the decoder's output.
    private const int Delay = 961;

    public static TheoryData<string> Encodes => Mp3HdDataTests.Encodes;

    [Theory]
    [MemberData(nameof(Encodes))]
    public void An_encode_restores_the_samples_of_its_source(string name)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd", name);
        var sink = new CollectingSink();
        using FileStream stream = File.OpenRead(path);

        Report report = Analyzer.CreateDefault().Analyze(name, stream, new AnalysisOptions { Decoding = new DecodeOptions { Output = sink.Declare } });

        StreamInfo info = Assert.Single(report.Streams);
        Assert.Equal(("mp3HD", CodingClass.Lossless, 16), (info.Codec, info.CodingClass, info.BitsPerSample));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(path, ".expected.json")));
        byte[] written = sink.Bytes();
        int frame = 2 * info.Channels;
        byte[] original = written[(Delay * frame)..(int)((Delay + info.Samples) * frame)];
        Assert.Equal(manifest.RootElement.GetProperty("source_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(original)));
        Assert.DoesNotContain(report.Findings, f => f.Code == "parse.failed" || f.Code.StartsWith("decode.", StringComparison.Ordinal));
    }

    private sealed class CollectingSink : IPcmSink
    {
        private readonly MemoryStream _written = new();
        private int _bits;

        public IPcmSink Declare(DecodedStream stream)
        {
            _bits = stream.Format.BitsPerSample;
            return this;
        }

        public void Write(PcmBlock block)
        {
            var buffer = new byte[CanonicalPcm.ByteCount(block, _bits)];
            CanonicalPcm.Write(block, _bits, buffer);
            _written.Write(buffer);
        }

        public void End(long samples)
        {
        }

        public byte[] Bytes() => _written.ToArray();
    }
}
