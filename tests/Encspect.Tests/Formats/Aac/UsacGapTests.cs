using Encspect.Core;
using Encspect.Host;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// A sample the MP4 container lost (before an independent unit of Extended HE-AAC, or in the middle of an AAC LC stream) is a gap for the decoder too: the unit after it is decoded from reset state, so its output
// and the output that depends on its state are withheld (docs/design/damaged-units.md), not written as if the lost unit's overlap had been there.
public class UsacGapTests
{
    [Theory]
    [InlineData("usac-gap-before-independent.m4a")]
    [InlineData("sample-lost-mid-stream.m4a")]
    public void ALostSampleWithholdsTheUnitAfterIt(string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "mp4", name));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        StreamInfo info = Analyzer.CreateDefault().Analyze(name, stream, options).Streams.Single();

        Assert.True(info.Measurements!.WithheldSamples > 0, "the unit after the lost sample was measured as if nothing was lost");
        Assert.Equal(info.Samples, info.Measurements.Samples + info.Measurements.LostSamples + info.Measurements.WithheldSamples);
    }

    // libxaac's encoder writes one independent unit per file, so after a lost unit no independent one follows; the eSBR state comes back at the first unit that codes its envelope and
    // noise floor across frequency instead (docs/design/usac.md, "Withheld after a gap, per tool").
    [Theory]
    [InlineData("xaac-esbr-8-3.m4a", 10, 8192)]
    [InlineData("xaac-esbr-2-1.m4a", 10, 6144 + 3010)]
    [InlineData("xaac-random-access.m4a", 10, 8192)]
    [InlineData("xaac-esbr-copy-up-mono.m4a", 10, 8192)]
    [InlineData("xaac-mps212.m4a", 10, 28672 + 3010)]
    public void AnEsbrStreamWhoseOnlyIndependentUnitIsBeforeTheGapIsMeasuredAgain(string name, int lostSample, long withheld)
    {
        StreamInfo info = AnalyzeLosing(name, lostSample, out _);

        StreamMeasurements m = info.Measurements!;

        // The last part of each figure is eSBR's delayed output (UsacFrameDecoder.SbrReach), or the one unit more where the chirp factors may still differ. Observed: three units (2,048 samples each; the first after the gap and two more) and, for MPEG Surround 2-1-2, until a frame codes its parameters without reference to the frame before (13 units here); the rule that waited for the next independent unit withheld all of the 25 units after the gap.
        Assert.Equal(withheld, m.WithheldSamples);
        Assert.Equal(info.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
    }

    // Every sample of the stream is counted wherever the lost sample falls, the first (the only independent unit) included.
    [Theory]
    [InlineData("xaac-esbr-copy-up-mono.m4a")]
    [InlineData("xaac-random-access.m4a")]
    public void ALostFirstUnitLeavesTheSamplesOfTheStreamAccountedFor(string name)
    {
        StreamInfo info = AnalyzeLosing(name, 1, out _);

        StreamMeasurements m = info.Measurements!;
        Assert.Equal(info.Samples, m.Samples + m.LostSamples + m.WithheldSamples);
    }

    private static StreamInfo AnalyzeLosing(string name, int lostSample, out Report report)
    {
        byte[] file = LoseSample(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", name)), lostSample);
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(file), options);
        return report.Streams.Single();
    }

    // Points the chunk of one MP4 sample (1-based) past the end of the file, so that the sample is lost and the others stay (the fixtures hold one chunk).
    internal static byte[] LoseSample(byte[] file, int lost)
    {
        byte[] d = file;
        int Find(string name) => System.Text.Encoding.ASCII.GetString(d).IndexOf(name, StringComparison.Ordinal) - 4;
        uint U32(int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at));
        int stsz = Find("stsz");
        int n = (int)U32(stsz + 16);
        int stco = Find("stco");
        int stsc = Find("stsc");
        long offset = U32(stco + 16);
        var chunks = new List<(int Count, long Offset)>();
        int current = -1;
        for (int i = 0; i < n; i++)
        {
            if (i + 1 == lost)
            {
                chunks.Add((1, 0x7fff0000 + i));
                current = -1;
            }
            else
            {
                if (current < 0)
                {
                    chunks.Add((0, offset));
                    current = chunks.Count - 1;
                }

                chunks[current] = (chunks[current].Count + 1, chunks[current].Offset);
            }

            offset += U32(stsz + 20 + (4 * i));
        }

        var entries = new List<(int First, int Count)>();
        for (int c = 0; c < chunks.Count; c++)
        {
            if (entries.Count == 0 || entries[^1].Count != chunks[c].Count)
            {
                entries.Add((c + 1, chunks[c].Count));
            }
        }

        int oldStsc = (int)U32(stsc);
        int oldStco = (int)U32(stco);
        int newStsc = 16 + (12 * entries.Count);
        int newStco = 16 + (4 * chunks.Count);
        int delta = newStsc - oldStsc + newStco - oldStco;
        var output = new List<byte>(d);
        void Put(int at, uint v) { for (int b = 0; b < 4; b++) { output[at + b] = (byte)(v >> (24 - (8 * b))); } }
        foreach (string box in new[] { "moov", "trak", "mdia", "minf", "stbl" })
        {
            int p = Find(box);
            Put(p, (uint)(U32(p) + delta));
        }

        var stcoBytes = new List<byte>();
        void Add(uint v) { for (int b = 0; b < 4; b++) { stcoBytes.Add((byte)(v >> (24 - (8 * b)))); } }
        Add((uint)newStco);
        stcoBytes.AddRange("stco"u8.ToArray());
        Add(0);
        Add((uint)chunks.Count);
        foreach ((int _, long off) in chunks)
        {
            Add((uint)(off < 0x7f000000 ? off + delta : off));
        }

        var stscBytes = new List<byte>();
        void AddS(uint v) { for (int b = 0; b < 4; b++) { stscBytes.Add((byte)(v >> (24 - (8 * b)))); } }
        AddS((uint)newStsc);
        stscBytes.AddRange("stsc"u8.ToArray());
        AddS(0);
        AddS((uint)entries.Count);
        foreach ((int first, int count) in entries)
        {
            AddS((uint)first);
            AddS((uint)count);
            AddS(1);
        }

        output.RemoveRange(stco, oldStco);
        output.InsertRange(stco, stcoBytes);
        output.RemoveRange(stsc, oldStsc);
        output.InsertRange(stsc, stscBytes);
        return [.. output];
    }
}
