using Encspect.Formats.MpegAudio.Mp3Pro;

namespace Encspect.Tests.Formats.MpegAudio;

// The band tables of an mp3PRO header (ISO/IEC 14496-3 4.6.18.3 at the output rate, with mp3PRO's start offsets, range limits and table check): the tables of
// headers that cover each rate and region, and each clause of the table check that the header grid reaches.
public class Mp3ProBandsTests
{
    private static SbrHeader Header(int start, int stop, int crossover) =>
        new(0, 0, start, stop, crossover, 0, false, false, false, 0, 2, 1, 2, 2, 2, 1, 1, 0, 0);

    [Theory]
    [InlineData(44100, 0, 0, 0, 12, 12, 23, 10, 5, 2, "2x9")]
    [InlineData(44100, 0, 3, 3, 12, 15, 29, 9, 5, 2, "5x7,4x7")]
    [InlineData(48000, 5, 7, 3, 16, 19, 38, 9, 5, 2, "5x11,8x8")]
    [InlineData(32000, 0, 13, 0, 16, 16, 64, 18, 9, 4, "2x14,4x11,3x13,6x10")]
    [InlineData(32000, 11, 3, 0, 32, 32, 38, 2, 1, 1, "26x6")]
    public void The_tables_of_a_header_are_built_at_the_output_rate(int rate, int start, int stop, int crossover, int k0, int kx, int k2, int high, int low, int noise, string patches)
    {
        Mp3ProBands? tables = Mp3ProBands.Build(Header(start, stop, crossover), rate, 0, out string? error);

        Assert.Null(error);
        Assert.NotNull(tables);
        Assert.Equal((k0, kx, k2, high, low, noise), (tables.K0, tables.Kx, tables.K2, tables.HighBands, tables.LowBands, tables.NoiseBands));
        Assert.Equal(patches, string.Join(",", tables.Patches.Select(p => $"{p.Source}x{p.Count}")));
    }

    [Theory]
    [InlineData(44100, 0, 13, 0, "the replicated range of 52 bands (from band 12 to band 64) is outside 1 to 36")]
    [InlineData(44100, 11, 3, 0, "the master frequency table has a region without bands")]
    [InlineData(48000, 0, 0, 0, "the master frequency table has a region without bands")]
    [InlineData(44100, 5, 0, 7, "the crossover band 7 is at or past the top of the master table, which has 4 bands")]
    [InlineData(44100, 11, 7, 3, "the crossover is at band 33, above band 32")]
    public void A_header_whose_tables_fail_the_check_gives_the_clause(int rate, int start, int stop, int crossover, string expected)
    {
        Mp3ProBands? tables = Mp3ProBands.Build(Header(start, stop, crossover), rate, 0, out string? error);

        Assert.Null(tables);
        Assert.Equal(expected, error);
    }
}
