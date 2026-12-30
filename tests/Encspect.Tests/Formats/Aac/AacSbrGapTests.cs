using Encspect.Core;
using Encspect.Host;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// After a gap the SBR envelope and noise floor values that are coded across time start from nothing, so the output stays withheld until the first frame that codes the first envelope and
// the first noise floor across frequency (docs/design/lossy-decoders.md); the core's overlap alone would end the span one frame after the gap.
public class AacSbrGapTests
{
    // Zeroes the sync word of ADTS frame number frame (0-based): the frame is lost and the one after it follows a gap.
    internal static byte[] CutAdtsFrame(byte[] file, int frame)
    {
        byte[] d = (byte[])file.Clone();
        int at = 0;
        int k = 0;
        while (at < d.Length - 7)
        {
            if (d[at] != 0xFF || (d[at + 1] & 0xF6) != 0xF0)
            {
                at++;
                continue;
            }

            int length = ((d[at + 3] & 3) << 11) | (d[at + 4] << 3) | (d[at + 5] >> 5);
            if (k == frame)
            {
                d[at] = 0;
                d[at + 1] = 0;
                return d;
            }

            at += length;
            k++;
        }

        throw new InvalidOperationException("the stream has fewer frames");
    }

    // The measured samples, the lost and the withheld ones of the stream with one frame cut, and the stream's own count of the intact file.
    [Theory]
    [InlineData("sample-kit/external-winamp-aacplus-he-cbr64-adts.aac", 60, 10240 + 962)]
    [InlineData("apple-hev2-adts-cbr-st44.aac", 10, 26624 + 962)]
    public void TheOutputAfterAGapIsWithheldUntilTheEnvelopesAreCodedAcrossFrequency(string name, int frame, long withheld)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        long intact = Analyzer.CreateDefault().Analyze(name, new MemoryStream(file), options).Streams.Single().Measurements!.Samples;

        StreamMeasurements m = Analyzer.CreateDefault().Analyze(name, new MemoryStream(CutAdtsFrame(file, frame)), options).Streams.Single().Measurements!;

        // One frame is lost; the core's overlap alone would withhold one more (2,048 samples at the doubled rate). The first frame that codes across frequency, then two more frames, are withheld too; parametric stereo
        // waits for ps_data that codes IID and ICC across frequency (13 frames in the second file).
        Assert.Equal(withheld, m.WithheldSamples);
        Assert.True(m.WithheldSamples > 2048, "only the core's overlap was withheld");
        Assert.Equal(intact, m.Samples + m.LostSamples + m.WithheldSamples + 2048);
    }

    // An LFE channel has no SBR data, and neither has the first single channel element of faac 2.1's 5.1 streams: they must not keep the stream withheld after the gap.
    [Theory]
    [InlineData("faac-2.2-he-51-adts.aac")]
    [InlineData("faac-2.1-he-51-adts.aac")]
    public void AChannelWithoutSbrDataDoesNotKeepTheStreamWithheld(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };

        StreamMeasurements m = Analyzer.CreateDefault().Analyze(name, new MemoryStream(CutAdtsFrame(file, 10)), options).Streams.Single().Measurements!;

        Assert.True(m.Samples > 0, "the whole stream was withheld after the gap");
        Assert.InRange(m.WithheldSamples, 1, 16384);
    }

    // An element whose width changes at a loss (here a change of the layout, which the decoder takes as one) starts again after the loss was handled: its chirp factors are not known either.
    [Fact]
    public void AnElementThatChangesWidthAtALossForgetsItsChirpFactors()
    {
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };

        StreamMeasurements m = Analyzer.CreateDefault().Analyze("joined.aac", new MemoryStream(SingleElementsThenAPair(8)), options).Streams.Single().Measurements!;

        // 50,114 where the factors of the pair's element, reset by its new width, count as known.
        Assert.Equal(53248, m.WithheldSamples);
    }

    // The frames of a 5.1 HE-AAC stream cut down to two channels: its single channel element twice (tags 0 and 1) before frame first, its first channel pair element from there on.
    private static byte[] SingleElementsThenAPair(int first)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "faac-2.2-he-51-adts.aac"));
        Report report = Analyzer.CreateDefault().Analyze("faac-2.2-he-51-adts.aac", new MemoryStream(file));
        var joined = new List<byte>();
        int frame = 0;
        foreach (Node node in AllNodes(report.Root).Where(n => n.Name == "Frame"))
        {
            Node block = node.Children.Single(c => c.Name == "Raw Data Block");
            string bits = string.Concat(file.Skip((int)block.Offset).Take((int)block.Length).Select(b => Convert.ToString(b, 2).PadLeft(8, '0')));
            List<int> starts = [.. block.Children.Select(c => (int)((c.Offset - block.Offset) * 8) + (c.BitOffset ?? 0))];
            string Element(int i) => bits[starts[i]..starts[i + 1]];
            // SCE, FIL, CPE, FIL: the instance tag is the four bits after the element's three of ID.
            string body = frame++ < first ? Element(0) + Element(1) + Element(0)[..3] + "0001" + Element(0)[7..] + Element(1) : Element(2) + Element(3);
            body += "111";
            body = body.PadRight((body.Length + 7) / 8 * 8, '0');
            int length = 7 + (body.Length / 8);
            byte[] header = file[(int)node.Offset..((int)node.Offset + 7)];
            // No CRC, channel configuration 2 and the new frame length.
            header[1] |= 1;
            header[2] &= 0xFE;
            header[3] = (byte)((header[3] & 0x3C) | 0x80 | (length >> 11));
            header[4] = (byte)(length >> 3);
            header[5] = (byte)(((length & 7) << 5) | 0x1F);
            header[6] = 0xFC;
            joined.AddRange(header);
            joined.AddRange(Enumerable.Range(0, body.Length / 8).Select(i => Convert.ToByte(body.Substring(8 * i, 8), 2)));
        }

        return [.. joined];
    }

    private static IEnumerable<Node> AllNodes(Node node) => node.Children.SelectMany(AllNodes).Prepend(node);

    // Without SBR a block that fails its checksum withholds only itself and the block after it (its overlap): the settle frames are an SBR rule.
    [Theory]
    [InlineData("adts/crc-mono-damaged.aac", 2048)]
    [InlineData("adts/crc-stereo-damaged.aac", 2048)]
    [InlineData("adts/crc-blocks-damaged.aac", 9216)]
    public void ALowComplexityBlockThatFailsItsChecksumWithholdsNoSettleFrames(string name, long withheld)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };

        StreamMeasurements m = Analyzer.CreateDefault().Analyze(name, new MemoryStream(file), options).Streams.Single().Measurements!;

        Assert.Equal(withheld, m.WithheldSamples);
    }

    // The first frame fails its ADTS CRC and holds no SBR payload before the first header, so the stream decoded with SBR writes it as the core upsampled and leaves it out of the measurements (as "checksum failed", which its failed CRC gives it first, and the frame after it that depends on its state), with no hole.
    [Fact]
    public void AFirstBlockWithNoSbrPayloadBeforeTheFirstHeaderIsWrittenAndLeftOutOfTheMeasurements()
    {
        const string name = "adts/sbr-after-first-frame-failing-crc.aac";
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };

        StreamMeasurements m = Analyzer.CreateDefault().Analyze(name, new MemoryStream(file), options).Streams.Single().Measurements!;

        Assert.Equal(12288 - 962, m.Samples);
        Assert.Equal(8192 + 962, m.WithheldSamples);
        Assert.Equal(8192 + 962, m.WithheldByReason.ChecksumFailed);
        Assert.Equal(0, m.WithheldByReason.AfterGap);
    }
}
