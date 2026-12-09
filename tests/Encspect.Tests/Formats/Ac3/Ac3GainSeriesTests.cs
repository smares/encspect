using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Ac3;

// "DRC Gain" and "Compression Gain": the lowest gain each program frame states, none for a frame without the field.
public class Ac3GainSeriesTests
{
    private static StreamInfo Read(string name)
    {
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "ac3", name));
        return Assert.Single(Analyzer.CreateDefault().Analyze(name, stream).Streams);
    }

    // bsi-fields: dialnorm 24, compr 0xEF in every frame (-6.30 dB) and dynrng 0x14 in block 0 (+4.22 dB), which blocks 1 to 5 keep (A/52 7.7.1.2).
    [Fact]
    public void A_frame_states_its_lowest_gain_and_blocks_without_a_word_keep_the_previous_one()
    {
        StreamInfo stream = Read("bsi-fields.ac3");

        Series drc = Assert.Single(stream.Series, s => s.Name == "DRC Gain");
        Assert.Equal("dB", drc.Unit);
        Assert.Equal(8, drc.Values.Length);
        Assert.All(drc.Values.ToArray(), v => Assert.Equal(4.22, v));
        Series compression = Assert.Single(stream.Series, s => s.Name == "Compression Gain");
        Assert.All(compression.Values.ToArray(), v => Assert.Equal(-6.3, v));
        Assert.Equal(drc.X.ToArray(), compression.X.ToArray());
    }

    [Fact]
    public void A_stream_without_compr_has_no_compression_series()
    {
        StreamInfo stream = Read("external-aften-stereo-192k-dynrng-film-standard.ac3");

        Series drc = Assert.Single(stream.Series, s => s.Name == "DRC Gain");
        Assert.True(drc.Values.Length > 10);
        Assert.All(drc.Values.ToArray(), v => Assert.InRange(v, -24.08, 23.95));
        Assert.DoesNotContain(stream.Series, s => s.Name == "Compression Gain");
    }

    [Fact]
    public void A_stream_without_gain_words_has_no_gain_series()
    {
        StreamInfo stream = Read("external-ffmpeg-stereo-192k.ac3");

        Assert.DoesNotContain(stream.Series, s => s.Name is "DRC Gain" or "Compression Gain");
    }

    [Fact]
    public void A_dependent_substream_that_is_not_the_last_with_a_compr_word_is_a_finding()
    {
        string name = "dependent-gain-words.eac3";
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "ac3", name));
        Report report = Analyzer.CreateDefault().Analyze(name, stream);

        Assert.Single(report.Findings, f => f.Code == "ac-3.dependent-gain-words");
        Assert.DoesNotContain(report.Streams[0].Series, s => s.Name == "Compression Gain");
    }
}
