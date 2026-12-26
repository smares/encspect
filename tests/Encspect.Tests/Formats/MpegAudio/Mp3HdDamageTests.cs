using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.MpegAudio;

// Damage at every unit of mp3HD encodes (docs/design/mp3hd.md, "Damage"): every sample that the measurements keep equals that of the undamaged decode within
// 4 LSB of 16 bits, and the samples left out are counted. A unit is one MP3 frame with its lossless frame.
public class Mp3HdDamageTests(ITestOutputHelper output)
{
    private const int Bound = 4;
    private const int Unit = 1152;

    // The samples of the decoder's output before the first of the original (mpeg-audio.md): the measurements start there and end with the header's count.
    private const int Delay = 961;

    private static readonly string[] Sources =
    [
        "external-mp3hd-clicks-st44-cbr128.mp3", "external-mp3hd-chord-st48-vbr2.mp3", "external-mp3hd-chord-mo32-cbr64.mp3", "external-mp3hd-sparse-5s-st44.mp3",
        "external-mp3hd-tone-st44-cbr320.mp3", "external-mp3hd-noise-st44-cbr128.mp3",
    ];

    public static TheoryData<string, string> Cases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (string source in Sources)
            {
                foreach (string damage in new[] { "lossless flipped", "lossless zeroed", "lossless zeroed over several", "main data flipped", "side info flipped", "header flipped", "two headers flipped", "bytes inserted", "frame zeroed", "frames zeroed over several", "frame removed", "frame doubled", "cut" })
                {
                    data.Add(source, damage);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Only_samples_close_to_the_undamaged_decode_are_measured(string source, string damage)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd", source));
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(file));
        Node[] lossless = Nodes(probe.Root, "Lossless Frames").SelectMany(n => n.Children).Where(n => n.Name == "Lossless Frame").ToArray();
        Node[] mp3 = Nodes(probe.Root, "MPEG Audio").SelectMany(n => n.Children).Where(n => n.Name == "Frame").ToArray();
        (Dictionary<long, int[]> expected, _, _) = Decode(file);
        long end = Delay + probe.Streams[0].Samples;
        bool isLossless = damage.StartsWith("lossless", StringComparison.Ordinal);
        long wrong = 0;
        var leftOut = new List<long>();
        Node[] frames = isLossless ? lossless : mp3;
        int units = frames.Length;

        // The first frame of the list is the information frame. The long source is damaged at every seventh unit, which keeps the test's time down.
        for (int i = isLossless ? 0 : 1; i < units; i += units > 100 ? 7 : 1)
        {
            byte[] damaged = Damage(file, damage, frames, i);
            (Dictionary<long, int[]> actual, List<(long First, long Samples)> spans, string[] findings) = Decode(damaged);
            Assert.DoesNotContain(findings, code => code is "parse.failed" or "decode.failed" or "measure.failed");

            // One damaged place does not make the data another encode's. A frame removed or doubled without lost sync renumbers nothing, bytes inserted before
            // most of the stream move the numbers after them, and a cut stream has nothing past the cut: there they can.
            if (damage is not ("frame removed" or "frame doubled" or "bytes inserted" or "cut"))
            {
                Assert.DoesNotContain("mp3hd.data-mismatch", findings);
            }

            if (actual.Count == 0)
            {
                output.WriteLine($"unit {i}: not decoded as mp3HD");
                continue;
            }

            long first = long.MaxValue;
            long off = 0;
            foreach ((long position, int[] samples) in actual.Where(p => p.Key >= Delay && p.Key < end))
            {
                if (!spans.Any(s => position >= s.First && position < s.First + s.Samples)
                    && (!expected.TryGetValue(position, out int[]? want) || samples.Zip(want).Any(p => Math.Abs(p.First - p.Second) > Bound)))
                {
                    off++;
                    first = Math.Min(first, position);
                }
            }

            // Damage that neither a check nor a finding about the data shows is outside what can be left out (docs/design/mp3hd.md, "Damage"). A sample beyond
            // 16 bits can show it only after some of the wrong ones are written.
            if (off > 0 && findings.Any(code => code.StartsWith("mp3hd.", StringComparison.Ordinal) && code != "mp3hd.sample-out-of-range"))
            {
                output.WriteLine($"unit {i}: {off} samples measured wrong from {first}");
                wrong += off;
            }

            leftOut.Add(expected.Keys.LongCount(p => !actual.ContainsKey(p) || spans.Any(s => p >= s.First && p < s.First + s.Samples)));
        }

        output.WriteLine($"left out of {expected.Count}: least {leftOut.Min()}, average {leftOut.Average():F0}, most {leftOut.Max()}");
        Assert.Equal(0, wrong);
    }

