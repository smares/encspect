using Encspect.Formats.Aac;
using Xunit;

namespace Encspect.Tests.Formats.Aac;

// The lag the walk reads from acb_index (ISO/IEC 23003-3:2020 7.14.5.1): the segment boundaries of the 9-bit quantizer, the clamps of the anchor of the 6-bit one, the rates of the core and
// the anchoring at 3 subframes, which docs/design/usac.md lists as a departure from the text that the conformance streams follow.
public sealed class UsacAcelpLagTests
{
    private static int Lag(int rate, int index, bool isAbsolute, int previous)
    {
        BlockReader.AcelpPitchBounds(rate, out int min, out int fr2, out int max);
        BlockReader.AcelpLag(index, isAbsolute, previous, min, fr2, max, out int quarters);
        return quarters;
    }

    [Theory]
    [InlineData(12800, 34, 128, 231)]
    [InlineData(9600, 26, 136, 183)]
    [InlineData(24000, 64, 98, 411)]
    [InlineData(6000, 16, 146, 123)]
    [InlineData(96000, 255, -93, 1557)]
    public void The_bounds_follow_the_rate(int rate, int min, int fr2, int max)
    {
        BlockReader.AcelpPitchBounds(rate, out int actualMin, out int actualFr2, out int actualMax);

        Assert.Equal((min, fr2, max), (actualMin, actualFr2, actualMax));
    }

    [Theory]
    [InlineData(12800, 0, 136)]
    [InlineData(12800, 375, (34 * 4) + 375)]
    [InlineData(12800, 376, 128 * 4)]
    [InlineData(12800, 376 + 63, (128 * 4) + 126)]
    [InlineData(12800, 376 + 64, 160 * 4)]
    [InlineData(12800, 511, 231 * 4)]
    [InlineData(9600, 0, 26 * 4)]
    [InlineData(9600, 440, 136 * 4)]
    public void The_nine_bit_index_has_quarter_half_and_whole_segments(int rate, int index, int quarters)
    {
        Assert.Equal(quarters, Lag(rate, index, true, 0));
    }

    [Theory]
    [InlineData(12800, 30, 0, (34 + 8 - 8) * 4)]
    [InlineData(12800, 300, 5, (231 - 7 - 8) * 4 + 5)]
    [InlineData(12800, 84, 63, (76 * 4) + 63)]
    [InlineData(24000, 10, 7, ((64 + 8 - 8) * 4) + 7)]
    public void The_anchor_of_the_six_bit_index_is_kept_within_its_bounds(int rate, int previous, int index, int quarters)
    {
        Assert.Equal(quarters, Lag(rate, index, false, previous));
    }

    [Fact]
    public void A_lag_past_the_decoders_buffers_is_clamped_with_its_fraction()
    {
        // A rate of 128 kHz (a UsacConfig can name any) puts TMIN at 340 and a 6-bit lag at the clamp of 7.14.5.1 near 2,000 samples.
        BlockReader.AcelpPitchBounds(128000, out int min, out int fr2, out int max);
        int whole = BlockReader.AcelpLag(63, false, 5000, min, fr2, max, out int quarters);

        Assert.True(whole > BlockReader.MaxAcelpLag);
        Assert.Equal((BlockReader.MaxAcelpLag * 4) + 3, quarters);
    }

    [Theory]
    [InlineData(8000, 626)]
    [InlineData(6000, 575)]
    [InlineData(12800, 231 * 4)]
    public void The_highest_nine_bit_lag_can_pass_TMAX_at_low_rates(int rate, int quarters)
    {
        Assert.Equal(quarters, Lag(rate, 511, true, 0));
        BlockReader.AcelpPitchBounds(rate, out _, out _, out int max);
        Assert.Equal(rate < 12800, quarters > max * 4);
    }

    [Fact]
    public void A_six_bit_index_anchors_on_the_lag_before_the_clamp()
    {
        BlockReader.AcelpPitchBounds(200000, out int min, out int fr2, out int max);
        int whole = BlockReader.AcelpLag(511, true, 0, min, fr2, max, out _);
        BlockReader.AcelpLag(0, false, whole, min, fr2, max, out int quarters);

        Assert.Equal(BlockReader.MaxAcelpLag * 4, quarters);
        Assert.True(whole > BlockReader.MaxAcelpLag);
    }

    // Writes acelp_coding (Table 40) for acelp_core_mode 0: 2 bits of mean energy, then per subframe the acb_index, the filtering flag, 20 bits of codebook index and 7 of gain.
    private static byte[] Frame(int subframes, params int[] indexes)
    {
        var bits = new List<bool>();
        void Write(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                bits.Add(((value >> i) & 1) != 0);
            }
        }

        Write(0, 2);
        for (int sfr = 0; sfr < subframes; sfr++)
        {
            Write(indexes[sfr], sfr == 0 || (subframes == 4 && sfr == 2) ? 9 : 6);
            Write(1, 1);
            Write(0, 20);
            Write(0, 7);
        }

        var bytes = new byte[(bits.Count + 7) / 8 + 1];
        for (int i = 0; i < bits.Count; i++)
        {
            if (bits[i])
            {
                bytes[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return bytes;
    }

    private static int[] Read(int subframes, int rate, params int[] indexes)
    {
        byte[] data = Frame(subframes, indexes);
        var bits = new AacBits(data, 0, data.Length * 8);
        var figures = new LpdFigures(0);
        BlockReader.UsacAcelpFrame(ref bits, 0, subframes, rate, ref figures, default);

        return [.. Enumerable.Range(0, figures.Subframes).Select(i => figures.Lags[i])];
    }

    [Fact]
    public void Four_subframes_anchor_each_six_bit_index_on_the_subframe_before_it()
    {
        // 12.8 kHz: index 200 is 84 samples (336 quarters); a 6-bit index 63 from 76 is 91.75; the third subframe is a 9-bit one again, and the fourth anchors on it.
        int[] lags = Read(4, 12800, 200, 63, 100, 0);

        Assert.Equal([336, (76 * 4) + 63, (34 * 4) + 100, (((34 * 4) + 100) / 4 - 8) * 4], lags);
    }

    [Fact]
    public void Three_subframes_anchor_the_third_on_the_first_as_the_conformance_streams_do()
    {
        // The text says the previous subframe (91, whose anchor would be 83 and the lag 332); the decoder, which matches ISO's reference waveforms, anchors on the first (84, from 76: 304).
        int[] lags = Read(3, 12800, 200, 63, 0);

        Assert.Equal([336, (76 * 4) + 63, 76 * 4], lags);
    }

    [Fact]
    public void The_rate_of_the_core_moves_the_segments()
    {
        int[] lags = Read(3, 9600, 0, 0, 0);

        Assert.Equal(26 * 4, lags[0]);
    }
}
