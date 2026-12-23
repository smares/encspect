using Encspect.Core;
using Encspect.Formats.Opus;

namespace Encspect.Tests.Formats.Opus;

// The fixtures that change between SILK-only and CELT-only in a real encode: the modes of the packets in turn, from the Modes series, and the redundant CELT frames that
// bridge a change (RFC 6716, section 4.5.1). Three change directly, both ways between them; the libopus 1.5.2 file reaches CELT-only through one hybrid frame and then
// changes directly back to SILK-only, where the SILK decoder is reset (section 4.5.2). The decoded samples around each change are held to libopus by crosscheck_opus_pcm.py.
public class OpusModeSwitchTests
{
    [Theory]
    [InlineData("external-opusenc-wideband-silk-to-celt.opus", "SILK-only 84, CELT-only 47", 1)]
    [InlineData("external-opusenc-wideband-celt-to-silk.opus", "CELT-only 148, SILK-only 11", 1)]
    [InlineData("external-opusenc-hard-cbr-celt-to-silk.opus", "CELT-only 147, SILK-only 54", 0)]
    [InlineData("external-libopus-mono-mode-switches.opus", "SILK-only 50, Hybrid 1, CELT-only 49, SILK-only 16", 1)]
    public void TheModesChangeAsTheEncoderChangedThem(string name, string runs, int redundant)
    {
        Report report = Fixtures.AnalyzeMpeg("ogg/" + name);
        CategorySeries modes = report.Streams.Single().CategorySeries.Single(s => s.Name == "Modes");

        var actual = new List<(string Mode, int Count)>();
        for (int i = 0; i < modes.Count; i++)
        {
            string mode = modes.Categories[modes[i, 0]].Name;
            if (actual.Count > 0 && actual[^1].Mode == mode)
            {
                actual[^1] = (mode, actual[^1].Count + 1);
            }
            else
            {
                actual.Add((mode, 1));
            }
        }

        Assert.Equal(runs, string.Join(", ", actual.Select(r => $"{r.Mode} {r.Count}")));
        Assert.Equal(redundant == 0 ? null : redundant.ToString(), Find(report.Root, "Frames With Redundancy")?.Value?.ToString());
        Assert.Empty(report.Findings);
    }

    // Which audio packet carries a redundant CELT frame, and at which of its ends: at the start where CELT comes before SILK (celt_to_silk), at the end otherwise.
    [Theory]
    [InlineData("external-opusenc-wideband-silk-to-celt.opus", "83 end")]
    [InlineData("external-opusenc-wideband-celt-to-silk.opus", "148 start")]
    [InlineData("external-opusenc-hard-cbr-celt-to-silk.opus", "")]
    [InlineData("external-libopus-mono-mode-switches.opus", "50 end")]
    public void TheRedundantFramesStandAtTheChanges(string name, string expected)
    {
        var walker = new OpusWalker(disableInv: false);
        var writer = new IntWriter { IsEnabled = false };
        var found = new List<string>();
        int number = 0;
        foreach (byte[] packet in OggPackets(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ogg", name))).Skip(2))
        {
            var frames = new ChunkedList<ushort>();
            PartRecord part = Framing.Read(packet, false, frames, out _);
            Assert.Equal(PartStatus.Valid, part.Status);
            int at = part.Header;
            for (int f = 0; f < part.Frames; f++)
            {
                int length = frames[part.FirstFrame + f];
                writer.Clear();
                FrameFacts facts = walker.Walk(writer, packet.AsSpan(at, length), Toc.Mode(part.TocByte), Toc.Bandwidth(part.TocByte), Toc.FrameSamples(part.TocByte), Toc.IsStereo(part.TocByte) ? 2 : 1);
                at += length;
                if (facts.HasRedundancy)
                {
                    found.Add($"{number} {(facts.IsCeltToSilk ? "start" : "end")}");
                }
            }

            number++;
        }

        Assert.Equal(expected, string.Join(", ", found));
    }

    // The packets of the one logical stream of an Ogg file (RFC 3533, section 6).
    private static IEnumerable<byte[]> OggPackets(byte[] file)
    {
        var packet = new List<byte>();
        for (int page = 0; page < file.Length;)
        {
            int segments = file[page + 26];
            int data = page + 27 + segments;
            for (int i = 0; i < segments; i++)
            {
                int length = file[page + 27 + i];
                packet.AddRange(file.AsSpan(data, length).ToArray());
                data += length;
                if (length < 255)
                {
                    yield return packet.ToArray();
                    packet.Clear();
                }
            }

            page = data;
        }
    }

    // The statistics stand near the top of the tree, so the packets are not walked.
    private static Node? Find(Node node, string name, int depth = 0) =>
        node.Name == name ? node : depth == 4 ? null : node.Children.Select(c => Find(c, name, depth + 1)).FirstOrDefault(found => found is not null);

    // Every subframe's lag as a local build of libopus 1.5.2 prints it from silk_decode_pitch (decode_pitch.c; docs/development.md has the repeatable check): this file changes its SILK rate, its first 60 subframes at 12 kHz and the other 164 at
    // 16 kHz, and each lag is shown at 48 kHz: times 4, then times 3.
    [Fact]
    public void ThePitchIsTheLagOfEachSilkSubframeAt48kHz()
    {
        Report report = Fixtures.AnalyzeMpeg("ogg/external-libopus-mono-silk-60ms-fec.opus");
        StreamInfo stream = report.Streams.Single();
        Series pitch = stream.Series.Single(s => s.Name == "Pitch");
        double[] values = pitch.Values.ToArray();

        Assert.Equal(224, values.Length);
        Assert.Equal((38 * 60 * 4) + ((10635 - (38 * 60)) * 3), values.Sum());
        Assert.All(values[..60], v => Assert.Equal(38 * 4, v));
        Assert.Equal(51 * 3, values[60]);
        Assert.Equal("samples", pitch.Unit);
        Assert.Equal("138 samples", Find(report.Root, "Shortest Pitch")?.Value?.ToString());
        Assert.Equal("156 samples", Find(report.Root, "Longest Pitch")?.Value?.ToString());
    }
}