    private static byte[] Damage(byte[] file, string damage, Node[] frames, int unit)
    {
        Node frame = frames[unit];
        Node last = frames[Math.Min(unit + 3, frames.Length - 1)];
        int at = (int)frame.Offset, length = (int)frame.Length;
        byte[] copy = [.. file];
        switch (damage)
        {
            case "lossless flipped":
                copy[at + (length / 2)] ^= 0x10;
                return copy;
            case "lossless zeroed":
            case "frame zeroed":
                copy.AsSpan(at, length).Clear();
                return copy;
            case "lossless zeroed over several":
            case "frames zeroed over several":
                copy.AsSpan(at + (length / 2), (int)(last.Offset + last.Length) - at - (length / 2)).Clear();
                return copy;
            case "side info flipped":
                copy[at + 8] ^= 0x10;
                return copy;
            case "header flipped":
                copy[at] ^= 0x10;
                return copy;
            case "two headers flipped":
                copy[at] ^= 0x10;
                copy[(int)frames[Math.Min(unit + 5, frames.Length - 1)].Offset + 1] ^= 0x80;
                return copy;
            case "bytes inserted":
                return [.. file[..(at + (length / 2))], .. new byte[516], .. file[(at + (length / 2))..]];
            case "main data flipped":
                copy[at + length - 8] ^= 0x10;
                return copy;
            case "frame removed":
                return [.. file[..at], .. file[(at + length)..]];
            case "frame doubled":
                return [.. file[..(at + length)], .. file[at..]];
            default:
                return file[..(at + (length / 2))];
        }
    }

    private static IEnumerable<Node> Nodes(Node node, string name) =>
        (node.Name == name ? [node] : Enumerable.Empty<Node>()).Concat(node.Children.SelectMany(c => Nodes(c, name)));

    // The decoded samples by position, the spans that the measurements leave out and the codes of the findings.
    private static (Dictionary<long, int[]> Samples, List<(long First, long Samples)> LeftOut, string[] Findings) Decode(byte[] file)
    {
        var sink = new PositionSink();
        var spans = new List<(long, long)>();
        Report report = Analyzer.CreateDefault().Analyze("damaged.mp3", new MemoryStream(file), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Output = sink.Declare, Measure = new MeasureOptions { LeftOut = (first, samples) => spans.Add((first, samples)) } },
        });
        return (sink.Samples, spans, report.Findings.Select(finding => finding.Code).ToArray());
    }

    private sealed class PositionSink : IPcmSink
    {
        private int _bits;

        public Dictionary<long, int[]> Samples { get; } = [];

        public IPcmSink Declare(DecodedStream stream)
        {
            _bits = stream.Format.BitsPerSample;
            return this;
        }

        public void Write(PcmBlock block)
        {
            // Analyzed as MP3: nothing is restored.
            if (_bits != 16)
            {
                return;
            }

            var bytes = new byte[CanonicalPcm.ByteCount(block, _bits)];
            CanonicalPcm.Write(block, _bits, bytes);
            int channels = bytes.Length / (2 * block.Length);
            for (int i = 0; i < block.Length; i++)
            {
                var values = new int[channels];
                for (int c = 0; c < channels; c++)
                {
                    values[c] = BitConverter.ToInt16(bytes, 2 * ((i * channels) + c));
                }

                Samples[block.Position + i] = values;
            }
        }

        public void End(long samples)
        {
        }
    }
}
