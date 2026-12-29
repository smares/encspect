using Encspect.Core;
using Encspect.Host;
using Encspect.Tests.Support;

namespace Encspect.Tests.Formats.Speex;

// The numeric and category series of the coding graphs, from one crafted narrowband frame of submode 3 (libspeex 1.2.1, modes.c: 160 bits) that follows an in-band stereo
// request, so every value is known: the sign and step of the balance, the energy ratio, the pitch lags, and the gain indexes.
public class SpeexCodingSeriesTests
{
    private sealed class Bits
    {
        private readonly List<byte> _bytes = [];
        private int _count;

        public void Put(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                if (_count % 8 == 0)
                {
                    _bytes.Add(0);
                }

                _bytes[^1] |= (byte)(((value >> i) & 1) << (7 - (_count % 8)));
                _count++;
            }
        }

        public byte[] Bytes => [.. _bytes];
    }

    private static StreamInfo Analyze(int sign, int exponent, int ratio, int channels = 1, bool request = true)
    {
        var bits = new Bits();
        if (request)
        {
            bits.Put(0, 1);
            bits.Put(14, 4);
            bits.Put(9, 4);
            bits.Put((sign << 7) | (exponent << 2) | ratio, 8);
        }

        bits.Put(0, 1);
        bits.Put(3, 4);
        foreach (int lsp in new[] { 5, 6, 7 })
        {
            bits.Put(lsp, 6);
        }

        bits.Put(9, 5);
        int[] pitch = [10, 20, 30, 40];
        int[] gain = [1, 2, 3, 4];
        int[] correction = [0, 1, 0, 1];
        for (int sub = 0; sub < 4; sub++)
        {
            bits.Put(pitch[sub], 7);
            bits.Put(gain[sub], 5);
            bits.Put(correction[sub], 1);
            bits.Put(0, 20);
        }

        byte[] packet = bits.Bytes;
        var builder = new OggBuilder()
            .Page(9, 0, 2, OggBuilder.SpeexHeader(8000, 0, channels: channels))
            .Page(9, 0, 0, OggBuilder.VorbisComment("Encoded with Speex 1.2.1"))
            .Page(9, 160 - 40, 4, packet);
        return Analyzer.CreateDefault().Analyze("speex.spx", new MemoryStream(builder.Bytes)).Streams.Single();
    }

    private static double[] Values(StreamInfo stream, string name) => stream.Series.Single(s => s.Name == name).Values.ToArray();

    [Theory]
    [InlineData(2, true, "Joint stereo")]
    [InlineData(2, false, "Stereo")]
    [InlineData(1, true, "Mono")]
    public void Two_channels_are_joint_stereo_where_packets_carry_the_intensity_stereo_requests(int channels, bool request, string expected)
    {
        Assert.Equal(expected, Analyze(0, 1, 0, channels, request).ChannelMode);
    }

    [Fact]
    public void Coded_bandwidth_is_the_top_of_the_highest_layer()
    {
        StreamInfo stream = Analyze(0, 1, 0);
        Assert.Equal([4000.0], Values(stream, "Coded Bandwidth"));
        Assert.Equal([4000.0], Values(stream, "Coded Bandwidth Over Time"));
    }

    [Theory]
    [InlineData(2, true, "Joint stereo")]
    [InlineData(2, false, "Stereo")]
    [InlineData(1, true, "Mono")]
    public void Two_channels_are_joint_stereo_where_packets_carry_the_intensity_stereo_requests(int channels, bool request, string expected)
    {
        Assert.Equal(expected, Analyze(0, 1, 0, channels, request).ChannelMode);
    }

    [Fact]
    public void The_pitch_is_the_lag_of_each_subframe_from_17_samples()
    {
        Series pitch = Analyze(0, 0, 0).Series.Single(s => s.Name == "Pitch");
        Assert.Equal("samples", pitch.Unit);
        Assert.Equal([27.0, 37.0, 47.0, 57.0], pitch.Values.ToArray());
    }

    [Theory]
    [InlineData(0, 4, 4.34)]
    [InlineData(1, 4, -4.34)]
    [InlineData(0, 31, 33.66)]
    [InlineData(1, 31, -33.66)]
    [InlineData(1, 0, 0.0)]
    public void The_balance_has_the_sign_and_the_step_of_its_request(int sign, int exponent, double expected)
    {
        StreamInfo stream = Analyze(sign, exponent, 0);
        Assert.Equal("dB", stream.Series.Single(s => s.Name == "Stereo Balance").Unit);
        Assert.Equal(expected, Values(stream, "Stereo Balance").Single());
    }

    [Theory]
    [InlineData(0, 25.0)]
    [InlineData(1, 31.5)]
    [InlineData(2, 39.7)]
    [InlineData(3, 50.0)]
    public void The_energy_ratio_is_the_value_its_index_picks(int ratio, double expected)
    {
        Assert.Equal([expected], Values(Analyze(0, 1, ratio), "Stereo Energy Ratio"));
    }

    [Fact]
    public void The_excitation_gain_is_in_dB_from_its_index()
    {
        Series gain = Analyze(0, 0, 0).Series.Single(s => s.Name == "Excitation Gain");
        Assert.Equal("dB", gain.Unit);

        // Index 9: 9 x 20 log10(e) / 3.5 = 22.335 dB.
        Assert.Equal([22.34], gain.Values.ToArray());
    }

    [Fact]
    public void The_gain_of_a_wideband_layer_of_submode_1_is_in_dB_from_its_index()
    {
        var bits = new Bits();

        // A narrowband frame of submode 1 (43 bits, all zero data), then the wideband layer: its marker, submode 1, two LSP indexes and four 5-bit gains.
        bits.Put(0, 1);
        bits.Put(1, 4);
        bits.Put(0, 38);
        bits.Put(1, 1);
        bits.Put(1, 3);
        bits.Put(0, 12);
        foreach (int q in new[] { 0, 10, 20, 31 })
        {
            bits.Put(q, 5);
        }

        var builder = new OggBuilder()
            .Page(9, 0, 2, OggBuilder.SpeexHeader(16000, 1))
            .Page(9, 0, 0, OggBuilder.VorbisComment("Encoded with Speex 1.2.1"))
            .Page(9, 320 - 143, 4, bits.Bytes);
        StreamInfo stream = Analyzer.CreateDefault().Analyze("speex.spx", new MemoryStream(builder.Bytes)).Streams.Single();

        // (q - 10) x 20 log10(e) / 8 dB.
        Assert.Equal([-10.86, 0.0, 10.86, 22.80], Values(stream, "Wideband Gain"));
        Assert.DoesNotContain(stream.Series, s => s.Name == "Wideband Gain Index");
    }

    [Fact]
    public void The_pitch_gain_and_the_gain_correction_are_counted_by_index()
    {
        StreamInfo stream = Analyze(0, 0, 0);
        CategorySeries gains = stream.CategorySeries.Single(s => s.Name == "Pitch Gain Index");
        Assert.Equal(4, gains.Total);
        foreach (int index in new[] { 1, 2, 3, 4 })
        {
            Assert.Equal(1, gains.Counts[index]);
        }

        CategorySeries corrections = stream.CategorySeries.Single(s => s.Name == "Gain Correction Index");
        Assert.Equal([2L, 2L], corrections.Counts.Take(2).ToArray());
        Assert.Equal(3, stream.CategorySeries.Count(s => s.Name.StartsWith("Narrowband Line Spectral Pairs", StringComparison.Ordinal)));
    }
}
