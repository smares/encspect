using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The mp3PRO decoder on the joined and damaged streams of docs/design/mp3pro.md, "What is withheld" and "Channels".
public class Mp3ProDecoderTests
{
    private const string Folder = "mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-";

    private static (Report Report, VorbisStreams.RecordingSink Sink) Decode(string name) =>
        VorbisStreams.Decode(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3")), name + ".mp3");

    [Fact]
    public void A_stereo_stream_that_turns_mono_keeps_two_channels_and_decodes_every_frame()
    {
        (Report report, VorbisStreams.RecordingSink sink) = Decode("mono-after-stereo");

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        Assert.NotEmpty(sink.Blocks);
        Assert.All(sink.Blocks, b => Assert.Equal(2, b.Channels.Length));
        Assert.Contains(sink.Blocks, b => b.Position >= 80 * 1152);
    }

    [Fact]
    public void A_failed_checksum_inside_an_after_gap_span_leaves_the_span_not_written()
    {
        (_, VorbisStreams.RecordingSink alone) = Decode("gap-span");
        (_, VorbisStreams.RecordingSink withCrc) = Decode("crc-in-gap-span");

        Assert.True(alone.Samples < 79 * 1152, "the lost frame and its span are not written");
        Assert.Equal(alone.Samples, withCrc.Samples);
        Assert.DoesNotContain(withCrc.Blocks, b => b.Position <= 41 * 1152 && b.Position + b.Channels[0].Length > 41 * 1152);
    }

    // A checksum that fails in the last frame of an after-gap span leaves the frames that depend on it written and out of the measurements, as it would without the gap.
    [Fact]
    public void A_failed_checksum_in_the_last_frame_of_an_after_gap_span_withholds_its_dependent_frames()
    {
        using var golden = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures.FixtureDirectory, Folder + "crc-at-gap-span-end.decode.json")));
        System.Text.Json.JsonElement stream = golden.RootElement.GetProperty("streams")[0];
        long afterGap = stream.GetProperty("withheldReasons").GetProperty("afterGap").GetInt64();
        long failed = stream.GetProperty("withheldReasons").GetProperty("checksumFailed").GetInt64();
        Assert.True(failed >= 30 * 1152, $"Only {failed} samples were withheld as failed after the span of {afterGap}.");
        (_, VorbisStreams.RecordingSink sink) = Decode("crc-at-gap-span-end");
        Assert.Contains(sink.Blocks, b => b.Position >= 40 * 1152);
    }

    // The core stage of the mp3PRO decoder (FrameDecoder.DecodeCore) must give, frame by frame, what MpegDecoder writes for the same frames, de-emphasis included.
    [Theory]
    [InlineData("mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3")]
    [InlineData("mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-channels-changed.mp3")]
    [InlineData("mpeg-audio/mp3pro/derived-nero-rom-mp3pro-cbr64-gap-span.mp3")]
    public void The_core_stage_equals_the_plain_decoders_output(string name) => CompareCore(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name)), name);

    [Fact]
    public void The_core_stage_applies_the_de_emphasis_the_headers_name()
    {
        string name = "mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3";
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        Report report = Analyzer.CreateDefault().Analyze("emphasis.mp3", new MemoryStream(data));
        int patched = 0;
        foreach (Node frame in report.Streams[0].Nodes.SelectMany(n => n.Children).Where(n => n.Kind == NodeKind.Frame))
        {
            data[frame.Offset + 3] |= 1;
            patched++;
        }

        Assert.True(patched > 100);

        CompareCore(data, name);
    }

    private static void CompareCore(byte[] data, string name)
    {
        var core = new Dictionary<long, float[][]>();
        Run(data, d => new Probe(core), new VorbisStreams.RecordingSink());
        var plain = new VorbisStreams.RecordingSink();
        Run(data, d => new PlainCore(), plain);

        int compared = 0;
        foreach ((long position, float[][] channels) in plain.Blocks)
        {
            if (!core.TryGetValue(position, out float[][]? expected))
            {
                continue;
            }

            Assert.Equal(channels.Length, expected.Length);
            for (int c = 0; c < channels.Length; c++)
            {
                Assert.Equal(channels[c], expected[c].AsSpan(0, channels[c].Length).ToArray());
            }

            compared++;
        }

        Assert.True(compared > 10, "the plain decoder's blocks and the core stage's frames meet at the same positions");
    }

    private static void Run(byte[] data, Func<IDecoder, IDecoder> replace, IPcmSink sink)
    {
        IEnumerable<IDecoder> decoders = DefaultParsers.Decoders.Select(d => d.Id == "mp3pro" ? replace(d) : d);
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        analyzer.Analyze("core.mp3", new MemoryStream(data), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
    }

    // The mp3PRO decoder, recording the core stage's output of each frame it writes, by position at the core's rate.
    private sealed class Probe(Dictionary<long, float[][]> core) : IDecoder
    {
        private readonly Mp3ProDecoder _pro = new();

        public string Id => "mp3pro";

        public bool DeclaresChecksums => false;

        public long WorkPerInputByte => _pro.WorkPerInputByte;

        public IFrameDecoder Open(DecodeContext context) => new Recording((Mp3ProFrameDecoder)_pro.Open(context), core);

        private sealed class Recording(Mp3ProFrameDecoder pro, Dictionary<long, float[][]> core) : IFrameDecoder
        {
            public int Decode(in CodedFrame frame)
            {
                int written = pro.Decode(frame);
                if (written > 0)
                {
                    int samples = frame.Samples / 2;
                    var planes = new float[pro.CorePlanar.Length / FrameDecoder.PlanarStride][];
                    for (int c = 0; c < planes.Length; c++)
                    {
                        planes[c] = pro.CorePlanar.AsSpan(c * FrameDecoder.PlanarStride, samples).ToArray();
                    }

                    core[frame.FirstSample / 2] = planes;
                }

                return written;
            }

            public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => pro.Finish(end);
        }
    }

    // MpegDecoder over the same frames at the core's positions, in place of the mp3PRO decoder.
    private sealed class PlainCore : IDecoder
    {
        private readonly MpegDecoder _plain = new();

        public string Id => "mp3pro";

        public bool DeclaresChecksums => false;

        public long WorkPerInputByte => _plain.WorkPerInputByte;

        public IFrameDecoder Open(DecodeContext context) => new Halved(_plain.Open(context));

        private sealed class Halved(IFrameDecoder inner) : IFrameDecoder
        {
            public int Decode(in CodedFrame frame) => 2 * inner.Decode(frame with { FirstSample = frame.FirstSample / 2, Samples = frame.Samples / 2 });

            public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => inner.Finish(end);
        }
    }
}
