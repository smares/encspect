using System.Globalization;
using Encspect.Core;
using Encspect.Tests.Support;

namespace Encspect.Tests.Formats.Aac;

// HE-AAC's figures of band replication, each worked out here from the tree's own fields: the payload sizes from the fill elements' counts (ISO/IEC 14496-3 4.4.2.7), the rate over
// the access units that carry them, and the replicated range from the QMF bands of the header, 128 of which reach the SBR sampling rate.
public class AacSbrFigureTests
{
    private static IEnumerable<Node> Nodes(Node node) => node.Children.SelectMany(c => Nodes(c).Prepend(c));

    private static long Number(string text) => long.Parse(text.AsSpan(0, text.IndexOf(' ') is var space and >= 0 ? space : text.Length), CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("aac/faac-2.2-he-24k-adts.aac")]
    [InlineData("aac/apple-hev2-adts-cbr-st44.aac")]
    public void The_figures_agree_with_the_fill_elements_and_the_header(string name)
    {
        Report report = Fixtures.AnalyzeMpeg(name);
        StreamInfo stream = Assert.Single(report.Streams);
        List<Node> nodes = Nodes(report.Root).ToList();

        // The bytes of each raw data block's SBR payloads, which a fill element states as its value: "fill element, EXT_SBR_DATA, 27 bytes" (EXT_SBR_DATA_CRC with a CRC).
        var sizes = new List<long>();
        foreach (Node block in nodes.Where(n => n.Name == "Raw Data Block"))
        {
            long bytes = block.Children.Where(n => n.Name == "FIL").Select(n => n.Value!.ToString()!.Split(", "))
                .Where(parts => parts is [_, "EXT_SBR_DATA" or "EXT_SBR_DATA_CRC", _]).Sum(parts => Number(parts[2]));
            if (bytes > 0)
            {
                sizes.Add(bytes);
            }
        }

        Assert.NotEmpty(sizes);
        Assert.Equal(sizes.Select(s => (double)s), stream.Series.Single(s => s.Name == "SBR Data Size").Values.ToArray());

        Node statistics = nodes.Single(n => n.Name == "SBR" && n.Children.Any(c => c.Name == "SBR Data Size"));
        Node Statistic(string figure) => statistics.Children.Single(c => c.Name == figure);
        int core = stream.SampleRate / 2;
        double seconds = sizes.Count * 1024.0 / core;
        Assert.StartsWith($"{(long)Math.Round(sizes.Sum() * 8 / seconds, MidpointRounding.ToEven)} bit/s (", Fixtures.Plain(Statistic("SBR Data Rate").Value!.ToString()));

        // "15 (QMF band 36, about 15504 Hz)": the header's band, at 1/128 of the SBR sampling rate each.
        long Edge(string figure)
        {
            string text = Statistic(figure).Value!.ToString()!;
            return Number(text[(text.IndexOf("QMF band ", StringComparison.Ordinal) + 9)..].TrimEnd(')').Split(',')[0]) * core * 2 / 128;
        }

        long crossover = Edge("Start Frequency");
        long upper = Edge("Stop Frequency");
        Assert.Equal($"{crossover} to {upper} Hz", Fixtures.Plain(Statistic("Replicated Range").Value!.ToString()));
        Assert.All(stream.Series.Single(s => s.Name == "SBR Crossover").Values.ToArray(), v => Assert.Equal(crossover, v));
        Assert.All(stream.Series.Single(s => s.Name == "SBR Upper Edge").Values.ToArray(), v => Assert.Equal(upper, v));
    }

    // Extended HE-AAC states the same figures: the size of an element's SBR data is that of its "SBR" node in bits, a unit's sum rounded to the nearest byte once, and a pre-roll's data is not counted again.
    [Theory]
    [InlineData("aac/xaac-esbr-2-1.m4a")]
    [InlineData("aac/xhe-fdk-stereo-16k.m4a")]
    public void The_usac_sizes_agree_with_the_sbr_data_of_each_access_unit(string name)
    {
        Report report = Fixtures.AnalyzeMpeg(name);
        StreamInfo stream = Assert.Single(report.Streams);

        List<double> sizes = Nodes(report.Root).Where(n => n.Name == "Access Unit")
            .Select(unit => Nodes(unit).Except(Nodes(unit).Where(n => n.Name == "Pre-Roll Access Unit").SelectMany(Nodes)).Where(n => n.Name == "SBR" && n.Children.Any(c => c.Name == "SBR Data")).Sum(n => n.BitLength!.Value))
            .Where(bits => bits > 0)
            .Select(bits => Math.Floor((bits + 4) / 8.0))
            .ToList();

        Assert.NotEmpty(sizes);
        Assert.Equal(sizes, stream.Series.Single(s => s.Name == "SBR Data Size").Values.ToArray());
    }
}
