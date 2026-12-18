using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// The mutation families of the private fuzz harness applied to the elements of two encodes (docs/design/mp3pro.md, "Damaged input"): bit flips, a byte set to 0, 1 and 255,
// the header flag raised and cleared, the length changed, the element zeroed or replaced by another, each with the CRC fixed and broken. Every mutant must decode
// without an exception or a hang, within the work allowance, with the findings of the rule it breaks, every lost frame followed by its after-gap span and every frame whose
// CRC fails counted among the samples a decode leaves out.
public class Mp3ProMutationTests
{
    private const int Frames = 100;

    private static readonly string[] Sources =
    [
        "mpeg-audio/sample-kit/external-nero-rom-mp3pro-cbr64.mp3",
        "mpeg-audio/sample-kit/external-nero-rom-mp3pro-mono-cbr32.mp3",
    ];

    public static TheoryData<int, string, bool, int> Cases()
    {
        var data = new TheoryData<int, string, bool, int>();
        for (int source = 0; source < Sources.Length; source++)
        {
            foreach (string family in new[] { "flip", "zero-byte", "one-byte", "ff-byte", "header-flag-raised", "header-flag-cleared", "length-plus-1", "length-minus-1", "element-zeroed", "element-copied" })
            {
                foreach (bool fixCrc in new[] { true, false })
                {
                    for (int seed = 0; seed < 2; seed++)
                    {
                        data.Add(source, family, fixCrc, seed);
                    }
                }
            }
        }

        return data;
    }

    private sealed record Element(int[] Positions, bool IsMono);

    private static (byte[] Data, Element[] Elements) Load(string name)
    {
        byte[] whole = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
        Report probe = Analyzer.CreateDefault().Analyze("probe.mp3", new MemoryStream(whole));
        Node audio = probe.Root.Children.Single(n => n.Name == "MPEG Audio");
        int cut = (int)audio.Children.Where(n => n.Name == "Frame").ElementAt(Frames).Offset;
        byte[] data = whole[..cut];
        Report report = Analyzer.CreateDefault().Analyze("cut.mp3", new MemoryStream(data));
        Node elements = report.Root.Children.Single(n => n.Name == "MPEG Audio").Children.Single(n => n.Name == "SBR Elements");
        Element[] list = elements.Children.Where(n => n.Name == "SBR Element").Select(n =>
        {
            IEnumerable<ByteRange> ranges = n.Ranges ?? [new ByteRange(n.Offset, n.Length)];
            return new Element(ranges.SelectMany(r => Enumerable.Range((int)r.Offset, (int)r.Length)).ToArray(), n.Children.Any(c => c.Name == "IsMonoElement" && c.Value?.ToString() == "True"));
        }).ToArray();
        return (data, list);
    }

    private static byte[] Segment(byte[] data, Element element) => element.Positions.Select(p => data[p]).ToArray();

    private static void Store(byte[] data, Element element, byte[] segment)
    {
        for (int i = 0; i < segment.Length; i++)
        {
            data[element.Positions[i]] = segment[i];
        }
    }

    // Writes the CRC the element's covered bits give, as an encoder does.
    private static void FixCrc(byte[] data, Element element, bool coreIsMono)
    {
        byte[] segment = Segment(data, element);
        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, coreIsMono);
        if (!framing.HasElement || framing.SegmentBits < framing.BodyBit + 8 + 1)
        {
            return;
        }

        int computed = Mp3ProElement.Crc(segment, framing).Computed;
        for (int i = 0; i < 7; i++)
        {
            int position = framing.BodyBit + 1 + i;
            int bit = (computed >> (6 - i)) & 1;
            segment[position >> 3] = (byte)((segment[position >> 3] & ~(0x80 >> (position & 7))) | (bit << (7 - (position & 7))));
        }

