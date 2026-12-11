using Encspect.Core;
using Encspect.Formats.Wav;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wav;

// The PCM codec parser's processor claims. No production container hands it two (processor claims come from fact chunk text, which no container that routes PCM reads), so a test container does.
public class PcmClaimTests
{
    private sealed class Container : IFormatParser
    {
        public string Name => "claims";

        public SniffResult Sniff(SniffContext context) => new(100, context.Reader.Start);

        public void Parse(ParseContext context)
        {
            Node node = context.Root.Add(new Node("Samples", context.Reader.Start, context.Reader.Length));
            EncoderClaim[] claims =
            [
                new("lossyWAV 1.4.2", node, "first fact chunk", ClaimRole.Processor) { Confidence = Confidence.High },
                new("other processor", node, "second fact chunk", ClaimRole.Processor) { Confidence = Confidence.Medium },
            ];
            var coding = new PcmCoding { Encoding = PcmEncoding.SignedInteger, IsBigEndian = false, ContainerBits = 16, SampleRate = 44100 };
            var configuration = new CodecConfiguration(new MappedBytes(Array.Empty<byte>(), 0), node)
            {
                Pcm = coding,
                Format = new AudioFormat(1, 2, 44100, 176400, 4, 16),
                DataBytes = context.Reader.Length,
                Claims = claims,
            };
            context.ParsePackets(PcmCodecParser.CodecId, node, [MappedBytes.Read(context.Reader, [new ByteRange(context.Reader.Start, context.Reader.Length)])], configuration);
        }
    }

    [Fact]
    public void ADifferingProcessorClaimIsReported()
    {
        Report report = new Analyzer([], [new Container()], [new PcmCodecParser()]).Analyze("claims.bin", new MemoryStream(new byte[400]));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "pcm.processor-claim-differs");
        Assert.NotNull(finding.Path);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed");
    }
}
