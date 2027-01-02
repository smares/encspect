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

    // dependent-gain-words: the independent frame states compr +6.02 dB, the first dependent frame +13.98 dB and the last 0 dB; a decoder of the complete mix uses the last's (Annex E 3.8.5).
    [Fact]
    public void A_program_with_dependent_substreams_takes_the_words_of_the_last_one_only()
    {
        string name = "dependent-gain-words.eac3";
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "ac3", name));
        Report report = Analyzer.CreateDefault().Analyze(name, stream);

        Assert.Single(report.Findings, f => f.Code == "ac-3.dependent-gain-words");
        Assert.DoesNotContain(report.Findings, f => f.Code == "ac-3.last-dependent-compre-clear");
        Series compression = Assert.Single(report.Streams[0].Series, s => s.Name == "Compression Gain");
        Assert.Equal(3, compression.Values.Length);
        Assert.All(compression.Values.ToArray(), v => Assert.Equal(0, v));
        Assert.DoesNotContain(report.Streams[0].Series, s => s.Name == "DRC Gain");
    }

    [Fact]
    public void A_last_dependent_substream_without_compre_is_a_finding_and_leaves_the_program_without_a_compression_point()
    {
        string name = "dependent-compre-clear.eac3";
        using FileStream stream = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "ac3", name));
        Report report = Analyzer.CreateDefault().Analyze(name, stream);

        Assert.Single(report.Findings, f => f.Code == "ac-3.last-dependent-compre-clear");
        Assert.DoesNotContain(report.Streams[0].Series, s => s.Name == "Compression Gain");
    }

    // gain-words-1plus1: compr +6.02 and compr2 -6.30 dB, dynrng +4.22 and dynrng2 -20.56 dB in block 0, kept by the later blocks: the lowest of the two channels.
    [Fact]
    public void A_1plus1_frame_states_the_lowest_of_its_two_channels()
    {
        StreamInfo stream = Read("gain-words-1plus1.ac3");

        Assert.All(Assert.Single(stream.Series, s => s.Name == "DRC Gain").Values.ToArray(), v => Assert.Equal(-20.56, v));
        Assert.All(Assert.Single(stream.Series, s => s.Name == "Compression Gain").Values.ToArray(), v => Assert.Equal(-6.3, v));
    }

    // emdf-loudness-moments: access units of 1,200 bytes whose states are worked out from the codes (loudness and peak -116 + 0.5 per step or (code - 1024) / 10, gain as
    // compr). Unit 2 states nothing; 3 fails its CRC, which keeps its gain only; 4 has two loudness payloads (momentary loudness and peak take the highest, the 3 second
    // loudness the last); 5 states none of the three; 6's dependent frame replaces every value of the independent one; 7's states none; 8 has two payloads of which the second
    // holds the higher momentary loudness and peak and the lower 3 second loudness.
    [Theory]
    [InlineData("Stated Short-Term Loudness", "0:-23 1:-22 4:-20 6:-19 7:-18 8:-22")]
    [InlineData("Stated Momentary Loudness", "0:-20 1:-19 4:-16 6:-22 7:-17 8:-14")]
    [InlineData("Stated True Peak", "0:-1 1:-2 4:-1 6:-11 7:-4 8:4")]
    [InlineData("Portable DRC Gain", "0:18.06 1:6.02 3:12.04 6:24.08 7:18.06")]
    public void The_values_of_the_moment_are_those_each_program_frame_states(string name, string expected)
    {
        Series series = Assert.Single(Read("emdf-loudness-moments.eac3").Series, s => s.Name == name);

        string[] points = [.. series.X.ToArray().Zip(series.Values.ToArray(), (x, y) => FormattableString.Invariant($"{(long)x / 1200}:{y}"))];
        Assert.Equal(expected, string.Join(' ', points));
    }

    [Fact]
    public void The_series_declare_the_range_the_tables_give()
    {
        StreamInfo stream = Read("bsi-fields.ac3");

        ValueRange drc = Assert.IsType<ValueRange>(Assert.Single(stream.Series, s => s.Name == "DRC Gain").DeclaredRange);
        Assert.Equal(-24.08, drc.Minimum);
        Assert.Equal(23.95, drc.Maximum);
        Assert.Equal(-48.16, Assert.Single(stream.Series, s => s.Name == "Compression Gain").DeclaredRange!.Minimum);
    }
}