        Store(data, element, segment);
    }

    private static int Crc(byte[] data, Element element, bool coreIsMono)
    {
        byte[] segment = Segment(data, element);
        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, coreIsMono);
        return framing.HasElement && framing.SegmentBits >= framing.BodyBit + 9 ? Mp3ProElement.Crc(segment, framing) is var (stored, computed) && stored != computed ? 1 : 0 : 0;
    }

    private static (string What, int Index, bool Changed) Apply(byte[] data, Element[] elements, bool coreIsMono, string family, bool fixCrc, int seed)
    {
        var random = new Random(1000 + seed * 7 + family.Length);
        // Elements of frames 10 and later: the first frames carry the stream's gate, which damaged-elements covers.
        int index = 10 + random.Next(elements.Length - 20);
        Element element = elements[index];
        byte[] segment = Segment(data, element);
        int bytes = segment.Length;
        string what = $"{family} at element {index}";
        switch (family)
        {
            case "flip":
                segment[(20 >> 3) + random.Next(bytes - 3)] ^= (byte)(1 << random.Next(8));
                break;
            case "zero-byte":
                segment[3 + random.Next(bytes - 3)] = 0;
                break;
            case "one-byte":
                segment[3 + random.Next(bytes - 3)] = 1;
                break;
            case "ff-byte":
                segment[3 + random.Next(bytes - 3)] = 0xFF;
                break;
            case "header-flag-raised":
                segment[0] |= 0x20;
                break;
            case "header-flag-cleared":
                segment[0] &= 0xDF;
                break;
            case "length-plus-1":
            case "length-minus-1":
                {
                    int length = ((segment[0] & 0x0F) << 4) | (segment[1] >> 4);
                    length = Math.Clamp(length + (family == "length-plus-1" ? 1 : -1), 0, 255);
                    segment[0] = (byte)((segment[0] & 0xF0) | (length >> 4));
                    segment[1] = (byte)((segment[1] & 0x0F) | ((length & 15) << 4));
                    break;
                }

            case "element-zeroed":
                Array.Clear(segment);
                break;
            default:
                {
                    byte[] other = Segment(data, elements[10 + random.Next(elements.Length - 20)]);
                    Array.Copy(other, segment, Math.Min(other.Length, segment.Length));
                    break;
                }
        }

        bool changed = !segment.SequenceEqual(Segment(data, element));
        Store(data, element, segment);
        if (fixCrc)
        {
            FixCrc(data, element, coreIsMono);
        }

        return (what, index, changed);
    }

    private static (Report Report, List<(long Position, int Length)> Written) Decode(byte[] data)
    {
        var written = new List<(long, int)>();
        var sink = new Sink(written);
        Report report = Analyzer.CreateDefault().Analyze("mutant.mp3", new MemoryStream(data), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Measure = DecodeGoldenCounts.Measure, Output = _ => sink },
        });
        return (report, written);
    }

    private sealed class Sink(List<(long, int)> written) : IPcmSink
    {
        public void Write(PcmBlock block) => written.Add((block.Position, block.Length));

        public void End(long samples)
        {
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_mutant_decodes_without_failing_and_keeps_the_rules_of_its_damage(int source, string family, bool fixCrc, int seed)
    {
        (byte[] data, Element[] elements) = Load(Sources[source]);
        (Report baseline, _) = Decode(data);
        bool coreIsMono = baseline.Streams.Single(s => s.Codec is not null).Channels == 1;
        int baselineCrcFailures = baseline.Findings.Count(f => f.Code == "mpeg-audio.mp3pro-crc-mismatch");
        (string what, int mutated, bool changed) = Apply(data, elements, coreIsMono, family, fixCrc, seed);

        (Report report, List<(long Position, int Length)> written) = Decode(data);

        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed" or "decode.limit");
        StreamInfo stream = report.Streams.Single(s => s.Codec is not null);
        StreamMeasurements measurements = stream.Measurements!;
        long skipped = measurements.LostSamples + measurements.WithheldSamples;

        // Every hole in the written frames, a lost frame and the frames after it, is at least the three frames of the span long, where it does not reach the stream's end.
        long[] frames = written.Select(w => w.Position / 1152).Distinct().Order().ToArray();
        for (int i = 1; i < frames.Length; i++)
        {
            long hole = frames[i] - frames[i - 1] - 1;
            Assert.True(hole == 0 || hole >= 3, $"{what}: a hole of {hole} frame(s) before frame {frames[i]}");
        }

        if (measurements.LostSamples - measurements.TrailingLostSamples > 0)
        {
            Assert.True(measurements.WithheldByReason[WithholdReason.AfterGap] + measurements.WithheldByReason[WithholdReason.MainDataUnavailable] > 0, $"{what}: a lost frame without its span");
        }

        int crcFailures = report.Findings.Count(f => f.Code == "mpeg-audio.mp3pro-crc-mismatch");
        if (crcFailures > baselineCrcFailures)
        {
            // A frame whose CRC fails is decoded and written, or lost and its samples counted: its 1,152 samples are among those the decode leaves out.
            Assert.True(skipped >= 1152 * (crcFailures - baselineCrcFailures), $"{what}: {crcFailures - baselineCrcFailures} failed CRCs and {skipped} samples left out");
        }

        switch (family)
        {
            case "element-zeroed":
                Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-element-missing");
                Assert.True(measurements.LostSamples > 0 || measurements.WithheldSamples > 0, $"{what}: no sample counted as lost or withheld");
                break;
            case "flip" or "zero-byte" or "one-byte" or "ff-byte" when !fixCrc && changed:
                // A byte inside the bits the CRC covers changed and the CRC was left as it was: the finding is raised.
                if (Crc(data, elements[mutated], coreIsMono) == 1)
                {
                    Assert.True(crcFailures > baselineCrcFailures, $"{what}: no CRC finding");
                }

                break;
        }
    }

    [Fact]
    public void Clearing_the_header_flag_of_the_first_element_withholds_the_frames_until_the_next_header()
    {
        (byte[] data, Element[] elements) = Load(Sources[0]);
        data[elements[0].Positions[0]] &= 0xDF;
        FixCrc(data, elements[0], false);

        (Report report, List<(long Position, int Length)> written) = Decode(data);

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3pro-before-header");
        Assert.DoesNotContain(written, w => w.Position == 0);
        Assert.Contains(written, w => w.Position >= 20 * 1152);
    }
}
